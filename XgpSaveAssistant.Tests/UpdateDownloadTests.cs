using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using XgpSaveAssistant.App;
using Xunit;

namespace XgpSaveAssistant.Tests;

public sealed class UpdateDownloadTests : IDisposable
{
	private const int Offset = 2143;
	private readonly string _dir = Path.Combine(Path.GetTempPath(), "xsa-tests-" + Guid.NewGuid().ToString("N"));
	private readonly byte[] _bytes = Enumerable.Range(0, 10000).Select(i => (byte)i).ToArray();
	private readonly AppUpdateInfo _release;

	public UpdateDownloadTests()
	{
		_bytes[0] = (byte)'M';
		_bytes[1] = (byte)'Z';
		_release = new AppUpdateInfo(new Version(0, 2, 4), "0.2.4", "https://gitee.com/test.exe", null,
			Convert.ToHexString(SHA256.HashData(_bytes)), null, "https://github.com/test.exe");
	}

	public void Dispose()
	{
		if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
	}

	private HttpResponseMessage Data(int offset = 0)
	{
		var message = new HttpResponseMessage(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
		{
			Content = new ByteArrayContent(_bytes[offset..])
		};
		if (offset > 0)
			message.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, _bytes.Length - 1, _bytes.Length);
		return message;
	}

	private HttpResponseMessage Interrupted()
	{
		var partial = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream(_bytes[..Offset])) };
		partial.Content.Headers.ContentLength = _bytes.Length;
		return partial;
	}

	private sealed class BrokenStream : MemoryStream
	{
		public BrokenStream(byte[] bytes) : base(bytes) { }
		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
			Position == Length ? throw new IOException("connection aborted") : base.ReadAsync(buffer, cancellationToken);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task BrokenAt21PercentResumesOrReplacesWithoutDuplicating(bool supportsRange)
	{
		int calls = 0;
		using var http = new HttpClient(new UpdateHandler((request, _) =>
		{
			if (++calls == 1)
			{
				Assert.Equal("gitee.com", request.RequestUri!.Host);
				return Task.FromResult(Interrupted());
			}
			Assert.Equal("github.com", request.RequestUri!.Host);
			Assert.Equal(Offset, request.Headers.Range!.Ranges.Single().From);
			return Task.FromResult(Data(supportsRange ? Offset : 0));
		}));
		var downloader = new UpdateDownload(http);
		var file = await downloader.RunAsync(_release, _dir, null, default);
		Assert.Equal(_bytes, File.ReadAllBytes(file));
		Assert.Equal(file, await downloader.RunAsync(_release, _dir, null, default));
		Assert.Equal(2, calls);
		Assert.Single(Directory.GetFiles(_dir));
	}

	[Fact]
	public async Task InvalidRangeIsNeverAppended()
	{
		var calls = 0;
		using var http = new HttpClient(new UpdateHandler((request, _) =>
		{
			switch (++calls)
			{
				case 1: return Task.FromResult(Interrupted());
				case 2: return Task.FromResult(Data(Offset - 1));
				default:
					Assert.Null(request.Headers.Range);
					return Task.FromResult(Data());
			}
		}));
		var file = await new UpdateDownload(http).RunAsync(_release, _dir, null, default);
		Assert.Equal(_bytes, File.ReadAllBytes(file));
		Assert.Equal(3, calls);
	}

	[Fact]
	public async Task KnownBadBytesAreDiscardedBeforeRetry()
	{
		var calls = 0;
		using var http = new HttpClient(new UpdateHandler((req, _) =>
		{
			Assert.Null(req.Headers.Range);
			var response = Data();
			if (++calls == 1)
			{
				var wrong = _bytes.ToArray();
				wrong[^1] ^= 1;
				response.Content = new ByteArrayContent(wrong);
			}
			return Task.FromResult(response);
		}));
		var file = await new UpdateDownload(http).RunAsync(_release, _dir, null, default);
		Assert.Equal(_bytes, File.ReadAllBytes(file));
		Assert.Equal(2, calls);
		File.WriteAllBytes(file, new byte[5000]);
		Assert.Throws<InvalidDataException>(() => UpdateDownload.Validate(_release, file));
	}

	[Fact]
	public async Task CancellationRetainsOnlyPartialAndNextRunResumes()
	{
		using var stop = new CancellationTokenSource();
		int calls = 0;
		using var http = new HttpClient(new UpdateHandler((req, token) =>
		{
			if (++calls == 1) return Task.FromResult(Interrupted());
			Assert.Equal(Offset, req.Headers.Range!.Ranges.Single().From);
			if (calls == 2)
			{
				stop.Cancel();
				token.ThrowIfCancellationRequested();
			}
			return Task.FromResult(Data(Offset));
		}));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			new UpdateDownload(http).RunAsync(_release, _dir, null, stop.Token));
		Assert.EndsWith(".part", Assert.Single(Directory.GetFiles(_dir)));
		var file = await new UpdateDownload(http).RunAsync(_release, _dir, null, default);
		Assert.Equal(_bytes, File.ReadAllBytes(file));
		Assert.Equal(3, calls);
	}

	[Fact]
	public async Task NoValidHashNeverStartsNetwork()
	{
		using var http = new HttpClient(new UpdateHandler((_, _) => throw new InvalidOperationException()));
		await Assert.ThrowsAsync<InvalidDataException>(() =>
			new UpdateDownload(http).RunAsync(_release with { Sha256 = null }, _dir, null, default));
		Assert.False(Directory.Exists(_dir));
	}

	[Fact]
	public async Task StallSwitchesToBackup()
	{
		using var http = new HttpClient(new UpdateHandler(async (request, token) =>
		{
			if (request.RequestUri!.Host == "gitee.com") await Task.Delay(Timeout.InfiniteTimeSpan, token);
			return Data();
		}));
		var file = await new UpdateDownload(http, TimeSpan.FromMilliseconds(200)).RunAsync(_release, _dir, null, default);
		Assert.Equal(_bytes, File.ReadAllBytes(file));
	}

	[Fact]
	public async Task AllSourcesBadNeverPublishInstaller()
	{
		var calls = 0;
		using var http = new HttpClient(new UpdateHandler((_, _) =>
		{
			calls++;
			return Task.FromResult(Data());
		}));
		await Assert.ThrowsAsync<InvalidDataException>(() =>
			new UpdateDownload(http).RunAsync(_release with { Sha256 = new string('0', 64) }, _dir, null, default));
		Assert.Empty(Directory.GetFiles(_dir));
		Assert.Equal(4, calls);
	}
}
