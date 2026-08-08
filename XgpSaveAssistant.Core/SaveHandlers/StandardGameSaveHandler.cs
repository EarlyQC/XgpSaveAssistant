using System.Text;
using System.IO.Compression;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.SaveHandlers;

public sealed record MappedSaveEntry(string OutputName, WgsEntryKey Target, string SourcePath)
{
	public static MappedSaveEntry Create(string outputName, ContainerMetaFile container, ContainerEntry entry) =>
		new(outputName, new WgsEntryKey(container.Name, entry.Name), entry.Path);
}

public sealed class StandardGameSaveHandler : IGameSaveHandler
{
	private readonly Func<GameSaveContext, IEnumerable<MappedSaveEntry>> _mapEntries;

	public StandardGameSaveHandler(
		string id,
		Func<GameSaveContext, IEnumerable<MappedSaveEntry>> mapEntries)
	{
		Id = id;
		_mapEntries = mapEntries;
	}

	public string Id { get; }

	public IReadOnlyList<IGameSaveOperation> GetOperations(GameSaveContext context)
	{
		if (!context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase))
			return new IGameSaveOperation[] { new ExportOperation(this) };
		return new IGameSaveOperation[]
		{
			new ExportOperation(this),
			new ReplaceOperation(this),
			new BatchReplaceOperation(this),
			new DeleteOperation(this)
		};
	}

	private IReadOnlyList<MappedSaveEntry> MapEntries(GameSaveContext context) =>
		_mapEntries(context).ToList();

	private sealed class ExportOperation : IGameSaveOperation
	{
		private readonly StandardGameSaveHandler _handler;

		public ExportOperation(StandardGameSaveHandler handler) => _handler = handler;

		public OperationDefinition Definition { get; } = new(
			"extract", "Extract Files", "Extract directly mapped WGS entries.", OperationKind.Export);

		public IReadOnlyList<OperationParameter> GetParameters(GameSaveContext context) =>
			Array.Empty<OperationParameter>();

		public Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var files = _handler.MapEntries(context)
				.Select(x => new ExportArtifact(x.OutputName, x.SourcePath))
				.ToList();
			return Task.FromResult<OperationPlan>(new ExportPlan(files, ArchiveName.Create(context)));
		}
	}

	private abstract class MutationOperation : IGameSaveOperation
	{
		protected const string TargetKey = "target";
		protected readonly StandardGameSaveHandler Handler;

		protected MutationOperation(StandardGameSaveHandler handler) => Handler = handler;

		public abstract OperationDefinition Definition { get; }

		public virtual IReadOnlyList<OperationParameter> GetParameters(GameSaveContext context)
		{
			var choices = Handler.MapEntries(context)
				.Select(x => new ChoiceOption(x.OutputName, SelectionKey(x.Target)))
				.ToList();
			if (choices.Count == 0)
				throw new InvalidOperationException("This handler does not expose any replaceable WGS entries.");
			return new OperationParameter[] { new ChoiceParameter(TargetKey, "Select WGS entry", choices) };
		}

		public abstract Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken);

		protected MappedSaveEntry GetSelectedEntry(GameSaveContext context, OperationArguments arguments)
		{
			var selected = arguments.GetRequiredString(TargetKey);
			return Handler.MapEntries(context).SingleOrDefault(x => SelectionKey(x.Target) == selected)
				?? throw new InvalidOperationException("The selected WGS entry is no longer available.");
		}

		private static string SelectionKey(WgsEntryKey target) =>
			Convert.ToBase64String(Encoding.UTF8.GetBytes($"{target.ContainerName}\n{target.FileName}"));
	}

	private sealed class ReplaceOperation : MutationOperation
	{
		private const string ReplacementKey = "replacement";

		public ReplaceOperation(StandardGameSaveHandler handler) : base(handler) { }

		public override OperationDefinition Definition { get; } = new(
			"replace-entry", "Replace Entry", "Replace one directly mapped WGS entry.", OperationKind.Import);

		public override IReadOnlyList<OperationParameter> GetParameters(GameSaveContext context) =>
			base.GetParameters(context)
				.Append(new FileParameter(ReplacementKey, "Replacement file"))
				.ToList();

		public override Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			arguments.Validate(GetParameters(context));
			var selected = GetSelectedEntry(context, arguments);
			OperationPlan plan = new ImportPlan(
				new PlannedWgsMutation[]
				{
					new PlannedReplacement(selected.Target, arguments.GetRequiredString(ReplacementKey))
				},
				Array.Empty<string>());
			return Task.FromResult(plan);
		}
	}

	private sealed class BatchReplaceOperation : IGameSaveOperation
	{
		private const string SourceKey = "batch-source";
		private readonly StandardGameSaveHandler _handler;

		public BatchReplaceOperation(StandardGameSaveHandler handler) => _handler = handler;

		public OperationDefinition Definition { get; } = new(
			"replace-entries",
			"Replace Multiple Entries",
			"Replace matching WGS entries from a file, Extract Files ZIP, or directory.",
			OperationKind.Import);

		public IReadOnlyList<OperationParameter> GetParameters(GameSaveContext context) =>
			new OperationParameter[]
			{
				new ArchiveOrDirectoryParameter(
					SourceKey,
					"Save file, Extract Files ZIP, or directory",
					"Only source files matching current WGS target paths will be replaced.")
			};

		public async Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			arguments.Validate(GetParameters(context));
			if (!context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase))
				throw new NotSupportedException("Batch replacement is supported only for WGS saves.");

			var expected = BuildExpectedEntries(_handler.MapEntries(context));
			if (expected.Count == 0)
				throw new InvalidOperationException("This handler does not expose any replaceable WGS entries.");

			var sourcePath = arguments.GetRequiredString(SourceKey);
			BatchSourceResult source;
			if (Directory.Exists(sourcePath))
				source = StageDirectory(sourcePath, expected, workspace, cancellationToken);
			else if (Path.GetExtension(sourcePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
				source = await StageArchiveAsync(sourcePath, expected, workspace, cancellationToken);
			else
				source = StageSingleFile(sourcePath, expected, workspace, cancellationToken);
			if (source.Matched.Count == 0)
				throw new InvalidDataException("No source files match the current WGS target paths.");

			var mutations = expected
				.Where(x => source.Matched.ContainsKey(x.Key))
				.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
				.Select(x => (PlannedWgsMutation)new PlannedReplacement(x.Value.Target, source.Matched[x.Key]))
				.ToList();
			var preview = expected
				.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
				.Select(x => new ImportPreviewEntry(
					x.Key,
					source.Matched.ContainsKey(x.Key) ? ImportPreviewStatus.Replace : ImportPreviewStatus.Keep))
				.Concat(source.Ignored
					.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
					.Select(x => new ImportPreviewEntry(x, ImportPreviewStatus.Ignore)))
				.ToList();
			return new ImportPlan(
				mutations,
				new[]
				{
					"Close the game and Xbox app before continuing. Cloud synchronization may overwrite imported files.",
					"A complete WGS backup will be created before any file is replaced."
				},
				preview);
		}

		private static Dictionary<string, MappedSaveEntry> BuildExpectedEntries(
			IEnumerable<MappedSaveEntry> entries)
		{
			var result = new Dictionary<string, MappedSaveEntry>(StringComparer.OrdinalIgnoreCase);
			foreach (var entry in entries)
			{
				var path = NormalizeLogicalPath(entry.OutputName);
				if (!result.TryAdd(path, entry))
					throw new InvalidDataException($"Duplicate mapped output path: {path}");
			}
			return result;
		}

		private static BatchSourceResult StageDirectory(
			string sourcePath,
			IReadOnlyDictionary<string, MappedSaveEntry> expected,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			var root = Path.GetFullPath(sourcePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
			var options = new EnumerationOptions
			{
				RecurseSubdirectories = true,
				IgnoreInaccessible = false,
				ReturnSpecialDirectories = false,
				AttributesToSkip = FileAttributes.ReparsePoint
			};
			var matched = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var ignored = new List<string>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var index = 0;
			foreach (var sourceFile in Directory.EnumerateFiles(sourcePath, "*", options))
			{
				cancellationToken.ThrowIfCancellationRequested();
				var fullPath = Path.GetFullPath(sourceFile);
				if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
					throw new InvalidDataException($"Batch source escapes the selected directory: {sourceFile}");
				var logicalPath = NormalizeLogicalPath(Path.GetRelativePath(sourcePath, fullPath));
				if (!seen.Add(logicalPath))
					throw new InvalidDataException($"Duplicate batch source path: {logicalPath}");
				if (!expected.ContainsKey(logicalPath))
				{
					ignored.Add(logicalPath);
					continue;
				}
				var preparedPath = workspace.GetPath($"batch/{index++:D6}.bin");
				File.Copy(fullPath, preparedPath, overwrite: false);
				matched.Add(logicalPath, preparedPath);
			}
			return new BatchSourceResult(matched, ignored);
		}

		private static async Task<BatchSourceResult> StageArchiveAsync(
			string sourcePath,
			IReadOnlyDictionary<string, MappedSaveEntry> expected,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			var matched = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var ignored = new List<string>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			using var archive = ZipFile.OpenRead(sourcePath);
			var index = 0;
			foreach (var entry in archive.Entries)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (string.IsNullOrEmpty(entry.Name)) continue;
				var logicalPath = NormalizeLogicalPath(entry.FullName);
				if (!seen.Add(logicalPath))
					throw new InvalidDataException($"Duplicate batch source path: {logicalPath}");
				if (!expected.ContainsKey(logicalPath))
				{
					ignored.Add(logicalPath);
					continue;
				}
				var preparedPath = workspace.GetPath($"batch/{index++:D6}.bin");
				await using var input = entry.Open();
				await using var output = File.Create(preparedPath);
				await input.CopyToAsync(output, cancellationToken);
				matched.Add(logicalPath, preparedPath);
			}
			return new BatchSourceResult(matched, ignored);
		}

		private static BatchSourceResult StageSingleFile(
			string sourcePath,
			IReadOnlyDictionary<string, MappedSaveEntry> expected,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var fullPath = Path.GetFullPath(sourcePath);
			if (!File.Exists(fullPath)) throw new FileNotFoundException("Single source file was not found.", fullPath);
			var sourceName = NormalizeLogicalPath(Path.GetFileName(fullPath));

			var matches = expected.Keys
				.Where(key => string.Equals(key, sourceName, StringComparison.OrdinalIgnoreCase))
				.ToList();
			if (matches.Count == 0)
			{
				matches = expected.Keys
					.Where(key => string.Equals(
						key.Split('/').Last(), sourceName, StringComparison.OrdinalIgnoreCase))
					.ToList();
			}
			if (matches.Count == 0)
				throw new InvalidDataException($"Single source file does not match any WGS target path: {sourceName}");
			if (matches.Count > 1)
				throw new InvalidDataException($"Single source file name is ambiguous across WGS target paths: {sourceName}");

			var preparedPath = workspace.GetPath("batch/000000.bin");
			File.Copy(fullPath, preparedPath, overwrite: false);
			return new BatchSourceResult(
				new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
				{
					[matches[0]] = preparedPath
				},
				Array.Empty<string>());
		}

		private static string NormalizeLogicalPath(string path)
		{
			if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
				throw new InvalidDataException($"Invalid batch source path: {path}");
			var parts = path.Replace('\\', '/').Split('/');
			if (parts.Length == 0 || parts.Any(x => string.IsNullOrWhiteSpace(x) || x == "." || x == ".."))
				throw new InvalidDataException($"Invalid batch source path: {path}");
			return string.Join('/', parts);
		}

		private sealed record BatchSourceResult(
			IReadOnlyDictionary<string, string> Matched,
			IReadOnlyList<string> Ignored);
	}

	private sealed class DeleteOperation : MutationOperation
	{
		public DeleteOperation(StandardGameSaveHandler handler) : base(handler) { }

		public override OperationDefinition Definition { get; } = new(
			"delete-entry", "Delete Entry", "Delete one directly mapped WGS entry.", OperationKind.Maintenance);

		public override Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			arguments.Validate(GetParameters(context));
			var selected = GetSelectedEntry(context, arguments);
			OperationPlan plan = new ImportPlan(
				new PlannedWgsMutation[]
				{
					new PlannedDeletion(selected.Target, ShouldDeleteContainerFolder(selected.SourcePath))
				},
				new[] { "Deleting save data can make a slot unavailable. Keep the backup until the game has been verified." });
			return Task.FromResult(plan);
		}

		private static bool ShouldDeleteContainerFolder(string sourcePath)
		{
			var file = new FileInfo(sourcePath);
			var directory = file.Directory;
			if (directory == null) return false;
			var otherFiles = directory.EnumerateFiles()
				.Where(x => !string.Equals(x.FullName, file.FullName, StringComparison.OrdinalIgnoreCase))
				.ToArray();
			return otherFiles.Length == 1
				&& !string.IsNullOrEmpty(otherFiles[0].Extension)
				&& int.TryParse(otherFiles[0].Extension.TrimStart('.'), out _);
		}
	}
}

internal static class ArchiveName
{
	public static string Create(GameSaveContext context)
	{
		var game = new string(context.Game.Name
			.ToLowerInvariant()
			.Select(c => char.IsLetterOrDigit(c) ? c : '_')
			.ToArray())
			.Trim('_');
		return $"{game}_{context.UserContainer.UserTag}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.zip";
	}
}
