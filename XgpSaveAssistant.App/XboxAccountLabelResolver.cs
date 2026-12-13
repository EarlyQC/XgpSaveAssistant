using System.Globalization;
using System.Security;
using Microsoft.Win32;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.App;

internal sealed class XboxAccountLabelResolver
{
	private readonly string? _activeXboxXuid;
	private readonly string? _activeXboxGamertag;

	public XboxAccountLabelResolver(string? localAppData = null)
	{
		var profile = ReadXboxProfile();
		_activeXboxXuid = profile.Xuid ?? FindActiveXboxXuid(
			localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
		_activeXboxGamertag = string.Equals(profile.Xuid, _activeXboxXuid, StringComparison.Ordinal)
			? profile.Gamertag
			: null;
	}

	public bool IsCurrent(UserContainerFolder location) =>
		ulong.TryParse(location.UserTag, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) &&
		id.ToString(CultureInfo.InvariantCulture) == _activeXboxXuid;

	public string ShortName(UserContainerFolder location) =>
		IsCurrent(location) && !string.IsNullOrWhiteSpace(_activeXboxGamertag)
			? _activeXboxGamertag
			: FormatUser(location.UserTag);

	public string Format(UserContainerFolder location)
	{
		var label = FormatUser(location.UserTag);
		return string.IsNullOrWhiteSpace(location.SnapshotId)
			? label
			: $"{label} / {location.SnapshotId}";
	}

	internal string FormatUser(string userTag)
	{
		if (!ulong.TryParse(userTag, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var numericXuid))
			return userTag;

		var decimalXuid = numericXuid.ToString(CultureInfo.InvariantCulture);
		if (!string.Equals(decimalXuid, _activeXboxXuid, StringComparison.Ordinal))
			return $"XUID {decimalXuid}";
		if (!string.IsNullOrWhiteSpace(_activeXboxGamertag))
			return $"当前 Xbox 用户 · {_activeXboxGamertag}";
		return $"当前 Xbox 用户 · XUID {decimalXuid}";
	}

	private static (string? Xuid, string? Gamertag) ReadXboxProfile()
	{
		try
		{
			using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\XboxLive");
			if (key == null) return default;

			var xuid = CleanValue(key.GetValue("Xuid"));
			if (!ulong.TryParse(xuid, NumberStyles.None, CultureInfo.InvariantCulture, out _)) xuid = null;

			var modernGamertag = CleanValue(key.GetValue("ModernGamertag"));
			var modernSuffix = CleanValue(key.GetValue("ModernGamertagSuffix"));
			var uniqueGamertag = CleanValue(key.GetValue("UniqueModernGamertag"));
			if (string.IsNullOrWhiteSpace(uniqueGamertag) &&
				!string.IsNullOrWhiteSpace(modernGamertag) &&
				!string.IsNullOrWhiteSpace(modernSuffix))
			{
				uniqueGamertag = $"{modernGamertag}#{modernSuffix}";
			}

			return (xuid, uniqueGamertag ?? modernGamertag ?? CleanValue(key.GetValue("Gamertag")));
		}
		catch (SecurityException)
		{
			return default;
		}
		catch (UnauthorizedAccessException)
		{
			return default;
		}
	}

	private static string? CleanValue(object? value)
	{
		var text = value?.ToString()?.Trim();
		return string.IsNullOrWhiteSpace(text) ? null : text;
	}

	private static string? FindActiveXboxXuid(string localAppData)
	{
		try
		{
			var configRoot = Path.Combine(
				localAppData,
				"Packages",
				"Microsoft.GamingApp_8wekyb3d8bbwe",
				"LocalCache",
				"AppConfig");
			if (!Directory.Exists(configRoot)) return null;

			const string prefix = "cache_XboxPcApp_";
			return Directory.EnumerateFiles(configRoot, "cache_XboxPcApp_*.json")
				.Select(fileName => new
				{
					File = new FileInfo(fileName),
					Xuid = Path.GetFileNameWithoutExtension(fileName)[prefix.Length..]
				})
				.Where(item => ulong.TryParse(item.Xuid, NumberStyles.None, CultureInfo.InvariantCulture, out _))
				.OrderByDescending(item => item.File.LastWriteTimeUtc)
				.Select(item => item.Xuid)
				.FirstOrDefault();
		}
		catch (IOException)
		{
			return null;
		}
		catch (UnauthorizedAccessException)
		{
			return null;
		}
	}
}
