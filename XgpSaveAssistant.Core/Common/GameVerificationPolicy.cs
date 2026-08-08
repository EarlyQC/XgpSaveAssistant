using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.Common;

public static class GameVerificationPolicy
{
	public static bool IsConfigurationVerified(GameInfo game)
	{
		ArgumentNullException.ThrowIfNull(game);
		return string.Equals(
			game.SupportStatus,
			GameSupportStatuses.Verified,
			StringComparison.OrdinalIgnoreCase);
	}

	public static bool IsReplacementVerified(
		ReplacementHistory? replacement,
		string? structureFingerprint) =>
		replacement?.VerifiedAtUtc.HasValue == true &&
		(structureFingerprint == null || replacement.IsVerifiedFor(structureFingerprint));

	public static bool HasPendingVerification(
		GameInfo game,
		ReplacementHistory? replacement,
		string? structureFingerprint)
	{
		ArgumentNullException.ThrowIfNull(game);
		if (replacement == null || IsConfigurationVerified(game)) return false;

		var canRequireVerification =
			string.Equals(game.SupportStatus, GameSupportStatuses.Candidate, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(game.SupportStatus, GameSupportStatuses.Untested, StringComparison.OrdinalIgnoreCase);
		return canRequireVerification && !IsReplacementVerified(replacement, structureFingerprint);
	}
}
