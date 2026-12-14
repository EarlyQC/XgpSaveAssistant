using System.Net;
using System.Text.Json;
using XgpSaveAssistant.App;
using Xunit;

namespace XgpSaveAssistant.Tests;

internal sealed class UpdateHandler : HttpMessageHandler
{
	private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

	public UpdateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => _send = send;

	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
		_send(request, token);
}

public sealed class UpdateCatalogTests
{
	private static readonly Version Current = new("0.2.3");
	private static readonly string Hash = new('a', 64);

	private static HttpResponseMessage Release(string version, bool gitee, string? hash, bool installer = true)
	{
		var name = $"XgpSaveAssistant-{version}-Setup.exe";
		return new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent(JsonSerializer.Serialize(new
			{
				tag_name = "v" + version,
				body = gitee && hash != null ? $"Notes\n## SHA-256\n```text\n{hash}  {name}\n```" : "Notes",
				assets = new[] { new {
					name = installer ? name : "Source.zip",
					digest = gitee || hash == null ? null : "sha256:" + hash,
					browser_download_url = "https://unrelated.invalid/other.exe"
				} }
			}))
		};
	}

	private static HttpClient Client(Func<bool, HttpResponseMessage> respond) =>
		new(new UpdateHandler((req, _) => Task.FromResult(respond(req.RequestUri!.Host == "gitee.com"))));

	[Theory]
	[InlineData("0.2.4", "0.2.4", "gitee.com")]
	[InlineData("0.2.4", "0.2.5", "github.com")]
	[InlineData("0.2.5", "0.2.4", "gitee.com")]
	[InlineData("1.0.2", "0.2.5", "github.com")]
	public async Task LatestEligibleVersionWinsAndBothLinksArePinned(string domestic, string github, string preferred)
	{
		using var http = Client(g => Release(g ? domestic : github, g, Hash));
		var release = await new UpdateCatalog(http, "qc/demo").CheckLatestAsync(Current, default);
		Assert.NotNull(release);
		Assert.Equal(preferred, new Uri(release!.DownloadUrl).Host);
		Assert.NotEqual(preferred, new Uri(release.FallbackUrl!).Host);
		var version = preferred == "gitee.com" ? domestic : github;
		var suffix = $"/releases/download/v{version}/XgpSaveAssistant-{version}-Setup.exe";
		Assert.EndsWith(suffix, release.DownloadUrl);
		Assert.EndsWith(suffix, release.FallbackUrl);
		Assert.Equal(Hash.ToUpperInvariant(), release.Sha256);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task EitherMetadataEndpointCanFail(bool broken)
	{
		using var http = Client(g => g != broken ? Release("0.2.4", g, Hash)
			: new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Login</html>") });
		var release = await new UpdateCatalog(http, "qc/demo").CheckLatestAsync(Current, default);
		Assert.Equal(broken ? "github.com" : "gitee.com", new Uri(release!.DownloadUrl).Host);
	}

	[Fact]
	public async Task ConflictingMirrorsBlockInstallation()
	{
		using var http = Client(g => Release("0.2.4", g, g ? Hash : new string('b', 64)));
		await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateCatalog(http, "qc/demo").CheckLatestAsync(Current, default));
	}

	[Fact]
	public async Task MissingHashOnBothSourcesCannotOfferDownload()
	{
		using var http = Client(g => Release("0.2.4", g, null));
		await Assert.ThrowsAsync<HttpRequestException>(() => new UpdateCatalog(http, "qc/demo").CheckLatestAsync(Current, default));
	}

	[Fact]
	public async Task MissingInstallerOnGiteeDoesNotHideGitHubRelease()
	{
		using var http = Client(g => Release("0.2.4", g, Hash, !g));
		var release = await new UpdateCatalog(http, "qc/demo").CheckLatestAsync(Current, default);
		Assert.StartsWith("https://github.com/", release!.DownloadUrl);
	}

	[Fact]
	public async Task UnconfiguredMirrorNeverCallsAnUnverifiedAddress()
	{
		using var http = Client(g =>
		{
			Assert.False(g);
			return Release("0.2.4", false, Hash);
		});
		var release = await new UpdateCatalog(http, "").CheckLatestAsync(Current, default);
		Assert.Null(release!.FallbackUrl);
	}

	[Fact]
	public async Task RateLimitedGitHubRecoversChecksumFromReleasePage()
	{
		using var http = new HttpClient(new UpdateHandler((req, _) =>
		{
			const string asset = "XgpSaveAssistant-0.2.4-Setup.exe";
			if (req.RequestUri!.Host == "api.github.com")
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
			var html = req.RequestUri.AbsolutePath.EndsWith("/latest")
				? $"<div data-test-selector=\"body-content\"><p>Info</p><pre>{Hash}  {asset}\n</pre></div>"
				: $"<a href=\"/EarlyQC/XgpSaveAssistant/releases/download/v0.2.4/{asset}\">";
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
			{
				RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/EarlyQC/XgpSaveAssistant/releases/tag/v0.2.4"),
				Content = new StringContent(html)
			});
		}));
		var release = await new UpdateCatalog(http, null).CheckLatestAsync(Current, default);
		Assert.Equal(Hash.ToUpperInvariant(), release!.Sha256);
	}

	[Theory]
	[InlineData("https://example.invalid/setup.exe", false)]
	[InlineData("file:///C:/setup.exe", true)]
	public async Task RemoteOverrideRequiresHashAndHttpsInstaller(string url, bool hash)
	{
		using var http = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new StringContent(JsonSerializer.Serialize(new { version = "0.2.4", downloadUrl = url, sha256 = hash ? Hash : null }))
		});
		await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateCatalog(http, null).ReadFeedAsync("https://example.invalid/feed", default));
	}
}
