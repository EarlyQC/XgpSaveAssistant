namespace XgpSaveAssistant.Core.Extensions;

public static class PortableLayout
{
	public const string RootEnvironmentVariable = "XGP_SAVE_ASSISTANT_PORTABLE_ROOT";

	public static string ResolveApplicationRoot(string? configuredRoot, string fallbackRoot)
	{
		var fallback = NormalizeOrOriginal(fallbackRoot);
		if (string.IsNullOrWhiteSpace(configuredRoot)) return fallback;

		try
		{
			var candidate = Path.GetFullPath(configuredRoot.Trim());
			return Directory.Exists(candidate) ? candidate : fallback;
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			return fallback;
		}
	}

	private static string NormalizeOrOriginal(string path)
	{
		try
		{
			return Path.GetFullPath(path);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			return path;
		}
	}
}
