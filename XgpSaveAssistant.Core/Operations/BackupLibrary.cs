using System.Globalization;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Extensions;

namespace XgpSaveAssistant.Core.Operations;

public sealed record SaveBackup(string DirectoryPath, DateTime CreatedLocal, int FileCount, long SizeBytes);

public static class BackupLibrary
{
	private const int MaxEntries = 100_000;

	public static IReadOnlyList<SaveBackup> List(GameSaveContext context, string backupRoot)
	{
		var results = new List<SaveBackup>();
		if (!IsWgs(context) || !Directory.Exists(backupRoot)) return results;

		var root = new DirectoryInfo(backupRoot);
		var remaining = MaxEntries;
		// 1.0.2 used date/localized game name/user tag/time-guid. Never infer identity
		// from the game folder or descend into unrelated accounts to find indexes.
		foreach (var date in Children(root))
		{
			if (!DateTime.TryParseExact(date.Name, "yyyy.MM.dd", CultureInfo.InvariantCulture,
				DateTimeStyles.None, out _)) continue;
			foreach (var game in Children(date))
			{
				var account = new DirectoryInfo(Path.Combine(game.FullName, context.UserContainer.UserTag));
				foreach (var operation in Children(account))
				{
					if (!TryTimestamp(date.Name, operation.Name, out var created)) continue;
					try
					{
						var (_, count, size) = Inspect(context, operation);
						results.Add(new SaveBackup(operation.FullName, created, count, size));
					}
					catch (Exception ex) when (Unreadable(ex))
					{
						// An incomplete copy or an unrelated package must not hide other backups.
					}
				}
			}
		}
		return results.OrderByDescending(x => x.CreatedLocal).ThenBy(x => x.DirectoryPath, StringComparer.Ordinal).ToArray();

		IEnumerable<DirectoryInfo> Children(DirectoryInfo parent)
		{
			if (remaining <= 0 || !parent.Exists || !NoLinks(parent)) return Array.Empty<DirectoryInfo>();
			try
			{
				var children = parent.EnumerateDirectories("*", new EnumerationOptions
				{
					AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true
				}).Take(remaining).ToArray();
				remaining -= children.Length;
				return children;
			}
			catch (Exception ex) when (Unreadable(ex))
			{
				return Array.Empty<DirectoryInfo>();
			}
		}
	}

	public static GameSaveContext ReadBackup(GameSaveContext context, string backupRoot, SaveBackup backup)
	{
		if (!IsWgs(context) || string.IsNullOrWhiteSpace(backupRoot) || !Path.IsPathFullyQualified(backup.DirectoryPath))
			throw new InvalidDataException("A WGS account and an absolute backup path are required.");

		var operation = new DirectoryInfo(Path.TrimEndingDirectorySeparator(backup.DirectoryPath));
		var account = operation.Parent;
		var date = account?.Parent?.Parent;
		if (date?.Parent == null || !SamePath(date.Parent.FullName, backupRoot) ||
			!string.Equals(account!.Name, context.UserContainer.UserTag, StringComparison.OrdinalIgnoreCase) ||
			!TryTimestamp(date.Name, operation.Name, out var created) || created != backup.CreatedLocal)
			throw new InvalidDataException("This backup does not belong to the selected account and backup root.");

		var (snapshot, count, size) = Inspect(context, operation);
		if (count != backup.FileCount || size != backup.SizeBytes)
			throw new InvalidDataException("The backup changed since it was listed.");
		return snapshot;
	}

	public static ImportPlan PrepareRestore(GameSaveContext context, string backupRoot, SaveBackup backup, ITempWorkspace workspace)
	{
		var snapshot = ReadBackup(context, backupRoot, backup);
		var source = Targets(snapshot);
		var (live, _, _) = Inspect(context, new DirectoryInfo(context.UserContainer.Dir));
		var current = Targets(live);
		var selected = Targets(context);
		if (selected.Count != current.Count || current.Any(x =>
			!selected.TryGetValue(x.Key, out var path) || !SamePath(x.Value, path)))
			throw new InvalidOperationException("The selected WGS entries changed. Refresh the account before restoring.");
		if (source.Keys.Any(key => !current.ContainsKey(key)))
			throw new InvalidDataException("The backup contains WGS entries missing from the current account.");

		var temp = new DirectoryInfo(workspace.RootPath);
		if (!NoLinks(temp) || IsWithin(temp.FullName, live.UserContainer.Dir) || IsWithin(temp.FullName, backupRoot))
			throw new InvalidDataException("Restoration requires a separate temporary workspace.");

		var mutations = new List<PlannedWgsMutation>();
		var preview = new List<ImportPreviewEntry>();
		foreach (var key in current.Keys)
		{
			var replace = source.TryGetValue(key, out var file);
			var logicalPath = $"{key.ContainerName}/{key.FileName}";
			preview.Add(new ImportPreviewEntry(logicalPath,
				replace ? ImportPreviewStatus.Replace : ImportPreviewStatus.Keep, replace ? logicalPath : null) { Target = key });
			if (!replace) continue;
			var staged = workspace.GetPath($"restore-{Guid.NewGuid():N}");
			if (!SamePath(Path.GetDirectoryName(staged)!, temp.FullName))
				throw new InvalidDataException("Invalid restore staging path.");
			File.Copy(file!, staged, overwrite: false);
			XgpSaveAssistant.Core.SaveHandlers.SaveImportSource.ValidateReplacement(current[key], staged);
			mutations.Add(new PlannedReplacement(key, staged));
		}
		return new ImportPlan(mutations, Array.Empty<string>(), preview);
	}

