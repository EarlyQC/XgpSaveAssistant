using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Core.Common;

public enum VerificationResult
{
	Ready, NeedsConfirmation, Saved, MissingHistory, Stale, InvalidMapping,
	Incompatible, MissingBaseline, WriteFailed
}

public static class ReplacementVerification
{
	public static VerificationResult Check(GameSaveContext context, ReplacementHistory history,
		string backupRoot, out string fingerprint)
	{
		var assessment = SaveStructureAnalyzer.Inspect(context);
		fingerprint = assessment.Fingerprint;
		if (!assessment.IsDetected || context.PgsSnapshot != null ||
			string.IsNullOrWhiteSpace(context.UserContainer.UserTag) ||
			!GameList.PackageEquals(context.StorePackage, context.Game.Package))
			return VerificationResult.InvalidMapping;
		if (string.Equals(fingerprint, history.StructureFingerprint, StringComparison.OrdinalIgnoreCase))
			return VerificationResult.Ready;

		var detected = context with { Game = assessment.ApplyDetectedConfiguration(context.Game) };
		if (string.IsNullOrEmpty(history.StructureFingerprint) || history.Handler != detected.Game.Handler ||
			history.HandlerArgs != detected.Game.HandlerArgs || !SaveStructureAnalyzer.HasCompleteMapping(detected))
			return VerificationResult.Incompatible;

		// Rebuild the previous fingerprint with the CURRENT user and handler. A matching
		// set of file names alone is not proof that the replacement was for this account.
		bool Matches(WgsEntryKey[] keys) => string.Equals(history.StructureFingerprint,
			SaveStructureAnalyzer.CreateFingerprint(detected, history.Handler, history.HandlerArgs, keys),
			StringComparison.OrdinalIgnoreCase);
		var baseline = history.Targets;
		if (baseline == null)
		{
			baseline = LegacyTargets(context, backupRoot).FirstOrDefault(Matches);
			if (baseline == null) return VerificationResult.MissingBaseline;
		}
		var current = SaveStructureAnalyzer.Targets(context).ToHashSet();
		if (baseline.Length == 0 || baseline.Length >= current.Count ||
			!Matches(baseline) || !current.IsSupersetOf(baseline))
			return VerificationResult.Incompatible;
		return VerificationResult.NeedsConfirmation;
	}

	// Older builds recorded a hash but no target list. Read only matching account
	// backups in the portable layout: date/game/account/operation/containers.index.
	private static IEnumerable<WgsEntryKey[]> LegacyTargets(GameSaveContext context, string root)
	{
		if (!Directory.Exists(root)) yield break;
		var options = new EnumerationOptions
		{
			RecurseSubdirectories = true, MaxRecursionDepth = 4,
			AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true
		};
		var repository = new XboxContainerRepository();
		foreach (var index in Directory.EnumerateFiles(root, "containers.index", options))
		{
			var folder = new FileInfo(index).Directory!;
			if (!string.Equals(folder.Parent?.Name, context.UserContainer.UserTag,
				StringComparison.OrdinalIgnoreCase)) continue;
			GameSaveContext backup;
			try
			{
				backup = repository.CreateGameSaveContext(context.Game, context.UserContainer with { Dir = folder.FullName });
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
			{
				continue;
			}
			if (GameList.PackageEquals(backup.StorePackage, context.StorePackage))
				yield return SaveStructureAnalyzer.Targets(backup);
		}
	}
}
