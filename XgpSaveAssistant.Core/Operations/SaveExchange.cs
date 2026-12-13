using System.Security.Cryptography;
using System.Text.Json;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Core.Operations;

// Only direct WGS mappings can be round-tripped. Special decoded exports stay plain.
public static class SaveExchange
{
	public const string ManifestName = ".xgp-transfer.json";
	private const int MaxManifestBytes = 4 * 1024 * 1024;
	private sealed record Item(string Path, WgsEntryKey Target, string Sha256);
	private sealed record Manifest(int Version, string Package, Item[] Items);

	private static string Digest(string path)
	{
		using var input = File.OpenRead(path);
		using var sha = SHA256.Create();
		return Convert.ToHexString(sha.ComputeHash(input));
	}

	private static Dictionary<string, WgsEntryKey>? DirectMap(GameSaveContext context, ExportPlan plan)
	{
		if (context.PgsSnapshot != null || !GameList.PackageEquals(context.Game.Package, context.StorePackage) ||
			!GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context)
				.Any(op => op.Definition.Id == "replace-entries")) return null;
		var physical = context.Containers.SelectMany(c => c.Files.Select(f =>
			(f.Path, Key: new WgsEntryKey(c.Name, f.Name))))
			.ToDictionary(x => x.Path, x => x.Key, StringComparer.OrdinalIgnoreCase);
		var map = new Dictionary<string, WgsEntryKey>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in plan.Files)
		{
			if (!physical.TryGetValue(file.PreparedFile, out var key)) return null;
			if (!map.TryAdd(file.OutputName.Replace('\\', '/'), key))
				throw new InvalidDataException("Duplicate export path: " + file.OutputName);
		}
		return map.Values.Distinct().Count() == map.Count ? map : null;
	}

	public static ExportPlan WithManifest(GameSaveContext context, ExportPlan plan, ITempWorkspace workspace)
	{
		var keys = DirectMap(context, plan);
		if (keys == null || keys.Count == 0) return plan;
		if (keys.ContainsKey(ManifestName)) throw new InvalidDataException("Reserved transfer path.");
		var files = new List<ExportArtifact>();
		var items = new List<Item>();
		foreach (var file in plan.Files)
		{
			var name = file.OutputName.Replace('\\', '/');
			var staged = workspace.GetPath($"exchange/export/{items.Count}.bin");
			File.Copy(file.PreparedFile, staged);
			files.Add(new ExportArtifact(name, staged));
			items.Add(new Item(name, keys[name], Digest(staged)));
		}
		var json = JsonSerializer.SerializeToUtf8Bytes(new Manifest(1, context.StorePackage, items.ToArray()));
		if (json.Length > MaxManifestBytes) throw new InvalidDataException("Transfer manifest too large.");
		var path = workspace.GetPath("exchange/export/index.json");
		File.WriteAllBytes(path, json);
		files.Add(new ExportArtifact(ManifestName, path));
		return plan with { Files = files };
	}

	public static async Task<ImportPlan> PrepareAsync(GameSaveContext context, string path,
		ITempWorkspace workspace, CancellationToken token, bool allowUnmatchedReview = false)
	{
		var operations = GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context);
		var import = operations.Single(x => x.Definition.Id == "replace-entries");
		async Task<ImportPlan> Prepare(string source) =>
			(ImportPlan)await import.PrepareAsync(context,
				new OperationArguments(new Dictionary<string, object?>
				{
					["batch-source"] = source, ["unmatched-review"] = allowUnmatchedReview
				}), workspace, token);

		if (!Directory.Exists(path) && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
			return await Prepare(path);
		using var source = SaveImportSource.Open(path, token);
		if (allowUnmatchedReview && !source.Names.Any())
			throw new InvalidDataException(Directory.Exists(path)
				? "No readable files in selected folder." : "No readable files in selected ZIP.");
		var indexes = source.Names.Where(n =>
			Path.GetFileName(n).Equals(ManifestName, StringComparison.OrdinalIgnoreCase)).ToArray();
		if (indexes.Length == 0) return await Prepare(path);
		if (indexes.Length != 1) throw new InvalidDataException("Invalid transfer manifest.");
		var prefix = indexes[0][..^ManifestName.Length];
		Manifest? manifest;
		try
		{
			using var stream = source.OpenEntry(indexes[0]);
			using var json = new MemoryStream();
			var buffer = new byte[16384];
			int n;
			while ((n = await stream.ReadAsync(buffer.AsMemory(), token)) != 0)
			{
				if (json.Length + n > MaxManifestBytes) throw new InvalidDataException("Invalid transfer manifest.");
				json.Write(buffer, 0, n);
			}
			manifest = JsonSerializer.Deserialize<Manifest>(json.ToArray());
		}
		catch (JsonException ex) { throw new InvalidDataException("Invalid transfer manifest.", ex); }
		if (manifest is not { Version: 1, Items.Length: > 0 } ||
			!GameList.PackageEquals(manifest.Package, context.Game.Package) ||
			!GameList.PackageEquals(manifest.Package, context.StorePackage))
			throw new InvalidDataException("Transfer package mismatch.");

		var export = operations.Single(x => x.Definition.Id == "extract");
		var plan = (ExportPlan)await export.PrepareAsync(context,
			new OperationArguments(new Dictionary<string, object?>()), workspace, token);
		var currentByName = DirectMap(context, plan)
			?? throw new InvalidDataException("Transfer mapping unavailable.");
		var current = currentByName.ToDictionary(x => x.Value, x => x.Key);
		var files = source.Names.Except(indexes).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var expected = new Dictionary<WgsEntryKey, string>();
		var matches = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (files.Count != manifest.Items.Length) throw new InvalidDataException("Transfer file count mismatch.");
		foreach (var item in manifest.Items)
		{
			if (item?.Target == null || string.IsNullOrWhiteSpace(item.Path) ||
				!files.Remove(prefix + item.Path) || !current.TryGetValue(item.Target, out var logical) ||
				!expected.TryAdd(item.Target, item.Sha256) || !matches.TryAdd(logical, prefix + item.Path))
				throw new InvalidDataException("Transfer mapping unavailable.");
		}
		// The destination supplies the actual targets. An archive never supplies a disk path.
		var entries = plan.Files.Select(f =>
		{
			var logical = f.OutputName.Replace('\\', '/');
			return new MappedSaveEntry(logical, currentByName[logical], f.PreparedFile);
		}).ToList();
		var result = await source.PrepareAsync(entries, matches, workspace, token);
		if (result.Mutations.Count != expected.Count || result.Mutations.Any(m =>
			m is not PlannedReplacement replacement || !expected.Remove(m.Target, out var digest) ||
			!string.Equals(digest, Digest(replacement.PreparedFile), StringComparison.Ordinal)))
			throw new InvalidDataException("Transfer content or mapping changed.");
		return result with { Preview = result.Preview!.Where(p => p.LogicalPath != indexes[0]).ToArray() };
	}
}
