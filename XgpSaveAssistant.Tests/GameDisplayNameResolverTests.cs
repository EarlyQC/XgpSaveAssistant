using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public class GameDisplayNameResolverTests
{
	[Fact]
	public void SelectName_UsesLocalizedInstalledName()
	{
		Assert.Equal("极限竞速：地平线 5", GameDisplayNameResolver.SelectName(
			"Microsoft.624F8B84B80_8wekyb3d8bbwe",
			"极限竞速：地平线 5"));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("ms-resource:AppName")]
	[InlineData("@{Package? ms-resource://AppName}")]
	public void SelectName_InvalidResourceNameFallsBackToPackage(string? candidate)
	{
		const string package = "A278AB0D.Asphalt9_h6adky7gbf63m";
		Assert.Equal(package, GameDisplayNameResolver.SelectName(package, candidate));
	}

	[Fact]
	public void ResolveUnregistered_PreservesRegisteredCatalogName()
	{
		var game = new GameInfo("Curated name", "pkg_family", GameSaveHandlerIds.EntryName, null);
		var resolved = GameDisplayNameResolver.ResolveUnregistered(game, _ => "Installed name");

		Assert.Same(game, resolved);
	}

	[Fact]
	public void ResolveUnregistered_ReplacesPackageIdentifierOnly()
	{
		var game = new UnregisteredGameInfo("pkg_family", "pkg_family");
		var resolved = GameDisplayNameResolver.ResolveUnregistered(game, _ => "Localized game");

		Assert.IsType<UnregisteredGameInfo>(resolved);
		Assert.Equal("Localized game", resolved.Name);
	}

	[Fact]
	public void ResolveUnregistered_DoesNotRenamePgsFallback()
	{
		var game = new UnregisteredGameInfo("PGS game 123", "pgs:123", "pgs-files", null, "pgs", new SourceArgs("123"));
		var resolved = GameDisplayNameResolver.ResolveUnregistered(game, _ => "Wrong name");

		Assert.Same(game, resolved);
	}
}
