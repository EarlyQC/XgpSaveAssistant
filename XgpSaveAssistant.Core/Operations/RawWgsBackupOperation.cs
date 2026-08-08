namespace XgpSaveAssistant.Core.Operations;

public sealed class RawWgsBackupOperation : IGameSaveOperation
{
	public OperationDefinition Definition { get; } = new(
		"backup-wgs",
		"Backup Original WGS",
		"Archive the selected WGS account without mapping or conversion.",
		OperationKind.Export);

	public IReadOnlyList<OperationParameter> GetParameters(GameSaveContext context) =>
		Array.Empty<OperationParameter>();

	public Task<OperationPlan> PrepareAsync(
		GameSaveContext context,
		OperationArguments arguments,
		ITempWorkspace workspace,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (!context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase))
			throw new NotSupportedException("Original backup is available only for WGS saves.");
		var root = Path.GetFullPath(context.UserContainer.Dir);
		if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);

		var options = new EnumerationOptions
		{
			RecurseSubdirectories = true,
			IgnoreInaccessible = false,
			ReturnSpecialDirectories = false,
			AttributesToSkip = FileAttributes.ReparsePoint
		};
		var files = Directory.EnumerateFiles(root, "*", options)
			.Select(path => new ExportArtifact(NormalizeRelativePath(root, path), path))
			.OrderBy(file => file.OutputName, StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (files.Count == 0) throw new InvalidDataException("The selected WGS account is empty.");

		return Task.FromResult<OperationPlan>(new ExportPlan(
			files,
			$"{ArchiveNamePart(context.Game.Name)}_{context.UserContainer.UserTag}_wgs_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.zip",
			Warnings: new[] { "This is an original WGS backup, not a converted cross-store save." }));
	}

	private static string NormalizeRelativePath(string root, string path)
	{
		var relative = Path.GetRelativePath(root, Path.GetFullPath(path)).Replace('\\', '/');
		var parts = relative.Split('/');
		if (parts.Length == 0 || parts.Any(part =>
			string.IsNullOrWhiteSpace(part) || part is "." or ".."))
			throw new InvalidDataException($"Invalid WGS backup path: {relative}");
		return string.Join('/', parts);
	}

	private static string ArchiveNamePart(string name)
	{
		var value = new string(name.ToLowerInvariant()
			.Select(character => char.IsLetterOrDigit(character) ? character : '_')
			.ToArray()).Trim('_');
		return string.IsNullOrWhiteSpace(value) ? "unknown_game" : value;
	}
}
