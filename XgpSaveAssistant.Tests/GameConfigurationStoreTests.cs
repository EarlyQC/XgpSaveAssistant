using System.Text;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public sealed class GameConfigurationStoreTests
{
	[Fact]
	public void PromoteVerified_AddsCandidateAndPreservesBackup()
	{
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "games.json");
		var original = CreateConfiguration();
		File.WriteAllText(path, original);
		var candidate = new UnregisteredGameInfo(
			"Hollow Knight", "TeamCherry.Test_123", GameSaveHandlerIds.OneFilePerContainer,
			new HandlerArgs(".sav", null)) with
		{
			Names = new Dictionary<string, string>
			{
				[GameDisplayNameResolver.ChineseNameKey] = "空洞骑士",
				[GameDisplayNameResolver.EnglishNameKey] = "Hollow Knight"
			}
		};

		var result = GameConfigurationStore.PromoteVerified(path, candidate);

		Assert.True(result.Added);
		Assert.Equal(original, File.ReadAllText(path + ".bak"));
		var games = GameList.ParseGameList(File.ReadAllText(path));
		var configured = Assert.Single(games, game => GameList.PackageEquals(game.Package, candidate.Package));
		Assert.Equal(GameSupportStatuses.Verified, configured.SupportStatus);
		Assert.Equal(GameConfigurationSources.LocalVerified, configured.ConfigSource);
		Assert.Equal(GameSaveHandlerIds.OneFilePerContainer, configured.Handler);
		Assert.Equal(".sav", configured.HandlerArgs?.Suffix);
		Assert.Equal("空洞骑士", configured.Names![GameDisplayNameResolver.ChineseNameKey]);
		Assert.Equal("Hollow Knight", configured.Names[GameDisplayNameResolver.EnglishNameKey]);
	}

	[Fact]
	public void DetectedCandidate_PersistsConcreteHandlerAndArguments()
	{
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "games.json");
		File.WriteAllText(path, CreateConfiguration());
		var payload = Path.Combine(temp.Path, "payload");
		File.WriteAllBytes(payload, Encoding.ASCII.GetBytes("GVAS"));
		var candidate = new UnregisteredGameInfo("Candidate", "Candidate.Package");
		var context = new GameSaveContext(
			candidate,
			new UserContainerFolder("USER", temp.Path),
			candidate.Package,
			new[]
			{
				new ContainerMetaFile(
					"GameSave0000",
					1,
					new List<ContainerEntry> { new("Data", payload) })
			});

		var assessment = SaveStructureAnalyzer.Inspect(context);
		var detected = assessment.ApplyDetectedConfiguration(candidate) with
		{
			Names = new Dictionary<string, string>
			{
				[GameDisplayNameResolver.ChineseNameKey] = "候选游戏",
				[GameDisplayNameResolver.EnglishNameKey] = "Candidate"
			}
		};
		GameConfigurationStore.PromoteVerified(path, detected);

		var configured = Assert.Single(GameList.ParseGameList(File.ReadAllText(path)));
		Assert.Equal(GameSaveHandlerIds.OneFilePerContainer, configured.Handler);
		Assert.Equal(".sav", configured.HandlerArgs?.Suffix);
		Assert.NotEqual(GameSaveHandlerIds.Auto, configured.Handler);
	}

	[Fact]
	public void PromoteVerified_RejectsCandidateWithoutConfirmedLocalizedNames()
	{
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "games.json");
		var original = CreateConfiguration();
		File.WriteAllText(path, original);
		var candidate = new UnregisteredGameInfo(
			"Unknown", "Unknown.Package", GameSaveHandlerIds.OneFilePerContainer, null);

		var error = Assert.Throws<InvalidDataException>(() =>
			GameConfigurationStore.PromoteVerified(path, candidate));

		Assert.Contains("zh-CN", error.Message);
		Assert.Equal(original, File.ReadAllText(path));
		Assert.False(File.Exists(path + ".bak"));
	}

	[Fact]
	public void PromoteVerified_UpdatesExistingEntryWithoutDuplicatingIt()
	{
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "games.json");
		File.WriteAllText(path, CreateConfiguration(includeExisting: true));
		var game = new GameInfo(
			"Configured", "Configured.Package", GameSaveHandlerIds.OneFilePerContainer,
			new HandlerArgs(".sav", null),
			Names: new Dictionary<string, string>
			{
				[GameDisplayNameResolver.ChineseNameKey] = "已配置",
				[GameDisplayNameResolver.EnglishNameKey] = "Configured"
			});

		var result = GameConfigurationStore.PromoteVerified(path, game);

		Assert.False(result.Added);
		var matches = GameList.ParseGameList(File.ReadAllText(path))
			.Where(candidate => GameList.PackageEquals(candidate.Package, game.Package))
			.ToList();
		var configured = Assert.Single(matches);
		Assert.Equal(GameSupportStatuses.Verified, configured.SupportStatus);
		Assert.Equal("bundled", configured.ConfigSource);
		Assert.Equal(GameSaveHandlerIds.OneFilePerContainer, configured.Handler);
		Assert.Equal(".sav", configured.HandlerArgs?.Suffix);
		Assert.Equal("已配置", configured.Names![GameDisplayNameResolver.ChineseNameKey]);
	}

	private static string CreateConfiguration(bool includeExisting = false)
	{
		var existing = includeExisting
			? "{\"name\":\"Configured\",\"names\":{\"zh-CN\":\"Configured\",\"en-US\":\"Configured\"}," +
			  "\"support_status\":\"untested\",\"category\":\"standard\",\"config_source\":\"bundled\"," +
			  "\"package\":\"Configured.Package\",\"handler\":\"entry-name\"}"
			: string.Empty;
		return "{\"schema_version\":2,\"games\":[" + existing + "]}";
	}

	private sealed class TempDirectory : IDisposable
	{
		public TempDirectory()
		{
			Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xgp-config-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Path);
		}

		public string Path { get; }

		public void Dispose() => Directory.Delete(Path, recursive: true);
	}
}
