using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;
using XgpSaveAssistant.Core.SaveSources;

namespace XgpSaveAssistant.App;

public sealed partial class MainWindow
{
	private static string L(string zh, string en) => AppLanguage.IsChinese ? zh : en;
	private bool _restoring;
	private bool _committing;
	private string? _preferredDir;
	private bool _filtering;

	private static string SizeText(long size) => size switch
	{
		>= 1073741824 => $"{size / 1073741824d:0.##} GB",
		>= 1048576 => $"{size / 1048576d:0.##} MB",
		>= 1024 => $"{size / 1024d:0.##} KB",
		_ => $"{size} B"
	};

	private sealed record BackupRow(SaveBackup Backup, string Root)
	{
		public string Path => Backup.DirectoryPath;
		public string Time => Backup.CreatedLocal.ToString("yyyy-MM-dd   HH:mm:ss");
		public string Detail => L($"含索引共 {Backup.FileCount} 个文件", $"{Backup.FileCount} files incl. index") + "   /   " + SizeText(Backup.SizeBytes);
		public override string ToString() => Time + " " + Detail;
	}

	private List<UserItem> Accounts(IGameSaveSource source, GameItem game)
	{
		var candidates = new List<(UserContainerFolder User, int Count, DateTime Time)>();
		foreach (var location in source.FindUserContainers(game.Game))
		{
			try
			{
				var ctx = source.CreateContext(game.Game, location);
				if (ctx.PgsSnapshot == null && !XgpSaveAssistant.Core.Common.GameList.PackageEquals(ctx.StorePackage, game.Package)) continue;
				var files = ctx.PgsSnapshot?.Files.Select(f => f.Path) ??
					ctx.Containers.SelectMany(c => c.Files).Select(f => f.Path);
				var available = files.Select(p => new FileInfo(p)).Where(file => file.Exists).ToList();
				if (available.Count > 0) candidates.Add((location, available.Count, available.Max(f => f.LastWriteTime)));
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
			{
				// Ignore an unreadable sibling, never select it as the default.
			}
		}
		return candidates.OrderByDescending(c => _accountLabels.IsCurrent(c.User)).ThenByDescending(c => c.Time)
			.Select((c, i) =>
			{
				var item = CreateUserItem(c.User);
				return candidates.Count(x => x.User.UserTag == c.User.UserTag) > 1
					? item with { Label = $"{item.Label} · #{i+1} · {c.Count} · {c.Time:MM-dd HH:mm}" }
					: item;
			}).ToList();
	}

	private void SetDropState()
	{
		var ready = _context != null && _supportsBatch;
		PickerActions.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
		DropTitle.Text = ready ? L("拖入存档", "Drop a save") : _context != null ? L("仅支持导出", "Export only") :
			_users.Count > 1 ? L("选择存档账户", "Choose a save account") : L("暂无可用存档", "No usable save");
		DropSubtitle.Text = ready ? L("单个文件、文件夹或 ZIP 压缩包", "A file, folder or ZIP archive") :
			_context != null ? L("当前格式不支持安全写入", "This format is read-only") :
			_users.Count > 1 ? L("有多个可用的存档位置", "Multiple save locations found") :
			L("请先在游戏中保存进度，再刷新列表", "Save in the game, then refresh");
		DropIcon.Glyph = ready ? "\uE8B7" : "\uE7BA";
	}

	private void UpdateBackups()
	{
		var enabled = !_busy && _context != null && BackupList.SelectedItem is BackupRow;
		OpenBackupsButton.IsEnabled = !_busy;
		ToolTipService.SetToolTip(OpenBackupsButton, (BackupList.SelectedItem as BackupRow)?.Path ?? IoExtensions.BackupOutput);
		BackupExportButton.IsEnabled = enabled && _supportsExport;
		RestoreButton.IsEnabled = enabled && _supportsBatch;
		OpenSaveButton.IsEnabled = !_busy && _context != null;
		var recent = BackupList.Items.FirstOrDefault() as BackupRow;
		RecentText.Text = recent == null ? L("暂无备份", "No backups yet") :
			$"{recent.Backup.CreatedLocal:yyyy-MM-dd HH:mm}   ·   {SizeText(recent.Backup.SizeBytes)}";
		ToolTipService.SetToolTip(RecentButton, recent?.Path ?? IoExtensions.BackupOutput);
		BackupEmpty.Visibility = BackupList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
	}

	private void BackupSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBackups();

	private async Task LoadBackupsAsync(GameSaveContext context)
	{
		var rows = await Task.Run(() =>
		{
			var result = new List<BackupRow>();
			if (context.PgsSnapshot != null) return result;
			foreach (var root in BackupRoots())
				result.AddRange(BackupLibrary.List(context, root).Select(backup => new BackupRow(backup, root)));
			return result.OrderByDescending(row => row.Backup.CreatedLocal).ToList();
		});
		if (!ReferenceEquals(context, _context)) return;
		BackupList.ItemsSource = rows;
		if (rows.Count > 0) BackupList.SelectedIndex = 0;
		UpdateBackups();
	}

	private static IEnumerable<string> BackupRoots()
	{
		yield return IoExtensions.BackupOutput;
		var parent = Directory.GetParent(IoExtensions.ApplicationRoot);
		if (parent == null) yield break;
		foreach (var sibling in new[] { "XgpSaveAssistant-2.0.0", "XgpSaveAssistant" })
		{
			var legacy = Path.Combine(parent.FullName, sibling, "Backups");
			if (!string.Equals(legacy, IoExtensions.BackupOutput, StringComparison.OrdinalIgnoreCase) &&
				Directory.Exists(legacy)) yield return legacy;
		}
	}

	private async void BrowseFolder_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || _context == null) return;
		var context = _context;
		try
		{
			var path = await PickFolderAsync(PickerLocationId.Downloads);
			if (path != null && ReferenceEquals(context, _context)) await PreparePreviewAsync(path);
		}
		catch (Exception ex) { ShowError(AppLanguage.C("无法导入来源"), ex, NoticeTask.Source); }
	}

	private void ClearSource_Click(object sender, RoutedEventArgs e)
	{
		if (_busy) return;
		ClearPendingPlan();
		ClearPreviewNotices();
		SetBusy(false);
		SetStatus(AppLanguage.T("Ready"));
	}

	private async void Restore_Click(object sender, RoutedEventArgs e)
	{
		if (BackupList.SelectedItem is BackupRow row && !_busy && _supportsBatch)
			await PreparePreviewAsync(row.Path, row);
	}

	private async void BackupExport_Click(object sender, RoutedEventArgs e)
	{
		if (BackupList.SelectedItem is BackupRow row) await ExportAsync(row);
	}

	private async void Export_Click(object sender, RoutedEventArgs e) => await ExportAsync(null);

	private async Task ExportAsync(BackupRow? row)
	{
		if (_context is not { } context || !_supportsExport || _busy) return;
		var plain = row == null && ExportMode.SelectedIndex == 1;
		var task = row == null ? NoticeTask.Export : NoticeTask.ExportBackup;
		SetBusy(true);
		try
		{
			var destination = await PickExportFolderAsync();
			if (destination == null) return;
			SetProgress(AppLanguage.C("正在导出存档..."));
			CheckDestination(context, destination);
			var result = await Task.Run(async () =>
			{
				var origin = row == null ? _sources.Resolve(context.Game).CreateContext(context.Game, context.UserContainer)
					: BackupLibrary.ReadBackup(context, row.Root, row.Backup);
				if (origin.PgsSnapshot == null && !XgpSaveAssistant.Core.Common.GameList.PackageEquals(origin.StorePackage, context.Game.Package))
					throw new InvalidDataException("Transfer package mismatch.");
				var operation = FindExportOperation(origin) ?? throw new InvalidDataException("No export operation.");
				using var workspace = new TempWorkspace();
				var plan = (ExportPlan)await operation.PrepareAsync(origin,
					new OperationArguments(new Dictionary<string, object?>()), workspace, CancellationToken.None);
				var executor = new OperationExecutor(_repository);
				var safe = string.Concat(origin.Game.Name.Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '_')).Trim();
				var name = $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss_fff}";
				if (!plain)
				{
					var zip = SaveExchange.WithManifest(origin, plan, workspace) with { SuggestedArchiveName = name + ".zip" };
					var output = executor.ExecuteExport(zip, destination);
					return (Count: plan.Files.Count, Path: output.OutputPath!);
				}
				var path = Path.Combine(destination, name);
				executor.ExecuteExportFiles(plan, path);
				return (Count: plan.Files.Count, Path: path);
			});
			SetStatus(AppLanguage.F("Exported {0} files", result.Count));
			ShowSuccess(row == null ? AppLanguage.C("导出完成") : L("备份导出完成", "Backup exported"),
				Path.GetFileName(result.Path), plain ? result.Path : destination, task);
		}
		catch (Exception ex) { ShowError(row == null ? L("存档导出失败", "Save export failed") : L("备份导出失败", "Backup export failed"), ex, task); }
		finally { SetBusy(false); }
	}

	private async Task PreparePreviewAsync(string sourcePath, BackupRow? backup = null, bool rematch = false)
	{
		if (_busy || !_supportsBatch || _context is not { } selected || GameList.SelectedItem is not GameItem game) return;
		if (!rematch && !await AllowDiscardAsync()) return;
		if (_busy || !ReferenceEquals(selected, _context)) return;
		SetBusy(true, AppLanguage.C("正在匹配目标文件..."));
		ClearPendingPlan();
		ClearPreviewNotices();
		TempWorkspace? workspace = null;
		try
		{
			workspace = new TempWorkspace();
			var source = _sources.Resolve(game.Game);
			var config = game.Game;
			var prepared = await Task.Run(async () =>
			{
				var context = source.CreateContext(config, selected.UserContainer);
				var initial = SaveStructureAnalyzer.Inspect(context);
				if (context.Game is UnregisteredGameInfo && initial.IsDetected)
					context = context with { Game = initial.ApplyDetectedConfiguration(context.Game) };
				var plan = backup == null
					? await SaveExchange.PrepareAsync(context, sourcePath, workspace, CancellationToken.None, allowUnmatchedReview: true)
					: BackupLibrary.PrepareRestore(context, backup.Root, backup.Backup, workspace);
				if (context.Game is UnregisteredGameInfo && !string.IsNullOrWhiteSpace(plan.DetectedHandler))
				{
					context = context with { Game = context.Game with
						{ Handler = plan.DetectedHandler, HandlerArgs = plan.DetectedHandlerArgs } };
				}
				var assessment = SaveStructureAnalyzer.Inspect(context);
				if (!assessment.IsDetected) throw new InvalidDataException(assessment.RejectionReason);
				plan = ImportPlanGuard.CaptureReview(context, plan);
				var extra = UnmatchedFiles.Inspect(context, plan, sourcePath);
				return (context, plan, rows: BuildReview(context, plan), assessment, extra);
			});
			if (!ReferenceEquals(_context, selected) || !ReferenceEquals(GameList.SelectedItem, game)) return;
			_context = prepared.context;
			game.SetCurrentStructureFingerprint(prepared.assessment.Fingerprint);
			UpdateSaveInfo(_context);
			await LoadExportPreviewAsync(_context);
			if (!ReferenceEquals(_context, prepared.context)) return;
			_sourcePath = sourcePath;
			_extras = prepared.extra;
			_pendingWorkspace = workspace;
			_pendingPlan = prepared.plan;
			_restoring = backup != null;
			SourcePathBox.Text = backup?.Time ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath));
			ToolTipService.SetToolTip(SourcePathBox, sourcePath);
			foreach (var row in prepared.rows) _preview.Add(row);
			UpdatePreviewCounts();
			WorkspaceTabs.SelectedItem = ReplaceTab;
			SetStatus(AppLanguage.C("预览已生成，尚未写入存档"));
		}
		catch (Exception ex)
		{
			ClearPendingPlan();
			ShowError(backup == null ? AppLanguage.C("无法生成替换预览") : L("无法预览恢复", "Restore preview failed"),
				ex, backup == null ? NoticeTask.Preview : NoticeTask.RestorePreview);
		}
		finally
		{
			if (!ReferenceEquals(_pendingWorkspace, workspace)) workspace?.Dispose();
			SetBusy(false);
		}
	}

	private async void Apply_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || _pendingPlan is not { GuardHash: not null, Mutations.Count: > 0 } plan || _context is not { } context ||
			_pendingWorkspace == null || GameList.SelectedItem is not GameItem game ||
			_selectedUser is not UserItem user || user.Location.Dir != context.UserContainer.Dir ||
			!XgpSaveAssistant.Core.Common.GameList.PackageEquals(context.Game.Package, game.Package)) return;
		var restore = _restoring;
		var action = restore ? L("恢复备份", "Restore backup") : L("确认替换", "Confirm replacement");
		var summary = $"{game.Name}\n{user.Label}\n{SourcePathBox.Text}\n\n{_counts}\n\n" +
			L("请先关闭游戏和 Xbox 应用。写入前会备份当前存档。", "Close the game and Xbox app. Your current save will be backed up first.");
		if (!await ConfirmAsync(action, summary, restore ? L("恢复", "Restore") : L("替换", "Replace"))) return;
		if (!ReferenceEquals(context, _context) || !ReferenceEquals(plan, _pendingPlan) || _busy) return;
		SetBusy(true, restore ? L("正在备份并恢复存档...", "Backing up and restoring...") : AppLanguage.C("正在备份并替换存档..."));
		OperationExecutionResult? result = null;
		var recorded = false;
		_committing = true;
		try
		{
			result = await Task.Run(() => new OperationExecutor(_repository).ExecuteImport(context, plan));
			var fingerprint = SaveStructureAnalyzer.Inspect(context).Fingerprint;
			recorded = _operationHistory.TryRecordReplacement(context.Game.Package, DateTimeOffset.UtcNow,
				result.AffectedFiles, fingerprint, context.Game.Handler, context.Game.HandlerArgs, context);
			game.SetLastReplacement(recorded ? _operationHistory.FindReplacement(game.Package, user.Location.UserTag) : null);
			UpdateSelectedGameStatus(game);
			ClearPendingPlan();
			await LoadBackupsAsync(context);
			ResolveNotice(NoticeTask.Backups);
			UpdateSaveInfo(context);
			await LoadExportPreviewAsync(context, afterWrite: true);
			var title = restore ? L("备份已恢复", "Backup restored") : L("替换完成", "Replacement complete");
			SetStatus(L("自动备份：", "Automatic backup: ") + result.BackupPath);
			RiskAlert.IsOpen = false;
			ClearPreviewNotices();
			if (recorded)
				ShowSuccess(title, L("已备份原存档。请在游戏中确认进度。", "Original saved. Check progress in the game."), task: NoticeTask.Write);
			else
				ShowWarning(title, new(L("存档已写入，但未能保存操作记录。", "Saves were written, but history could not be saved."),
					L("原存档已备份，本次操作可能无法标记为已验证。", "The original save was backed up. Verification may be unavailable."),
					L("不要重复替换。先在游戏内确认进度，再检查应用数据目录的写入权限。", "Do not repeat the write. Check progress in-game and check app data permissions."),
					BackupPath: result.BackupPath), NoticeTask.Write, saveRisk: true);
		}
		catch (Exception ex)
		{
			ClearPendingPlan();
			if (result == null)
				ShowError(restore ? L("恢复失败", "Restore failed") : AppLanguage.C("替换失败"), ex, NoticeTask.Write, saveRisk: true);
			else ShowWarning(L("已写入，请勿重复操作", "Save written; do not repeat"), new(
				L("存档已写入，但后续处理未完成。", "Saves were written, but the follow-up did not finish."),
				recorded ? L("操作已记录，界面可能还在显示旧内容。", "History is saved. The display may be out of date.")
					: L("原存档已备份，操作记录可能未保存。", "The original was backed up. History may not have been saved."),
				L("请先刷新，核对账户和备份，再到游戏内确认进度。无需重新写入。", "Refresh, check the account and backup, then verify progress in-game. Do not write again."),
				PlayerNotice.Failure(NoticeTask.Backups, ex, AppLanguage.IsChinese).Diagnostic, result.BackupPath), NoticeTask.Write, saveRisk: true);
		}
		finally
		{
			_committing = false;
			SetBusy(false);
		}
	}

	private void ClearPendingPlan()
	{
		_pendingPlan = null;
		_pendingWorkspace?.Dispose();
		_pendingWorkspace = null;
		_preview.Clear();
		_extras = Array.Empty<UnmatchedFile>();
		_sourcePath = null;
		_showExtras = false;
		_restoring = false;
		SourcePathBox.Text = string.Empty;
		UpdatePreviewCounts();
	}

	private void ResetSelection()
	{
		_localRows = Array.Empty<PreviewItem>();
		_localSummary = "";
		RiskAlert.IsOpen = false;
		ClearPendingPlan();
		ClearNotices(keepCatalog: true);
		_context = null;
		_supportsBatch = _supportsExport = false;
		_exportPreview.Clear();
		TargetCountText.Text = "";
		SaveSummary.Text = "";
		BackupList.ItemsSource = null;
		SelectedGameStatus.Text = "";
	}
}
