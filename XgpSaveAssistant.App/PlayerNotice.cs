using System.IO;
using System.Net.Http;
using XgpSaveAssistant.Core.Operations;

namespace XgpSaveAssistant.App;

internal enum NoticeTask
{
	General, Scan, Read, Source, Preview, RestorePreview, ExportPreview, Export, ExportBackup,
	ExportExtras, Backups, Write, Verify, Configuration, CheckUpdate, Update, Open, Catalog
}

internal sealed record PlayerNotice(string Summary, string Impact, string Action,
	string? Diagnostic = null, string? BackupPath = null)
{
	public static string Technical(Exception ex)
	{
		var line = $"{ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}";
		if (ex is AggregateException aggregate)
			return line + "\n" + string.Join("\n", aggregate.Flatten().InnerExceptions.Select(Technical));
		return ex.InnerException == null ? line : line + "\n" + Technical(ex.InnerException);
	}

	public static PlayerNotice Failure(NoticeTask task, Exception error, bool chinese)
	{
		string L(string zh, string en) => chinese ? zh : en;
		var write = task == NoticeTask.Write ? WriteFailure.From(error) : null;
		var cause = write == null ? error : error.InnerException ?? error;
		var message = cause.Message;
		bool Has(string part) => message.Contains(part, StringComparison.OrdinalIgnoreCase);
		var export = task is NoticeTask.Export or NoticeTask.ExportBackup or NoticeTask.ExportExtras;
		var impact = task switch
		{
			NoticeTask.Write => L("写入前已停止，助手没有替换存档。", "Stopped before writing. No saves were replaced."),
			NoticeTask.RestorePreview => L("没有恢复备份，当前存档未改动。", "Nothing was restored. Current saves are unchanged."),
			NoticeTask.Preview or NoticeTask.Source => L("游戏存档未改动。", "Game saves are unchanged."),
			NoticeTask.ExportExtras => L("另存未完成。原始文件和游戏存档未改动，当前预览仍可用。", "The archive was not completed. The source, game saves and preview are intact."),
			NoticeTask.ExportBackup => L("没有完成导出，原备份和当前存档未改动。", "Export did not finish. The backup and current saves are unchanged."),
			NoticeTask.Export => L("没有完成导出，游戏存档未改动。", "Export did not finish. Game saves are unchanged."),
			NoticeTask.ExportPreview => L("导出列表不可用。这不代表游戏存档已丢失。", "The export list is unavailable. This does not mean saves were lost."),
			NoticeTask.Backups => L("备份列表可能不完整，不代表备份已删除。", "The list may be incomplete. Backups may still be on disk."),
			NoticeTask.Verify => L("无法确认验证记录的保存结果。此操作不会替换游戏存档。", "Verification could not be confirmed. This does not replace saves."),
			NoticeTask.Configuration => L("读档验证已保存，不需要再次替换存档。", "Verification was saved. Do not replace saves again."),
			NoticeTask.CheckUpdate => L("暂时无法判断是否有新版本，当前版本仍可使用。", "Update availability is unknown. You can keep using this version."),
			NoticeTask.Update => L("更新未完成，不影响游戏存档。", "Update did not complete. Game saves are unaffected."),
			NoticeTask.Scan or NoticeTask.Read => L("本次读取不完整，不代表存档已丢失。", "Reading did not finish. This does not mean saves were lost."),
			_ => L("此操作不会替换游戏存档。", "This action does not replace game saves.")
		};
		var refresh = L("退出游戏和 Xbox 应用，刷新助手，核对游戏和账户后重新预览。",
			"Close the game and Xbox app, refresh, check the game and account, then preview again.");
		var action = task switch
		{
			NoticeTask.CheckUpdate or NoticeTask.Update => L("检查网络，稍后从“更多”重新检查更新。", "Check your connection and retry from More."),
			NoticeTask.Open => L("确认目标仍在原位置，并且可以在资源管理器中打开。", "Check that the item still exists and opens in Explorer."),
			NoticeTask.Configuration => L("检查 %LOCALAPPDATA%\\XgpSaveAssistant 的写入权限，然后刷新。", "Check write access to %LOCALAPPDATA%\\XgpSaveAssistant, then refresh."),
			NoticeTask.Backups or NoticeTask.ExportBackup or NoticeTask.RestorePreview => L("刷新后核对账户，在“备份”页重新选择完整的备份。", "Refresh, check the account and select a complete backup in Backups."),
			NoticeTask.Verify => L("刷新后查看验证状态，若仍待验证，请核对游戏和账户再确认。", "Refresh and check the verification status and account before confirming again."),
			NoticeTask.Export => L("刷新存档列表，另选一个可写的普通文件夹再导出。", "Refresh saves, then export to another writable folder."),
			NoticeTask.ExportExtras => L("检查来源文件是否还在，重新匹配后选择可写的导出目录。", "Check the source, match again and choose a writable destination."),
			NoticeTask.Source or NoticeTask.Preview => L("核对游戏和账户，选择原始存档文件、文件夹或 ZIP 再预览。", "Check the game and account, then preview the original file, folder or ZIP."),
			NoticeTask.Write => refresh,
			_ => L("退出游戏后刷新，核对游戏、账户和本地存档目录。", "Exit the game, refresh and check the game, account and local save folder.")
		};

		PlayerNotice Hint(string zh, string en, string? next = null, bool diagnostic = false) =>
			new(L(zh, en), impact, next ?? action, diagnostic ? Technical(error) : null);

		PlayerNotice Describe()
		{
			if ((task is NoticeTask.Scan or NoticeTask.Read) && cause.HResult == unchecked((int)0x800701C0))
				return Hint("Windows 阻止了对链接目录的访问。", "Windows blocked access to a linked folder.",
					L("退出游戏后重新扫描。若仍失败，请提供下方排查信息。无需删除存档或修改系统权限。",
						"Close the game and rescan. If this persists, share the diagnostics below. Do not delete saves or change system permissions."), diagnostic: true);
			if (cause is UnauthorizedAccessException || cause.HResult == unchecked((int)0x80070005))
				return Hint("没有权限访问所需的文件或目录。", "Access to a required file or folder was denied.",
					export ? L("确认来源可以读取，并改用有写入权限的文件夹，例如“文档”。", "Check source access and export to a writable folder such as Documents.")
						: task == NoticeTask.Configuration ? action : L("检查相关目录的访问权限，关闭占用文件的程序后再试。", "Check folder permissions and close apps using the files."), diagnostic: true);
			if (cause.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
				return Hint("文件正被其他程序占用。", "Another app is using the file.",
					L("退出游戏，等待同步完成，关闭占用文件的程序后再试。", "Exit the game, wait for sync and close other apps using the file."));
			if (cause.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027))
				return Hint("磁盘可用空间不足。", "Not enough disk space.",
					L("检查系统盘和目标盘的剩余空间。请保留原存档和自动备份。", "Check free space on the system and destination drives. Keep original saves and backups."));
			if (task is NoticeTask.CheckUpdate or NoticeTask.Update)
			{
				if (cause is HttpRequestException or OperationCanceledException or TimeoutException)
					return Hint("暂时无法从更新服务获取数据。", "Could not reach the update service.");
				if (Has("更新组件不存在"))
					return Hint("缺少更新组件。", "The updater is missing.", L("重新解压完整便携包，保留原来的 Backups 目录。", "Extract the full portable package again. Keep the original Backups folder."));
				if (Has("更新包"))
					return Hint("更新包缺失、不完整或未通过校验。", "The update package is missing or failed validation.",
						L("请从“更多”重新下载，不要手动启动未通过校验的安装包。", "Download again from More. Do not run an unverified installer."));
			}
			if (cause is FileNotFoundException or DirectoryNotFoundException)
				return Hint("找不到需要的文件或文件夹。", "A required file or folder was not found.");
			if (cause is PathTooLongException)
				return Hint("文件路径太长。", "A file path is too long.", L("为导入或导出选择层级更少的目录。不要移动游戏的存档目录。", "Use a shorter transfer path. Do not move your live saves."));
			if (export && (Has("导出目录不能") || Has("outside the live save")))
				return Hint("不能导出到当前存档目录中。", "Cannot export into the live save folder.",
					L("选择存档目录以外的文件夹，例如“文档”或“下载”。", "Choose another folder, such as Documents or Downloads."));
			if (export && Has("already exists"))
				return Hint("导出位置已有同名文件或文件夹。", "The export name is already in use.",
					L("请另选文件夹。助手不会覆盖已有文件。", "Choose another folder. Existing files are not overwritten."));
			if (Has("Source changed.") || Has("prepared import changed") || Has("entries changed") || Has("package changed"))
				return Hint("预览后文件或存档位置发生了变化。", "Files or save locations changed after the preview.", refresh);
			if (Has("backup contains WGS entries"))
				return Hint("当前账户缺少备份中的存档槽。", "The current account is missing slots required by the backup.",
					L("核对账户，在游戏内创建缺少的槽位，保存退出后刷新。", "Check the account, create the missing slots in-game, save, exit and refresh."));
			if (Has("backup changed") || Has("backup does not belong") || Has("incompatible WGS backup"))
				return Hint("这份备份已变化、不完整或不属于当前账户。", "The backup changed, is incomplete or belongs to another account.");
			if (Has("package mismatch") || Has("Different WGS package") || Has("package does not match"))
				return Hint("存档的游戏标识与当前游戏不一致。", "The save's game ID does not match this game.");
			if (Has("transfer manifest") || Has("Transfer mapping") || Has("Transfer file count") || Has("Transfer content"))
				return Hint("迁移清单与存档文件或目标槽位不一致。", "Transfer metadata does not match the files or target slots.",
					export ? action : L("使用未改动的原始 ZIP，核对目标游戏及槽位。修改过的存档请重新导出。", "Use the unmodified ZIP and check the game and slots. Export edited saves again."));
			if (Has("4 GiB"))
				return Hint("本次处理的文件总量超过 4 GiB 上限。", "The files exceed the 4 GiB limit.",
					L("只选择需要的存档目录，保留原始文件和目录结构。", "Choose only the required saves, preserving their folder layout."));
			if (Has("Multiple source folders") || Has("ambiguous across") || Has("multiple WGS mappings"))
				return Hint("有多份存档可以匹配，无法确定该用哪一份。", "Multiple saves match. The correct one is unclear.",
					L("只选择一份存档的完整文件夹，保留原始目录结构。", "Select one complete save folder with its original layout."));
			if (Has("Duplicate export path") || Has("Duplicate mapped output") || Has("Duplicate WGS target"))
				return Hint("多个存档指向同一个文件位置。", "Multiple saves map to the same file.",
					L("刷新后核对游戏配置。若仍有冲突，请保留技术信息，不要手动覆盖文件。", "Refresh and check the game configuration. Keep the diagnostics if the conflict persists. Do not overwrite files manually."));
			if (message is "No readable files in selected folder." or "No readable files in selected ZIP.")
				return Hint(Has("ZIP") ? "所选 ZIP 中没有可读取的文件。" : "所选文件夹中没有可读取的文件。",
					Has("ZIP") ? "The ZIP has no readable files." : "The folder has no readable files.",
					L("请选择包含存档的文件夹或 ZIP。", "Choose a folder or ZIP containing your saves."));
			if (Has("Single source file does not match"))
				return Hint("所选文件与当前存档的文件名不匹配。", "The file name does not match the current saves.",
					L("请核对游戏和文件名，或选择保留原目录结构的文件夹或 ZIP。", "Check the game and file name, or use a folder or ZIP with the original layout."));
			if (Has("No source files match") || Has("No unique source-assisted"))
				return Hint("找不到与当前游戏存档对应的来源文件。", "No source file matches this game's saves.",
					L("请核对游戏和存档槽位，选择保留原目录结构的存档。", "Check the game and slots. Keep the original save folders."));
			if (Has("empty source") || Has("incompatible with"))
				return Hint("来源文件为空或内容格式与目标存档不同。", "The source is empty or uses a different save format.");
			if (Has("batch source path"))
				return Hint("来源中有重复或不安全的文件路径。", "The source contains duplicate or unsafe paths.");
			if (Has("WGS layout") || Has("WGS index") || Has("WGS entry") || Has("WGS container"))
				return Hint("当前存档的文件结构与预期不一致。", "The local save layout does not match the expected structure.");
			if (Has("No user container") || Has("尚未找到可用存档") || Has("无法识别这个 WGS") || Has("identify this WGS") || Has("not a valid WGS"))
				return Hint("没有找到可读取的本地存档。", "No readable local save was found.",
					L("核对存档账户和目录。在游戏中保存一次，退出游戏后刷新。", "Check the account and folder. Save in-game, exit and refresh."));
			if (Has("请只拖入") || Has("only one file"))
				return Hint("一次只能拖入一个文件、文件夹或 ZIP。", "Drop only one file, folder or ZIP at a time.");
			if (task is NoticeTask.Source or NoticeTask.Preview && cause is InvalidDataException)
				return Hint("无法读取所选内容或确认存档格式。", "Could not read the selection or verify the format.", diagnostic: true);
			return Hint("暂时无法确定原因。", "The cause could not be determined.", diagnostic: true);
		}

		var notice = Describe();
		if (write == null) return notice;
		var incomplete = write.Outcome == WriteOutcome.RollbackIncomplete;
		return notice with
		{
			Summary = incomplete ? L("部分文件未能还原，请停止操作。", "Rollback incomplete. Stop here.") : notice.Summary,
			Impact = write.Outcome switch
			{
				WriteOutcome.RollbackIncomplete => L("存档可能混有新旧进度。已保留自动备份和临时恢复文件。", "Saves may contain both old and new data. Backup and recovery files were retained."),
				WriteOutcome.RolledBack => L("助手已撤销本次写入，原存档已还原。", "This write was rolled back. The original files were restored."),
				_ => impact
			},
			Action = incomplete ? L("请勿启动游戏、重复替换或删除临时文件。先复制下方备份到安全位置，再核对账户和文件，必要时寻求帮助。",
				"Do not launch the game, retry or delete temporary files. Copy the backup below to a safe location and check your account and files before recovery.") : notice.Action,
			BackupPath = write.BackupPath,
			Diagnostic = incomplete ? Technical(error) : notice.Diagnostic
		};
	}
}
