using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Tests;

public sealed class GamePresenceTests
{
	[Fact]
	public void ActiveGamingPackages_RequireCurrentPackageAndGamingRegistration()
	{
		var packages = new[]
		{
			new InstalledPackageDescriptor("Beast_1.0_x64__pub", "Beast_pub", "Beast"),
			new InstalledPackageDescriptor("WoLong_1.0_x64__pub", "WoLong_pub", "Wo Long"),
			new InstalledPackageDescriptor("HollowKnight_1.0_x64__pub", "HollowKnight_pub", "Hollow Knight"),
			new InstalledPackageDescriptor("Utility_1.0_x64__pub", "Utility_pub", "Utility")
		};
		var gamingRegistrations = new[]
		{
			"Beast_1.0_x64__pub",
			"WoLong_1.0_x64__pub",
			"HollowKnight_1.0_x64__pub",
			"RemovedGame_1.0_x64__pub"
		};

		var result = GamePresenceDiscovery.SelectActiveGamingPackages(packages, gamingRegistrations);

		Assert.Equal(
			new[] { "Beast_pub", "HollowKnight_pub", "WoLong_pub" },
			result.Select(x => x.FamilyName).OrderBy(x => x).ToArray());
	}

	[Fact]
	public void Merge_IncludesInstalledGamesWithoutSavesAndMarksMissingConfiguration()
	{
		var beast = new GameInfo("Beast", "Beast_pub", "1c1f", null);
		var woLong = new GameInfo("Wo Long", "WoLong_pub", "1cnf-folder", null);
		var installed = new[]
		{
			new InstalledGamePackage("Beast_pub", "Beast"),
			new InstalledGamePackage("WoLong_pub", "Wo Long"),
			new InstalledGamePackage("HollowKnight_pub", "Hollow Knight")
		};

		var result = GamePresenceDiscovery.Merge(
			new[] { beast, woLong },
			new[] { beast },
			installed);

		Assert.Equal(3, result.Count);
		var beastResult = result.Single(x => x.Game.Package == "Beast_pub");
		Assert.True(beastResult.IsInstalled);
		Assert.True(beastResult.HasLocalSave);
		var woLongResult = result.Single(x => x.Game.Package == "WoLong_pub");
		Assert.True(woLongResult.IsInstalled);
		Assert.False(woLongResult.HasLocalSave);
		var hollowKnight = result.Single(x => x.Game.Package == "HollowKnight_pub");
		Assert.IsType<UnregisteredGameInfo>(hollowKnight.Game);
		Assert.Equal("Hollow Knight", hollowKnight.Game.Name);
		Assert.False(hollowKnight.HasLocalSave);
	}

	[Fact]
	public void Merge_PreservesSaveFromUninstalledGame()
	{
		var save = new UnregisteredGameInfo("Old save", "OldSave_pub");

		var result = GamePresenceDiscovery.Merge(
			Array.Empty<GameInfo>(),
			new[] { save },
			Array.Empty<InstalledGamePackage>());

		var item = Assert.Single(result);
		Assert.False(item.IsInstalled);
		Assert.True(item.HasLocalSave);
	}

	[Theory]
	[InlineData(LocalSaveState.Missing)]
	[InlineData(LocalSaveState.Invalid)]
	[InlineData(LocalSaveState.Unreadable)]
	public void Merge_DoesNotLetCompatibilityWgsOverridePgsSave(LocalSaveState state)
	{
		var pgs = new GameInfo(
			"PGS Game",
			"PGS.Package",
			"pgs-files",
			null,
			"pgs",
			new SourceArgs("ABC"));

		var result = GamePresenceDiscovery.Merge(
			new[] { pgs },
			new[] { pgs },
			new[] { new InstalledGamePackage("PGS.Package", "PGS Game") },
			new[] { new LocalSaveInspection("PGS.Package", state) });

		Assert.True(Assert.Single(result).HasLocalSave);
	}
}
