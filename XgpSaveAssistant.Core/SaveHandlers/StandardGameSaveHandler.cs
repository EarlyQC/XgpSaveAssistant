using System.Text;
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

	internal IReadOnlyList<MappedSaveEntry> MapEntries(GameSaveContext context)
	{
		var entries = _mapEntries(context).ToList();
		if (entries.Count == 0 && Id is GameSaveHandlerIds.OneFilePerContainer or GameSaveHandlerIds.FirstContainer or "scorn")
			throw new InvalidDataException($"The current WGS layout does not match the '{Id}' mapping.");

		var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var entry in entries)
		{
			var path = SaveImportSource.NormalizePath(entry.OutputName);
			if (!outputs.Add(path))
				throw new InvalidDataException($"Duplicate mapped output path: {path}");
			if (!targets.Add($"{entry.Target.ContainerName}\n{entry.Target.FileName}"))
				throw new InvalidDataException($"Duplicate WGS target: {entry.Target.ContainerName}/{entry.Target.FileName}");
		}
		return entries;
	}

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

		public override async Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			arguments.Validate(GetParameters(context));
			var selected = GetSelectedEntry(context, arguments);
			using var source = SaveImportSource.Open(arguments.GetRequiredString(ReplacementKey),
				cancellationToken, forceSingleFile: true);
			return await source.PrepareAsync(new[] { selected },
				new Dictionary<string, string> { [selected.OutputName] = source.Names.Single() },
				workspace, cancellationToken);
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

			var entries = _handler.MapEntries(context);
			if (entries.Count == 0)
				throw new InvalidOperationException("This handler does not expose any replaceable WGS entries.");

			using var source = SaveImportSource.Open(arguments.GetRequiredString(SourceKey), cancellationToken);
			var matches = source.Match(entries, wrapped: false, out _);
			if (matches.Count == 0 && !source.IsSingleFile)
			{
				matches = source.Match(entries, wrapped: true, out var multipleRoots);
				if (multipleRoots) throw new InvalidDataException(SaveImportSource.AmbiguousFolders);
			}
			if (matches.Count == 0 && (!arguments.GetBoolean("unmatched-review") || !source.Names.Any()))
				throw new InvalidDataException(source.IsSingleFile
					? $"Single source file does not match any WGS target path: {source.Names.Single()}"
					: "No source files match the current WGS target paths.");
			return await source.PrepareAsync(entries, matches, workspace, cancellationToken);
		}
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
