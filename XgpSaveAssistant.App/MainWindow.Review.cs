using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XgpSaveAssistant.Core.Operations;

namespace XgpSaveAssistant.App;

public sealed partial class MainWindow
{
	private IReadOnlyList<PreviewItem> _localRows = Array.Empty<PreviewItem>();
	private IReadOnlyList<UnmatchedFile> _extras = Array.Empty<UnmatchedFile>();
	private string? _sourcePath;
	private string _localSummary = "";
	private string _counts = "";
	private bool _showExtras;

	private sealed record PreviewItem(string LogicalPath, ImportPreviewStatus? Status, string? Source,
		string LocalSize, string Incoming, string Modified)
	{
		public string FileName => Path.GetFileName(LogicalPath);
		public int LocalSpan => Status == null ? 2 : 1;
		public string LocalColumnText => Status == null ? Modified : LocalSize;
		public string Tooltip => string.Join("\n", new[] { LogicalPath, Source, Modified }.Where(s => !string.IsNullOrEmpty(s)));
		public string Origin
		{
			get
			{
				var dir = Path.GetDirectoryName(LogicalPath)?.Replace('\\', '/');
				if (!string.IsNullOrEmpty(Source)) return Source;
				if (Status == ImportPreviewStatus.Replace && Incoming == LocalSize)
					return L("内容不同", "Different content") + (string.IsNullOrEmpty(dir) ? "" : " · " + dir);
				return dir ?? "";
			}
		}
		public Visibility OriginVisibility => Origin.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
		public string StatusLabel => Status switch
		{
			ImportPreviewStatus.Replace => L("替换", "Replace"),
			ImportPreviewStatus.Same => L("相同", "Same"),
			ImportPreviewStatus.Keep => L("保留", "Keep"),
			_ => LocalSize
		};
		public string StatusGlyph => Status switch
		{
			ImportPreviewStatus.Replace => "\uE8AB",
			ImportPreviewStatus.Same => "\uE73E",
			ImportPreviewStatus.Keep => "\uE738",
			_ => ""
		};
		public override string ToString() => LogicalPath + " " + StatusLabel;
	}

	private sealed record ExtraGroup(UnmatchedReason Reason, string? Slot, IReadOnlyList<UnmatchedFile> Files)
	{
		public string Title => Reason switch
		{
			UnmatchedReason.MissingSlot => L($"未找到第 {Slot} 槽", $"Slot {Slot} not found"),
			UnmatchedReason.DifferentFormat => L("共享文件格式不同", "Different shared data formats"),
			UnmatchedReason.RestorePoint => L("恢复点缺少对应位置", "Unmatched restore points"),
			UnmatchedReason.Backup => L("版本副本与备份", "Versioned files and backups"),
			UnmatchedReason.Platform => L("平台配置", "Platform settings"),
			UnmatchedReason.PathMismatch => L("同名文件路径不同", "Same name, different path"),
			_ => L("其他未匹配文件", "Other unmatched files")
		};
		public string Display => Title + "   ·   " + L($"{Files.Count} 项", $"{Files.Count} files");
		public string Summary => Reason switch
		{
			UnmatchedReason.RestorePoint => L($"恢复点 {Files.Count}", $"Restore points: {Files.Count}"),
			UnmatchedReason.Backup => L($"副本 {Files.Count}", $"Copies: {Files.Count}"),
			UnmatchedReason.Platform => L($"平台配置 {Files.Count}", $"Metadata: {Files.Count}"),
			UnmatchedReason.DifferentFormat => L($"格式不同 {Files.Count}", $"Formats: {Files.Count}"),
			_ => Display
		};
		public string Detail => Reason switch
		{
			UnmatchedReason.MissingSlot => Path.GetFileName(Files[0].Path) + L("：在游戏内创建对应槽位，保存退出后重新匹配。",
				": create this slot in the game, save, exit and match again."),
			UnmatchedReason.DifferentFormat => L("来源 shared.dat 是二进制，本地 sharedData.dat 是文本结构，不能直接覆盖。",
				"Binary shared.dat cannot directly replace text-based sharedData.dat."),
			UnmatchedReason.RestorePoint => L("按原目录与编号保留，不合并不同槽位的恢复点。", "Keep the original folders and numbers; slots are not merged."),
			UnmatchedReason.Backup => L("不使用历史副本自动覆盖主存档。", "Historical copies never automatically replace the main save."),
			UnmatchedReason.Platform => L("平台同步配置不参与存档替换。", "Platform sync metadata is not copied."),
			UnmatchedReason.PathMismatch => L("请核对原始目录结构，不自动合并同名文件。", "Check the folder layout. Duplicate names are not merged."),
			_ => L("没有找到唯一的本地目标，请检查游戏、版本和目录。", "No unique local target; check the game, version and folder.")
		};
		public string Glyph => Reason switch
		{
			UnmatchedReason.RestorePoint => "\uE81C",
			UnmatchedReason.Backup => "\uE8B7",
			UnmatchedReason.Platform => "\uE713",
			_ => "\uE7BA"
		};
		public override string ToString() => Display;
	}

