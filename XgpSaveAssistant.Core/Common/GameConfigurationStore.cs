using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Core.Common;

public sealed record GameConfigurationUpdate(
	GameInfo Game,
	bool Added,
	string? BackupPath,
	bool Persisted = true);

public static class GameConfigurationStore
{
	private static readonly object Gate = new();

	public static GameConfigurationUpdate PromoteVerified(string path, GameInfo game)
	{
		if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("games.json path is required.", nameof(path));
		ArgumentNullException.ThrowIfNull(game);
		if (!GameSaveHandlerRegistry.IsRegistered(game.Handler))
			throw new InvalidDataException($"Cannot save unknown handler '{game.Handler}'.");

		lock (Gate)
		{
			var fullPath = Path.GetFullPath(path);
			if (!File.Exists(fullPath)) throw new FileNotFoundException(fullPath);

			var raw = File.ReadAllText(fullPath);
			var root = JObject.Parse(raw);
			var games = root.GetValue("games", StringComparison.OrdinalIgnoreCase) as JArray
				?? throw new InvalidDataException("The game configuration has no games array.");
			var existing = games
				.OfType<JObject>()
				.FirstOrDefault(entry => MatchesIdentity(entry, game));
			var added = existing == null;

			if (existing == null)
			{
				existing = CreateVerifiedEntry(game);
				games.Add(existing);
			}
			else
			{
				UpdateVerifiedEntry(existing, game);
			}

			var updatedRaw = root.ToString(Formatting.Indented) + Environment.NewLine;
			var parsed = GameList.ParseGameList(updatedRaw, CultureInfo.CurrentUICulture);
			var configured = parsed.Single(candidate => MatchesIdentity(candidate, game));
			var directory = Path.GetDirectoryName(fullPath)
				?? throw new InvalidOperationException("games.json path has no parent directory.");
			var backupPath = fullPath + ".bak";
			var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

			try
			{
				File.WriteAllText(temporaryPath, updatedRaw, new UTF8Encoding(false));
				GameList.ParseGameList(File.ReadAllText(temporaryPath), CultureInfo.InvariantCulture);
				File.Copy(fullPath, backupPath, overwrite: true);
				File.Move(temporaryPath, fullPath, overwrite: true);
			}
			finally
			{
				if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
			}

			return new GameConfigurationUpdate(configured, added, backupPath);
		}
	}

