using System.Globalization;
using System.Text.RegularExpressions;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public sealed class GameConfigurationTests
{
	[Fact]
	public void BundledSchemaV2_HasChineseDisplayNamesForEveryGame()
	{
		var games = GameList.ReadGameList(CultureInfo.GetCultureInfo("zh-CN"));

		Assert.Equal(80, games.Count);
		foreach (var game in games)
		{
			Assert.True(
				game.Names!.TryGetValue(GameDisplayNameResolver.ChineseNameKey, out var chineseName),
				$"{game.Name} is missing zh-CN.");
			Assert.Matches(new Regex(@"[\u3400-\u4DBF\u4E00-\u9FFF]"), chineseName!);
		}

		var gamesByEnglishName = games.ToDictionary(
			game => game.Names![GameDisplayNameResolver.EnglishNameKey],
			StringComparer.Ordinal);
		Assert.Equal("如龙 0", gamesByEnglishName["Yakuza 0"].Names![GameDisplayNameResolver.ChineseNameKey]);
		Assert.Equal("宿命残响", gamesByEnglishName["Chained Echoes"].Names![GameDisplayNameResolver.ChineseNameKey]);
		Assert.Equal("小小梦魇3", gamesByEnglishName["Little Nightmares III"].Names![GameDisplayNameResolver.ChineseNameKey]);
	}

	[Fact]
	public void SchemaV1_DefaultsFieldsAndMigratesLegacyGenericHandler()
	{
		var game = Assert.Single(GameList.ParseGameList(
			"{\"games\":[{\"name\":\"Legacy\",\"package\":\"Legacy.Package\",\"handler\":\"generic\"}]}",
			CultureInfo.GetCultureInfo("en-US")));

		Assert.Equal("wgs", game.Source);
		Assert.Equal(GameSupportStatuses.Untested, game.SupportStatus);
		Assert.Equal(GameSaveHandlerIds.EntryName, game.Handler);
	}

	[Fact]
	public void SchemaV2_ResolvesOnlyConfiguredChineseAndEnglishNames()
	{
		const string json = @"{
		  ""schema_version"": 2,
		  ""games"": [{
		    ""name"": ""Fallback"",
		    ""names"": { ""zh-CN"": ""中文名称"", ""en-US"": ""English Name"" },
		    ""support_status"": ""untested"",
		    ""category"": ""standard"",
		    ""config_source"": ""bundled"",
		    ""package"": ""Test.Package"",
		    ""handler"": ""entry-name""
		  }]
		}";

		var chinese = Assert.Single(GameList.ParseGameList(json, CultureInfo.GetCultureInfo("zh-CN")));
		var english = Assert.Single(GameList.ParseGameList(json, CultureInfo.GetCultureInfo("en-US")));

		Assert.Equal("中文名称", chinese.Name);
		Assert.Equal("English Name", english.Name);
	}

	[Fact]
	public void SchemaV2_RejectsAdditionalLocales()
	{
		const string json = @"{
		  ""schema_version"": 2,
		  ""games"": [{
		    ""name"": ""Test"",
		    ""names"": { ""zh-CN"": ""测试"", ""en-US"": ""Test"", ""ja-JP"": ""テスト"" },
		    ""support_status"": ""untested"",
		    ""category"": ""standard"",
		    ""config_source"": ""bundled"",
		    ""package"": ""Test.Package"",
		    ""handler"": ""entry-name""
		  }]
		}";

		var error = Assert.Throws<InvalidDataException>(() => GameList.ParseGameList(json));

		Assert.Contains("unsupported locale", error.Message);
	}

	[Fact]
	public void SchemaV2_RejectsUnknownHandler()
	{
		const string json = @"{
		  ""schema_version"": 2,
		  ""games"": [{
		    ""name"": ""Test"",
		    ""names"": { ""zh-CN"": ""测试"", ""en-US"": ""Test"" },
		    ""support_status"": ""untested"",
		    ""category"": ""custom"",
		    ""config_source"": ""bundled"",
		    ""package"": ""Test.Package"",
		    ""handler"": ""missing-handler""
		  }]
		}";

		var error = Assert.Throws<InvalidDataException>(() => GameList.ParseGameList(json));

		Assert.Contains("not registered", error.Message);
	}

	[Fact]
	public void SchemaV2_RejectsUnsupportedSchemaVersion()
	{
		var error = Assert.Throws<InvalidDataException>(() => GameList.ParseGameList(
			"{\"schema_version\":3,\"games\":[]}"));

		Assert.Contains("Unsupported games.json schema version", error.Message);
	}

	[Fact]
	public void SchemaV2_RejectsDuplicateGameIdentity()
	{
		const string entry = "{\"name\":\"Test\",\"names\":{\"zh-CN\":\"测试\",\"en-US\":\"Test\"}," +
			"\"support_status\":\"untested\",\"category\":\"standard\",\"config_source\":\"bundled\"," +
			"\"package\":\"Test.Package\",\"handler\":\"entry-name\"}";
		var json = "{\"schema_version\":2,\"games\":[" + entry + "," + entry + "]}";

		var error = Assert.Throws<InvalidDataException>(() => GameList.ParseGameList(json));

		Assert.Contains("duplicates game identity", error.Message);
	}

	[Fact]
	public void HandlerRegistry_RejectsInvalidProgrammaticSupportStatus()
	{
		var game = new GameInfo(
			"Invalid",
			"Invalid.Package",
			GameSaveHandlerIds.EntryName,
			null,
			SupportStatus: "ready");

		var error = Assert.Throws<InvalidDataException>(() => GameSaveHandlerRegistry.Resolve(game));

		Assert.Contains("invalid support status", error.Message);
	}

	[Fact]
	public void SchemaV2_RejectsUnknownCategory()
	{
		const string json = "{\"schema_version\":2,\"games\":[{" +
			"\"name\":\"Test\",\"names\":{\"zh-CN\":\"测试\",\"en-US\":\"Test\"}," +
			"\"support_status\":\"untested\",\"category\":\"misc\",\"config_source\":\"bundled\"," +
			"\"package\":\"Test.Package\",\"handler\":\"entry-name\"}]}";

		var error = Assert.Throws<InvalidDataException>(() => GameList.ParseGameList(json));

		Assert.Contains("category 'misc' is invalid", error.Message);
	}

	[Fact]
	public void ProgrammaticCandidateWithConcreteHandler_IsExportOnly()
	{
		var game = new GameInfo(
			"Candidate",
			"Candidate.Package",
			GameSaveHandlerIds.EntryName,
			null,
			SupportStatus: GameSupportStatuses.Candidate);
		var context = CreateContext(game);

		var operations = GameSaveHandlerRegistry.Resolve(game).GetOperations(context);

		var operation = Assert.Single(operations);
		Assert.Equal(OperationKind.Export, operation.Definition.Kind);
	}

	[Fact]
	public void UnsupportedHandler_ExposesNoOperations()
	{
		var game = new GameInfo(
			"Unsupported",
			"Unsupported.Package",
			GameSaveHandlerIds.EntryName,
			null,
			SupportStatus: GameSupportStatuses.Unsupported);

		Assert.Empty(GameSaveHandlerRegistry.Resolve(game).GetOperations(CreateContext(game)));
	}

	[Fact]
	public void UnregisteredGame_IsCandidateByDefault()
	{
		var game = new UnregisteredGameInfo("Local", "Local.Package");

		Assert.Equal(GameSupportStatuses.Candidate, game.SupportStatus);
		Assert.Equal(GameSaveHandlerIds.Auto, game.Handler);
	}

	[Fact]
	public void PersistedAutoHandler_IsRejected()
	{
		var game = new GameInfo(
			"Invalid auto",
			"Invalid.Auto.Package",
			GameSaveHandlerIds.Auto,
			null,
			SupportStatus: GameSupportStatuses.Verified,
			Category: GameCategories.Standard,
			ConfigSource: GameConfigurationSources.LocalVerified);

		var error = Assert.Throws<InvalidDataException>(() => GameSaveHandlerRegistry.Resolve(game));
		Assert.Contains("unknown save handler", error.Message);
	}

	private static GameSaveContext CreateContext(GameInfo game) => new(
		game,
		new UserContainerFolder("TEST", Path.GetTempPath()),
		game.Package,
		Array.Empty<ContainerMetaFile>());
}
