using XgpSaveAssistant.Core.Operations;

namespace XgpSaveAssistant.Core.SaveHandlers;

internal sealed class CandidateGameSaveHandler : IGameSaveHandler
{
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
		var operations = GameSaveHandlerRegistry.ResolveConcrete(assessment.DetectedHandler!)
			.GetOperations(detectedContext);
		var selected = assessment.AllowsCandidateReplacement
			? operations.Where(operation => operation.Definition.Id is "extract" or "replace-entries")
			: operations.Where(operation => operation.Definition.Kind == OperationKind.Export);
		return selected.Select(operation =>
			(IGameSaveOperation)new DetectedOperation(operation, detectedContext)).ToList();
	}

	private sealed class DetectedOperation : IGameSaveOperation
	{
		private readonly IGameSaveOperation _inner;
		private readonly GameSaveContext _context;

		public DetectedOperation(IGameSaveOperation inner, GameSaveContext context)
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
}