	private static bool IsWgs(GameSaveContext context)
	{
		var tag = context.UserContainer.UserTag;
		return context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase) && context.PgsSnapshot == null &&
			string.Equals(context.UserContainer.Source, "wgs", StringComparison.OrdinalIgnoreCase) &&
			!string.IsNullOrWhiteSpace(tag) && tag.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
			tag.TrimEnd(' ', '.') == tag && !GameList.PackageEquals(context.StorePackage, "") &&
			GameList.PackageEquals(context.Game.Package, context.StorePackage);
	}

	private static bool TryTimestamp(string date, string operation, out DateTime created)
	{
		created = default;
		return operation.Length == 45 && operation[12] == '-' && Guid.TryParseExact(operation[13..], "N", out _) &&
			DateTime.TryParseExact($"{date} {operation[..12]}", "yyyy.MM.dd HH-mm-ss-fff",
				CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out created);
	}

	private static (GameSaveContext Context, int Count, long Size) Inspect(GameSaveContext context, DirectoryInfo folder)
	{
		if (!NoLinks(folder)) throw new InvalidDataException("Invalid WGS directory or reparse point.");
		var index = new FileInfo(Path.Combine(folder.FullName, "containers.index"));
		if (!index.Exists || index.Attributes.HasFlag(FileAttributes.ReparsePoint) || index.Length > 32 * 1024 * 1024)
			throw new InvalidDataException("Missing or invalid WGS index.");

		using var reader = new BinaryReader(index.OpenRead());
		var slots = ValidateIndex(reader, context.StorePackage);
		var count = 0;
		long size = 0;
		var remaining = MaxEntries;
		long metadataBudget = MaxEntries * (8 + 160L); // blob header + fixed-size file record
		Measure(folder, 0);

		var parsed = new XboxContainerRepository().CreateGameSaveContext(context.Game,
			context.UserContainer with { Dir = folder.FullName });
		if (parsed.Containers.Count != slots || !GameList.PackageEquals(parsed.StorePackage, context.StorePackage))
			throw new InvalidDataException("Incomplete or incompatible WGS backup.");
		Targets(parsed);
		return (parsed, count, size);

		void Measure(DirectoryInfo directory, int depth)
		{
			if (depth > 8) throw new InvalidDataException("Unexpected WGS directory depth.");
			foreach (var item in directory.EnumerateFileSystemInfos())
			{
				if (--remaining < 0 || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
					throw new InvalidDataException("Unexpected WGS directory size or reparse point.");
				if (item is DirectoryInfo child) Measure(child, depth + 1);
				else
				{
					var length = ((FileInfo)item).Length;
					if (item.Name.StartsWith("container.", StringComparison.OrdinalIgnoreCase) &&
						(metadataBudget -= length) < 0)
						throw new InvalidDataException("Oversized WGS container metadata.");
					count++;
					size = checked(size + length);
				}
			}
		}
	}

	// The shared parser trusts string lengths, accepts truncated final padding and
	// skips missing slots. Check bounds before letting it allocate or resolve blobs.
	private static int ValidateIndex(BinaryReader reader, string package)
	{
		var stream = reader.BaseStream;
		reader.ReadInt32();
		var slots = reader.ReadInt32();
		if (slots is <= 0 or > MaxEntries) throw new InvalidDataException("Invalid WGS slot count.");
		SkipString();
		var store = reader.ReadUtf16(StringLength());
		if (!GameList.PackageEquals(store, package)) throw new InvalidDataException("Different WGS package.");
		stream.Position += 12;
		SkipString();
		stream.Position += 8;
		var folders = new HashSet<Guid>();
		for (var i = 0; i < slots; i++)
		{
			SkipString();
			SkipString();
			SkipString();
			stream.Position += 1 + 4;
			var id = reader.ReadBytes(16);
			if (id.Length != 16 || !folders.Add(new Guid(id)))
				throw new InvalidDataException("Missing or repeated WGS slot directory.");
			stream.Position += 24;
		}
		if (stream.Position > stream.Length) throw new InvalidDataException("Truncated WGS index.");
		return slots;

		void SkipString()
		{
			var length = StringLength();
			stream.Position += length * 2;
		}

		int StringLength()
		{
			var length = reader.ReadInt32();
			if (length < 0 || length > (stream.Length - stream.Position) / 2)
				throw new InvalidDataException("Invalid WGS string length.");
			return length;
		}
	}

	private static Dictionary<WgsEntryKey, string> Targets(GameSaveContext context)
	{
		var targets = new Dictionary<WgsEntryKey, string>();
		var containers = new HashSet<string>(StringComparer.Ordinal);
		var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var container in context.Containers)
		{
			if (string.IsNullOrWhiteSpace(container.Name) || !containers.Add(container.Name) || container.Files.Count == 0)
				throw new InvalidDataException("Empty or ambiguous WGS container.");
			foreach (var file in container.Files)
			{
				if (string.IsNullOrWhiteSpace(file.Name) || !paths.Add(Path.GetFullPath(file.Path)) ||
					!targets.TryAdd(new WgsEntryKey(container.Name, file.Name), file.Path))
					throw new InvalidDataException("Empty or ambiguous WGS entry.");
			}
		}
		if (targets.Count == 0) throw new InvalidDataException("No WGS entries found.");
		return targets;
	}

	private static bool NoLinks(DirectoryInfo? folder)
	{
		for (; folder != null; folder = folder.Parent)
			if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
		return true;
	}

	private static bool SamePath(string left, string right) =>
		string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
			Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
			OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	private static bool IsWithin(string path, string root) =>
		SamePath(path, root) || Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
			+ Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

	private static bool Unreadable(Exception ex) =>
		ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException;
}
