using System.IO.Compression;
using System.Security.Cryptography;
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
			var sourcePath = arguments.GetRequiredString(SourceKey);
			var sourceExtensions = ReadSourceExtensions(sourcePath, cancellationToken);
			var outcomes = new List<CandidateOutcome>();
			try
			{
				foreach (var candidate in BuildCandidates(sourceExtensions))
				{
					cancellationToken.ThrowIfCancellationRequested();
					var candidateContext = _context with
					{
						Game = _context.Game with
						{
							Handler = candidate.Handler,
							HandlerArgs = candidate.Arguments
						}
					};
					var operation = GameSaveHandlerRegistry.ResolveConcrete(candidate.Handler)
						.GetOperations(candidateContext)
						.FirstOrDefault(item => item.Definition.Id == "replace-entries");
					if (operation == null) continue;

					var candidateWorkspace = new TempWorkspace();
					try
					{
						var plan = (ImportPlan)await operation.PrepareAsync(
							candidateContext,
							arguments,
							candidateWorkspace,
							cancellationToken);
						ValidateStrongSignatures(candidateContext, plan);
						outcomes.Add(new CandidateOutcome(candidate, plan, candidateWorkspace));
					}
					catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
					{
						candidateWorkspace.Dispose();
					}
				}

				if (outcomes.Count == 0)
					throw new InvalidDataException(
						"No unique source-assisted WGS mapping matches the selected save source.");

				var ranked = outcomes
					.OrderByDescending(outcome => outcome.Plan.Mutations.Count)
					.ThenBy(outcome => IgnoredCount(outcome.Plan))
					.ToList();
				var best = ranked[0];
				var tied = ranked.Where(outcome =>
					outcome.Plan.Mutations.Count == best.Plan.Mutations.Count &&
					IgnoredCount(outcome.Plan) == IgnoredCount(best.Plan)).ToList();
				if (tied.Select(CreateMutationSignature).Distinct(StringComparer.Ordinal).Count() > 1)
					throw new InvalidDataException(
						"The selected source matches multiple WGS mappings with equal confidence.");

				best = tied.FirstOrDefault(IsInitialCandidate) ?? tied[0];
				return CopyPlan(best, workspace);
			}
			finally
			{
				foreach (var outcome in outcomes) outcome.Workspace.Dispose();
			}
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

		private bool IsInitialCandidate(CandidateOutcome outcome) =>
			string.Equals(
				outcome.Mapping.Handler,
				_initialAssessment.DetectedHandler,
				StringComparison.OrdinalIgnoreCase) &&
			string.Equals(
				outcome.Mapping.Arguments?.Suffix,
				_initialAssessment.DetectedHandlerArgs?.Suffix,
				StringComparison.OrdinalIgnoreCase);

		private static ImportPlan CopyPlan(CandidateOutcome outcome, ITempWorkspace workspace)
		{
			var mutations = new List<PlannedWgsMutation>();
			var index = 0;
			foreach (var mutation in outcome.Plan.Mutations)
			{
				if (mutation is not PlannedReplacement replacement)
					throw new InvalidDataException("Candidate import produced an unsupported mutation type.");
				var preparedPath = workspace.GetPath($"source-aware/{index++:D6}.bin");
				File.Copy(replacement.PreparedFile, preparedPath, overwrite: false);
				mutations.Add(new PlannedReplacement(replacement.Target, preparedPath));
			}

			return new ImportPlan(
				mutations,
				outcome.Plan.Warnings.Append(
					"The mapping was selected by comparing the source with all safe WGS structure candidates.")
					.ToList(),
				outcome.Plan.Preview,
				outcome.Mapping.Handler,
				outcome.Mapping.Arguments);
		}

		private static int IgnoredCount(ImportPlan plan) =>
			plan.Preview?.Count(entry => entry.Status == ImportPreviewStatus.Ignore) ?? 0;

		private static void ValidateStrongSignatures(GameSaveContext context, ImportPlan plan)
		{
			var targets = context.Containers
				.SelectMany(container => container.Files.Select(file =>
					(Key: $"{container.Name}\n{file.Name}", file.Path)))
				.ToDictionary(item => item.Key, item => item.Path, StringComparer.OrdinalIgnoreCase);
			foreach (var replacement in plan.Mutations.Cast<PlannedReplacement>())
			{
				var key = $"{replacement.Target.ContainerName}\n{replacement.Target.FileName}";
				if (!targets.TryGetValue(key, out var targetPath))
					throw new InvalidDataException("Candidate import references an unknown WGS target.");
				var targetSignature = DetectStrongSignature(targetPath);
				if (targetSignature == null) continue;
				var sourceSignature = DetectStrongSignature(replacement.PreparedFile);
				if (!string.Equals(targetSignature, sourceSignature, StringComparison.Ordinal))
					throw new InvalidDataException(
						$"Source content is incompatible with the '{targetSignature}' WGS target format.");
			}
		}

		private static string? DetectStrongSignature(string path)
		{
			Span<byte> header = stackalloc byte[16];
			using var stream = File.OpenRead(path);
			var length = stream.Read(header);
			var data = header[..length];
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

		private static string CreateMutationSignature(CandidateOutcome outcome)
		{
			var values = outcome.Plan.Mutations
				.Cast<PlannedReplacement>()
				.Select(replacement =>
					$"{replacement.Target.ContainerName}/{replacement.Target.FileName}:" +
					HashFile(replacement.PreparedFile))
				.OrderBy(value => value, StringComparer.OrdinalIgnoreCase);
			return string.Join("\n", values);
		}

		private static string HashFile(string path)
		{
			using var stream = File.OpenRead(path);
			using var sha256 = SHA256.Create();
			return Convert.ToHexString(sha256.ComputeHash(stream));
		}

		private static IReadOnlyList<string> ReadSourceExtensions(
			string sourcePath,
			CancellationToken cancellationToken)
		{
			IEnumerable<string> names;
			if (Directory.Exists(sourcePath))
			{
				names = Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories)
					.Select(path => Path.GetRelativePath(sourcePath, path));
			}
			else if (Path.GetExtension(sourcePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
			{
				using var archive = ZipFile.OpenRead(sourcePath);
				names = archive.Entries
					.Where(entry => !string.IsNullOrEmpty(entry.Name))
					.Select(entry => entry.FullName)
					.ToList();
			}
			else
			{
				if (!File.Exists(sourcePath)) throw new FileNotFoundException("Save source was not found.", sourcePath);
				names = new[] { Path.GetFileName(sourcePath) };
			}

			var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var name in names)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var normalized = NormalizeSourcePath(name);
				var extension = Path.GetExtension(normalized.Split('/').Last());
				if (extension.Length is >= 2 and <= 12 && extension.Skip(1).All(char.IsLetterOrDigit))
					extensions.Add(extension);
			}
			return extensions
				.OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase)
				.Take(MaxCandidateSuffixes)
				.ToList();
		}

		private static string NormalizeSourcePath(string path)
		{
			if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
				throw new InvalidDataException($"Invalid save source path: {path}");
			var parts = path.Replace('\\', '/').Split('/');
			if (parts.Length == 0 || parts.Any(part =>
				string.IsNullOrWhiteSpace(part) || part is "." or ".."))
				throw new InvalidDataException($"Invalid save source path: {path}");
			return string.Join('/', parts);
		}

		private sealed record CandidateMapping(string Handler, HandlerArgs? Arguments);

		private sealed record CandidateOutcome(
			CandidateMapping Mapping,
			ImportPlan Plan,
			TempWorkspace Workspace);
	}
}
