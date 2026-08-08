using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public sealed class GameCatalogPersistenceTests
{
	[Fact]
	public void EffectiveCatalog_UsesBundledGamesWhenLocalFileIsMissing()
	{
		using var temp = new TempDirectory();
		var bundled = WriteBundled(temp.Path, "release-a", GameSupportStatuses.Untested);

		var result = GameList.ReadEffectiveGameCatalog(bundled, Path.Combine(temp.Path, "games.local.json"));

		Assert.Single(result.Games);
		Assert.Null(result.Warning);
		Assert.False(result.UsedLocalBackup);
	}

	[Fact]
	public void EffectiveCatalog_LocalGameAddsMissingGameAndWorksAcrossReleaseDirectories()
	{
		using var temp = new TempDirectory();
		var local = Path.Combine(temp.Path, "profile", "games.local.json");
		var firstBundled = WriteBundled(temp.Path, "release-a", GameSupportStatuses.Untested);
		var secondBundled = WriteBundled(temp.Path, "release-b", GameSupportStatuses.Untested);
		var localGame = CreateGame("Local.Package", "本机游戏", "Local Game");
		GameConfigurationStore.PromoteLocalVerified(firstBundled, local, localGame);

		var first = GameList.ReadEffectiveGameCatalog(firstBundled, local, CultureInfo.GetCultureInfo("zh-CN"));
		var second = GameList.ReadEffectiveGameCatalog(secondBundled, local, CultureInfo.GetCultureInfo("zh-CN"));

		Assert.Equal("本机游戏", Assert.Single(first.Games, game => game.Package == "Local.Package").Name);
		Assert.Equal("本机游戏", Assert.Single(second.Games, game => game.Package == "Local.Package").Name);
	}

	[Theory]
	[InlineData(GameSupportStatuses.Untested, GameSupportStatuses.Verified)]
	[InlineData(GameSupportStatuses.Candidate, GameSupportStatuses.Verified)]
	[InlineData(GameSupportStatuses.Verified, GameSupportStatuses.Verified)]
	[InlineData(GameSupportStatuses.Unsupported, GameSupportStatuses.Unsupported)]
	public void EffectiveCatalog_AppliesDocumentedPrecedence(string bundledStatus, string expectedStatus)
	{
		using var temp = new TempDirectory();
		var bundled = WriteBundled(temp.Path, "release", bundledStatus);
		var local = Path.Combine(temp.Path, "games.local.json");
		File.WriteAllText(local, Configuration(CreateGame("Bundled.Package", "本机名称", "Local Name")));

		var result = GameList.ReadEffectiveGameCatalog(bundled, local, CultureInfo.GetCultureInfo("zh-CN"));
		var game = Assert.Single(result.Games);

		Assert.Equal(expectedStatus, game.SupportStatus);
		Assert.Equal(
			bundledStatus is GameSupportStatuses.Verified or GameSupportStatuses.Unsupported ? "内置游戏" : "本机名称",
			game.Name);
	}

	[Fact]
	public void EffectiveCatalog_UsesValidBackupWhenPrimaryIsMalformed()
	{
		using var temp = new TempDirectory();
		var bundled = WriteBundled(temp.Path, "release", GameSupportStatuses.Untested);
		var local = Path.Combine(temp.Path, "games.local.json");
		File.WriteAllText(local, "{ invalid");
		File.WriteAllText(local + ".bak", Configuration(CreateGame("Local.Package", "备份游戏", "Backup Game")));

		var result = GameList.ReadEffectiveGameCatalog(bundled, local, CultureInfo.GetCultureInfo("zh-CN"));

		Assert.True(result.UsedLocalBackup);
		Assert.NotNull(result.Warning);
		Assert.Contains(result.Games, game => game.Package == "Local.Package");
	}

	[Fact]
	public void EffectiveCatalog_InvalidPrimaryAndBackupFallBackToBundled()
	{
		using var temp = new TempDirectory();
		var bundled = WriteBundled(temp.Path, "release", GameSupportStatuses.Untested);
		var local = Path.Combine(temp.Path, "games.local.json");
		File.WriteAllText(local, "{ invalid");
		File.WriteAllText(local + ".bak", "{ also invalid");

		var result = GameList.ReadEffectiveGameCatalog(bundled, local);

		Assert.Single(result.Games);
		Assert.NotNull(result.Warning);
		Assert.False(result.UsedLocalBackup);
	}

	[Fact]
	public void EffectiveCatalog_RejectsNonLocalConfigurationSource()
	{
		using var temp = new TempDirectory();
		var bundled = WriteBundled(temp.Path, "release", GameSupportStatuses.Untested);
		var local = Path.Combine(temp.Path, "games.local.json");
		var invalidLocal = CreateGame("Local.Package", "本机游戏", "Local Game") with
		{
			ConfigSource = GameConfigurationSources.Bundled
		};
		File.WriteAllText(local, Configuration(invalidLocal));

		var result = GameList.ReadEffectiveGameCatalog(bundled, local);

		Assert.Single(result.Games);
		Assert.NotNull(result.Warning);
	}

	[Fact]
	public void PromoteLocalVerified_CreatesThenUpdatesAtomicLocalCatalogWithBackup()
	{
		using var temp = new TempDirectory();
		var bundled = WriteBundled(temp.Path, "release", GameSupportStatuses.Untested);
		var local = Path.Combine(temp.Path, "profile", "games.local.json");
		var original = CreateGame("Local.Package", "本机游戏", "Local Game");

		var first = GameConfigurationStore.PromoteLocalVerified(bundled, local, original);
		var firstRaw = File.ReadAllText(local);
		var updated = original with { HandlerArgs = new HandlerArgs(".dat", null) };
		var second = GameConfigurationStore.PromoteLocalVerified(bundled, local, updated);

		Assert.True(first.Added);
		Assert.Null(first.BackupPath);
		Assert.False(second.Added);
		Assert.Equal(local + ".bak", second.BackupPath);
		Assert.Equal(firstRaw, File.ReadAllText(local + ".bak"));
		var configured = Assert.Single(GameList.ParseGameList(File.ReadAllText(local)));
		Assert.Equal(".dat", configured.HandlerArgs?.Suffix);
		Assert.Equal(GameConfigurationSources.LocalVerified, configured.ConfigSource);
	}

	[Theory]
	[InlineData(GameSupportStatuses.Verified)]
	[InlineData(GameSupportStatuses.Unsupported)]
	public void PromoteLocalVerified_DoesNotOverrideAuthoritativeBundledGame(string status)
	{
		using var temp = new TempDirectory();
		var bundled = WriteBundled(temp.Path, "release", status);
		var local = Path.Combine(temp.Path, "games.local.json");

		var result = GameConfigurationStore.PromoteLocalVerified(
			bundled,
			local,
			CreateGame("Bundled.Package", "本机名称", "Local Name"));

		Assert.False(result.Persisted);
		Assert.False(File.Exists(local));
		Assert.Equal(status, result.Game.SupportStatus);
	}

	private static string WriteBundled(string root, string directoryName, string status)
	{
		var directory = Path.Combine(root, directoryName);
		Directory.CreateDirectory(directory);
		var path = Path.Combine(directory, "games.json");
		var game = CreateGame("Bundled.Package", "内置游戏", "Bundled Game") with
		{
			SupportStatus = status,
			ConfigSource = GameConfigurationSources.Bundled
		};
		File.WriteAllText(path, Configuration(game));
		return path;
	}

	private static GameInfo CreateGame(string package, string chinese, string english) => new(
		english,
		package,
		GameSaveHandlerIds.OneFilePerContainer,
		new HandlerArgs(".sav", null),
		Names: new Dictionary<string, string>
		{
			[GameDisplayNameResolver.ChineseNameKey] = chinese,
			[GameDisplayNameResolver.EnglishNameKey] = english
		},
		SupportStatus: GameSupportStatuses.Verified,
		Category: GameCategories.Standard,
		ConfigSource: GameConfigurationSources.LocalVerified);

	private static string Configuration(params GameInfo[] games)
	{
		var entries = new JArray(games.Select(game => new JObject
		{
			["name"] = game.Names![GameDisplayNameResolver.EnglishNameKey],
			["names"] = new JObject
			{
				[GameDisplayNameResolver.ChineseNameKey] = game.Names[GameDisplayNameResolver.ChineseNameKey],
				[GameDisplayNameResolver.EnglishNameKey] = game.Names[GameDisplayNameResolver.EnglishNameKey]
			},
			["support_status"] = game.SupportStatus,
			["category"] = game.Category,
			["config_source"] = game.ConfigSource,
			["package"] = game.Package,
			["handler"] = game.Handler,
			["source"] = game.Source,
			["handler_args"] = new JObject { ["suffix"] = game.HandlerArgs?.Suffix }
		}));
		return new JObject
		{
			["schema_version"] = 2,
			["games"] = entries
		}.ToString(Formatting.Indented);
	}

	private sealed class TempDirectory : IDisposable
	{
		public TempDirectory()
		{
			Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xgp-catalog-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Path);
		}

		public string Path { get; }

		public void Dispose() => Directory.Delete(Path, recursive: true);
	}
}
