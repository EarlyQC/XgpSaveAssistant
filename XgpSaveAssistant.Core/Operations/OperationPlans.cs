namespace XgpSaveAssistant.Core.Operations;

public abstract record OperationPlan;

public sealed record ExportArtifact(string OutputName, string PreparedFile);

public sealed record ExportPlan(
	IReadOnlyList<ExportArtifact> Files,
	string SuggestedArchiveName,
	IReadOnlyList<string>? Warnings = null)
	: OperationPlan;

public sealed record WgsEntryKey(string ContainerName, string FileName);

public abstract record PlannedWgsMutation(WgsEntryKey Target);

public sealed record PlannedReplacement(WgsEntryKey Entry, string PreparedFile)
	: PlannedWgsMutation(Entry);

public sealed record PlannedDeletion(WgsEntryKey Entry, bool DeleteContainerFolder = false)
	: PlannedWgsMutation(Entry);

public enum ImportPreviewStatus
{
	Replace,
	Keep,
	Ignore,
	Same
}

public sealed record ImportPreviewEntry(
	string LogicalPath,
	ImportPreviewStatus Status,
	string? SourceName = null)
{
	public WgsEntryKey? Target { get; init; }
	public long? SourceSize { get; init; }
}

public sealed record ImportPlan(
	IReadOnlyList<PlannedWgsMutation> Mutations,
	IReadOnlyList<string> Warnings,
	IReadOnlyList<ImportPreviewEntry>? Preview = null,
	string? DetectedHandler = null,
	XgpSaveAssistant.Core.Records.HandlerArgs? DetectedHandlerArgs = null)
	: OperationPlan
{
	public string? GuardHash { get; init; }
	internal IReadOnlyList<PlannedWgsMutation> CompareOnly { get; init; } = Array.Empty<PlannedWgsMutation>();
}
