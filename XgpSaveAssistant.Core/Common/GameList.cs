using Newtonsoft.Json;
using System.Globalization;
using Newtonsoft.Json.Serialization;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;
using XgpSaveAssistant.Core.SaveSources;
using static XgpSaveAssistant.Core.Extensions.IoExtensions;

namespace XgpSaveAssistant.Core.Common
{
    public sealed record GameCatalogLoadResult(
        List<GameInfo> Games,
        string? Warning = null,
        bool UsedLocalBackup = false);

    public static class GameList
    {
        private static JsonSerializerSettings SerializerSettings => new()
        {
            ContractResolver = new DefaultContractResolver
            {
                NamingStrategy = new SnakeCaseNamingStrategy()
            }
        };

        public static List<GameInfo> ReadGameList(CultureInfo? culture = null)
        {
            if (!File.Exists(GameListPath)) throw new FileNotFoundException(GameListPath);

            string raw = File.ReadAllText(GameListPath);
            return ParseGameList(raw, culture);
        }

        public static List<GameInfo> ReadEffectiveGameList(CultureInfo? culture = null) =>
            ReadEffectiveGameCatalog(culture).Games;

        public static GameCatalogLoadResult ReadEffectiveGameCatalog(CultureInfo? culture = null) =>
            ReadEffectiveGameCatalog(GameListPath, LocalGameListPath, culture);

