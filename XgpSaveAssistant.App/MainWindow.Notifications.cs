using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace XgpSaveAssistant.App;

public sealed partial class MainWindow
{
	private sealed record Notice(NoticeTask Task, string Title, string Message, InfoBarSeverity Severity,
		PlayerNotice? Detail = null, string? Directory = null);

	private readonly List<Notice> _notices = new();
	private DispatcherTimer? _noticeTimer;
	private ContentDialog? _noticeDetails;
	private bool _showingProgress;

	private void SetProgress(string message)
	{
		SetStatus(message);
		_showingProgress = true;
	}

	private void ShowSuccess(string title, string message, string? directory = null, NoticeTask task = NoticeTask.General) =>
		ShowNotice(new(task, title, message, InfoBarSeverity.Success, Directory: directory));

	private void ShowWarning(string title, PlayerNotice detail, NoticeTask task, bool saveRisk = false) =>
		ShowNotice(new(task, title, detail.Summary, InfoBarSeverity.Warning, detail), saveRisk);

	private void ShowError(string title, Exception exception, NoticeTask task, bool saveRisk = false)
	{
		var detail = PlayerNotice.Failure(task, exception, AppLanguage.IsChinese);
		ShowNotice(new(task, title, detail.Summary, InfoBarSeverity.Error, detail), saveRisk);
	}

	private static void SetDetails(Button button, Notice notice)
	{
		button.Tag = notice.Detail == null ? null : notice;
		button.Visibility = notice.Detail == null ? Visibility.Collapsed : Visibility.Visible;
	}

	private void ShowNotice(Notice notice, bool saveRisk = false)
	{
		if (_windowClosed) return;
		if (saveRisk)
		{
			SetDetails(RiskDetailsButton, notice);
			RiskAlert.Title = notice.Title;
			RiskAlert.Message = notice.Message;
			RiskAlert.Severity = notice.Severity;
			RiskAlert.IsOpen = true;
			return;
		}

		// Only a retry of the same operation may resolve its failure.
		var current = _notices.FirstOrDefault();
		_notices.RemoveAll(n => n.Task == notice.Task || n.Severity is InfoBarSeverity.Success or InfoBarSeverity.Informational);
		if (notice.Severity == InfoBarSeverity.Error)
			_notices.Insert(0, notice);
		else if (notice.Severity == InfoBarSeverity.Warning || _notices.Count == 0)
			_notices.Add(notice);
		if (!ReferenceEquals(current, _notices.FirstOrDefault())) DisplayNextNotice();
	}

	private void ClearNotices(bool keepCatalog = false)
	{
		_noticeDetails?.Hide();
		_notices.RemoveAll(n => !keepCatalog || n.Task != NoticeTask.Catalog);
		DisplayNextNotice();
	}

	private void ClearPreviewNotices()
	{
		_noticeDetails?.Hide();
		if (_notices.RemoveAll(n => n.Task is NoticeTask.Source or NoticeTask.Preview or NoticeTask.RestorePreview
			or NoticeTask.ExportExtras || n.Severity is InfoBarSeverity.Informational or InfoBarSeverity.Success) > 0)
			DisplayNextNotice();
	}

	private void ResolveNotice(NoticeTask task)
	{
		if (_notices.RemoveAll(n => n.Task == task) > 0) DisplayNextNotice();
	}