	public static GameConfigurationUpdate PromoteLocalVerified(
		string bundledPath,
		string localPath,
		GameInfo game)
	{
		if (string.IsNullOrWhiteSpace(bundledPath))
			throw new ArgumentException("Bundled games.json path is required.", nameof(bundledPath));
		if (string.IsNullOrWhiteSpace(localPath))
			throw new ArgumentException("Local games.json path is required.", nameof(localPath));
		ArgumentNullException.ThrowIfNull(game);
		if (!GameSaveHandlerRegistry.IsRegistered(game.Handler))
			throw new InvalidDataException($"Cannot save unknown handler '{game.Handler}'.");

		lock (Gate)
		{
			var bundledFullPath = Path.GetFullPath(bundledPath);
			var localFullPath = Path.GetFullPath(localPath);
			if (!File.Exists(bundledFullPath)) throw new FileNotFoundException(bundledFullPath);

			var bundledGame = GameList.ParseGameList(File.ReadAllText(bundledFullPath), CultureInfo.InvariantCulture)
				.FirstOrDefault(candidate => MatchesIdentity(candidate, game));
			if (bundledGame != null &&
				(string.Equals(bundledGame.SupportStatus, GameSupportStatuses.Verified, StringComparison.OrdinalIgnoreCase) ||
				 string.Equals(bundledGame.SupportStatus, GameSupportStatuses.Unsupported, StringComparison.OrdinalIgnoreCase)))
			{
				return new GameConfigurationUpdate(bundledGame, Added: false, BackupPath: null, Persisted: false);
			}

			var root = LoadLocalRoot(localFullPath, out var primaryWasValid);
			var games = root.GetValue("games", StringComparison.OrdinalIgnoreCase) as JArray
				?? throw new InvalidDataException("The local game configuration has no games array.");
			var existing = games.OfType<JObject>().FirstOrDefault(entry => MatchesIdentity(entry, game));
			var added = existing == null;
			if (existing == null)
				games.Add(CreateVerifiedEntry(game));
			else
				UpdateVerifiedEntry(existing, game, preserveConfigurationSource: false);

			var updatedRaw = root.ToString(Formatting.Indented) + Environment.NewLine;
			var parsed = GameList.ParseGameList(updatedRaw, CultureInfo.InvariantCulture);
			if (parsed.Any(candidate => !string.Equals(
				candidate.ConfigSource,
				GameConfigurationSources.LocalVerified,
				StringComparison.OrdinalIgnoreCase)))
			{
				throw new InvalidDataException("Local game configuration may contain only local-verified entries.");
			}
			var configured = parsed.Single(candidate => MatchesIdentity(candidate, game));

			var directory = Path.GetDirectoryName(localFullPath)
				?? throw new InvalidOperationException("Local games.json path has no parent directory.");
			Directory.CreateDirectory(directory);
			var backupPath = localFullPath + ".bak";
			var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(localFullPath)}.{Guid.NewGuid():N}.tmp");
			var backupCreated = false;
			try
			{
				File.WriteAllText(temporaryPath, updatedRaw, new UTF8Encoding(false));
				GameList.ParseGameList(File.ReadAllText(temporaryPath), CultureInfo.InvariantCulture);
				if (File.Exists(localFullPath) && primaryWasValid)
				{
					File.Copy(localFullPath, backupPath, overwrite: true);
					backupCreated = true;
				}
				File.Move(temporaryPath, localFullPath, overwrite: true);
			}
			finally
			{
				if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
			}

			return new GameConfigurationUpdate(
				configured,
				added,
				backupCreated ? backupPath : null);
		}
	}

	private static JObject LoadLocalRoot(string localFullPath, out bool primaryWasValid)
	{
		primaryWasValid = false;
		if (!File.Exists(localFullPath))
			return new JObject { ["schema_version"] = 2, ["games"] = new JArray() };

		try
		{
			var root = JObject.Parse(File.ReadAllText(localFullPath));
			ValidateLocalRoot(root);
			primaryWasValid = true;
			return root;
		}
		catch (Exception primaryError) when (primaryError is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
		{
			var backupPath = localFullPath + ".bak";
			if (!File.Exists(backupPath))
				throw new InvalidDataException(
					"The local game configuration is invalid and no valid backup is available.",
					primaryError);
			try
			{
				var backupRoot = JObject.Parse(File.ReadAllText(backupPath));
				ValidateLocalRoot(backupRoot);
				return backupRoot;
			}
			catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
			{
				throw new InvalidDataException(
					"Both the local game configuration and its backup are invalid.",
					new AggregateException(primaryError, backupError));
			}
		}
	}

	private static void ValidateLocalRoot(JObject root)
	{
		var parsed = GameList.ParseGameList(root.ToString(Formatting.None), CultureInfo.InvariantCulture);
		if (parsed.Any(game => !string.Equals(
			game.ConfigSource,
			GameConfigurationSources.LocalVerified,
			StringComparison.OrdinalIgnoreCase)))
		{
			throw new InvalidDataException("Local game configuration may contain only local-verified entries.");
		}
	}

	private static void UpdateVerifiedEntry(
		JObject existing,
		GameInfo game,
		bool preserveConfigurationSource = true)
	{
		var verified = CreateVerifiedEntry(game);
		var existingSource = existing.Value<string>("config_source");
		existing.Remove("handler_args");
		existing.Remove("source_args");
		foreach (var property in verified.Properties().ToList())
			existing[property.Name] = property.Value.DeepClone();
		if (preserveConfigurationSource && !string.IsNullOrWhiteSpace(existingSource))
			existing["config_source"] = existingSource;
	}

	private static JObject CreateVerifiedEntry(GameInfo game)
	{
		var chineseName = RequireName(game, GameDisplayNameResolver.ChineseNameKey);
		var englishName = RequireName(game, GameDisplayNameResolver.EnglishNameKey);
		var entry = new JObject
		{
			["name"] = englishName,
			["names"] = new JObject
			{
				[GameDisplayNameResolver.ChineseNameKey] = chineseName,
				[GameDisplayNameResolver.EnglishNameKey] = englishName
			},
			["support_status"] = GameSupportStatuses.Verified,
			["category"] = string.Equals(game.Source, "pgs", StringComparison.OrdinalIgnoreCase)
				? GameCategories.Pgs
				: GameCategories.Standard,
			["config_source"] = GameConfigurationSources.LocalVerified,
			["package"] = game.Package,
			["handler"] = game.Handler,
			["source"] = string.IsNullOrWhiteSpace(game.Source) ? "wgs" : game.Source
		};

		if (game.HandlerArgs != null)
		{
			var args = new JObject();
			if (!string.IsNullOrWhiteSpace(game.HandlerArgs.Suffix)) args["suffix"] = game.HandlerArgs.Suffix;
			if (!string.IsNullOrWhiteSpace(game.HandlerArgs.IconFormat)) args["icon_format"] = game.HandlerArgs.IconFormat;
			if (args.HasValues) entry["handler_args"] = args;
		}
		if (game.SourceArgs != null && !string.IsNullOrWhiteSpace(game.SourceArgs.GameId))
			entry["source_args"] = new JObject { ["game_id"] = game.SourceArgs.GameId };

		return entry;
	}

	private static string RequireName(GameInfo game, string locale)
	{
		if (game.Names != null && game.Names.TryGetValue(locale, out var name) && !string.IsNullOrWhiteSpace(name))
			return name.Trim();
		throw new InvalidDataException($"A verified local configuration requires a confirmed '{locale}' name.");
	}

	private static bool MatchesIdentity(JObject entry, GameInfo game)
	{
		var source = entry.Value<string>("source") ?? "wgs";
		if (string.Equals(game.Source, "pgs", StringComparison.OrdinalIgnoreCase))
		{
			return string.Equals(source, "pgs", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(
					entry["source_args"]?.Value<string>("game_id"),
					game.SourceArgs?.GameId,
					StringComparison.OrdinalIgnoreCase);
		}

		return !string.Equals(source, "pgs", StringComparison.OrdinalIgnoreCase) &&
			GameList.PackageEquals(entry.Value<string>("package"), game.Package);
	}

	private static bool MatchesIdentity(GameInfo candidate, GameInfo game)
	{
		if (string.Equals(game.Source, "pgs", StringComparison.OrdinalIgnoreCase))
			return string.Equals(candidate.Source, "pgs", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(candidate.SourceArgs?.GameId, game.SourceArgs?.GameId, StringComparison.OrdinalIgnoreCase);

		return !string.Equals(candidate.Source, "pgs", StringComparison.OrdinalIgnoreCase) &&
			GameList.PackageEquals(candidate.Package, game.Package);
	}
}
