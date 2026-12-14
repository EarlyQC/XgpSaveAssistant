using XgpSaveAssistant.App;
using Xunit;

namespace XgpSaveAssistant.Tests;

public sealed class ReleaseNotesTests
{
	[Fact]
	public void ReleaseApiAndWebFallbackShowTheSameChanges()
	{
		const string markdown = "## 修复游戏库扫描失败\r\n- **修复** `WGS` & [PGS](https://example.org)\n" +
			"## 安装或升级\n请下载安装包\n## SHA-256\n012345";
		const string html = "<nav>Other releases</nav><div data-test-selector=\"body-content\" class=\"markdown-body\">" +
			"<h2>修复游戏库扫描失败</h2><ul><li><strong>修复</strong> <code>WGS</code> &amp; " +
			"<a href=\"https://example.org\">PGS</a></li></ul><h2>安装或升级</h2><p>请下载安装包</p></div>";
		var expected = "修复游戏库扫描失败" + Environment.NewLine + "• 修复 WGS & PGS";
		Assert.Equal(expected, ReleaseNotes.ForDisplay(markdown));
		Assert.Equal(expected, ReleaseNotes.ForDisplay(ReleaseNotes.FromGitHubPage(html)));
	}

	[Theory]
	[InlineData(null)]
	[InlineData(" \r\n ")]
	[InlineData("## SHA-256\nabcdef")]
	public void MissingNotesDoNotInventChanges(string? notes) =>
		Assert.Null(ReleaseNotes.ForDisplay(notes));

	[Fact]
	public void UnrelatedOrPartialHtmlIsNotShownAsReleaseNotes()
	{
		Assert.Null(ReleaseNotes.FromGitHubPage("<div>Sign in</div>"));
		Assert.Null(ReleaseNotes.FromGitHubPage("<div data-test-selector=\"body-content\">partial"));
		Assert.Equal("New feature", ReleaseNotes.FromGitHubPage(
			"<div data-test-selector=\"body-content\">New feature</div><footer>more</footer>"));
	}

	[Fact]
	public void PlainTextAndLongListsRemainReadable()
	{
		var notes = string.Join("\n", Enumerable.Range(1, 80).Select(i => $"* Change {i}"));
		Assert.EndsWith("• Change 80", ReleaseNotes.ForDisplay(notes));
		Assert.Equal("Fixes to installation", ReleaseNotes.ForDisplay("Fixes to installation\n## Checksums\nabc"));
	}
}
