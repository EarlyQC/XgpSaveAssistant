using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.Common;

public sealed record InstalledPackageDescriptor(
	string FullName,
	string FamilyName,
	string DisplayName);

public sealed record InstalledGamePackage(
	string FamilyName,
	string DisplayName);

public enum LocalSaveState
{
	Missing,
	Available,
	Invalid,
	Unreadable
}

public sealed record LocalSaveInspection(
	string Package,
	LocalSaveState State);

public sealed record GamePresence(
	GameInfo Game,
	bool IsInstalled,
	LocalSaveState SaveState)
{
	public bool HasLocalSave => SaveState == LocalSaveState.Available;
}

public static class GamePresenceDiscovery
{
	public static IReadOnlyList<InstalledGamePackage> SelectActiveGamingPackages(
		IEnumerable<InstalledPackageDescriptor> packages,
		IEnumerable<string> gamingPackageFullNames)
	{
		var gamingPackages = new HashSet<string>(
			gamingPackageFullNames.Where(x => !string.IsNullOrWhiteSpace(x)),
			StringComparer.OrdinalIgnoreCase);

		return packages
			.Where(package => gamingPackages.Contains(package.FullName))
			.Where(package => !string.IsNullOrWhiteSpace(package.FamilyName))
			.GroupBy(package => package.FamilyName, StringComparer.OrdinalIgnoreCase)
			.Select(group => group.First())
			.Select(package => new InstalledGamePackage(
				package.FamilyName,
				string.IsNullOrWhiteSpace(package.DisplayName)
					? package.FamilyName
					: package.DisplayName))
			.OrderBy(package => package.DisplayName, StringComparer.CurrentCultureIgnoreCase)
			.ToList();
	}

	public static IReadOnlyList<GamePresence> Merge(
		IEnumerable<GameInfo> configuredGames,
		IEnumerable<GameInfo> saveGames,
		IEnumerable<InstalledGamePackage> installedGames,
		IEnumerable<LocalSaveInspection>? inspections = null)
	{
		var configured = configuredGames.ToList();
		var result = new Dictionary<string, GamePresence>(StringComparer.OrdinalIgnoreCase);

		foreach (var installed in installedGames)
		{
			var game = configured.FirstOrDefault(candidate =>
				GameList.PackageEquals(candidate.Package, installed.FamilyName))
				?? new UnregisteredGameInfo(
					installed.DisplayName,
					installed.FamilyName,
					HandlerArgs: null);
			result[NormalizePackage(game.Package)] = new GamePresence(game, true, LocalSaveState.Missing);
		}

		foreach (var game in saveGames)
		{
			var key = NormalizePackage(game.Package);
			var isInstalled = result.TryGetValue(key, out var existing) && existing.IsInstalled;
			result[key] = new GamePresence(game, isInstalled, LocalSaveState.Available);
		}

		foreach (var inspection in inspections ?? Array.Empty<LocalSaveInspection>())
		{
			var key = NormalizePackage(inspection.Package);
			if (!result.TryGetValue(key, out var existing)) continue;
			if (string.Equals(existing.Game.Source, "pgs", StringComparison.OrdinalIgnoreCase)) continue;
			result[key] = existing with { SaveState = inspection.State };
		}

		return result.Values
			.OrderByDescending(item => item.HasLocalSave)
			.ThenByDescending(item => item.IsInstalled)
			.ThenBy(item => item.Game.Name, StringComparer.CurrentCultureIgnoreCase)
			.ToList();
	}

	private static string NormalizePackage(string? package) =>
		(package ?? string.Empty).Split('!', 2)[0].Trim();
}