        public static GameCatalogLoadResult ReadEffectiveGameCatalog(
            string bundledPath,
            string localPath,
            CultureInfo? culture = null)
        {
            if (string.IsNullOrWhiteSpace(bundledPath))
                throw new ArgumentException("Bundled games.json path is required.", nameof(bundledPath));
            if (string.IsNullOrWhiteSpace(localPath))
                throw new ArgumentException("Local games.json path is required.", nameof(localPath));

            var bundledFullPath = Path.GetFullPath(bundledPath);
            var localFullPath = Path.GetFullPath(localPath);
            if (!File.Exists(bundledFullPath)) throw new FileNotFoundException(bundledFullPath);
            var bundled = ParseGameList(File.ReadAllText(bundledFullPath), culture);
            if (!File.Exists(localFullPath)) return new GameCatalogLoadResult(bundled);

            var warnings = new List<string>();
            var usedBackup = false;
            if (!TryReadLocalGames(localFullPath, culture, out var local, out var primaryError))
            {
                var backupPath = localFullPath + ".bak";
                var backupError = string.Empty;
                if (File.Exists(backupPath) &&
                    TryReadLocalGames(backupPath, culture, out local, out backupError))
                {
                    usedBackup = true;
                    warnings.Add("本机游戏配置已损坏，当前使用上一次有效备份。");
                }
                else
                {
                    var detail = File.Exists(backupPath)
                        ? $"{primaryError}；备份也不可用：{backupError}"
                        : primaryError;
                    warnings.Add($"本机游戏配置不可用，已仅加载内置配置。{detail}");
                    return new GameCatalogLoadResult(bundled, string.Join(" ", warnings));
                }
            }

            var merged = bundled.ToList();
            foreach (var localGame in local)
            {
                var index = merged.FindIndex(game => SameIdentity(game, localGame));
                if (index < 0)
                {
                    merged.Add(localGame);
                    continue;
                }

                var bundledGame = merged[index];
                if (string.Equals(bundledGame.SupportStatus, GameSupportStatuses.Verified, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(bundledGame.SupportStatus, GameSupportStatuses.Unsupported, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                merged[index] = localGame;
            }

            return new GameCatalogLoadResult(
                merged,
                warnings.Count == 0 ? null : string.Join(" ", warnings),
                usedBackup);
        }

        public static List<GameInfo> ParseGameList(string raw, CultureInfo? culture = null)
        {
            var wrapper = JsonConvert.DeserializeObject<GameInfoJson>(raw, SerializerSettings);
            if (wrapper?.Games == null) throw new InvalidDataException("The game configuration has no games array.");

            var schemaVersion = wrapper.SchemaVersion <= 0 ? 1 : wrapper.SchemaVersion;
            if (schemaVersion is < 1 or > 2)
                throw new InvalidDataException($"Unsupported games.json schema version '{schemaVersion}'.");

            var normalizedGames = wrapper.Games.Select(NormalizeDefaults).ToList();
            ValidateGames(normalizedGames, schemaVersion);
            return normalizedGames
                .Select(game => GameDisplayNameResolver.ResolveConfigured(game, culture))
                .ToList();
        }

        public static IEnumerable<GameInfo> DiscoverUserGames(
            IEnumerable<GameInfo>? supportedGameList = null,
            GameSaveSourceResolver? sources = null,
            IEnumerable<LocalSaveInspection>? inspections = null)
        {
            var games = (supportedGameList ?? ReadEffectiveGameList()).ToList();
            sources ??= GameSaveSourceRegistry.Default;
            var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var packageName in inspections == null ? sources.Wgs.EnumeratePackageNames()
                : inspections.Where(x => x.State == LocalSaveState.Available).Select(x => x.Package))
            {
                //supported
                var supported = games.FirstOrDefault(x =>
                    PackageEquals(x.Package, packageName) &&
                    (string.IsNullOrWhiteSpace(x.Source) || x.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase)));
                if (supported != null)
                {
                    if (yielded.Add($"wgs:{supported.Package}")) yield return supported;
                    continue;
                }

                // A PGS package can retain an empty compatibility wgs directory.
                if (games.Any(x => PackageEquals(x.Package, packageName))) continue;

                //Unregistered
                if (yielded.Add($"wgs:{packageName}"))
                    yield return new UnregisteredGameInfo(packageName, packageName, HandlerArgs: null);
            }

            foreach (var pgsRoot in sources.Pgs.EnumerateUserRoots())
            {
                var supported = games.FirstOrDefault(x =>
                    string.Equals(x.Source, "pgs", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.SourceArgs?.GameId, pgsRoot.GameId, StringComparison.OrdinalIgnoreCase));
                if (supported != null)
                {
                    if (yielded.Add($"pgs:{pgsRoot.GameId}")) yield return supported;
                    continue;
                }

                if (yielded.Add($"pgs:{pgsRoot.GameId}"))
                    yield return new UnregisteredGameInfo(
                        $"PGS game {pgsRoot.GameId}",
                        $"pgs:{pgsRoot.GameId}",
                        "pgs-files",
                        null,
                        "pgs",
                        new SourceArgs(pgsRoot.GameId));
            }
        }

        public static bool PackageEquals(string? left, string? right) =>
            string.Equals(NormalizePackageName(left), NormalizePackageName(right), StringComparison.OrdinalIgnoreCase);

        private static string NormalizePackageName(string? packageName) =>
            (packageName ?? string.Empty).Split('!', 2)[0].Trim();

        private static bool TryReadLocalGames(
            string path,
            CultureInfo? culture,
            out List<GameInfo> games,
            out string error)
        {
            try
            {
                games = ParseGameList(File.ReadAllText(path), culture);
                if (games.Any(game => !string.Equals(
                    game.ConfigSource,
                    GameConfigurationSources.LocalVerified,
                    StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidDataException(
                        "Local game configuration may contain only local-verified entries.");
                }
                error = string.Empty;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                games = new List<GameInfo>();
                error = ex.Message;
                return false;
            }
        }

        private static bool SameIdentity(GameInfo left, GameInfo right)
        {
            var leftPgs = string.Equals(left.Source, "pgs", StringComparison.OrdinalIgnoreCase);
            var rightPgs = string.Equals(right.Source, "pgs", StringComparison.OrdinalIgnoreCase);
            if (leftPgs || rightPgs)
                return leftPgs && rightPgs && string.Equals(
                    left.SourceArgs?.GameId,
                    right.SourceArgs?.GameId,
                    StringComparison.OrdinalIgnoreCase);
            return PackageEquals(left.Package, right.Package);
        }

        private static GameInfo NormalizeDefaults(GameInfo game) => game with
        {
            Handler = string.Equals(game.Handler, "generic", StringComparison.OrdinalIgnoreCase)
                ? GameSaveHandlerIds.EntryName
                : game.Handler,
            Source = string.IsNullOrWhiteSpace(game.Source) ? "wgs" : game.Source,
            SupportStatus = string.IsNullOrWhiteSpace(game.SupportStatus)
                ? GameSupportStatuses.Untested
                : game.SupportStatus
        };

        private static void ValidateGames(IReadOnlyList<GameInfo> games, int schemaVersion)
        {
            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < games.Count; index++)
            {
                var game = games[index];
                var label = $"games[{index}]";
                if (string.IsNullOrWhiteSpace(game.Name))
                    throw new InvalidDataException($"{label}.name is required.");
                if (string.IsNullOrWhiteSpace(game.Package))
                    throw new InvalidDataException($"{label}.package is required.");
                if (!GameSaveHandlerRegistry.IsRegistered(game.Handler))
                    throw new InvalidDataException($"{label}.handler '{game.Handler}' is not registered.");
                if (!GameSupportStatuses.IsKnown(game.SupportStatus))
                    throw new InvalidDataException($"{label}.support_status '{game.SupportStatus}' is invalid.");
                if (!string.Equals(game.Source, "wgs", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(game.Source, "pgs", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{label}.source '{game.Source}' is invalid.");
                if (string.Equals(game.Source, "pgs", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(game.SourceArgs?.GameId))
                    throw new InvalidDataException($"{label}.source_args.game_id is required for PGS games.");

                ValidateNames(game, label, schemaVersion);
                if (schemaVersion >= 2 && !GameCategories.IsKnownConfigCategory(game.Category))
                    throw new InvalidDataException($"{label}.category '{game.Category}' is invalid for schema v2.");
                if (schemaVersion >= 2 && string.IsNullOrWhiteSpace(game.ConfigSource))
                    throw new InvalidDataException($"{label}.config_source is required for schema v2.");

                var identity = string.Equals(game.Source, "pgs", StringComparison.OrdinalIgnoreCase)
                    ? $"pgs:{game.SourceArgs!.GameId}"
                    : $"wgs:{NormalizePackageName(game.Package)}";
                if (!identities.Add(identity))
                    throw new InvalidDataException($"{label} duplicates game identity '{identity}'.");
            }
        }

        private static void ValidateNames(GameInfo game, string label, int schemaVersion)
        {
            if (game.Names == null)
            {
                if (schemaVersion >= 2)
                    throw new InvalidDataException($"{label}.names is required for schema v2.");
                return;
            }

            var allowedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                GameDisplayNameResolver.ChineseNameKey,
                GameDisplayNameResolver.EnglishNameKey
            };
            foreach (var (key, value) in game.Names)
            {
                if (!allowedKeys.Contains(key))
                    throw new InvalidDataException($"{label}.names contains unsupported locale '{key}'.");
                if (string.IsNullOrWhiteSpace(value))
                    throw new InvalidDataException($"{label}.names['{key}'] cannot be empty.");
            }

            if (schemaVersion >= 2 &&
                (!game.Names.ContainsKey(GameDisplayNameResolver.ChineseNameKey) ||
                 !game.Names.ContainsKey(GameDisplayNameResolver.EnglishNameKey)))
                throw new InvalidDataException($"{label}.names must contain zh-CN and en-US.");
        }
    }
}
