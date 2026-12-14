using System.Diagnostics;
using System.Net.Http;
using System.Reflection;

namespace XgpSaveAssistant.App;

internal sealed class UpdateService
{
	public const string FeedOverrideEnvironmentVariable = "XGP_SAVE_ASSISTANT_UPDATE_FEED";
	private static readonly HttpClient Http = CreateHttpClient();
	private readonly UpdateCatalog _catalog = new(Http,
		Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
			.FirstOrDefault(a => a.Key == "GiteeRepository")?.Value);

	public static Version CurrentVersion =>
		Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

	public async Task<AppUpdateInfo?> CheckAsync(CancellationToken cancellationToken = default)
	{
		var feed = Environment.GetEnvironmentVariable(FeedOverrideEnvironmentVariable);
		if (!string.IsNullOrWhiteSpace(feed))
			return await _catalog.ReadFeedAsync(feed.Trim(), cancellationToken);
		var localFeed = Path.Combine(ResolveApplicationRoot(), "App", "update-feed.json");
		return File.Exists(localFeed)
			? await _catalog.ReadFeedAsync(localFeed, cancellationToken)
			: await _catalog.CheckLatestAsync(CurrentVersion, cancellationToken);
	}

	public Task<string> DownloadAsync(AppUpdateInfo update, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
	{
		var updaterPath = Path.Combine(ResolveApplicationRoot(), "App", "XgpSaveAssistant.Updater.exe");
		if (!File.Exists(updaterPath))
			throw new FileNotFoundException("更新组件不存在，请重新安装完整版本。", updaterPath);

		var directory = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant", "updates");
		return new UpdateDownload(Http).RunAsync(update, directory, progress, cancellationToken);
	}

	public void ValidateDownloadedInstaller(AppUpdateInfo update, string installerPath) =>
		UpdateDownload.Validate(update, installerPath);

	public void LaunchUpdater(AppUpdateInfo update, string installerPath, string language)
	{
		var root = ResolveApplicationRoot();
		var updaterPath = Path.Combine(root, "App", "XgpSaveAssistant.Updater.exe");
		if (!File.Exists(updaterPath))
			throw new FileNotFoundException("更新组件不存在，请重新安装完整版本。", updaterPath);
		ValidateDownloadedInstaller(update, installerPath);

		var launcherPath = Path.Combine(root, "XgpSaveAssistant.exe");
		var arguments = $"--wait-pid {Environment.ProcessId} --installer {Quote(installerPath)} --application {Quote(launcherPath)} --language {language} --sha256 {update.Sha256}";
		Process.Start(new ProcessStartInfo(updaterPath, arguments)
		{
			UseShellExecute = false,
			WorkingDirectory = root
		});
		Environment.Exit(0);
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
		var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
		client.DefaultRequestHeaders.UserAgent.ParseAdd($"XgpSaveAssistant/{CurrentVersion.ToString(3)}");
		return client;
	}
}
