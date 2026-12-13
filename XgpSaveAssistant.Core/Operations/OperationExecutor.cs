using System.IO.Compression;
using XgpSaveAssistant.Core.Extensions;

namespace XgpSaveAssistant.Core.Operations;

public sealed record OperationExecutionResult(
	int AffectedFiles,
	string? OutputPath = null,
	string? BackupPath = null);

public enum WriteOutcome { NotCommitted, RolledBack, RollbackIncomplete }

// Keep exception types and messages compatible with existing CLI clients.
public sealed record WriteFailure(WriteOutcome Outcome, string BackupPath)
{
	internal T Attach<T>(T error) where T : Exception
	{
		error.Data[typeof(WriteFailure)] = this;
		return error;
	}

	public static WriteFailure? From(Exception error) => error.Data[typeof(WriteFailure)] as WriteFailure;
}

public sealed class OperationExecutor
{
	private readonly XboxContainerRepository _repository;
	private readonly string _backupRoot;
	private readonly Action<int>? _beforeCommit;

	public OperationExecutor(XboxContainerRepository repository, string? backupRoot = null)
		: this(repository, backupRoot, null)
	{
	}

	internal OperationExecutor(
		XboxContainerRepository repository,
		string? backupRoot,
		Action<int>? beforeCommit)
	{
		_repository = repository;
		_backupRoot = backupRoot ?? IoExtensions.BackupOutput;
		_beforeCommit = beforeCommit;
	}

