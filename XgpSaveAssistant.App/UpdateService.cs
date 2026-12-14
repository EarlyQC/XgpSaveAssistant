using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace XgpSaveAssistant.App;

internal sealed record AppUpdateInfo(
	Version Version,
	string VersionText,
	string DownloadUrl,
	string? ReleaseUrl,
	string? Sha256,
	string? Notes);

internal sealed class UpdateService
{
	public const string FeedOverrideEnvironmentVariable = "XGP_SAVE_ASSISTANT_UPDATE_FEED";
	private const string GitHubLatestReleaseUrl =
		"https://api.github.com/repos/EarlyQC/XgpSaveAssistant/releases/latest";
	private static readonly HttpClient Http = CreateHttpClient();

	public static Version CurrentVersion =>
		Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

	public async Task<AppUpdateInfo?> CheckAsync(CancellationToken cancellationToken = default)
	{
		var feedOverride = Environment.GetEnvironmentVariable(FeedOverrideEnvironmentVariable);
		if (!string.IsNullOrWhiteSpace(feedOverride))
			return await ReadFeedAsync(feedOverride.Trim(), cancellationToken);
		var localFeed = Path.Combine(ResolveApplicationRoot(), "App", "update-feed.json");
		if (File.Exists(localFeed))
			return await ReadFeedAsync(localFeed, cancellationToken);

		using var response = await Http.GetAsync(GitHubLatestReleaseUrl, cancellationToken);
		if (response.IsSuccessStatusCode)
		{
			await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
			using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
			return ParseGitHubRelease(document.RootElement);
		}

		if ((int)response.StatusCode == 403 || (int)response.StatusCode == 429)
			return await ReadGitHubReleasePageAsync(cancellationToken);
		response.EnsureSuccessStatusCode();
		return null;
	}

	private static async Task<AppUpdateInfo?> ReadGitHubReleasePageAsync(CancellationToken cancellationToken)
	{
		using var response = await Http.GetAsync(
			"https://github.com/EarlyQC/XgpSaveAssistant/releases/latest",
			HttpCompletionOption.ResponseHeadersRead,
			cancellationToken);
		response.EnsureSuccessStatusCode();
		var finalUri = response.RequestMessage?.RequestUri;
		var tag = finalUri?.Segments.LastOrDefault()?.Trim('/');
		if (string.IsNullOrWhiteSpace(tag)) return null;
		tag = Uri.UnescapeDataString(tag);
		var version = ParseVersion(tag);
		var notes = ReleaseNotes.FromGitHubPage(await response.Content.ReadAsStringAsync(cancellationToken));
		// GitHub renders release assets through a separate endpoint. The normal
		// release page may contain no download links when the API is rate-limited.
		using var assetsResponse = await Http.GetAsync(
			$"https://github.com/EarlyQC/XgpSaveAssistant/releases/expanded_assets/{Uri.EscapeDataString(tag)}",
			HttpCompletionOption.ResponseHeadersRead,
			cancellationToken);
		assetsResponse.EnsureSuccessStatusCode();
		var assetsHtml = await assetsResponse.Content.ReadAsStringAsync(cancellationToken);
		var assetUrl = ExtractSetupAssetUrl(assetsHtml, tag);
		return new AppUpdateInfo(version, version.ToString(3), assetUrl,
			$"https://github.com/EarlyQC/XgpSaveAssistant/releases/tag/{Uri.EscapeDataString(tag)}", null,
			notes);
	}

