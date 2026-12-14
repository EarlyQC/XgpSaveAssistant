using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using XgpSaveAssistant.Core.Common;

namespace XgpSaveAssistant.App;

internal sealed record AppUpdateInfo(
	Version Version,
	string VersionText,
	string DownloadUrl,
	string? ReleaseUrl,
	string? Sha256,
	string? Notes,
	string? FallbackUrl = null)
{
	public static bool ValidHash(string? value) =>
		value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

internal sealed class UpdateCatalog
{
	private const string GitHub = "https://github.com/EarlyQC/XgpSaveAssistant";
	private const string GitHubApi = "https://api.github.com/repos/EarlyQC/XgpSaveAssistant/releases/latest";
	private readonly HttpClient _http;
	private readonly string? _giteeRepository;

	public UpdateCatalog(HttpClient http, string? giteeRepository)
	{
		_http = http;
		if (!string.IsNullOrWhiteSpace(giteeRepository) &&
			Regex.IsMatch(giteeRepository, @"\A[a-zA-Z0-9_-]+/[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z"))
			_giteeRepository = giteeRepository;
	}

	public async Task<AppUpdateInfo?> CheckLatestAsync(Version current, CancellationToken token)
	{
		var checks = new List<Task<(AppUpdateInfo? Release, Exception? Error)>>();
		if (_giteeRepository != null)
			checks.Add(CheckSourceAsync($"https://gitee.com/api/v5/repos/{_giteeRepository}/releases/latest", token));
		checks.Add(CheckSourceAsync(GitHubApi, token));
		var results = await Task.WhenAll(checks);
		token.ThrowIfCancellationRequested();

		// A mirror can be one release behind, especially while the assets are being uploaded.
		var releases = results.Select(r => r.Release).OfType<AppUpdateInfo>()
			.Where(r => ReleaseVersionPolicy.IsUpgrade(current, r.Version))
			.OrderByDescending(r => r.Version).ToList();
		if (releases.Count == 0)
		{
			if (results.All(r => r.Error != null))
				throw new HttpRequestException("无法获取更新信息。请检查网络后重试。", results[0].Error);
			return null;
		}

		var latest = releases[0];
		var ready = releases.Where(r => r.Version == latest.Version && r.DownloadUrl.Length > 0).ToList();
		if (ready.Count == 0) return latest;
		if (ready.Any(r => !string.Equals(r.Sha256, ready[0].Sha256, StringComparison.OrdinalIgnoreCase)))
			throw new InvalidDataException("两个更新源的安装包校验值不一致。未下载更新，请稍后重试。");

		var primary = ready[0];
		if (_giteeRepository == null) return primary;
		// Even when one metadata endpoint is down we know the exact, versioned counterpart.
		var alternate = primary.DownloadUrl.StartsWith(GitHub + "/", StringComparison.Ordinal)
			? $"https://gitee.com/{_giteeRepository}" : GitHub;
		return primary with { FallbackUrl = alternate + DownloadPath(primary.VersionText) };
	}

	private async Task<(AppUpdateInfo? Release, Exception? Error)> CheckSourceAsync(string endpoint, CancellationToken token)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		try
		{
			using var response = await _http.GetAsync(endpoint, timeout.Token);
			if (endpoint == GitHubApi && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
				return (await ReadGitHubPageAsync(timeout.Token), null);

			response.EnsureSuccessStatusCode();
			using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
			var root = json.RootElement;
			if (Flag(root, "draft") || Flag(root, "prerelease")) return (null, null);
			var version = ParseVersion(Field(root, "tag_name"));
			var name = Installer(version.ToString());
			var notes = Field(root, "body");
			var repo = endpoint == GitHubApi ? GitHub : $"https://gitee.com/{_giteeRepository}";
			if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
			{
				foreach (var asset in assets.EnumerateArray())
				{
					if (Field(asset, "name") != name) continue;
					var digest = Field(asset, "digest");
					if (digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true)
						digest = digest[7..];
					return (FromRelease(repo, version, notes, true, digest), null);
				}
			}
			return (FromRelease(repo, version, notes, false, null), null);
		}
		catch (Exception ex) when (!token.IsCancellationRequested && ex is
			HttpRequestException or IOException or InvalidDataException or JsonException or InvalidOperationException or OperationCanceledException)
		{
			return (null, ex);
		}
	}

	private async Task<AppUpdateInfo> ReadGitHubPageAsync(CancellationToken token)
	{
		using var page = await _http.GetAsync($"{GitHub}/releases/latest", token);
		page.EnsureSuccessStatusCode();
		var version = ParseVersion(page.RequestMessage?.RequestUri?.Segments.LastOrDefault()?.Trim('/'));
		var notes = ReleaseNotes.FromGitHubPage(await page.Content.ReadAsStringAsync(token));
		var assets = await _http.GetStringAsync($"{GitHub}/releases/expanded_assets/v{version}", token);
		var available = assets.Contains("/EarlyQC/XgpSaveAssistant" + DownloadPath(version.ToString()) + "\"", StringComparison.Ordinal);
		return FromRelease(GitHub, version, notes, available, null);
	}

	private static AppUpdateInfo FromRelease(string repo, Version version, string? notes, bool available, string? digest)
	{
		var text = version.ToString();
		var file = Regex.Escape(Installer(text));
		var checksum = Regex.Match(notes ?? "", $@"(?im)^[ \t]*([a-f0-9]{{64}})[ \t]+\*?{file}[ \t]*\r?$");
		if (checksum.Success)
		{
			var hash = checksum.Groups[1].Value;
			if (digest != null && !hash.Equals(digest, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("发布说明和附件的校验值不一致。");
			digest = hash;
		}
		if (available && !AppUpdateInfo.ValidHash(digest))
			throw new InvalidDataException("安装包缺少有效的 SHA-256 校验值。");
		return new AppUpdateInfo(version, text, available ? repo + DownloadPath(text) : "",
			$"{repo}/releases/tag/v{text}", digest?.ToUpperInvariant(), notes);
	}

	public async Task<AppUpdateInfo> ReadFeedAsync(string source, CancellationToken token)
	{
		var remote = Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
		if (remote && uri!.Scheme != Uri.UriSchemeHttps)
			throw new InvalidDataException("远程更新源必须使用 HTTPS。");
		var json = remote ? await _http.GetStringAsync(uri, token) : await File.ReadAllTextAsync(Path.GetFullPath(source), token);
		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;
		var version = ParseVersion(Field(root, "version"));
		var hash = Field(root, "sha256");
		if (!AppUpdateInfo.ValidHash(hash)) throw new InvalidDataException("更新源缺少有效的 SHA-256 校验值。");
		var url = Field(root, "downloadUrl");
		if (!Uri.TryCreate(url, UriKind.Absolute, out var asset) ||
			(asset.Scheme != Uri.UriSchemeHttps && (remote || !asset.IsFile || asset.IsUnc)))
			throw new InvalidDataException("更新源的下载地址无效。");
		return new AppUpdateInfo(version, version.ToString(), asset.AbsoluteUri, Field(root, "releaseUrl"),
			hash!.ToUpperInvariant(), Field(root, "notes"));
	}

	private static string Installer(string version) => $"XgpSaveAssistant-{version}-Setup.exe";
	private static string DownloadPath(string version) => $"/releases/download/v{version}/{Installer(version)}";

	private static Version ParseVersion(string? value) =>
		Version.TryParse(value?.Trim().TrimStart('v'), out var version) && version.Build >= 0 && version.Revision < 0
			? version : throw new InvalidDataException("无法识别更新版本。");

	private static string? Field(JsonElement element, string key) =>
		element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private static bool Flag(JsonElement element, string key) =>
		element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
}