	public OperationExecutionResult ExecuteExport(ExportPlan plan, string? outputDirectory = null)
	{
		var files = ValidateExportFiles(plan);
		outputDirectory ??= Directory.GetCurrentDirectory();
		Directory.CreateDirectory(outputDirectory);

		var archiveName = Path.GetFileName(plan.SuggestedArchiveName);
		if (string.IsNullOrWhiteSpace(archiveName) || archiveName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
			throw new InvalidOperationException("Invalid archive name.");
		if (!archiveName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) archiveName += ".zip";
		var archivePath = Path.Combine(outputDirectory, archiveName);
		if (File.Exists(archivePath)) throw new IOException($"Output archive already exists: {archivePath}");

		var temporary = Path.Combine(outputDirectory, $".xgp-save-assistant-{Guid.NewGuid():N}.tmp");
		try
		{
			using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
			{
				foreach (var artifact in files)
					zip.CreateEntryFromFile(artifact.PreparedFile, artifact.OutputName, CompressionLevel.Optimal);
			}
			File.Move(temporary, archivePath, overwrite: false);
		}
		finally
		{
			TryDelete(temporary);
		}

		return new OperationExecutionResult(files.Length, archivePath);
	}

	public void ExecuteExportFiles(ExportPlan plan, string newDirectory)
	{
		var files = ValidateExportFiles(plan);
		var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newDirectory));
		if (Directory.Exists(destination) || File.Exists(destination))
			throw new IOException($"Export destination already exists: {destination}");
		var parent = Path.GetDirectoryName(destination) ?? throw new IOException("Invalid export destination.");
		var staging = Path.Combine(parent, $".xgp-save-assistant-{Guid.NewGuid():N}.stage");
		Directory.CreateDirectory(staging);
		try
		{
			foreach (var artifact in files)
			{
				var path = Path.Combine(staging, artifact.OutputName);
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				File.Copy(artifact.PreparedFile, path, overwrite: false);
			}
			Directory.Move(staging, destination);
		}
		catch
		{
			TryDeleteDirectory(staging);
			throw;
		}
	}

	private static ExportArtifact[] ValidateExportFiles(ExportPlan plan)
	{
		var files = plan.Files.ToArray();
		if (files.Length == 0) throw new InvalidOperationException("The export plan contains no files.");
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		for (var i = 0; i < files.Length; i++)
		{
			var artifact = files[i];
			var name = artifact.OutputName.Replace('\\', '/');
			if (Path.IsPathRooted(name) || name.Split('/').Any(part =>
				string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
				part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':')))
				throw new InvalidOperationException($"Invalid export path: {name}");
			if (!names.Add(name))
				throw new InvalidOperationException($"Duplicate export path: {name}");
			if (!File.Exists(artifact.PreparedFile))
				throw new FileNotFoundException("Prepared export file was not found.", artifact.PreparedFile);
			files[i] = artifact with { OutputName = name };
		}
		return files;
	}

	public OperationExecutionResult ExecuteImport(GameSaveContext context, ImportPlan plan)
	{
		if (!context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase))
			throw new NotSupportedException(
				$"The {context.Source.ToUpperInvariant()} save source is read-only. Import is not supported.");
		if (plan.Mutations.Count == 0) throw new InvalidOperationException("The import plan contains no mutations.");
		if (plan.Mutations.Count > 1 && plan.Mutations.OfType<PlannedDeletion>().Any(x => x.DeleteContainerFolder))
			throw new InvalidOperationException("Deleting an entire WGS container folder must be executed as a standalone operation.");

		var index = Path.Combine(context.UserContainer.Dir, "containers.index");
		var indexHash = ImportPlanGuard.HashFile(index);
		var resolved = ResolveCurrent(context, plan);
		var metadata = resolved.Select(x => x.MetadataPath).Distinct().ToDictionary(x => x, ImportPlanGuard.HashFile);

		var backupPath = CreateBackup(context);
		var transactionId = Guid.NewGuid().ToString("N");
		var staged = new List<StagedMutation>();
		var committed = new List<StagedMutation>();
		var preserveEvidence = false;

		try
		{
			foreach (var item in resolved)
			{
				if (item.Mutation is PlannedDeletion { DeleteContainerFolder: true })
				{
					var targetDirectory = Path.GetDirectoryName(item.TargetPath)
						?? throw new InvalidOperationException("Could not resolve the WGS container directory.");
					var rollbackDirectory = targetDirectory + $".xgp-save-assistant-{transactionId}.rollback";
					if (Directory.Exists(rollbackDirectory))
						throw new IOException($"Transaction directory already exists: {rollbackDirectory}");
					staged.Add(new StagedMutation(item, null, null, rollbackDirectory));
					continue;
				}

				var prefix = item.TargetPath + $".xgp-save-assistant-{transactionId}";
				var rollbackPath = prefix + ".rollback";
				var stagedPath = item.SourcePath == null ? null : prefix + ".stage";
				staged.Add(new StagedMutation(item, stagedPath, rollbackPath, null));
				File.Copy(item.TargetPath, rollbackPath, overwrite: false);
				if (stagedPath != null) File.Copy(item.SourcePath!, stagedPath, overwrite: false);
			}

			for (var commitIndex = 0; commitIndex < staged.Count; commitIndex++)
			{
				var item = staged[commitIndex];
				_beforeCommit?.Invoke(commitIndex);
				if (commitIndex == 0 && !resolved.SequenceEqual(ResolveCurrent(context, plan)))
					throw ImportPlanGuard.StalePreview();

				// Re-reading the entire repository after a deletion can no longer resolve
				// the deleted payload. Check the mapping files and pending bytes directly.
				var target = item.Target;
				if (item.StagedPath != null && ImportPlanGuard.HashFile(item.StagedPath) != target.SourceHash)
					throw ImportPlanGuard.StalePreview();
				if (item.RollbackPath != null && ImportPlanGuard.HashFile(item.RollbackPath) != target.TargetHash)
					throw ImportPlanGuard.StalePreview();
				if (commitIndex > 0 && target.SourcePath != null && ImportPlanGuard.HashFile(target.SourcePath) != target.SourceHash)
					throw ImportPlanGuard.StalePreview();
				if (ImportPlanGuard.HashFile(target.TargetPath) != target.TargetHash ||
					ImportPlanGuard.HashFile(index) != indexHash ||
					ImportPlanGuard.HashFile(target.MetadataPath) != metadata[target.MetadataPath])
					throw ImportPlanGuard.StalePreview();
				target.ValidateFolderDeletion();
				switch (target.Mutation)
				{
					case PlannedReplacement:
						File.Move(item.StagedPath!, target.TargetPath, overwrite: true);
						break;
					case PlannedDeletion { DeleteContainerFolder: true }:
						var targetDirectory = Path.GetDirectoryName(target.TargetPath)!;
						Directory.Move(targetDirectory, item.RollbackDirectory!);
						break;
					case PlannedDeletion:
						File.Delete(target.TargetPath);
						break;
					default:
						throw new NotSupportedException($"Unsupported mutation: {target.Mutation.GetType().Name}");
				}
				committed.Add(item);
			}
		}
		catch (Exception commitError)
		{
			var rollbackErrors = new List<Exception>();
			foreach (var item in committed.AsEnumerable().Reverse())
			{
				try
				{
					RollBack(item);
				}
				catch (Exception rollbackError)
				{
					rollbackErrors.Add(rollbackError);
				}
			}

			if (rollbackErrors.Count > 0)
			{
				preserveEvidence = true;
				throw new WriteFailure(WriteOutcome.RollbackIncomplete, backupPath).Attach(
					new AggregateException($"Import failed and rollback was incomplete. Transaction files retained. WGS backup: {backupPath}",
						new[] { commitError }.Concat(rollbackErrors)));
			}

			var status = committed.Count == 0 ? "No changes were committed." : "Committed changes were rolled back.";
			var outcome = committed.Count == 0 ? WriteOutcome.NotCommitted : WriteOutcome.RolledBack;
			throw new WriteFailure(outcome, backupPath).Attach(
				new InvalidOperationException($"Import failed. {status} {commitError.Message} WGS backup: {backupPath}", commitError));
		}
		finally
		{
			if (!preserveEvidence)
			{
				foreach (var item in staged)
				{
					TryDelete(item.StagedPath);
					TryDelete(item.RollbackPath);
					TryDeleteDirectory(item.RollbackDirectory);
				}
			}
		}

		return new OperationExecutionResult(committed.Count, BackupPath: backupPath);
	}

	private List<ResolvedMutation> ResolveCurrent(GameSaveContext context, ImportPlan plan)
	{
		var current = _repository.CreateGameSaveContext(context.Game, context.UserContainer);
		if (!string.Equals(current.StorePackage, context.StorePackage, StringComparison.Ordinal))
			throw new InvalidOperationException("The selected WGS store package changed while preparing the operation.");
		return ImportPlanGuard.Validate(current, plan);
	}

	private static void RollBack(StagedMutation item)
	{
		var target = item.Target;
		if (item.RollbackDirectory != null)
		{
			// Move fails if the copy disappeared or another writer recreated the folder.
			Directory.Move(item.RollbackDirectory, Path.GetDirectoryName(target.TargetPath)!);
			return;
		}

		var copy = item.RollbackPath ?? throw new IOException("Missing WGS rollback path.");
		if (ImportPlanGuard.HashFile(copy) != target.TargetHash)
			throw new IOException($"WGS rollback copy changed: {copy}");
		var overwrite = target.Mutation is PlannedReplacement && File.Exists(target.TargetPath);
		if (overwrite && ImportPlanGuard.HashFile(target.TargetPath) != target.SourceHash)
			throw new IOException($"WGS file changed after commit: {target.TargetPath}");
		File.Copy(copy, target.TargetPath, overwrite);
		if (ImportPlanGuard.HashFile(target.TargetPath) != target.TargetHash)
			throw new IOException($"WGS rollback verification failed: {target.TargetPath}");
	}

	private string CreateBackup(GameSaveContext context)
	{
		var gameName = string.Concat(context.Game.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
		var destination = Path.Combine(
			_backupRoot,
			DateTime.Now.ToString("yyyy.MM.dd"),
			gameName,
			context.UserContainer.UserTag,
			$"{DateTime.Now:HH-mm-ss-fff}-{Guid.NewGuid():N}");
		return IoExtensions.CopyDirectory(context.UserContainer.Dir, destination);
	}

	private static void TryDelete(string? path)
	{
		if (path == null) return;
		try
		{
			if (File.Exists(path)) File.Delete(path);
		}
		catch
		{
			// The original data and full backup are more important than transaction-file cleanup.
		}
	}

	private static void TryDeleteDirectory(string? path)
	{
		if (path == null) return;
		try
		{
			if (Directory.Exists(path)) Directory.Delete(path, true);
		}
		catch
		{
			// The full WGS backup remains available if transaction-directory cleanup fails.
		}
	}

	private sealed record StagedMutation(
		ResolvedMutation Target,
		string? StagedPath,
		string? RollbackPath,
		string? RollbackDirectory);
}