	private static List<PreviewItem> BuildReview(GameSaveContext ctx, ImportPlan plan)
	{
		var targets = ctx.Containers.SelectMany(c => c.Files.Select(f => (Key: new WgsEntryKey(c.Name, f.Name), f.Path)))
			.ToDictionary(x => x.Key, x => x.Path);
		var result = new List<PreviewItem>();
		foreach (var row in plan.Preview!)
		{
			if (row.Status == ImportPreviewStatus.Ignore) continue;
			var file = new FileInfo(targets[row.Target!]);
			var source = string.Equals(row.SourceName, row.LogicalPath, StringComparison.OrdinalIgnoreCase) ? null : row.SourceName;
			result.Add(new PreviewItem(row.LogicalPath, row.Status, source, SizeText(file.Length),
				row.SourceSize is long bytes ? SizeText(bytes) : "", file.LastWriteTime.ToString("yyyy-MM-dd HH:mm")));
		}
		return result.OrderBy(r => r.Status == ImportPreviewStatus.Replace ? 0 : r.Status == ImportPreviewStatus.Same ? 1 : 2).ToList();
	}

	private void UpdateSaveInfo(GameSaveContext context, IReadOnlyList<ExportArtifact>? mapped = null)
	{
		// A decoded export may have a different layout; only relabel exact physical paths.
		var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var entry in mapped ?? Array.Empty<ExportArtifact>()) names.TryAdd(entry.PreparedFile, entry.OutputName);
		var paths = context.PgsSnapshot?.Files.Select(x => (x.Path, Label: x.RelativePath)) ??
			context.Containers.SelectMany(c => c.Files.Select(f =>
				(f.Path, Label: names.GetValueOrDefault(f.Path) ?? $"{c.Name}/{f.Name}")));
		var items = paths.Select(x => (Info: new FileInfo(x.Path), x.Label)).Where(x => x.Info.Exists)
			.OrderByDescending(x => x.Info.LastWriteTime).ToList();
		_localRows = items.Select(x => new PreviewItem(x.Label, null, null, SizeText(x.Info.Length), "",
			x.Info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"))).ToList();
		_localSummary = items.Count == 0 ? "" : L($"{items.Count} 个文件", $"{items.Count} files") +
			"   ·   " + SizeText(items.Sum(x => x.Info.Length));
		ToolTipService.SetToolTip(SaveSummary, context.UserContainer.Dir);
		ToolTipService.SetToolTip(SelectedGameName, context.Game.Package);
		UpdatePreviewCounts();
	}

	private void UpdatePreviewCounts()
	{
		var reviewing = _pendingPlan != null || _preview.Count > 0;
		var replace = _preview.Count(x => x.Status == ImportPreviewStatus.Replace);
		var keep = _preview.Count(x => x.Status == ImportPreviewStatus.Keep);
		var same = _preview.Count(x => x.Status == ImportPreviewStatus.Same);
		var extra = _extras.Count;
		if (!reviewing || extra == 0) _showExtras = false;
		var groups = _extras.GroupBy(x => (x.Reason, x.Slot)).Select(g =>
			new ExtraGroup(g.Key.Reason, g.Key.Slot, g.ToArray())).ToArray();
		ExtraList.ItemsSource = groups;
		ReasonTitle.Text = groups.FirstOrDefault()?.Display ?? "";
		ReasonDetail.Text = groups.FirstOrDefault()?.Detail ?? "";
		ToolTipService.SetToolTip(ReasonDetail, ReasonDetail.Text);
		_counts = L($"替换 {replace} · 相同 {same} · 本地保留 {keep} · 未匹配 {extra}",
			$"Replace {replace} · Same {same} · Keep {keep} · Unmatched {extra}");
		PreviewHint.Text = replace > 0 ? L("写入前自动备份", "Backup before writing") :
			extra > 0 ? L("没有可写入的变更", "No applicable changes") : L("内容相同，无需写入", "Already identical");
		ToolTipService.SetToolTip(PreviewHint, _counts);
		ApplyButton.Content = _restoring ? L("恢复备份", "Restore backup") : L($"替换 {replace} 个文件", $"Replace {replace} files");
		SourceCount.Text = L($"{replace+same+extra} 个来源文件", $"{replace+same+extra} source files");
		ChangedCount.Text = replace.ToString();
		SameCount.Text = same.ToString();
		ExtraCount.Text = extra.ToString();
		var extraLabel = _showExtras ? L("返回预览", "Back to preview") : L($"查看全部 {extra} 项未匹配文件", $"Show {extra} unmatched files");
		Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ShowExtrasButton, extraLabel);
		ToolTipService.SetToolTip(ShowExtrasButton, extraLabel);
		ExtraArrow.Glyph = _showExtras ? "\uE76B" : "\uE76C";
		PanelTitle.Text = _showExtras ? L("未匹配文件", "Unmatched files") :
			reviewing ? (_restoring ? L("恢复预览", "Restore preview") : L("替换预览", "Review changes")) :
			L("本地存档", "Local saves");
		SaveSummary.Text = _showExtras ? L($"{extra} 项", $"{extra} files") :
			reviewing ? L("尚未写入", "Not written") : _localSummary;
		SourceTitle.Text = _restoring ? L("备份来源", "Backup") : L("替换来源", "Source");
		DropSurface.Visibility = reviewing ? Visibility.Collapsed : Visibility.Visible;
		SourceReview.Visibility = reviewing ? Visibility.Visible : Visibility.Collapsed;
		ReviewPane.Visibility = reviewing && !_showExtras ? Visibility.Visible : Visibility.Collapsed;
		PositionNotice();
		TablePane.Visibility = FolderLink.Visibility = _showExtras ? Visibility.Collapsed : Visibility.Visible;
		ExtraList.Visibility = BackToReview.Visibility = _showExtras ? Visibility.Visible : Visibility.Collapsed;
		ExtraActions.Visibility = ShowExtrasButton.Visibility = extra > 0 ? Visibility.Visible : Visibility.Collapsed;
		ExtraHint.Visibility = !_showExtras && extra > 0 ? Visibility.Visible : Visibility.Collapsed;
		PreviewList.ItemsSource = reviewing ? _preview : _localRows;
		LocalEmpty.Visibility = !reviewing && _localRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
		ExtraSummary.Text = string.Join("   ·   ", groups.Skip(1).Select(g => g.Summary));
		ExtraSummary.Visibility = groups.Length > 1 && !_showExtras ? Visibility.Visible : Visibility.Collapsed;
		ToolTipService.SetToolTip(ExtraSummary, ExtraSummary.Text);
		NameColumn.Text = L("存档文件", "Save file");
		LocalColumn.Text = reviewing ? L("本地大小", "Local size") : "";
		SourceColumn.Text = reviewing ? L("来源大小", "Source size") : L("修改时间", "Modified");
		ActionColumn.Text = reviewing ? L("操作", "Action") : L("大小", "Size");
	}

