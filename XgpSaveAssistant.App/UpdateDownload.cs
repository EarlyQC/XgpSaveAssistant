using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace XgpSaveAssistant.App;

internal sealed class UpdateDownload
{
	private const long MaxBytes = 256L * 1024 * 1024;
	private readonly HttpClient _http;
	private readonly TimeSpan _stallTimeout;

	public UpdateDownload(HttpClient http, TimeSpan? stallTimeout = null)
	{
		_http = http;
		_stallTimeout = stallTimeout ?? TimeSpan.FromSeconds(20);
	}

	public async Task<string> RunAsync(AppUpdateInfo update, string directory, IProgress<double>? progress, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		if (!AppUpdateInfo.ValidHash(update.Sha256)) throw new InvalidDataException("更新包缺少有效的 SHA-256 校验值。");
		Directory.CreateDirectory(directory);
		var target = Path.Combine(directory, $"XgpSaveAssistant-{update.Version}-Setup.exe");
		var partial = $"{target}.{update.Sha256}.part";
		using var guard = new FileStream(target + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
			FileShare.None, 1, FileOptions.DeleteOnClose);

		if (File.Exists(target))
		{
			try
			{
				Validate(update, target);
				progress?.Report(100);
				return target;
			}
			catch (InvalidDataException) { File.Delete(target); }
		}

		var primary = new Uri(update.DownloadUrl);
		if (primary.IsFile && !primary.IsUnc)
		{
			File.Copy(primary.LocalPath, partial, true);
			try { Validate(update, partial); }
			catch (InvalidDataException) { File.Delete(partial); throw; }
		}
		else
		{
			var alternate = update.FallbackUrl == null ? null : new Uri(update.FallbackUrl);
			await DownloadWithRetryAsync(update, primary, alternate, partial, progress, token).ConfigureAwait(false);
		}

		token.ThrowIfCancellationRequested();
		File.Move(partial, target);
		progress?.Report(100);
		return target;
	}

	private async Task DownloadWithRetryAsync(AppUpdateInfo update, Uri primary, Uri? alternate, string partial,
		IProgress<double>? progress, CancellationToken token)
	{
		var attempts = alternate == null ? 3 : 4;
		for (var attempt = 0; attempt < attempts; attempt++)
		{
			token.ThrowIfCancellationRequested();
			var source = attempt % 2 == 1 && alternate != null ? alternate : primary;
			if (source.Scheme != Uri.UriSchemeHttps)
				throw new InvalidDataException("更新下载地址必须使用 HTTPS。");
			try
			{
				await DownloadOnceAsync(source, partial, progress, token).ConfigureAwait(false);
				token.ThrowIfCancellationRequested();
				Validate(update, partial);
				return;
			}
			catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException)
			{
				token.ThrowIfCancellationRequested();
				// Retain interrupted bytes, never a malformed response or a failed checksum.
				if (ex is InvalidDataException) File.Delete(partial);
				if (attempt == attempts - 1)
				{
					if (ex is InvalidDataException) throw;
					throw new HttpRequestException("下载更新中断。请检查网络后在“更多”中重试。", ex);
				}
				if (attempt > 0 || alternate == null)
					await Task.Delay(300 * (attempt + 1), token).ConfigureAwait(false);
			}
		}
	}

	private async Task DownloadOnceAsync(Uri source, string partial, IProgress<double>? progress, CancellationToken token)
	{
		var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
		using var request = new HttpRequestMessage(HttpMethod.Get, source);
		if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(_stallTimeout);
		using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
		if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
		{
			if (offset > 0 && response.Content.Headers.ContentRange?.Length == offset) return;
			throw new InvalidDataException("服务器无法继续传输更新包。");
		}
		response.EnsureSuccessStatusCode();

		var length = response.Content.Headers.ContentLength;
		long? total;
		if (response.StatusCode == HttpStatusCode.PartialContent)
		{
			var range = response.Content.Headers.ContentRange;
			if (range == null || !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
				range.From != offset || range.Length == null || range.To != range.Length - 1 ||
				(length.HasValue && length != range.Length - offset))
				throw new InvalidDataException("更新包的续传位置不正确。");
			total = range.Length;
		}
		else if (response.StatusCode == HttpStatusCode.OK)
		{
			// Some mirrors ignore Range. A 200 response always replaces, never appends.
			offset = 0;
			total = length;
		}
		else throw new InvalidDataException("更新源没有返回安装包。");

		if (total is <= 0 or > MaxBytes || response.Content.Headers.ContentType?.MediaType == "text/html")
			throw new InvalidDataException("更新源没有返回有效的安装包。");
		await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
		await using var output = new FileStream(partial, offset > 0 ? FileMode.Append : FileMode.Create,
			FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
		var buffer = new byte[65536];
		var received = offset;
		while (true)
		{
			timeout.CancelAfter(_stallTimeout);
			int count;
			try { count = await input.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false); }
			catch (IOException ex) { throw new HttpRequestException("下载连接中断。", ex); }
			if (count == 0) break;
			received += count;
			if (received > MaxBytes || received > total)
				throw new InvalidDataException("更新包大小与下载信息不一致。");
			await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
			if (total > 0) progress?.Report(Math.Min(99, received * 100d / total.Value));
		}
		if (total.HasValue && received < total)
			throw new HttpRequestException("下载提前结束。");
	}

	public static void Validate(AppUpdateInfo update, string path)
	{
		using var file = File.OpenRead(path);
		if (file.Length is < 4096 or > MaxBytes || file.ReadByte() != 'M' || file.ReadByte() != 'Z')
			throw new InvalidDataException("更新包不完整或不是 Windows 安装程序。");
		file.Position = 0;
		using var sha256 = SHA256.Create();
		if (!AppUpdateInfo.ValidHash(update.Sha256) ||
			!Convert.ToHexString(sha256.ComputeHash(file)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
			throw new InvalidDataException("更新包校验失败，未启动更新。请重新下载。");
	}
}
