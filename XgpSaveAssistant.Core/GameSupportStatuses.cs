namespace XgpSaveAssistant.Core.Records;

public static class GameSupportStatuses
{
	public const string Candidate = "candidate";
	public const string Untested = "untested";
	public const string Verified = "verified";
	public const string Unsupported = "unsupported";

	private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
	{
		Candidate,
		Untested,
		Verified,
		Unsupported
	};

	public static bool IsKnown(string? value) =>
		!string.IsNullOrWhiteSpace(value) && Known.Contains(value);

	public static bool AllowsMutation(string? value) =>
		string.Equals(value, Untested, StringComparison.OrdinalIgnoreCase) ||
		string.Equals(value, Verified, StringComparison.OrdinalIgnoreCase);
}

public static class GameCategories
{
	public const string Standard = "standard";
	public const string Custom = "custom";
	public const string RawExport = "raw-export";
	public const string Pgs = "pgs";
	public const string Inferred = "inferred";

	private static readonly HashSet<string> ConfigCategories = new(StringComparer.OrdinalIgnoreCase)
	{
		Standard,
		Custom,
		RawExport,
		Pgs
	};

	public static bool IsKnownConfigCategory(string? value) =>
		!string.IsNullOrWhiteSpace(value) && ConfigCategories.Contains(value);
}

public static class GameConfigurationSources
{
	public const string Bundled = "bundled";
	public const string LocalVerified = "local-verified";
}