	private static string ExtractSetupAssetUrl(string html, string tag)
	{
		var marker = "/EarlyQC/XgpSaveAssistant/releases/download/";
		var start = html.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
		while (start >= 0)
		{
			var end = html.IndexOf('"', start);
			if (end > start)
			{
				var encoded = html.Substring(start, end - start)
					.Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase);
				if (IsInstallerAsset(Path.GetFileName(encoded)))
					return "https://github.com" + encoded;
			}
			start = html.IndexOf(marker, start + marker.Length, StringComparison.OrdinalIgnoreCase);
		}
		return string.Empty;
	}

	private static bool IsInstallerAsset(string? name) =>
		!string.IsNullOrWhiteSpace(name) &&
		name.StartsWith("XgpSaveAssistant", StringComparison.OrdinalIgnoreCase) &&
		name.Contains("-Setup", StringComparison.OrdinalIgnoreCase) &&
		name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

	public async Task<string> DownloadAsync(AppUpdateInfo update, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
	{
		var root = ResolveApplicationRoot();
		var updaterPath = Path.Combine(root, "App", "XgpSaveAssistant.Updater.exe");
		if (!File.Exists(updaterPath))
			throw new FileNotFoundException("更新组件不存在，请重新安装完整版本。", updaterPath);

		var updateDirectory = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant", "updates");
		Directory.CreateDirectory(updateDirectory);
		var installerPath = Path.Combine(updateDirectory, $"XgpSaveAssistant-{update.VersionText}-Setup.exe");
		if (File.Exists(installerPath)) File.Delete(installerPath);

		if (update.DownloadUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
		{
			var localPath = new Uri(update.DownloadUrl).LocalPath;
			File.Copy(localPath, installerPath);
			progress?.Report(100);
		}
		else
		{
			using var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			response.EnsureSuccessStatusCode();
			await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
			await using var output = File.Create(installerPath);
			var total = response.Content.Headers.ContentLength;
			var buffer = new byte[64 * 1024];
			long received = 0;
			int read;
			while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
			{
				await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
				received += read;
				if (total is > 0) progress?.Report(received * 100d / total.Value);
			}
			progress?.Report(100);
		}

		if (!string.IsNullOrWhiteSpace(update.Sha256) &&
			!string.Equals(update.Sha256, ComputeSha256(installerPath), StringComparison.OrdinalIgnoreCase))
			throw new InvalidDataException("更新包校验失败，未启动更新。 ");

		return installerPath;
	}

	public void ValidateDownloadedInstaller(AppUpdateInfo update, string installerPath)
	{
		if (!File.Exists(installerPath))
			throw new FileNotFoundException("更新包不存在，请重新下载。", installerPath);
		var fileInfo = new FileInfo(installerPath);
		if (fileInfo.Length < 4096)
			throw new InvalidDataException("更新包不完整，请重新下载。 ");
		using (var stream = File.OpenRead(installerPath))
		{
			if (stream.ReadByte() != 'M' || stream.ReadByte() != 'Z')
				throw new InvalidDataException("更新包不是有效的 Windows 安装程序。 ");
		}
		if (!string.IsNullOrWhiteSpace(update.Sha256) &&
			!string.Equals(update.Sha256, ComputeSha256(installerPath), StringComparison.OrdinalIgnoreCase))
			throw new InvalidDataException("更新包校验失败，请重新下载。 ");
	}

	public void LaunchUpdater(AppUpdateInfo update, string installerPath)
	{
		var root = ResolveApplicationRoot();
		var updaterPath = Path.Combine(root, "App", "XgpSaveAssistant.Updater.exe");
		if (!File.Exists(updaterPath))
			throw new FileNotFoundException("更新组件不存在，请重新安装完整版本。", updaterPath);
		if (!File.Exists(installerPath))
			throw new FileNotFoundException("更新包不存在，请重新下载。", installerPath);

		var launcherPath = Path.Combine(root, "XgpSaveAssistant.exe");
		var arguments = $"--wait-pid {Environment.ProcessId} --installer {Quote(installerPath)} --application {Quote(launcherPath)} --language {AppLanguage.Language}";
		Process.Start(new ProcessStartInfo(updaterPath, arguments)
		{
			UseShellExecute = false,
			WorkingDirectory = root
		});
		Environment.Exit(0);
	}

	private static async Task<AppUpdateInfo?> ReadFeedAsync(string source, CancellationToken cancellationToken)
	{
		string json;
		if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
			json = await Http.GetStringAsync(uri, cancellationToken);
		else
			json = await File.ReadAllTextAsync(Path.GetFullPath(source), cancellationToken);

		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;
		return ParseSimpleFeed(root);
	}

	private static AppUpdateInfo? ParseGitHubRelease(JsonElement root)
	{
		if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
		if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.GetBoolean()) return null;
		var tag = root.GetProperty("tag_name").GetString()?.TrimStart('v')
			?? throw new InvalidDataException("GitHub Release 没有版本号。");
		var version = ParseVersion(tag);
		var asset = root.GetProperty("assets").EnumerateArray()
			.FirstOrDefault(item => IsInstallerAsset(item.GetProperty("name").GetString()));
		if (asset.ValueKind == JsonValueKind.Undefined)
			return new AppUpdateInfo(version, tag, string.Empty, root.GetProperty("html_url").GetString(), null, ReadOptionalString(root, "body"));
		return new AppUpdateInfo(
			version,
			tag,
			asset.GetProperty("browser_download_url").GetString() ?? string.Empty,
			root.GetProperty("html_url").GetString(),
			ReadOptionalString(asset, "digest")?.Replace("sha256:", string.Empty, StringComparison.OrdinalIgnoreCase),
			ReadOptionalString(root, "body"));
	}

	private static AppUpdateInfo? ParseSimpleFeed(JsonElement root)
	{
		var versionText = root.GetProperty("version").GetString() ?? throw new InvalidDataException("更新源没有版本号。");
		return new AppUpdateInfo(
			ParseVersion(versionText), versionText.TrimStart('v'),
			root.GetProperty("downloadUrl").GetString() ?? throw new InvalidDataException("更新源没有下载地址。"),
			ReadOptionalString(root, "releaseUrl"), ReadOptionalString(root, "sha256"), ReadOptionalString(root, "notes"));
	}

	private static Version ParseVersion(string value) =>
		Version.TryParse(value.Trim().TrimStart('v'), out var version)
			? version
			: throw new InvalidDataException($"无法识别更新版本 '{value}'。");

	private static string? ReadOptionalString(JsonElement element, string name) =>
		element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private static string ComputeSha256(string path)
	{
		using var stream = File.OpenRead(path);
		return Convert.ToHexString(SHA256.HashData(stream));
	}

	private static string Quote(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

	private static string ResolveApplicationRoot()
	{
		var configured = Environment.GetEnvironmentVariable("XGP_SAVE_ASSISTANT_PORTABLE_ROOT");
		if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return Path.GetFullPath(configured);
		var appDirectory = new DirectoryInfo(AppContext.BaseDirectory);
		return string.Equals(appDirectory.Name, "App", StringComparison.OrdinalIgnoreCase) && appDirectory.Parent != null
			? appDirectory.Parent.FullName
			: appDirectory.FullName;
	}

	private static HttpClient CreateHttpClient()
	{
		var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
		client.DefaultRequestHeaders.UserAgent.ParseAdd("XgpSaveAssistant/1.0");
		client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
		return client;
	}
}
