using System.Security.Cryptography;
using XgpSaveAssistant.Core.Common;

namespace XgpSaveAssistant.Core.Operations;

public static class ImportPlanGuard
{
	// Compare payloads only after any manifest validation. The write guard
	// must cover exactly the same bytes we compared, without a second capture window.
	public static ImportPlan CaptureReview(GameSaveContext context, ImportPlan plan)
	{
		if (plan.Preview == null) throw new InvalidDataException("Missing import preview.");
		var targets = Resolve(context, plan);
		var pending = targets.ToDictionary(x => x.Mutation.Target);
		var changes = new List<ResolvedMutation>();
		var identical = new List<ResolvedMutation>();
		var preview = new List<ImportPreviewEntry>();
		foreach (var row in plan.Preview)
		{
			if (row.Status != ImportPreviewStatus.Replace)
			{
				preview.Add(row);
				continue;
			}
			if (row.Target == null || !pending.Remove(row.Target, out var item) || item.SourcePath == null)
				throw new InvalidDataException("Import preview does not match its targets.");
			var same = item.TargetHash == item.SourceHash;
			preview.Add(row with
			{
				Status = same ? ImportPreviewStatus.Same : ImportPreviewStatus.Replace,
				SourceSize = new FileInfo(item.SourcePath).Length
			});
			if (same) identical.Add(item);
			else changes.Add(item);
		}
		if (pending.Count != 0) throw new InvalidDataException("Incomplete import preview.");
		return plan with
		{
			Preview = preview,
			Mutations = changes.Select(x => x.Mutation).ToArray(),
			CompareOnly = identical.Select(x => x.Mutation).ToArray(),
			GuardHash = Fingerprint(context, changes.Concat(identical).ToList(), changes.Count)
		};
	}

	public static ImportPlan Capture(GameSaveContext context, ImportPlan plan)
	{
		var targets = Resolve(context, plan);
		return plan with { GuardHash = Fingerprint(context, targets, plan.Mutations.Count) };
	}

	internal static List<ResolvedMutation> Validate(GameSaveContext context, ImportPlan plan)
	{
		var targets = Resolve(context, plan);
		if (plan.GuardHash != null && plan.GuardHash != Fingerprint(context, targets, plan.Mutations.Count))
			throw StalePreview();
		// Equal entries participate in freshness checks but must not be staged or committed.
		targets.RemoveRange(plan.Mutations.Count, plan.CompareOnly.Count);
		return targets;
	}

	private static List<ResolvedMutation> Resolve(GameSaveContext context, ImportPlan plan)
	{
		if (string.IsNullOrWhiteSpace(context.StorePackage) ||
			!GameList.PackageEquals(context.StorePackage, context.Game.Package))
			throw new InvalidOperationException("The WGS package does not match the selected game.");

		var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.UserContainer.Dir));
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var result = new List<ResolvedMutation>();
		foreach (var mutation in plan.Mutations.Concat(plan.CompareOnly))
		{
			var key = mutation.Target;
			var container = context.Containers.SingleOrDefault(x => x.Name == key.ContainerName)
				?? throw new InvalidOperationException($"WGS container not found: {key.ContainerName}");
			var entry = container.Files.SingleOrDefault(x => x.Name == key.FileName)
				?? throw new InvalidOperationException($"WGS entry not found: {key.ContainerName}/{key.FileName}");
			var path = Path.GetFullPath(entry.Path);
			var relative = Path.GetRelativePath(root, path);
			if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
				throw new InvalidOperationException("Resolved WGS target is outside the selected user container.");
			if (!seen.Add(path))
				throw new InvalidOperationException($"Duplicate WGS target: {key.ContainerName}/{key.FileName}");

			var source = mutation is PlannedReplacement replacement ? Path.GetFullPath(replacement.PreparedFile) : null;
			var target = new ResolvedMutation(mutation, path, HashFile(path), source,
				source == null ? null : HashFile(source), container.Number);
			target.ValidateFolderDeletion();
			result.Add(target);
		}
		return result;
	}

	private static string Fingerprint(GameSaveContext context, List<ResolvedMutation> targets, int writeCount)
	{
		// Length-prefixed strings keep arbitrary WGS names and paths unambiguous.
		using var buffer = new MemoryStream();
		using var writer = new BinaryWriter(buffer);
		writer.Write(context.Game.Package);
		writer.Write(context.StorePackage);
		writer.Write(context.UserContainer.UserTag);
		writer.Write(Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.UserContainer.Dir)));
		writer.Write(targets.Count);
		writer.Write(writeCount);
		foreach (var item in targets)
		{
			writer.Write(item.Mutation.Target.ContainerName);
			writer.Write(item.Mutation.Target.FileName);
			writer.Write(item.ContainerNumber);
			writer.Write(item.TargetPath);
			writer.Write(item.TargetHash);
			writer.Write(item.Mutation is PlannedDeletion { DeleteContainerFolder: true });
			writer.Write(item.SourcePath ?? string.Empty);
			writer.Write(item.SourceHash ?? string.Empty);
		}
		return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
	}

	internal static string HashFile(string path)
	{
		using var stream = File.OpenRead(path);
		using var sha = SHA256.Create();
		return Convert.ToHexString(sha.ComputeHash(stream));
	}

	internal static InvalidOperationException StalePreview() =>
		new("The WGS target or prepared import changed. Refresh the import preview and try again.");
}

internal sealed record ResolvedMutation(
	PlannedWgsMutation Mutation, string TargetPath, string TargetHash,
	string? SourcePath, string? SourceHash, int ContainerNumber)
{
	public string MetadataPath => Path.Combine(Path.GetDirectoryName(TargetPath)!, $"container.{ContainerNumber}");

	public void ValidateFolderDeletion()
	{
		if (Mutation is not PlannedDeletion { DeleteContainerFolder: true }) return;
		// A newly synced sibling must never be swept up by a single-save deletion.
		var directory = Path.GetDirectoryName(TargetPath)!;
		if (!File.Exists(MetadataPath) || Directory.EnumerateFileSystemEntries(directory)
			.Any(path => path != TargetPath && path != MetadataPath))
			throw ImportPlanGuard.StalePreview();
	}
}
