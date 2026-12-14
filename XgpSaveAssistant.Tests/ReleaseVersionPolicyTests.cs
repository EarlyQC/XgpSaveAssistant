using Xunit;
using XgpSaveAssistant.Core.Common;

namespace XgpSaveAssistant.Tests;

public sealed class ReleaseVersionPolicyTests
{
	[Theory]
	[InlineData("0.2.1.0", "0.2.0", false)]
	[InlineData("0.2.1.0", "0.2.1", false)]
	[InlineData("0.2.1", "0.2.1.0", false)]
	[InlineData("0.2.1.0", "1.0.0", false)]
	[InlineData("0.2.1.0", "1.0.1", false)]
	[InlineData("0.2.1.0", "1.0.2", false)]
	[InlineData("0.2.1", "1.0.2.0", false)]
	[InlineData("0.2.1.0", "0.2.2", true)]
	[InlineData("0.2.2.0", "0.2.3", true)]
	[InlineData("0.2.3.0", "0.2.3", false)]
	[InlineData("0.2.3.0", "0.2.2", false)]
	[InlineData("0.2.1.0", "1.0.3", true)]
	[InlineData("0.2.1.0", "2.0.0", true)]
	[InlineData("1.0.1", "1.0.2", true)]
	public void ComparesReleaseAcrossVersionReset(string current, string release, bool expected) =>
		Assert.Equal(expected, ReleaseVersionPolicy.IsUpgrade(Version.Parse(current), Version.Parse(release)));
}