	private void Recent_Click(object sender, RoutedEventArgs e)
	{
		if (_busy) return;
		WorkspaceTabs.SelectedItem = SavesTab;
		if (BackupList.Items.Count > 0) BackupList.SelectedIndex = 0;
	}

	private void ShowExtras_Click(object sender, RoutedEventArgs e)
	{
		_showExtras = !_showExtras;
		UpdatePreviewCounts();
	}

	private void BackToReview_Click(object sender, RoutedEventArgs e)
	{
		_showExtras = false;
		UpdatePreviewCounts();
	}

	private async void ExtraList_Click(object sender, ItemClickEventArgs e)
	{
		if (e.ClickedItem is not ExtraGroup group) return;
		var list = new ListView { ItemsSource = group.Files.Select(x => x.Path).ToList(),
			MaxHeight = 300, SelectionMode = ListViewSelectionMode.None };
		ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
		ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Enabled);
		var content = new StackPanel { Spacing = 12 };
		content.Children.Add(new TextBlock { Text = group.Detail, TextWrapping = TextWrapping.Wrap });
		content.Children.Add(list);
		await new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = group.Display,
			Content = content, CloseButtonText = AppLanguage.T("Done") }.ShowAsync();
	}

	private async void Rematch_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || _sourcePath == null || _restoring) return;
		await PreparePreviewAsync(_sourcePath, rematch: true);
	}

	private async void ArchiveExtra_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || _sourcePath is not string source || _extras.Count == 0 || _context is not { } context) return;
		var files = _extras;
		SetBusy(true);
		try
		{
			var folder = await PickExportFolderAsync();
			if (folder == null) return;
			CheckDestination(context, folder);
			var result = await Task.Run(async () =>
			{
				using var staging = new TempWorkspace();
				var plan = await UnmatchedFiles.PrepareExportAsync(source, files, staging, CancellationToken.None);
				return new OperationExecutor(_repository).ExecuteExport(plan, folder);
			});
			ShowSuccess(L("未匹配文件已另存", "Unmatched files saved"), Path.GetFileName(result.OutputPath!), folder, NoticeTask.ExportExtras);
		}
		catch (Exception ex) { ShowError(L("未匹配文件另存失败", "Could not save unmatched files"), ex, NoticeTask.ExportExtras); }
		finally { SetBusy(false); }
	}

	private async Task<bool> AllowDiscardAsync()
	{
		if (_pendingPlan == null) return true;
		return await ConfirmAsync(L("放弃当前预览？", "Discard preview?"),
			L("当前预览尚未写入。继续将关闭此次预览。", "No files have been written. Continuing will close this preview."),
			L("继续", "Continue"));
	}

	private static void CheckDestination(GameSaveContext context, string destination)
	{
		var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.UserContainer.Dir)) + Path.DirectorySeparatorChar;
		if ((Path.GetFullPath(destination) + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException(L("导出目录不能位于当前存档中。", "Choose a folder outside the live save."));
	}
}
