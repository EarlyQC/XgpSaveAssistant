using XgpSaveAssistant.App;
using XgpSaveAssistant.Core.Operations;
using Xunit;

namespace XgpSaveAssistant.Tests;

public class PlayerNoticeTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void BlockedMountExplainsScanFailureWithoutSuggestingPermissionChanges(bool chinese)
	{
		var error = new IOException("AC", unchecked((int)0x800701C0));
		var notice = PlayerNotice.Failure(NoticeTask.Scan, error, chinese);
		Assert.Contains(chinese ? "链接目录" : "linked folder", notice.Summary);
		Assert.Contains(chinese ? "重新扫描" : "rescan", notice.Action);
		Assert.Contains("0x800701C0", notice.Diagnostic);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void UnknownFailuresExplainLimitsAndKeepDetails(bool chinese)
	{
		foreach (var task in Enum.GetValues<NoticeTask>())
		{
			var notice = PlayerNotice.Failure(task, new Exception("unclassified"), chinese);
			Assert.Contains(chinese ? "无法确定" : "could not be determined", notice.Summary);
			Assert.DoesNotContain("unclassified", notice.Summary);
			Assert.False(string.IsNullOrWhiteSpace(notice.Impact));
			Assert.False(string.IsNullOrWhiteSpace(notice.Action));
			Assert.Contains("unclassified", notice.Diagnostic);
		}
	}

	[Theory]
	[InlineData("No source files match the current WGS target paths.", "对应")]
	[InlineData("No readable files in selected folder.", "文件夹")]
	[InlineData("No readable files in selected ZIP.", "ZIP")]
	[InlineData("Single source file name is ambiguous across WGS target paths: 1", "多份")]
	[InlineData("Invalid batch source path: aaa", "路径")]
	[InlineData("Transfer package mismatch.", "游戏标识")]
	[InlineData("Transfer content or mapping changed.", "迁移清单")]
	[InlineData("Matched ZIP files exceed the 4 GiB import limit.", "4 GiB")]
	[InlineData("The WGS target or prepared import changed.", "变化")]
	[InlineData("Source content is incompatible with target.", "格式")]
	public void PreviewFailureExplainsNoWrite(string reason, string expected)
	{
		var message = PlayerNotice.Failure(NoticeTask.Preview, new InvalidDataException(reason), true);
		Assert.Contains(expected, message.Summary);
		Assert.Contains("未改动", message.Impact);
		Assert.Null(message.Diagnostic);
	}

	[Fact]
	public void AccessDeniedExplainsWhatWasPreservedForEachOperation()
	{
		PlayerNotice Denied(NoticeTask task) => PlayerNotice.Failure(task, new UnauthorizedAccessException(), true);
		Assert.Contains("权限", Denied(NoticeTask.Export).Summary);
		Assert.Contains("预览", Denied(NoticeTask.ExportExtras).Impact);
		Assert.Contains("原备份", Denied(NoticeTask.ExportBackup).Impact);
		Assert.Contains("验证已保存", Denied(NoticeTask.Configuration).Impact);
		Assert.Contains("0x80070005", Denied(NoticeTask.Export).Diagnostic);
	}

	[Fact]
	public void RecoveryStatusComesFromTheExecutorNotAnExceptionString()
	{
		const string path = @"D:\Backups\demo (2)";
		foreach (var outcome in Enum.GetValues<WriteOutcome>())
		{
			var error = new WriteFailure(outcome, path).Attach(new InvalidOperationException("outer", new IOException("inner")));
			var message = PlayerNotice.Failure(NoticeTask.Write, error, true);
			Assert.Equal(path, message.BackupPath);
			Assert.Contains("inner", message.Diagnostic);
			if (outcome == WriteOutcome.RollbackIncomplete)
			{
				Assert.Contains("停止", message.Summary);
				Assert.DoesNotContain("重试", message.Action);
				Assert.Contains("请勿启动", message.Action);
			}
			else Assert.Contains(outcome == WriteOutcome.RolledBack ? "已还原" : "没有替换", message.Impact);
		}
	}

	[Fact]
	public void NonSaveFaultsDoNotSuggestAReplacement()
	{
		var network = PlayerNotice.Failure(NoticeTask.CheckUpdate, new HttpRequestException(), true);
		Assert.Contains("网络", network.Action);
		var update = PlayerNotice.Failure(NoticeTask.Update, new InvalidDataException("更新包校验失败"), true);
		Assert.Contains("重新下载", update.Action);
		var missing = PlayerNotice.Failure(NoticeTask.Open, new DirectoryNotFoundException(), true);
		Assert.Contains("资源管理器", missing.Action);
	}
}
