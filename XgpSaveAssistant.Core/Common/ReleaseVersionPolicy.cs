namespace XgpSaveAssistant.Core.Common;

public static class ReleaseVersionPolicy
{
	public static bool IsUpgrade(Version current, Version release)
	{
		// The 0.x portable line followed the original 1.0.0-1.0.2 releases.
		if (current.Major == 0 && release is { Major: 1, Minor: 0, Build: <= 2 }) return false;
		return Normalize(release) > Normalize(current);
	}

	private static Version Normalize(Version version) =>
		new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
}
