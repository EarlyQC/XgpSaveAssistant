using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.SaveHandlers;

internal sealed class CandidateGameSaveHandler : IGameSaveHandler
{
	private const string SourceKey = "batch-source";
	private const int MaxCandidateSuffixes = 8;

	public string Id => GameSaveHandlerIds.Auto;

	public IReadOnlyList<IGameSaveOperation> GetOperations(GameSaveContext context)
	{
		var assessment = SaveStructureAnalyzer.Inspect(context);
		if (!assessment.IsDetected)
			return context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase) &&
				Directory.Exists(context.UserContainer.Dir)
					? new IGameSaveOperation[] { new RawWgsBackupOperation() }
					: Array.Empty<IGameSaveOperation>();

		var detectedContext = context with
		{
			Game = assessment.ApplyDetectedConfiguration(context.Game)
		};
		var export = GameSaveHandlerRegistry.ResolveConcrete(assessment.DetectedHandler!)
			.GetOperations(detectedContext)
			.FirstOrDefault(operation => operation.Definition.Id == "extract");
		var operations = new List<IGameSaveOperation>();
		if (export != null) operations.Add(new DetectedExportOperation(export, detectedContext));
		if (context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase))
			operations.Add(new SourceAwareImportOperation(context, assessment));
		return operations;
	}

	private sealed class DetectedExportOperation : IGameSaveOperation
	{
		private readonly IGameSaveOperation _inner;
		private readonly GameSaveContext _context;

		public DetectedExportOperation(IGameSaveOperation inner, GameSaveContext context)
		{
			_inner = inner;
			_context = context;
		}

		public OperationDefinition Definition => _inner.Definition;

		public IReadOnlyList<OperationParameter> GetParameters(GameSaveContext context) =>
			_inner.GetParameters(_context);

		public Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken) =>
			_inner.PrepareAsync(_context, arguments, workspace, cancellationToken);
	}

	private sealed class SourceAwareImportOperation : IGameSaveOperation
	{
		private readonly GameSaveContext _context;
		private readonly SaveStructureAssessment _initialAssessment;

		public SourceAwareImportOperation(
			GameSaveContext context,
			SaveStructureAssessment initialAssessment)
		{
			_context = context;
			_initialAssessment = initialAssessment;
		}

		public OperationDefinition Definition { get; } = new(
			"replace-entries",
			"Replace Multiple Entries",
			"Identify the safest WGS mapping from the selected source before replacement.",
			OperationKind.Import);

		public IReadOnlyList<OperationParameter> GetParameters(GameSaveContext context) =>
			new OperationParameter[]
			{
				new ArchiveOrDirectoryParameter(
					SourceKey,
					"Save file, Extract Files ZIP, or directory",
					"The source is compared with every structurally valid WGS mapping.")
			};

		public async Task<OperationPlan> PrepareAsync(
			GameSaveContext context,
			OperationArguments arguments,
			ITempWorkspace workspace,
			CancellationToken cancellationToken)
		{
			arguments.Validate(GetParameters(context));
			using var source = SaveImportSource.Open(arguments.GetRequiredString(SourceKey), cancellationToken);
			var candidates = new List<CandidateOutcome>();
			foreach (var mapping in BuildCandidates(ReadSourceExtensions(source.Names)))
			{
				cancellationToken.ThrowIfCancellationRequested();
				var candidateContext = _context with
				{
					Game = _context.Game with { Handler = mapping.Handler, HandlerArgs = mapping.Arguments }
				};
				if (GameSaveHandlerRegistry.ResolveConcrete(mapping.Handler) is not StandardGameSaveHandler handler)
					continue;
				try
				{
					var entries = handler.MapEntries(candidateContext);
					if (entries.Count > 0) candidates.Add(new CandidateOutcome(mapping, entries));
				}
				catch (InvalidDataException)
				{
					// A flat mapping may collide while container-qualified paths remain unique.
				}
			}

			var best = SelectMapping(source, candidates, wrapped: false);
			if (best == null && !source.IsSingleFile)
				best = SelectMapping(source, candidates, wrapped: true);
			if (best == null && arguments.GetBoolean("unmatched-review") && source.Names.Any())
			{
				var local = candidates.FirstOrDefault(x => x.Mapping.Handler == _initialAssessment.DetectedHandler &&
					Equals(x.Mapping.Arguments, _initialAssessment.DetectedHandlerArgs));
				if (local != null)
					return await source.PrepareAsync(local.Entries, new Dictionary<string, string>(), workspace, cancellationToken);
			}
			if (best == null) throw new InvalidDataException(NoMapping);

			ImportPlan plan;
			try
			{
				plan = await source.PrepareAsync(best.Entries, best.Matches, workspace, cancellationToken);
			}
			catch (InvalidDataException error)
			{
				throw new InvalidDataException($"{NoMapping} {error.Message}", error);
			}
			return plan with
			{
				Warnings = plan.Warnings.Append(
					"The mapping was selected by comparing the source with all safe WGS structure candidates.").ToList(),
				DetectedHandler = best.Mapping.Handler,
				DetectedHandlerArgs = best.Mapping.Arguments
			};
		}

		private const string NoMapping = "No unique source-assisted WGS mapping matches the selected save source.";

		private static CandidateOutcome? SelectMapping(SaveImportSource source,
			IReadOnlyList<CandidateOutcome> candidates, bool wrapped)
		{
			var outcomes = new List<CandidateOutcome>();
			foreach (var candidate in candidates)
			{
				candidate.Matches = source.Match(candidate.Entries, wrapped, out var multipleRoots);
				candidate.MultipleRoots = multipleRoots;
				if (candidate.Matches.Count > 0) outcomes.Add(candidate);
			}
			if (outcomes.Count == 0) return null;

			// Stable order prefers the initial assessment when bindings are identical.
			// A flat view can see multiple folders for the same bindings as a qualified mapping.
			// It can veto a conflicting choice, but must never win on its own.
			var best = outcomes.Where(item => !item.MultipleRoots)
				.OrderByDescending(item => item.Matches.Count).FirstOrDefault()
				?? throw new InvalidDataException(SaveImportSource.AmbiguousFolders);
			var bindings = best.Bindings();
			foreach (var other in outcomes)
			{
				if (ReferenceEquals(other, best)) continue;
				var differentRoot = other.MultipleRoots ||
					(wrapped && !other.Prefix.Equals(best.Prefix, StringComparison.OrdinalIgnoreCase));
				if (!differentRoot && other.Matches.Count != best.Matches.Count) continue;
				if (other.Matches.Count == bindings.Count && other.Bindings().All(pair =>
					bindings.TryGetValue(pair.Key, out var name) && name == pair.Value)) continue;
				if (differentRoot)
					throw new InvalidDataException(SaveImportSource.AmbiguousFolders);
				throw new InvalidDataException(
					"The selected source matches multiple WGS mappings with equal confidence.");
			}
			return best;
		}

		private IReadOnlyList<CandidateMapping> BuildCandidates(IReadOnlyList<string> sourceExtensions)
		{
			var candidates = new List<CandidateMapping>();
			var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			void Add(string handler, HandlerArgs? arguments = null)
			{
				var key = $"{handler}|{arguments?.Suffix}|{arguments?.IconFormat}";
				if (keys.Add(key)) candidates.Add(new CandidateMapping(handler, arguments));
			}

			if (_initialAssessment.IsDetected)
				Add(_initialAssessment.DetectedHandler!, _initialAssessment.DetectedHandlerArgs);
			Add(GameSaveHandlerIds.EntryName);
			if (_context.Containers.All(container => container.Files.Count == 1))
			{
				Add(GameSaveHandlerIds.OneFilePerContainer);
				foreach (var extension in sourceExtensions)
					Add(GameSaveHandlerIds.OneFilePerContainer, new HandlerArgs(extension, null));
			}
			if (_context.Containers.Count == 1) Add(GameSaveHandlerIds.FirstContainer);
			Add(GameSaveHandlerIds.ContainerFolders);
			return candidates;
		}

		private static IReadOnlyList<string> ReadSourceExtensions(IEnumerable<string> names) =>
			names.Select(name => Path.GetExtension(name))
				.Where(extension => extension.Length is >= 2 and <= 12 && extension.Skip(1).All(char.IsLetterOrDigit))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase)
				.Take(MaxCandidateSuffixes)
				.ToList();

		private sealed record CandidateMapping(string Handler, HandlerArgs? Arguments);

		private sealed record CandidateOutcome(CandidateMapping Mapping, IReadOnlyList<MappedSaveEntry> Entries)
		{
			public Dictionary<string, string> Matches { get; set; } = new();

			public bool MultipleRoots { get; set; }

			public string Prefix => Matches.First().Value[..^Matches.First().Key.Length];

			public Dictionary<WgsEntryKey, string> Bindings() =>
				Entries.Where(entry => Matches.ContainsKey(entry.OutputName))
					.ToDictionary(entry => entry.Target, entry => Matches[entry.OutputName]);
		}
	}
}
