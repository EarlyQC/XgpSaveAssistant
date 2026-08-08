using XgpSaveAssistant.Core.Extensions;

namespace XgpSaveAssistant.Tests;

public sealed class PortableLayoutTests
{
	[Fact]
	public void ResolveApplicationRoot_UsesExistingConfiguredRoot()
	{
		var configuredRoot = Path.Combine(Path.GetTempPath(), $"xgp-portable-{Guid.NewGuid():N}");
		Directory.CreateDirectory(configuredRoot);
		try
		{
			var result = PortableLayout.ResolveApplicationRoot(configuredRoot, AppContext.BaseDirectory);

			Assert.Equal(Path.GetFullPath(configuredRoot), result);
		}
		finally
		{
			Directory.Delete(configuredRoot, recursive: true);
		}
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("missing-portable-root")]
	[InlineData("invalid\0portable-root")]
	public void ResolveApplicationRoot_FallsBackForMissingOrInvalidConfiguration(string? configuredRoot)
	{
		var fallbackRoot = AppContext.BaseDirectory;

		var result = PortableLayout.ResolveApplicationRoot(configuredRoot, fallbackRoot);

		Assert.Equal(Path.GetFullPath(fallbackRoot), result);
	}
}
