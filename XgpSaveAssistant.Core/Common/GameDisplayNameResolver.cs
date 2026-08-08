using System.Globalization;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.Common;

public static class GameDisplayNameResolver
{
	public const string ChineseNameKey = "zh-CN";
	public const string EnglishNameKey = "en-US";

	public static GameInfo ResolveConfigured(GameInfo game, CultureInfo? culture = null)
	{
		ArgumentNullException.ThrowIfNull(game);
		if (game.Names == null || game.Names.Count == 0) return game;

		culture ??= CultureInfo.CurrentUICulture;
		var preferredKey = culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
			? ChineseNameKey
			: EnglishNameKey;
		var resolvedName = FindConfiguredName(game, preferredKey)
			?? FindConfiguredName(game, EnglishNameKey)
			?? SelectName(game.Package, game.Name);

		return string.Equals(resolvedName, game.Name, StringComparison.Ordinal)
			? game
			: game with { Name = resolvedName };
	}

	public static GameInfo ResolveUnregistered(GameInfo game, Func<string, string?> localizedNameLookup)
	{
		ArgumentNullException.ThrowIfNull(game);
		ArgumentNullException.ThrowIfNull(localizedNameLookup);

		if (game is not UnregisteredGameInfo ||
			string.Equals(game.Source, "pgs", StringComparison.OrdinalIgnoreCase))
		{
			return game;
		}

		var resolvedName = SelectName(game.Package, localizedNameLookup(game.Package));
		return string.Equals(resolvedName, game.Name, StringComparison.Ordinal)
			? game
			: game with { Name = resolvedName };
	}

	public static string SelectName(string packageIdentifier, string? localizedDisplayName)
	{
		var fallback = string.IsNullOrWhiteSpace(packageIdentifier)
			? "未知游戏"
			: packageIdentifier.Trim();
		var candidate = localizedDisplayName?.Trim();

		if (string.IsNullOrWhiteSpace(candidate) ||
			candidate.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ||
			candidate.StartsWith("@{", StringComparison.Ordinal))
		{
			return fallback;
		}

		return candidate;
	}

	private static string? FindConfiguredName(GameInfo game, string key) =>
		game.Names!.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
			? value.Trim()
			: null;
}
