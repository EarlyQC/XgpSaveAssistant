using System.Text.RegularExpressions;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Core.Operations;

public enum UnmatchedReason
{
	MissingSlot, DifferentFormat, RestorePoint, Backup, Platform, PathMismatch, Unknown
}

public sealed record UnmatchedFile(string Path, UnmatchedReason Reason, string? Slot = null);

public static class UnmatchedFiles
{
	private static readonly Regex Slot = new(@"^(user|slot|save|profile)[_-]?(\d{1,6})(\.[a-z0-9]+)$",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	private static readonly Regex Backup = new(@"(?:\.bak\d*|\.backup|\.old|[_-]v?\d+(?:\.\d+){1,4}\.[a-z0-9]+)$",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	// These are hints for the user, never alternative bindings or permission to write.
	public static IReadOnlyList<UnmatchedFile> Inspect(GameSaveContext context, ImportPlan plan, string path)
	{
		var rows = plan.Preview ?? throw new InvalidDataException("Missing preview.");
		var extra = rows.Where(x => x.Status == ImportPreviewStatus.Ignore).ToList();
		if (extra.Count == 0) return Array.Empty<UnmatchedFile>();
		var targets = rows.Where(x => x.Target != null).ToArray();
		var leaves = targets.Select(x => Path.GetFileName(x.LogicalPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var slots = leaves.Select(x => Slot.Match(x!)).Where(m => m.Success)
			.Select(m => m.Groups[1].Value + m.Groups[3].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var shared = targets.FirstOrDefault(x =>
			Path.GetFileName(x.LogicalPath).Equals("sharedData.dat", StringComparison.OrdinalIgnoreCase))?.Target;
		var result = new List<UnmatchedFile>();
		using var source = SaveImportSource.Open(path, CancellationToken.None);
		foreach (var item in extra)
		{
			var name = item.LogicalPath;
			var leaf = Path.GetFileName(name);
			var match = Slot.Match(leaf);
			var role = UnmatchedReason.Unknown;
			string? number = null;
			if (leaf.Equals("steam_autocloud.vdf", StringComparison.OrdinalIgnoreCase))
				role = UnmatchedReason.Platform;
			else if (Backup.IsMatch(leaf))
				role = UnmatchedReason.Backup;
			else if (name.Split('/').Any(part => part.StartsWith("Restore_Points", StringComparison.OrdinalIgnoreCase)))
				role = UnmatchedReason.RestorePoint;
			else if (leaves.Contains(leaf))
				role = UnmatchedReason.PathMismatch;
			else if (match.Success && slots.Contains(match.Groups[1].Value + match.Groups[3].Value))
			{
				role = UnmatchedReason.MissingSlot;
				number = match.Groups[2].Value;
			}
			else if (shared != null && leaf.Equals("shared.dat", StringComparison.OrdinalIgnoreCase))
			{
				var file = context.Containers.Single(c => c.Name == shared.ContainerName)
					.Files.Single(f => f.Name == shared.FileName);
				using var local = File.OpenRead(file.Path);
				using var other = source.OpenEntry(name);
				if (local.ReadByte() == '{' && other.ReadByte() == 0)
					role = UnmatchedReason.DifferentFormat;
			}
			result.Add(new UnmatchedFile(name, role, number));
		}
		return result.OrderBy(x => x.Reason).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToArray();
	}

	public static async Task<ExportPlan> PrepareExportAsync(string path, IReadOnlyList<UnmatchedFile> files,
		ITempWorkspace workspace, CancellationToken token)
	{
		if (files.Count == 0) throw new InvalidOperationException("No unmatched files.");
		using var source = SaveImportSource.Open(path, token);
		var available = source.Names.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var result = new List<ExportArtifact>();
		long remaining = 4L * 1024 * 1024 * 1024;
		var buffer = new byte[81920];
		foreach (var item in files)
		{
			var name = SaveImportSource.NormalizePath(item.Path);
			if (!available.Remove(name)) throw new InvalidDataException("Source changed. Refresh the import preview.");
			var temp = workspace.GetPath($"unmatched/{result.Count}.bin");
			await using var input = source.OpenEntry(name);
			await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
			int read;
			while ((read = await input.ReadAsync(buffer.AsMemory(), token)) > 0)
			{
				if ((remaining -= read) < 0) throw new InvalidDataException("Unmatched files exceed the 4 GiB limit.");
				await output.WriteAsync(buffer.AsMemory(0, read), token);
			}
			result.Add(new ExportArtifact(name, temp));
		}
		return new ExportPlan(result, $"Unmatched_{DateTime.Now:yyyyMMdd_HHmmss_fff}.zip");
	}
}