	private void DisplayNextNotice()
	{
		_noticeTimer?.Stop();
		_noticeTimer = null;
		ToastOpen.Visibility = Visibility.Collapsed;
		MessageDetailsButton.Visibility = Visibility.Collapsed;
		MessageDetailsButton.Tag = null;
		if (_notices.FirstOrDefault() is not { } notice)
		{
			NotificationToast.Visibility = Visibility.Collapsed;
			return;
		}

		ApplyNoticeColors();
		var error = notice.Severity == InfoBarSeverity.Error;
		AutomationProperties.SetLiveSetting(ToastText, error
			? Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive
			: Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
		ToastText.Text = notice.Title + L("：", ": ") + notice.Message.ReplaceLineEndings(" ");
		ToolTipService.SetToolTip(ToastText, ToastText.Text);
		SetDetails(MessageDetailsButton, notice);
		ToastOpen.Visibility = notice.Directory == null ? Visibility.Collapsed : Visibility.Visible;
		PositionNotice();
		NotificationToast.Visibility = Visibility.Visible;
		if (error) return;

		var seconds = notice.Severity == InfoBarSeverity.Warning ? 8 : 5;
		var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
		_noticeTimer = timer;
		timer.Tick += (_, _) =>
		{
			if (ReferenceEquals(timer, _noticeTimer)) DismissNotice();
		};
		timer.Start();
	}

	private void ApplyNoticeColors()
	{
		if (_notices.FirstOrDefault() is not { } notice) return;
		var (key, symbol) = notice.Severity switch
		{
			InfoBarSeverity.Error => ("NoticeError", "\uE783"),
			InfoBarSeverity.Warning => ("NoticeWarning", "\uE7BA"),
			InfoBarSeverity.Success => ("Transfer", "\uE73E"),
			_ => ("NoticeInfo", "\uE946")
		};
		var success = notice.Severity == InfoBarSeverity.Success;
		Brush Color(string suffix) => (Brush)Application.Current.Resources[key + suffix];
		NotificationToast.Background = Color(success ? "Muted" : "Fill");
		NotificationToast.BorderBrush = Color(success ? "Helper" : "Edge");
		ToastIcon.Glyph = symbol;
		MessageDetailsButton.Foreground = ToastIcon.Foreground = ToastText.Foreground = Color(success ? "Accent" : "Text");
	}

	private void ShowUpdateCard(AppUpdateInfo update)
	{
		UpdateTitle.Text = L($"发现新版本 {update.VersionText}", $"Update available: {update.VersionText}");
		var current = UpdateService.CurrentVersion.ToString(3);
		UpdateCurrentVersion.Text = L($"当前版本 {current}", $"Current version: {current}");
		UpdateChangesLabel.Text = L("本次更新", "What’s new");
		UpdateChanges.Text = ReleaseNotes.ForDisplay(update.Notes) ??
			L("此版本暂未提供更新说明。", "No release notes are available for this version.");
		UpdateLater.Content = L("稍后提醒", "Remind me later");
		UpdateDownload.Content = L("立即下载", "Download now");
		AutomationProperties.SetName(UpdateClose, AppLanguage.T("Dismiss notification"));
		ToolTipService.SetToolTip(UpdateClose, AppLanguage.T("Dismiss notification"));
		UpdateCard.Visibility = Visibility.Visible;
		PositionNotice();
	}

	private void DeferUpdate_Click(object sender, RoutedEventArgs e) => HideUpdateCard();

	private void HideUpdateCard()
	{
		UpdateCard.Visibility = Visibility.Collapsed;
		PositionNotice();
	}

	private void PositionNotice()
	{
		if (NotificationToast == null) return;
		var selected = WorkspaceTabs.SelectedItem;
		var offset = ReferenceEquals(selected, SavesTab) ? Math.Max(78, RestoreButton.ActualHeight + 36)
			: ReferenceEquals(selected, ReplaceTab) && ReviewPane.Visibility == Visibility.Visible
				? Math.Max(78, ReviewPane.ActualHeight + 14) : 14;
		if (ReferenceEquals(selected, ReplaceTab) && RecentPanel.ActualWidth > 0 &&
			(RightPane.ActualWidth - NotificationToast.ActualWidth) / 2 < RecentPanel.ActualWidth + 32)
			offset = Math.Max(offset, RecentPanel.ActualHeight + 24);
		if (UpdateCard?.Visibility == Visibility.Visible)
			offset = Math.Max(offset, UpdateCard.ActualHeight + 24);
		NotificationToast.Margin = new Thickness(16, 0, 16, offset);
	}

	private void DismissNotice()
	{
		if (_notices.Count > 0) _notices.RemoveAt(0);
		DisplayNextNotice();
	}

	private void ToastDismiss_Click(object sender, RoutedEventArgs e) => DismissNotice();

	private void ToastOpen_Click(object sender, RoutedEventArgs e)
	{
		if (_notices.FirstOrDefault()?.Directory is not string path) return;
		DismissNotice();
		try { OpenDirectory(path); }
		catch (Exception ex) { ShowError(L("无法打开目录", "Cannot open folder"), ex, NoticeTask.Open); }
	}

	private async void MessageDetails_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || _noticeDetails != null || sender is not Button { Tag: Notice { Detail: { } detail } notice }) return;
		var content = new StackPanel { Spacing = 12, MaxWidth = 460 };
		content.Children.Add(new TextBlock
		{
			Text = detail.Summary + L("", " ") + detail.Impact,
			TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
		});
		content.Children.Add(new TextBlock
		{
			Text = detail.Action, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
		});
		AddDetailsSection(content, L("自动备份位置", "Automatic backup location"), detail.BackupPath);
		if (!string.IsNullOrWhiteSpace(detail.Diagnostic))
		{
			content.Children.Add(new Expander
			{
				Header = L("排查信息", "Diagnostics"),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				Margin = new Thickness(0, 8, 0, 0),
				Content = new TextBlock { Text = detail.Diagnostic, TextWrapping = TextWrapping.Wrap,
					FontSize = 12, IsTextSelectionEnabled = true }
			});
		}
		var dialog = new ContentDialog
		{
			XamlRoot = RootGrid.XamlRoot,
			Title = notice.Title,
			Content = new ScrollViewer
			{
				Content = content, MaxHeight = 420, HorizontalScrollMode = ScrollMode.Disabled,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto
			},
			CloseButtonText = AppLanguage.T("Close"),
			DefaultButton = ContentDialogButton.Close
		};
		_noticeDetails = dialog;
		try { await dialog.ShowAsync(); }
		finally { _noticeDetails = null; }
	}
}
