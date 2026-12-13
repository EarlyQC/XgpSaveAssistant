using System.IO.Compression;
using XgpSaveAssistant.Core.Operations;

namespace XgpSaveAssistant.Core.SaveHandlers;

// Index once, resolve paths before opening payloads, then stage only the winning mapping.
internal sealed class SaveImportSource : IDisposable
{
	private const long MaxArchiveBytes = 4L * 1024 * 1024 * 1024;
	private readonly Dictionary<string, Func<Stream>> _files = new(StringComparer.OrdinalIgnoreCase);
	private ZipArchive? _archive;

	private SaveImportSource() { }

	public IEnumerable<string> Names => _files.Keys;
	public Stream OpenEntry(string name) => _files[name]();
	public bool IsSingleFile { get; private set; }

	public static SaveImportSource Open(string path, CancellationToken token, bool forceSingleFile = false)
	{
		token.ThrowIfCancellationRequested();
		var source = new SaveImportSource();
		try
		{
			var root = Path.GetFullPath(path);
			CheckLink(root);
			if (!forceSingleFile && Directory.Exists(root))
			{
				var options = new EnumerationOptions
				{
					RecurseSubdirectories = true,
					IgnoreInaccessible = false,
					AttributesToSkip = FileAttributes.ReparsePoint
				};
				foreach (var file in Directory.EnumerateFiles(root, "*", options))
				{
					token.ThrowIfCancellationRequested();
					source.AddFile(Path.GetRelativePath(root, file), file);
				}
			}
			else if (!forceSingleFile && Path.GetExtension(root).Equals(".zip", StringComparison.OrdinalIgnoreCase))
			{
				source._archive = ZipFile.OpenRead(root);
				foreach (var entry in source._archive.Entries)
				{
					token.ThrowIfCancellationRequested();
					var directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
					var name = NormalizePath(directory ? entry.FullName[..^1] : entry.FullName);
					if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
						((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
						throw new InvalidDataException($"Invalid batch source path: {name}");
					if (directory) continue;
					if (!source._files.TryAdd(name, entry.Open))
						throw new InvalidDataException($"Duplicate batch source path: {name}");
				}
			}
			else
			{
				source.IsSingleFile = true;
				source.AddFile(Path.GetFileName(root), root);
			}
			return source;
		}
		catch
		{
			source.Dispose();
			throw;
		}
	}

	private static void CheckLink(string path)
	{
		if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
			throw new InvalidDataException($"Invalid batch source path: {path}");
	}

	private void AddFile(string name, string file)
	{
		name = NormalizePath(name);
		if (!_files.TryAdd(name, () =>
		{
			CheckLink(file);
			return File.OpenRead(file);
		}))
			throw new InvalidDataException($"Duplicate batch source path: {name}");
	}

	internal static string NormalizePath(string path)
	{
		var normalized = path.Replace('\\', '/');
		if (Path.IsPathRooted(path) || normalized.Split('/').Any(part =>
			string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
			part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':')))
			throw new InvalidDataException($"Invalid batch source path: {path}");
		return normalized;
	}

	internal const string AmbiguousFolders = "Multiple source folders match the current WGS target paths.";

	public Dictionary<string, string> Match(IReadOnlyList<MappedSaveEntry> entries, bool wrapped,
		out bool multipleRoots)
	{
		multipleRoots = false;
		var matches = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (IsSingleFile)
		{
			var name = Names.Single();
			foreach (var entry in entries)
			{
				var leaf = Path.GetFileName(NormalizePath(entry.OutputName));
				if (!leaf.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
				if (matches.Count != 0)
					throw new InvalidDataException($"Single source file name is ambiguous across WGS target paths: {name}");
				matches.Add(entry.OutputName, name);
			}
			return matches;
		}

		var expected = entries.ToDictionary(entry => NormalizePath(entry.OutputName),
			entry => entry.OutputName, StringComparer.OrdinalIgnoreCase);
		var maxDepth = expected.Keys.Max(path => path.Count(c => c == '/') + 1);
		string? prefix = null;
		foreach (var name in Names)
		{
			if (!wrapped)
			{
				if (expected.TryGetValue(name, out var exact)) matches.Add(exact, name);
				continue;
			}

			// A single prefix must explain every match, including competing suffixes of one path.
			var depth = maxDepth;
			for (var i = name.LastIndexOf('/'); i > 0 && depth-- > 0; i = name.LastIndexOf('/', i - 1))
			{
				if (!expected.TryGetValue(name[(i + 1)..], out var output)) continue;
				var wrapper = name[..(i + 1)];
				prefix ??= wrapper;
				multipleRoots |= !prefix.Equals(wrapper, StringComparison.OrdinalIgnoreCase);
				if (!matches.TryAdd(output, name))
					throw new InvalidDataException(AmbiguousFolders);
			}
		}
		return matches;
	}

	public async Task<ImportPlan> PrepareAsync(IReadOnlyList<MappedSaveEntry> entries,
		IReadOnlyDictionary<string, string> matches, ITempWorkspace workspace, CancellationToken token)
	{
		var mutations = new List<PlannedWgsMutation>();
		var preview = new List<ImportPreviewEntry>();
		var remaining = MaxArchiveBytes;
		var buffer = new byte[81920];
		foreach (var entry in entries.OrderBy(entry => NormalizePath(entry.OutputName), StringComparer.OrdinalIgnoreCase))
		{
			token.ThrowIfCancellationRequested();
			var path = NormalizePath(entry.OutputName);
			if (!matches.TryGetValue(entry.OutputName, out var source))
			{
				preview.Add(new ImportPreviewEntry(path, ImportPreviewStatus.Keep) { Target = entry.Target });
				continue;
			}

			var staged = workspace.GetPath($"batch/{mutations.Count:D6}.bin");
			await using (var input = _files[source]())
			await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				int read;
				while ((read = await input.ReadAsync(buffer.AsMemory(), token)) > 0)
				{
					if (_archive != null && (remaining -= read) < 0)
						throw new InvalidDataException("Matched ZIP files exceed the 4 GiB import limit.");
					await output.WriteAsync(buffer.AsMemory(0, read), token);
				}
			}
			ValidateReplacement(entry.SourcePath, staged);
			mutations.Add(new PlannedReplacement(entry.Target, staged));
			preview.Add(new ImportPreviewEntry(path, ImportPreviewStatus.Replace, source) { Target = entry.Target });
		}

		foreach (var ignored in Names.Except(matches.Values, StringComparer.OrdinalIgnoreCase)
			.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
			preview.Add(new ImportPreviewEntry(ignored, ImportPreviewStatus.Ignore));
		return new ImportPlan(mutations, new[]
		{
			"Close the game and Xbox app before continuing. Cloud synchronization may overwrite imported files.",
			"A complete WGS backup will be created before any file is replaced."
		}, preview);
	}

	internal static void ValidateReplacement(string target, string replacement)
	{
		using var current = File.OpenRead(target);
		using var source = File.OpenRead(replacement);
		if (source.Length == 0 && current.Length != 0)
			throw new InvalidDataException("An empty source file cannot replace a non-empty WGS target.");
		var expected = DetectStrongSignature(current);
		if (expected != null && expected != DetectStrongSignature(source))
			throw new InvalidDataException($"Source content is incompatible with the '{expected}' WGS target format.");
	}

	private static string? DetectStrongSignature(Stream stream)
	{
		using var reader = new BinaryReader(stream);
		ReadOnlySpan<byte> data = reader.ReadBytes(16);
		if (data.StartsWith(new byte[] { 0x47, 0x56, 0x41, 0x53 })) return "GVAS";
		if (data.StartsWith(new byte[]
			{
				0x53, 0x51, 0x4C, 0x69, 0x74, 0x65, 0x20, 0x66,
				0x6F, 0x72, 0x6D, 0x61, 0x74, 0x20, 0x33, 0x00
			})) return "SQLite";
		if (data.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 })) return "ZIP";
		if (data.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "PNG";
		return null;
	}

	public void Dispose() => _archive?.Dispose();
}
