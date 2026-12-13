using System.Globalization;
using Microsoft.Win32;
using Windows.Management.Deployment;
using XgpSaveAssistant.Core.Common;

namespace XgpSaveAssistant.App;

internal sealed class InstalledPackageNameCatalog
{
	private readonly IReadOnlyDictionary<string, LocalizedPackageNames> _names;
	private readonly Dictionary<string, string> _logos = new(StringComparer.OrdinalIgnoreCase);

	private InstalledPackageNameCatalog(
		IReadOnlyDictionary<string, LocalizedPackageNames> names,
		IReadOnlyList<InstalledGamePackage> games)
	{
		_names = names;
		Games = games;
	}

	public IReadOnlyList<InstalledGamePackage> Games { get; }

	public static InstalledPackageNameCatalog Load()
	{
		var names = new Dictionary<string, LocalizedPackageNames>(StringComparer.OrdinalIgnoreCase);
		var packages = new List<InstalledPackageDescriptor>();
		var logos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var gaming = ReadGamingPackageFullNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
		try
		{
			var manager = new PackageManager();
			foreach (var package in manager.FindPackagesForUser(string.Empty))
			{
				try
				{
					var familyName = package.Id.FamilyName;
					var displayName = package.DisplayName;
					var localizedNames = PackageLocalizedNameReader.Read(
						package.InstalledLocation?.Path,
						displayName);
					if (!string.IsNullOrWhiteSpace(familyName))
						names.TryAdd(familyName, localizedNames);
					packages.Add(new InstalledPackageDescriptor(
						package.Id.FullName,
						familyName,
						localizedNames.Preferred(AppLanguage.Culture) ?? displayName));
					if (gaming.Contains(package.Id.FullName) && package.Logo is { IsFile: true } logo)
						logos[familyName] = logo.LocalPath;
				}
				catch
				{
					// One malformed package must not prevent other installed games from appearing.
				}
			}
		}
		catch
		{
			// Package metadata is optional; callers retain the package identifier as fallback.
		}

		var games = GamePresenceDiscovery.SelectActiveGamingPackages(packages, gaming);
		var catalog = new InstalledPackageNameCatalog(names, games);
		foreach (var logo in logos) catalog._logos[logo.Key] = logo.Value;
		return catalog;
	}

	public string? FindLogo(string package) => _logos.GetValueOrDefault(package.Split('!')[0]);

	public string? Find(string packageIdentifier)
	{
		var familyName = (packageIdentifier ?? string.Empty).Split('!', 2)[0].Trim();
		return _names.TryGetValue(familyName, out var names)
			? names.Preferred(AppLanguage.Culture)
			: null;
	}

	public LocalizedPackageNames? FindLocalized(string packageIdentifier)
	{
		var familyName = (packageIdentifier ?? string.Empty).Split('!', 2)[0].Trim();
		return _names.TryGetValue(familyName, out var names) ? names : null;
	}

	private static IReadOnlyList<string> ReadGamingPackageFullNames()
	{
		try
		{
			using var key = Registry.LocalMachine.OpenSubKey(
				@"SOFTWARE\Microsoft\GamingServices\GameConfig",
				writable: false);
			return key?.GetSubKeyNames() ?? Array.Empty<string>();
		}
		catch
		{
			// Save discovery remains available when Gaming Services metadata is inaccessible.
			return Array.Empty<string>();
		}
	}
}
