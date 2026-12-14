using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using XgpSaveAssistant.Core;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;
using XgpSaveAssistant.Core.SaveSources;
using GameCatalog = XgpSaveAssistant.Core.Common.GameList;

namespace XgpSaveAssistant.App;

public sealed partial class MainWindow : Window
{
	private readonly XboxContainerRepository _repository = new();
	private readonly GameSaveSourceResolver _sources;
	private XboxAccountLabelResolver _accountLabels = new();
	private readonly OperationHistoryStore _operationHistory = new(OperationHistoryStore.DefaultPath);
	private readonly UpdateService _updateService = new();
	private readonly ObservableCollection<GameItem> _visibleGames = new();
	private List<UserItem> _users = new();
	private readonly ObservableCollection<PreviewItem> _preview = new();
	private readonly ObservableCollection<ExportPreviewItem> _exportPreview = new();
	private readonly List<GameItem> _allGames = new();
	private List<GameInfo> _registeredGames = new();
	private InstalledPackageNameCatalog _packageNames = InstalledPackageNameCatalog.Load();
	private GameSaveContext? _context;
	private TempWorkspace? _pendingWorkspace;
	private ImportPlan? _pendingPlan;
	private AppWindow? _appWindow;
	private readonly Windows.UI.ViewManagement.AccessibilitySettings _accessibility = new();
	private bool _busy;
	private UserItem? _selectedUser;
	private bool _supportsBatch;
	private bool _supportsExport;
	private bool _startupStarted;
	private CancellationTokenSource? _updateCheck;
	private bool CheckingForUpdates => _updateCheck != null;
	private bool _windowClosed;
	private bool _updateFailed;
	private AppUpdateInfo? _availableUpdate;
	private string? _downloadedInstallerPath;
	private CancellationTokenSource? _updateDownloadCancellation;
	private bool _enforcingMinimumSize;
	private int _minimumWidth;
	private int _minimumHeight;

	public MainWindow()
	{
		InitializeComponent();
		AppLanguage.Changed += AppLanguage_Changed;
		RootGrid.AddHandler(UIElement.DragOverEvent, new DragEventHandler(ReplaceArea_DragOver), true);
		RootGrid.AddHandler(UIElement.DropEvent, new DragEventHandler(ReplaceArea_Drop), true);
		RootGrid.ActualThemeChanged += (_, _) => ApplyNoticeColors();
		ReviewPane.SizeChanged += (_, _) => PositionNotice();
		RecentPanel.SizeChanged += (_, _) => PositionNotice();
		NotificationToast.SizeChanged += (_, _) => PositionNotice();
		UpdateCard.SizeChanged += (_, _) => PositionNotice();
		RightPane.SizeChanged += (_, _) => PositionNotice();
		RestoreButton.SizeChanged += (_, _) => PositionNotice();
		_sources = new GameSaveSourceResolver(new WgsGameSaveSource(_repository));
		GameList.ItemsSource = _visibleGames;
		LibraryList.ItemsSource = _visibleGames;
		_ = LoadBrandIconAsync();
		ExportPreviewList.ItemsSource = _exportPreview;
		ToolTipService.SetToolTip(OpenBackupsButton, IoExtensions.BackupOutput);
		Closed += MainWindow_Closed;
		WorkspaceTabs.SelectedItem = ReplaceTab;
		ConfigureWindow();
		ApplyLanguage();
	}

	private void WorkspaceTabs_SelectionChanged(object sender, SelectionChangedEventArgs args)
	{
		if (BackupPage == null) return;
		var selected = WorkspaceTabs.SelectedItem;
		ReplacePage.Visibility = ReferenceEquals(selected, ReplaceTab) ? Visibility.Visible : Visibility.Collapsed;
		ExportPage.Visibility = ReferenceEquals(selected, ExportTab) ? Visibility.Visible : Visibility.Collapsed;
		BackupPage.Visibility = ReferenceEquals(selected, SavesTab) ? Visibility.Visible : Visibility.Collapsed;
		PositionNotice();
	}

	private void ConfigureWindow()
	{
		var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
		var windowId = Win32Interop.GetWindowIdFromWindow(windowHandle);
		_appWindow = AppWindow.GetFromWindowId(windowId);
		ExtendsContentIntoTitleBar = true;
		SetTitleBar(TitleSurface);
		if (AppWindowTitleBar.IsCustomizationSupported())
			_appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
		TitleSurface.SizeChanged += (_, _) => QueueTitleLayout();
		SingleAccount.SizeChanged += (_, _) => QueueTitleLayout();
		UserButton.SizeChanged += (_, _) => QueueTitleLayout();
		ApplyTitleBarColors();
		RootGrid.RegisterPropertyChangedCallback(Panel.BackgroundProperty, (_, _) => ApplyTitleBarColors());
		Activated += (_, args) =>
		{
			if (args.WindowActivationState == WindowActivationState.Deactivated) return;
			ApplyTitleBarColors();
			QueueTitleLayout();
		};
		var iconPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
		if (File.Exists(iconPath)) _appWindow.SetIcon(iconPath);
		var display = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
		var workArea = display.WorkArea;
		var scale = Math.Max(1d, GetDpiForWindow(windowHandle) / 96d);

		_minimumWidth = Math.Min((int)Math.Round(980 * scale), Math.Max(760, workArea.Width - 32));
		_minimumHeight = Math.Min((int)Math.Round(640 * scale), Math.Max(560, workArea.Height - 32));
		var width = Math.Min((int)Math.Round(1180 * scale), workArea.Width - 48);
		var height = Math.Min((int)Math.Round(760 * scale), workArea.Height - 48);
		width = Math.Max(width, _minimumWidth);
		height = Math.Max(height, _minimumHeight);

		_appWindow.Resize(new SizeInt32(width, height));
		_appWindow.Move(new PointInt32(
			workArea.X + Math.Max(0, (workArea.Width - width) / 2),
			workArea.Y + Math.Max(0, (workArea.Height - height) / 2)));
		_appWindow.Changed += AppWindow_Changed;
		_appWindow.Closing += AppWindow_Closing;
	}

	private bool _titleLayoutQueued;

	private void QueueTitleLayout()
	{
		if (_titleLayoutQueued || _windowClosed || !TitleSurface.IsLoaded) return;
		_titleLayoutQueued = DispatcherQueue.TryEnqueue(() =>
		{
			_titleLayoutQueued = false;
			if (_windowClosed || _appWindow == null || TitleSurface.XamlRoot == null) return;
			var scale = TitleSurface.XamlRoot.RasterizationScale;
			CaptionSpace.Width = new GridLength(_appWindow.TitleBar.RightInset / scale);
			TitleSurface.UpdateLayout();

			// Reserve the native caption buttons. Only interactive controls receive client input.
			RectInt32 Bounds(FrameworkElement element)
			{
				var point = element.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point());
				return new RectInt32((int)Math.Floor(point.X * scale), (int)Math.Floor(point.Y * scale),
					(int)Math.Ceiling(element.ActualWidth * scale), (int)Math.Ceiling(element.ActualHeight * scale));
			}
			var regions = new[] { (FrameworkElement)SearchBox, UserButton, SingleAccount, RefreshButton }
				.Where(control => control.Visibility == Visibility.Visible && control.ActualWidth > 0 && control.ActualHeight > 0)
				.Select(Bounds).ToArray();
			InputNonClientPointerSource.GetForWindowId(_appWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, regions);
		});
	}

	private void ApplyTitleBarColors()
	{
		if (_windowClosed || _appWindow == null || !AppWindowTitleBar.IsCustomizationSupported()) return;
		var bar = _appWindow.TitleBar;
		if (_accessibility.HighContrast)
		{
			bar.BackgroundColor = bar.ButtonBackgroundColor = null;
			bar.InactiveBackgroundColor = bar.ButtonInactiveBackgroundColor = null;
			bar.ForegroundColor = bar.ButtonForegroundColor = null;
			bar.InactiveForegroundColor = bar.ButtonInactiveForegroundColor = null;
			bar.ButtonHoverBackgroundColor = bar.ButtonPressedBackgroundColor = null;
			bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = null;
			return;
		}
		if (RootGrid.Background is not SolidColorBrush chrome) return;
		var background = chrome.Color;
		bar.BackgroundColor = bar.ButtonBackgroundColor = background;
		bar.InactiveBackgroundColor = bar.ButtonInactiveBackgroundColor = background;
		bar.ForegroundColor = bar.ButtonForegroundColor = Colors.White;
		bar.InactiveForegroundColor = bar.ButtonInactiveForegroundColor = ColorHelper.FromArgb(255, 184, 196, 196);
		bar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(255, 51, 61, 64);
		bar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(255, 67, 77, 80);
		bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Colors.White;
	}

	private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
	{
		if (!_committing) return;
		args.Cancel = true;
		SetProgress(L("正在保护存档，请在写入完成后关闭。", "Wait for the save operation to finish before closing."));
	}

	private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
	{
		if (!args.DidSizeChange || _enforcingMinimumSize) return;
		var current = sender.Size;
		var width = Math.Max(current.Width, _minimumWidth);
		var height = Math.Max(current.Height, _minimumHeight);
		if (width == current.Width && height == current.Height) return;

		_enforcingMinimumSize = true;
		try
		{
			sender.Resize(new SizeInt32(width, height));
		}
		finally
		{
			_enforcingMinimumSize = false;
		}
	}

	private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
	{
		if (_startupStarted || _windowClosed) return;
		_startupStarted = true;
		TitleSurface.XamlRoot.Changed += TitleRootChanged;
		QueueTitleLayout();
		if (Environment.GetEnvironmentVariable("XGP_SAVE_ASSISTANT_CLIENT_DEMO") == "1")
		{
			LoadDemoState();
			return;
		}
		_ = CheckForUpdatesAsync(showLatest: false);
		await RefreshGamesAsync();
	}

	private void OpenInstructions_Click(object sender, RoutedEventArgs e)
	{
		var fileName = AppLanguage.IsChinese ? "使用说明.txt" : "Instructions.txt";
		var path = Path.Combine(ResolvePackageRoot(), AppLanguage.IsChinese ? fileName : Path.Combine("App", fileName));
		try
		{
			if (File.Exists(path))
			{
				Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
				ResolveNotice(NoticeTask.Open);
			}
			else ShowWarning(AppLanguage.C("找不到使用说明"), new(AppLanguage.C("当前目录没有使用说明文件。"),
				L("其他功能仍可使用。", "Other features still work."),
				L("重新解压完整便携包并保留 App 文件夹。", "Extract the complete package, including App.")), NoticeTask.Open);
		}
		catch (Exception ex) { ShowError(L("无法打开使用说明", "Cannot open instructions"), ex, NoticeTask.Open); }
	}

	private async void About_Click(object sender, RoutedEventArgs e)
	{
		var content = new StackPanel { Spacing = 8, MaxWidth = 560 };
		content.Children.Add(new TextBlock
		{
			Text = AppLanguage.F("Version: {0}", UpdateService.CurrentVersion.ToString(3)),
			TextWrapping = TextWrapping.Wrap
		});
		content.Children.Add(new TextBlock { Text = AppLanguage.T("About description"), TextWrapping = TextWrapping.Wrap });
		var github = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
		github.Children.Add(new TextBlock
		{
			Text = AppLanguage.T("GitHub:"),
			VerticalAlignment = VerticalAlignment.Center
		});
		github.Children.Add(new HyperlinkButton
		{
			Content = "github.com/EarlyQC/XgpSaveAssistant",
			NavigateUri = new Uri("https://github.com/EarlyQC/XgpSaveAssistant"),
			Padding = new Thickness(0),
			HorizontalAlignment = HorizontalAlignment.Left
		});
		content.Children.Add(github);
		var dialog = new ContentDialog
		{
			XamlRoot = RootGrid.XamlRoot,
			Title = AppLanguage.T("About XGP Save Assistant"),
			Content = content,
			CloseButtonText = AppLanguage.T("Close"),
			DefaultButton = ContentDialogButton.Close
		};
		await dialog.ShowAsync();
	}

	private static string ResolvePackageRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		return string.Equals(directory.Name, "App", StringComparison.OrdinalIgnoreCase) && directory.Parent != null
			? directory.Parent.FullName
			: directory.FullName;
	}

	private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
	{
		await CheckForUpdatesAsync(showLatest: true);
	}

	private async Task CheckForUpdatesAsync(bool showLatest)
	{
		// A startup scan can still be loading the selected game. It must not suppress
		// the update check, or let a late network response unlock the workspace.
		if (CheckingForUpdates || _updateDownloadCancellation != null || _windowClosed) return;
		using var check = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		_updateCheck = check;
		RefreshUpdateMenu();
		try
		{
			var release = await _updateService.CheckAsync(check.Token);
			if (_windowClosed) return;
			var current = UpdateService.CurrentVersion;
			var update = release != null && ReleaseVersionPolicy.IsUpgrade(current, release.Version) ? release : null;
			if (_availableUpdate?.Version != update?.Version ||
				!string.Equals(_availableUpdate?.Sha256, update?.Sha256, StringComparison.OrdinalIgnoreCase))
			{
				_downloadedInstallerPath = null;
				_updateFailed = false;
			}
			_availableUpdate = update;
			if (string.IsNullOrWhiteSpace(update?.DownloadUrl))
				HideUpdateCard();
			else if (!showLatest || UpdateCard.Visibility == Visibility.Visible)
				ShowUpdateCard(update);
			if (!showLatest) return;
			ResolveNotice(NoticeTask.CheckUpdate);
			if (update == null)
				ShowSuccess(AppLanguage.C("检查更新"), L($"当前版本 {current.ToString(3)}，暂无可用更新", $"No updates available for {current.ToString(3)}"));
			else if (string.IsNullOrWhiteSpace(update.DownloadUrl))
				ShowWarning(AppLanguage.C("发现新版本"), new(AppLanguage.C("当前没有可用的更新安装包"),
					L("当前版本可继续使用。", "You can continue using this version."),
					L("稍后在“更多”中重新检查更新。", "Check again later from More.")), NoticeTask.CheckUpdate);
			else if (UpdateCard.Visibility != Visibility.Visible)
				ShowSuccess(AppLanguage.C("发现新版本"), L($"可在“更多”中更新至 {update.VersionText}", $"Update to {update.VersionText} in More"));
		}
		catch (Exception ex)
		{
			if (showLatest && !_windowClosed) ShowError(AppLanguage.C("检查更新失败"), ex, NoticeTask.CheckUpdate);
		}
		finally
		{
			_updateCheck = null;
			if (!_windowClosed) RefreshUpdateMenu();
		}
	}

	private void RefreshUpdateMenu()
	{
		var version = _availableUpdate?.VersionText;
		var available = !string.IsNullOrWhiteSpace(_availableUpdate?.DownloadUrl);
		UpdateDot.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
		UpdateActionMenuItem.Visibility = _availableUpdate == null ? Visibility.Collapsed : Visibility.Visible;
		UpdateActionMenuItem.IsEnabled = available && !CheckingForUpdates && _updateDownloadCancellation == null;
		UpdateDownload.IsEnabled = !_busy && UpdateActionMenuItem.IsEnabled;
		UpdateActionMenuItem.Text = !available ? L($"{version} 暂无安装包", $"No installer for {version}") :
			_downloadedInstallerPath != null ? L($"重启并安装 {version}", $"Restart and install {version}") :
			_updateFailed ? L($"重新下载 {version}", $"Retry download {version}") :
			L($"下载更新 {version}", $"Download update {version}");
		CheckUpdatesMenuItem.IsEnabled = !CheckingForUpdates && _updateDownloadCancellation == null;
		CheckUpdatesMenuItem.Text = CheckingForUpdates ? L("正在检查更新…", "Checking for updates…") : AppLanguage.T("Check for updates");
		var label = AppLanguage.T("More");
		if (available) label += L($" · 可更新至 {version}", $" · Update to {version}");
		ToolTipService.SetToolTip(MoreButton, label);
		Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MoreButton, label);
	}

	private async void UpdateAction_Click(object sender, RoutedEventArgs e)
	{
		if (_availableUpdate is not { } update || _busy || CheckingForUpdates || _windowClosed || _updateDownloadCancellation != null ||
			string.IsNullOrWhiteSpace(update.DownloadUrl) || !ReleaseVersionPolicy.IsUpgrade(UpdateService.CurrentVersion, update.Version)) return;
		HideUpdateCard();
		if (_downloadedInstallerPath is string installer)
		{
			try
			{
				if (!await AllowDiscardAsync() || _busy || _windowClosed) return;
				_updateService.ValidateDownloadedInstaller(update, installer);
				if (!await ConfirmAsync(AppLanguage.C("确认更新"),
					L($"确认重启并安装 {update.VersionText}？", $"Restart and install {update.VersionText}?"),
					AppLanguage.T("Restart now"))) return;
				if (!_busy && !_windowClosed && ReferenceEquals(_availableUpdate, update))
					_updateService.LaunchUpdater(update, installer, AppLanguage.Language);
			}
			catch (Exception ex) { ShowUpdateError(ex); }
			return;
		}
		using var download = new CancellationTokenSource();
		_updateDownloadCancellation = download;
		_updateFailed = false;
		SetBusy(true, AppLanguage.C("正在下载更新..."));
		try
		{
			var progress = new Progress<double>(value =>
			{
				if (!_windowClosed && ReferenceEquals(download, _updateDownloadCancellation))
					SetProgress(AppLanguage.F("Downloading update {0}%", Math.Round(value)));
			});
			_downloadedInstallerPath = await _updateService.DownloadAsync(update, progress, download.Token);
			if (_windowClosed) return;
			SetStatus(AppLanguage.T("Update is ready"));
			ShowSuccess(AppLanguage.T("Update is ready"), L("在“更多”中重启并安装", "Restart and install from More"), task: NoticeTask.Update);
		}
		catch (Exception ex) { if (!_windowClosed) ShowUpdateError(ex); }
		finally
		{
			_updateDownloadCancellation = null;
			if (!_windowClosed)
			{
				RefreshUpdateMenu();
				SetBusy(false);
			}
		}
	}

	private void ShowUpdateError(Exception exception)
	{
		_downloadedInstallerPath = null;
		_updateFailed = true;
		RefreshUpdateMenu();
		ShowError(AppLanguage.C("更新失败"), exception, NoticeTask.Update);
	}

	private void TitleRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => QueueTitleLayout();

	private void MainWindow_Closed(object sender, WindowEventArgs args)
	{
		_windowClosed = true;
		_updateCheck?.Cancel();
		if (TitleSurface.XamlRoot != null) TitleSurface.XamlRoot.Changed -= TitleRootChanged;
		_updateDownloadCancellation?.Cancel();
		AppLanguage.Changed -= AppLanguage_Changed;
		_noticeTimer?.Stop();
		ClearPendingPlan();
		if (_appWindow != null) _appWindow.Changed -= AppWindow_Changed;
		if (_appWindow != null) _appWindow.Closing -= AppWindow_Closing;
	}

	private async Task RefreshGamesAsync()
	{
		if (_busy) return;
		var selected = (GameList.SelectedItem as GameItem)?.Package;
		if (!await AllowDiscardAsync()) return;
		_preferredDir = _context?.UserContainer.Dir;
		SetBusy(true, AppLanguage.C("正在扫描游戏..."));
		RiskAlert.IsOpen = false;
		ClearNotices();
		try
		{
			ClearPendingPlan();
			_context = null;
			_supportsBatch = false;
			_supportsExport = false;
			_repository.OverrideWgsPath = null;
			SetAccounts(new(), null);
			_exportPreview.Clear();
			GameList.SelectedItem = null;
			Workspace.Visibility = Visibility.Collapsed;
			EmptyState.Visibility = Visibility.Visible;

			var result = await Task.Run(() =>
			{
				var catalog = GameCatalog.ReadEffectiveGameCatalog(AppLanguage.Culture);
				var registered = catalog.Games;
				var packageNames = InstalledPackageNameCatalog.Load();
				var inspections = _sources.Wgs.InspectPackages();
				var saveGames = GameCatalog.DiscoverUserGames(registered, _sources, inspections)
					.Select(x => GameDisplayNameResolver.ResolveUnregistered(x, packageNames.Find))
					.ToList();
				var games = GamePresenceDiscovery.Merge(registered, saveGames, packageNames.Games, inspections);
				return (registered, games, packageNames, catalog.Warning);
			});

			_accountLabels = new XboxAccountLabelResolver();
			_registeredGames = result.registered;
			_packageNames = result.packageNames;
			_allGames.Clear();
			_allGames.AddRange(result.games.Select(x => new GameItem(
				x.Game,
				null,
				x.IsInstalled,
				x.SaveState,
				_operationHistory.FindReplacement(x.Game.Package), _packageNames.FindLogo(x.Game.Package))));
			RefreshGameList();
			GameCountText.Text = _allGames.Count.ToString();
			var saveCount = _allGames.Count(x => x.HasLocalSave);
			SetStatus(_allGames.Count == 0
				? AppLanguage.C("未检测到游戏")
				: AppLanguage.F("Detected {0} games, {1} with local saves", _allGames.Count, saveCount));
			if (!string.IsNullOrWhiteSpace(result.Warning))
			{
				var backup = result.Warning.Contains("上一次有效备份");
				ShowWarning(AppLanguage.C("本机游戏配置异常"), new(
					backup ? L("已改用上一次有效的配置。", "Using the last valid configuration.")
						: L("仅加载了内置配置。", "Only bundled settings were loaded."),
					L("部分游戏的识别结果可能不同，游戏存档未改动。", "Game detection may differ. Saves are unchanged."),
					L("保留原配置，检查本机配置文件和访问权限后刷新。", "Keep the original configuration. Check the file and permissions, then refresh.")), NoticeTask.Catalog);
			}
			else if (_allGames.Count == 0)
				ShowNotice(new(NoticeTask.Scan, AppLanguage.C("未检测到游戏"), L("确认游戏已安装并在本机保存过进度，然后刷新。", "Install a game, save locally and refresh."), InfoBarSeverity.Informational));
		}
		catch (Exception ex)
		{
			_allGames.Clear();
			RefreshGameList();
			SetStatus(AppLanguage.C("扫描游戏失败"));
			ShowError(AppLanguage.C("扫描游戏失败"), ex, NoticeTask.Scan);
			return;
		}
		finally
		{
			SetBusy(false);
		}
		GameList.SelectedItem = _visibleGames.FirstOrDefault(g => g.Package == selected)
			?? _visibleGames.FirstOrDefault(g => g.HasLocalSave) ?? _visibleGames.FirstOrDefault();
	}

	private void RefreshGameList()
	{
		var previous = GameList.SelectedItem as GameItem;
		_filtering = true;
		try
		{
			_visibleGames.Clear();
			foreach (var item in _allGames) _visibleGames.Add(item);
			if (previous != null && _visibleGames.Contains(previous)) GameList.SelectedItem = previous;
			GameCountText.Text = _visibleGames.Count.ToString();
			SearchBox.Text = "";
			SearchBox.ItemsSource = null;
		}
		finally { _filtering = false; }
	}

	private List<GameItem> Matches(string query) => _allGames.Where(x =>
		x.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
		x.Package.Contains(query, StringComparison.OrdinalIgnoreCase) ||
		x.Game.Names?.Values.Any(n => n.Contains(query, StringComparison.CurrentCultureIgnoreCase)) == true).ToList();

	private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
	{
		if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
		var query = sender.Text.Trim();
		sender.ItemsSource = query.Length == 0 ? null : Matches(query);
	}

	private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
	{
		var game = args.ChosenSuggestion as GameItem;
		if (game == null)
		{
			var results = Matches(args.QueryText.Trim());
			if (results.Count != 1)
			{
				sender.ItemsSource = results;
				sender.IsSuggestionListOpen = results.Count > 0;
				if (results.Count == 0) SetStatus(L("未找到匹配的游戏", "No matching game"));
				return;
			}
			game = results[0];
		}
		ChooseGame(game);
	}

	private void LibraryFlyout_Opening(object sender, object args)
	{
		foreach (var game in _visibleGames)
			game.LibraryCheck = ReferenceEquals(game, GameList.SelectedItem) ? Visibility.Visible : Visibility.Collapsed;
		if (GameList.SelectedItem != null) LibraryList.ScrollIntoView(GameList.SelectedItem);
	}

	private void LibraryList_Click(object sender, ItemClickEventArgs args)
	{
		LibraryFlyout.Hide();
		if (args.ClickedItem is GameItem game) ChooseGame(game);
	}

	private void ChooseGame(GameItem game)
	{
		if (_busy || !_visibleGames.Contains(game)) return;
		SearchBox.Text = "";
		GameList.SelectedItem = game;
		GameList.ScrollIntoView(game);
	}

	private async Task LoadBrandIconAsync()
	{
		try
		{
			using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "app.ico"));
			using var stream = input.AsRandomAccessStream();
			var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
			var frame = await decoder.GetFrameAsync(0);
			for (uint i = 1; i < decoder.FrameCount && frame.PixelWidth < 64; i++)
				frame = await decoder.GetFrameAsync(i);
			using var pixels = await frame.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
				Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
			var icon = new Microsoft.UI.Xaml.Media.Imaging.SoftwareBitmapSource();
			await icon.SetBitmapAsync(pixels);
			BrandImage.Source = icon;
		}
		catch { BrandImage.Visibility = Visibility.Collapsed; }
	}

	private void LoadDemoState()
	{
		_busy = true;
		var samples = new[]
		{
			new GameItem(new GameInfo("Forza Horizon 5", "Microsoft.624F8B84B80_8wekyb3d8bbwe", "forza", null), null, true, LocalSaveState.Available, null),
			new GameItem(new GameInfo("Sea of Stars", "SabotageStudio.SeaofStars_p3aneehax6csy", "1cnf", null), null, true, LocalSaveState.Available, null),
			new GameItem(new GameInfo("Palworld", "PocketpairInc.Palworld_ad4psfrxyesvt", "palworld", null), null, true, LocalSaveState.Available, null)
		};
		_allGames.AddRange(samples);
		RefreshGameList();
		_filtering = true;
		GameList.SelectedIndex = 0;
		_filtering = false;
		GameCountText.Text = samples.Length.ToString();
		_users.Add(CreateUserItem(new UserContainerFolder("00000001", @"C:\Demo\wgs\00000001_1")));
		SetAccounts(_users, _users[0]);
		SelectedGameName.Text = samples[0].Name;
		SaveSummary.Text = L("8 个文件", "8 files");
		UpdateSelectedGameStatus(samples[0]);
		TargetCountText.Text = AppLanguage.F("{0} exportable files", 8);
		_preview.Add(new PreviewItem("Profile/ProfileData", ImportPreviewStatus.Replace, "Player/Profile/ProfileData", "12 KB", "14 KB", ""));
		_preview.Add(new PreviewItem("SaveGame/Slot01.sav", ImportPreviewStatus.Replace, "Player/SaveGame/Slot01.sav", "5.4 MB", "5.9 MB", ""));
		_preview.Add(new PreviewItem("Settings/UserSettings", ImportPreviewStatus.Keep, null, "12 KB", "", ""));
		_exportPreview.Add(new ExportPreviewItem("Profile/ProfileData"));
		_exportPreview.Add(new ExportPreviewItem("SaveGame/Slot01.sav"));
		_exportPreview.Add(new ExportPreviewItem("SaveGame/Slot02.sav"));
		_exportPreview.Add(new ExportPreviewItem("SaveGame/AutoSave01.sav"));
		_exportPreview.Add(new ExportPreviewItem("SaveGame/AutoSave02.sav"));
		_exportPreview.Add(new ExportPreviewItem("Settings/UserSettings"));
		_exportPreview.Add(new ExportPreviewItem("Settings/GraphicsSettings"));
		_exportPreview.Add(new ExportPreviewItem("Profile/PlayerStats"));
		UpdatePreviewCounts();
		SourcePathBox.Text = @"D:\Saves\ForzaHorizon5.zip";
		_supportsBatch = true;
		Workspace.Visibility = Visibility.Visible;
		EmptyState.Visibility = Visibility.Collapsed;
		_busy = false;
		SetBusy(false);
		BrowseSourceButton.IsEnabled = false;
		ApplyButton.IsEnabled = false;
		ExportButton.IsEnabled = false;
		ShowNotice(new(NoticeTask.General, AppLanguage.C("视觉检查模式"), AppLanguage.C("演示数据不会读取或写入真实存档。"), InfoBarSeverity.Informational));
		SetStatus(AppLanguage.C("视觉检查模式"));
	}

	private void ChineseLanguage_Click(object sender, RoutedEventArgs e) => AppLanguage.Set("zh-CN");

	private void EnglishLanguage_Click(object sender, RoutedEventArgs e) => AppLanguage.Set("en-US");

	private void AppLanguage_Changed(object? sender, EventArgs e)
	{
		ApplyLanguage();
		_packageNames = InstalledPackageNameCatalog.Load();
		foreach (var game in _allGames) game.ApplyLanguage(_packageNames);
		RefreshGameList();
		if (GameList.SelectedItem is GameItem selectedGame)
		{
			SelectedGameName.Text = selectedGame.Name;
			UpdateSelectedGameStatus(selectedGame);
		}
		if (_notices.FirstOrDefault()?.Severity is InfoBarSeverity.Success or InfoBarSeverity.Informational) DismissNotice();
	}

	private void ApplyLanguage()
	{
		void Name(DependencyObject element, string title) =>
			Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, AppLanguage.T(title));
		Name(RefreshButton, "Rescan games");
		Name(MoreButton, "More");
		Name(ToastDismiss, "Dismiss notification");
		Name(SearchBox, "Search games or package names");
		Name(GameList, "Xbox games");
		Name(CustomPathButton, "Add WGS path...");
		Name(UserButton, "Save account");
		Name(ExportMode, L("导出格式", "Export format"));
		Title = AppLanguage.T("XGP Save Assistant");
		AppTitleText.Text = AppLanguage.T("XGP Save Assistant");
		RiskDetailsButton.Content = MessageDetailsButton.Content = AppLanguage.T("View details");
		ToastOpen.Content = L("打开文件夹", "Open folder");
		ToolTipService.SetToolTip(ToastDismiss, AppLanguage.T("Dismiss notification"));
		RefreshButton.SetValue(ToolTipService.ToolTipProperty, AppLanguage.T("Rescan games"));
		RefreshUpdateMenu();
		if (UpdateCard.Visibility == Visibility.Visible && _availableUpdate is { } update)
			ShowUpdateCard(update);
		InstructionsMenuItem.Text = AppLanguage.T("Instructions");
		LanguageMenuItem.Text = AppLanguage.T("Language");
		ChineseLanguageMenuItem.Text = AppLanguage.IsChinese ? "简体中文 ✓" : "简体中文";
		EnglishLanguageMenuItem.Text = AppLanguage.IsChinese ? "English" : "English ✓";
		AboutMenuItem.Text = AppLanguage.T("About");
		ToolTipService.SetToolTip(CustomPathButton, AppLanguage.T("Add WGS path..."));
		SetAccounts(_users, _selectedUser);
		GamesHeadingText.Text = L("游戏库", "Library");
		FolderText.Text = L("存档目录", "Save folder");
		ChangedText.Text = L("待替换", "To replace");
		SameText.Text = L("内容相同", "Identical");
		ExtraText.Text = L("未匹配", "Unmatched");
		ArchiveExtraText.Text = L("另存未匹配文件", "Save unmatched files");
		RematchText.Text = L("重新匹配", "Match again");
		BackToReview.Content = L("返回预览", "Back to preview");
		CancelReview.Content = AppLanguage.T("Cancel");
		RecentTitle.Text = L("最近备份", "Latest backup");
		LocalEmpty.Text = L("暂无可显示的存档", "No saves to show");
		SearchBox.PlaceholderText = AppLanguage.T("Search games or package names");
		EmptyTitleText.Text = AppLanguage.T("Select a game to begin");
		EmptyDescriptionText.Text = AppLanguage.T("View installation, configuration, and local save status");
		ReplaceLabel.Text = AppLanguage.T("Replace");
		ExportLabel.Text = AppLanguage.T("Export");
		SavesLabel.Text = L("备份", "Backups");
		ChooseFileText.Text = L("选择文件", "Choose file");
		ChooseFolderText.Text = L("选择文件夹", "Choose folder");
		Name(BrowseSourceButton, ChooseFileText.Text);
		Name(BrowseFolderButton, ChooseFolderText.Text);
		Name(LibraryButton, GamesHeadingText.Text);
		Name(ReplaceTab, ReplaceLabel.Text);
		Name(ExportTab, ExportLabel.Text);
		Name(SavesTab, SavesLabel.Text);
		Name(FolderLink, FolderText.Text);
		Name(ArchiveExtraButton, ArchiveExtraText.Text);
		ExportButton.Content = L("导出", "Export");
		ModeZip.Content = L("ZIP 压缩包", "ZIP archive");
		ModeFiles.Content = L("普通文件夹", "PC files");
		ExportTypeHeaderText.Text = AppLanguage.T("Type");
		ExportPathHeaderText.Text = AppLanguage.T("Export path");
		OpenSaveButton.Content = L("存档目录", "Save folder");
		BackupTitleText.Text = L("自动备份", "Automatic backups");
		BackupEmpty.Text = L("当前账户暂无备份", "No backups for this account");
		BackupExportButton.Content = L("导出 ZIP", "Export ZIP");
		RestoreButton.Content = L("预览恢复", "Preview restore");
		OpenBackupsButton.Content = L("备份目录", "Backup folder");
		ToolTipService.SetToolTip(ClearSourceButton, L("取消预览", "Discard preview"));
		Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ClearSourceButton, L("取消预览", "Discard preview"));
		EmptyDescriptionText.Text = "";
		SetStatus(AppLanguage.T("Ready"));
		SetDropState();
		UpdatePreviewCounts();
		UpdateBackups();
	}

	private async void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_busy || _filtering) return;
		if (_pendingPlan != null && e.RemovedItems.FirstOrDefault() is GameItem previous)
		{
			var requested = GameList.SelectedItem as GameItem;
			_filtering = true;
			GameList.SelectedItem = previous;
			_filtering = false;
			if (requested != null && await AllowDiscardAsync())
			{
				ClearPendingPlan();
				ChooseGame(requested);
			}
			else GameList.ScrollIntoView(previous);
			return;
		}
		if (GameList.SelectedItem is not GameItem item)
		{
			ResetSelection();
			Workspace.Visibility = Visibility.Collapsed;
			EmptyState.Visibility = Visibility.Visible;
			return;
		}

		var loadSelectedUser = false;
		SetBusy(true, AppLanguage.C("正在读取存档账户..."));
		ClearNotices(keepCatalog: true);
		try
		{
			ResetSelection();
			_repository.OverrideWgsPath = item.OverrideWgsPath;
			SelectedGameName.Text = item.Name;
			ToolTipService.SetToolTip(SelectedGameName, item.Package);
			UpdateSelectedGameStatus(item);
			Workspace.Visibility = Visibility.Visible;
			EmptyState.Visibility = Visibility.Collapsed;
			SetAccounts(new(), null);
			TargetCountText.Text = item.SaveState switch
			{
				LocalSaveState.Available => AppLanguage.C("正在读取本地存档"),
				LocalSaveState.Missing => AppLanguage.C("未发现本地存档"),
				_ => item.SummaryStatusLabel
			};

			if (!item.HasLocalSave)
			{
				PreviewHint.Text = AppLanguage.C("尚未发现可用存档");
				if (item.SaveState == LocalSaveState.Unreadable)
				{
					PreviewHint.Text = item.SummaryStatusLabel;
					ShowWarning(item.SummaryStatusLabel, new(
						L("助手无法访问这个游戏的存档目录或文件。", "The save folder or files for this game could not be accessed."),
						L("存档未改动，其他游戏仍可使用。", "Saves are unchanged. Other games remain available."),
						L("退出游戏，等待 Xbox 同步完成后刷新。若仍无法读取，请确认当前账户可访问原存档目录。不要删除存档或更改系统权限。",
							"Close the game, wait for Xbox sync and refresh. If this persists, check that your account can access the original save folder. Do not delete saves or change system permissions.")),
						NoticeTask.Read, saveRisk: true);
					SetStatus(item.SummaryStatusLabel);
					return;
				}
				if (item.SaveState == LocalSaveState.Invalid)
				{
					ShowWarning(AppLanguage.C("存档结构异常"), new(
						L("发现了存档目录，但无法读取有效的存档。", "A save folder was found, but its contents could not be read."),
						L("索引可能不完整，或还没有可读的文件。助手没有修改存档。", "The index may be incomplete or no files are readable. Saves were not changed."),
						L("请勿删除存档目录。核对账户，等游戏同步结束并退出后再刷新。", "Keep the save folder. Check the account, wait for sync, exit the game and refresh.")),
						NoticeTask.Read, saveRisk: true);
					SetStatus(AppLanguage.T("Ready"));
					return;
				}
				var create = L("请先启动游戏并保存一次，退出游戏后刷新。", "Save once in the game, exit and refresh.");
				if (item.IsConfigured)
					ShowNotice(new(NoticeTask.Read, AppLanguage.C("游戏已安装，尚未发现存档"), create, InfoBarSeverity.Informational));
				else
					ShowWarning(AppLanguage.C("游戏已安装，但尚未配置"), new(
						L("尚未发现本地存档。", "No local save was found."),
						L("有本地存档后，助手才能尝试识别文件格式。", "Local saves are needed to detect the file format."), create), NoticeTask.Read);
				SetStatus(AppLanguage.IsChinese ? $"{item.Name} 已安装，未发现本地存档" : $"{item.Name} is installed, but no local save was found");
				return;
			}

			var source = _sources.Resolve(item.Game);
			var locations = await Task.Run(() => Accounts(source, item));
			if (locations.Count == 0)
				throw new InvalidDataException("尚未找到可用存档，请先启动游戏并完成一次存档。");
			var active = locations.Where(x => _accountLabels.IsCurrent(x.Location)).ToList();
			var preferred = locations.FirstOrDefault(x => x.Location.Dir == _preferredDir);
			_preferredDir = null;
			SetAccounts(locations, preferred ?? (locations.Count == 1 ? locations[0] :
				active.Count == 1 ? active[0] : null));
			loadSelectedUser = _selectedUser != null;
			SetStatus(AppLanguage.F("Read {0} save accounts", locations.Count));
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("读取存档失败"), ex, NoticeTask.Read);
		}
		finally
		{
			SetBusy(false);
		}
		if (loadSelectedUser) await LoadSelectedUserAsync();
	}

	private void SetAccounts(List<UserItem> users, UserItem? selected)
	{
		_users = users;
		QueueTitleLayout();
		_selectedUser = selected;
		SingleAccount.Visibility = users.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
		UserButton.Visibility = users.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
		SingleUserName.Text = selected == null ? "" : _accountLabels.ShortName(selected.Location);
		ToolTipService.SetToolTip(SingleUserName, selected?.Label);
		SelectedUserText.Text = selected == null ? L("选择存档账户", "Choose account") :
			users.Count(u => u.Location.UserTag == selected.Location.UserTag) == 1 ? SingleUserName.Text : selected.Label;
		ToolTipService.SetToolTip(UserButton, selected?.Label ?? SelectedUserText.Text);
		UserMenu.Items.Clear();
		if (users.Count < 2) return;
		foreach (var user in users)
		{
			var option = new MenuFlyoutItem { Text = user.Label, Tag = user };
			if (ReferenceEquals(user, selected)) option.Icon = new FontIcon { Glyph = "\uE73E" };
			ToolTipService.SetToolTip(option, user.Label);
			option.Click += SelectAccount_Click;
			UserMenu.Items.Add(option);
		}
	}

	private async void SelectAccount_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || sender is not MenuFlyoutItem { Tag: UserItem requested } || ReferenceEquals(requested, _selectedUser)) return;
		if (!await AllowDiscardAsync() || _busy || !_users.Any(u => ReferenceEquals(u, requested))) return;
		SetAccounts(_users, requested);
		await LoadSelectedUserAsync();
	}

	private async Task LoadSelectedUserAsync()
	{
		_exportPreview.Clear();
		if (_selectedUser is not UserItem user || GameList.SelectedItem is not GameItem game) return;
		SetBusy(true, AppLanguage.C("正在解析 WGS 结构..."));
		try
		{
			ResetSelection();
			game.SetLastReplacement(_operationHistory.FindReplacement(game.Package, user.Location.UserTag));
			var source = _sources.Resolve(game.Game);
			var context = await Task.Run(() => source.CreateContext(game.Game, user.Location));
			var structure = SaveStructureAnalyzer.Inspect(context);
			if (game.Game is UnregisteredGameInfo && structure.IsDetected)
				context = context with { Game = structure.ApplyDetectedConfiguration(context.Game) };
			_context = context;
			game.SetCurrentStructureFingerprint(structure.Fingerprint);
			GameConfigurationUpdate? promotedConfiguration = null;
			Exception? configurationError = null;
			var configurationNameCanceled = false;
			if (game.IsLocallyVerified && !game.IsConfigured)
			{
				var names = await RequestVerifiedGameNamesAsync(game);
				if (names == null)
				{
					configurationNameCanceled = true;
				}
				else try
				{
					promotedConfiguration = await PromoteVerifiedConfigurationAsync(game, names);
					context = context with { Game = promotedConfiguration.Game };
					_context = context;
				}
				catch (Exception ex)
				{
					configurationError = ex;
				}
			}
			UpdateSelectedGameStatus(game);
			UpdateSaveInfo(context);
			var targetCount = context.PgsSnapshot?.Files.Count ?? context.Containers.Sum(x => x.Files.Count);
			TargetCountText.Text = AppLanguage.IsChinese
				? $"{targetCount} 个 {context.Source.ToUpperInvariant()} 文件"
				: $"{targetCount} {context.Source.ToUpperInvariant()} files";
			await LoadExportPreviewAsync(context);
			var operations = GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context);
			_supportsBatch = _exportPreview.Count > 0 && structure.IsDetected && context.PgsSnapshot == null &&
				operations.Any(x => x.Definition.Id == "replace-entries");
			_supportsExport = _exportPreview.Count > 0;
			game.SetCapabilities(_supportsBatch, _supportsExport);
			if (!_supportsBatch && _supportsExport && ReferenceEquals(WorkspaceTabs.SelectedItem, ReplaceTab))
				WorkspaceTabs.SelectedItem = ExportTab;
			try { await LoadBackupsAsync(context); }
			catch (Exception ex) { ShowError(L("备份读取失败", "Cannot read backups"), ex, NoticeTask.Backups); }
			if (configurationError != null)
				ShowWarning(AppLanguage.C("验证记录有效，但配置更新失败"), PlayerNotice.Failure(NoticeTask.Configuration, configurationError, AppLanguage.IsChinese), NoticeTask.Configuration);
			else if (configurationNameCanceled)
				ShowWarning(AppLanguage.C("尚未更新游戏配置"), new(AppLanguage.C("确认中英文名称后才能保存本机游戏配置。"),
					L("已保存的读档验证不受影响。", "Saved verification is unchanged."),
					L("重新选择游戏，核对两个名称后确认。", "Reselect the game and confirm both names.")), NoticeTask.Configuration);
			else if (promotedConfiguration != null)
				ShowSuccess(AppLanguage.C("已更新游戏配置"), AppLanguage.C("本机验证结果已持久保存，后续版本会自动读取。"), task: NoticeTask.Configuration);
			else if (!_supportsExport && !_supportsBatch && !_notices.Any(n => n.Severity == InfoBarSeverity.Error))
				ShowWarning(L("暂无可用操作", "No available actions"), new(
					L("暂时无法识别可用的存档文件。", "Could not identify usable saves."),
					L("当前不能导出或替换，存档未改动。", "Export and replacement are unavailable. Saves are unchanged."),
					L("核对账户，保存游戏并退出后刷新。若仍无法识别，当前格式可能不受支持。", "Check the account, save, exit and refresh. This format may not be supported.")), NoticeTask.Read);
			if (_supportsBatch || _supportsExport)
				SetStatus(AppLanguage.F("Loaded {0} save files", targetCount));
		}
		catch (Exception ex)
		{
			_context = null;
			_supportsBatch = false;
			_supportsExport = false;
			ShowError(AppLanguage.C("解析存档失败"), ex, NoticeTask.Read);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private static IGameSaveOperation? FindExportOperation(GameSaveContext context)
	{
		var operations = GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context);
		return operations.FirstOrDefault(x => x.Definition.Id == "extract")
			?? operations.FirstOrDefault(x => x.Definition.Kind == OperationKind.Export);
	}

	private async Task LoadExportPreviewAsync(GameSaveContext context, bool afterWrite = false)
	{
		_exportPreview.Clear();
		var operation = FindExportOperation(context);
		if (operation == null || operation.GetParameters(context).Count > 0)
			{
				TargetCountText.Text = L("此格式不支持直接导出", "Direct export unavailable");
				return;
			}

		try
		{
			var outputs = await Task.Run(async () =>
			{
				using var workspace = new TempWorkspace();
				var plan = (ExportPlan)await operation.PrepareAsync(
					context,
					new OperationArguments(new Dictionary<string, object?>()),
					workspace,
					CancellationToken.None);
				return plan.Files;
			});

			if (!ReferenceEquals(_context, context)) return;
			foreach (var file in outputs) _exportPreview.Add(new ExportPreviewItem(file.OutputName));
			ResolveNotice(NoticeTask.ExportPreview);
			UpdateSaveInfo(context, outputs);
			TargetCountText.Text = AppLanguage.F("{0} exportable files", outputs.Count);
		}
		catch (Exception ex)
		{
			if (!ReferenceEquals(_context, context)) return;
			_exportPreview.Clear();
			TargetCountText.Text = L("无法生成文件列表", "Cannot preview export");
			if (afterWrite) throw;
			ShowError(L("导出预览失败", "Export preview failed"), ex, NoticeTask.ExportPreview);
		}
	}

	private async void BrowseSource_Click(object sender, RoutedEventArgs e)
	{
		var selected = _context;
		try
		{
			var picker = new FileOpenPicker
			{
				ViewMode = PickerViewMode.List,
				SuggestedStartLocation = PickerLocationId.Downloads,
				SettingsIdentifier = "ReplacementSource"
			};
			picker.FileTypeFilter.Add("*");
			InitializePicker(picker);
			var file = await picker.PickSingleFileAsync();
			if (file != null && ReferenceEquals(selected, _context)) await PreparePreviewAsync(file.Path);
		}
		catch (Exception ex) { ShowError(AppLanguage.C("无法导入来源"), ex, NoticeTask.Source); }
	}

	private void ReplaceArea_DragOver(object sender, DragEventArgs e)
	{
		var canAccept = IsInsideActiveReplacePane(e) && !_busy && _context != null && _supportsBatch &&
			e.DataView.Contains(StandardDataFormats.StorageItems);
		e.AcceptedOperation = canAccept ? DataPackageOperation.Copy : DataPackageOperation.None;
		if (canAccept)
		{
			e.DragUIOverride.Caption = AppLanguage.C("释放以生成替换预览");
			e.DragUIOverride.IsCaptionVisible = true;
			e.DragUIOverride.IsContentVisible = true;
			e.DragUIOverride.IsGlyphVisible = true;
		}
		e.Handled = true;
	}

	private async void ReplaceArea_Drop(object sender, DragEventArgs e)
	{
		e.Handled = true;
		if (!IsInsideActiveReplacePane(e) || _busy || _context == null || !_supportsBatch) return;

		try
		{
			var selected = _context;
			var sourcePath = await TryGetDroppedSourceAsync(e.DataView);
			if (!ReferenceEquals(selected, _context)) return;
			if (sourcePath == null)
			{
				ShowError(AppLanguage.C("无法导入来源"), new InvalidDataException("Drop only one file or folder."), NoticeTask.Source);
				return;
			}

			await PreparePreviewAsync(sourcePath);
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("无法导入来源"), ex, NoticeTask.Source);
		}
	}

	private static async Task<string?> TryGetDroppedSourceAsync(DataPackageView data)
	{
		if (!data.Contains(StandardDataFormats.StorageItems)) return null;
		var items = await data.GetStorageItemsAsync();
		if (items.Count != 1) return null;

		return items[0] switch
		{
			StorageFolder folder => folder.Path,
			StorageFile file => file.Path,
			_ => null
		};
	}

	private async void CustomPath_Click(object sender, RoutedEventArgs e)
	{
		if (_busy) return;
		string? selectedPath;
		try { selectedPath = await PickFolderAsync(); }
		catch (Exception ex) { ShowError(AppLanguage.C("添加 WGS 路径失败"), ex, NoticeTask.Read); return; }
		if (selectedPath == null || !await AllowDiscardAsync()) return;
		ClearPendingPlan();
		var path = selectedPath;
		if (File.Exists(Path.Combine(path, "containers.index")))
			path = Directory.GetParent(path)?.FullName ?? path;

		GameItem? selectedItem = null;
		var previousOverrideWgsPath = _repository.OverrideWgsPath;
		SetBusy(true, AppLanguage.C("正在添加 WGS 路径..."));
		try
		{
			_repository.OverrideWgsPath = path;
			var discoveredGame = await Task.Run(() => _repository.DiscoverGameInfoFromPath(path, _registeredGames))
				?? throw new InvalidDataException(AppLanguage.C("无法识别这个 WGS 路径。"));
			var game = GameDisplayNameResolver.ResolveUnregistered(discoveredGame, _packageNames.Find);
			var item = new GameItem(
				game,
				path,
				_packageNames.Games.Any(x => GameCatalog.PackageEquals(x.FamilyName, game.Package)),
				LocalSaveState.Available,
				_operationHistory.FindReplacement(game.Package));
			_allGames.RemoveAll(x => x.OverrideWgsPath != null && x.Game.Package == game.Package);
			_allGames.Insert(0, item);
			RefreshGameList();
			GameCountText.Text = _allGames.Count.ToString();
			selectedItem = item;
		}
		catch (Exception ex)
		{
			_repository.OverrideWgsPath = previousOverrideWgsPath;
			ShowError(AppLanguage.C("添加 WGS 路径失败"), ex, NoticeTask.Read);
		}
		finally
		{
			SetBusy(false);
		}
		if (selectedItem != null) GameList.SelectedItem = selectedItem;
	}

	private async void Refresh_Click(object sender, RoutedEventArgs e)
	{
		await RefreshGamesAsync();
	}

	private void OpenSave_Click(object sender, RoutedEventArgs e)
	{
		try { if (_context != null) OpenDirectory(_context.UserContainer.Dir); }
		catch (Exception ex) { ShowError(L("无法打开存档目录", "Cannot open saves"), ex, NoticeTask.Open); }
	}

	private void OpenBackups_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			if (BackupList.SelectedItem is BackupRow row)
				OpenDirectory(row.Path);
			else
				OpenDirectory(Directory.CreateDirectory(IoExtensions.BackupOutput).FullName);
		}
		catch (Exception ex) { ShowError(L("无法打开备份", "Cannot open backups"), ex, NoticeTask.Open); }
	}

	private async Task<string?> PickFolderAsync(
		PickerLocationId suggestedStartLocation = PickerLocationId.DocumentsLibrary)
	{
		var picker = new FolderPicker
		{
			SuggestedStartLocation = suggestedStartLocation
		};
		picker.FileTypeFilter.Add("*");
		InitializePicker(picker);
		var folder = await picker.PickSingleFolderAsync();
		return folder?.Path;
	}

	private Task<string?> PickExportFolderAsync()
	{
		var dialog = (IFileDialog)new FileOpenDialog();
		IShellItem? initialFolder = null;
		try
		{
			dialog.GetOptions(out var options);
			dialog.SetOptions(options | FileDialogOptions.PickFolders | FileDialogOptions.ForceFileSystem | FileDialogOptions.PathMustExist);
			dialog.SetTitle(AppLanguage.C("选择导出文件夹"));
			dialog.SetOkButtonLabel(AppLanguage.C("选择文件夹"));

			var initialPath = GetDefaultExportDirectory();
			var shellItemGuid = typeof(IShellItem).GUID;
			if (Directory.Exists(initialPath) &&
				NativeMethods.SHCreateItemFromParsingName(initialPath, IntPtr.Zero, ref shellItemGuid, out initialFolder) == 0)
			{
				dialog.SetFolder(initialFolder);
				dialog.SetFileName(Path.GetFileName(initialPath));
			}

			var result = dialog.Show(WinRT.Interop.WindowNative.GetWindowHandle(this));
			if (result == NativeMethods.ErrorCancelled) return Task.FromResult<string?>(null);
			Marshal.ThrowExceptionForHR(result);
			dialog.GetResult(out var selectedItem);
			try
			{
				selectedItem.GetDisplayName(ShellItemDisplayName.FileSystemPath, out var pathPointer);
				try { return Task.FromResult<string?>(Marshal.PtrToStringUni(pathPointer)); }
				finally { Marshal.FreeCoTaskMem(pathPointer); }
			}
			finally { Marshal.ReleaseComObject(selectedItem); }
		}
		finally
		{
			if (initialFolder != null) Marshal.ReleaseComObject(initialFolder);
			Marshal.ReleaseComObject(dialog);
		}
	}

	private static string GetDefaultExportDirectory()
	{
		var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
		return Directory.Exists(downloads)
			? downloads
			: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
	}

	private void InitializePicker(object picker)
	{
		WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
	}

	private void OpenDirectory(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) throw new DirectoryNotFoundException(path);
		Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
		ResolveNotice(NoticeTask.Open);
	}

	private void SetBusy(bool busy, string? message = null)
	{
		_busy = busy;
		BusyRing.IsActive = busy;
		BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
		RefreshButton.IsEnabled = !busy;
		SearchBox.IsEnabled = !busy;
		LibraryButton.IsEnabled = !busy;
		RematchButton.IsEnabled = !busy;
		ArchiveExtraButton.IsEnabled = !busy;
		ShowExtrasButton.IsEnabled = !busy;
		foreach (var game in _visibleGames)
		{
			game.VerificationVisibility = _context != null && _pendingPlan == null &&
				ReferenceEquals(game, GameList.SelectedItem) && game.HasPendingVerification &&
				GameCatalog.PackageEquals(_context.Game.Package, game.Package) &&
				_selectedUser?.Location.Dir == _context.UserContainer.Dir
				? Visibility.Visible : Visibility.Collapsed;
		}
		CancelReview.IsEnabled = !busy;
		RecentButton.IsEnabled = !busy;
		FolderLink.IsEnabled = !busy && _context != null;
		WorkspaceTabs.IsEnabled = !busy;
		MoreButton.IsEnabled = !busy;
		UpdateDownload.IsEnabled = !busy && UpdateActionMenuItem.IsEnabled;
		MessageDetailsButton.IsEnabled = RiskDetailsButton.IsEnabled = !busy;
		ClearSourceButton.IsEnabled = !busy;
		BrowseFolderButton.IsEnabled = !busy && _context != null && _supportsBatch;
		ExportMode.IsEnabled = !busy && _supportsExport;
		UpdateBackups();
		if (!busy) SetDropState();
		GameList.IsEnabled = !busy;
		UserButton.IsEnabled = !busy && _users.Count > 1;
		CustomPathButton.IsEnabled = !busy;
		BrowseSourceButton.IsEnabled = !busy && _context != null && _supportsBatch;
		ExportButton.IsEnabled = !busy && _context != null && _supportsExport;
		ApplyButton.IsEnabled = !busy && _pendingPlan?.Mutations.Count > 0;
		if (!string.IsNullOrWhiteSpace(message)) SetProgress(message);
		else if (!busy && _showingProgress)
			SetStatus(_pendingPlan == null ? AppLanguage.T("Ready") : AppLanguage.C("预览已生成，尚未写入存档"));
	}

	private void SetStatus(string message)
	{
		StatusText.Text = message;
		ToolTipService.SetToolTip(StatusText, message);
		_showingProgress = false;
	}

	private void ShowVerificationFailure(VerificationResult result)
	{
		var (message, action) = result switch
		{
			VerificationResult.MissingHistory => (L("未找到对应的替换记录。", "No matching replacement record was found."),
				L("刷新列表，确认选择的是上次替换时的游戏和账户。", "Refresh and select the game and account used for the replacement.")),
			VerificationResult.WriteFailed => (L("无法保存本机替换记录。", "Could not save the local history."),
				L(@"请检查 %LOCALAPPDATA%\XgpSaveAssistant 的写入权限和磁盘空间，再确认读档。", @"Check free space and write access to %LOCALAPPDATA%\XgpSaveAssistant, then confirm again.")),
			VerificationResult.MissingBaseline => (L("未找到与替换记录匹配的自动备份。", "No matching automatic backup was found."),
				L("核对存档账户，在“备份”页确认原备份仍在。不要为验证而再次替换。", "Check the account and original backup in Backups. Do not replace again just to verify.")),
			VerificationResult.InvalidMapping => (L("无法确认游戏和存档文件的对应关系。", "The save files could not be matched to the game."),
				L("请退出游戏，核对存档目录和账户后刷新。", "Exit the game, check the save folder and account, then refresh.")),
			VerificationResult.Incompatible => (L("当前账户或存档结构与替换记录不一致。", "The account or file layout differs from the replacement record."),
				L("请核对游戏版本、账户和原有槽位。不能用另一份存档确认本次替换。", "Check the game version, account and original slots. A different save cannot verify this replacement.")),
			_ => (L("存档或替换记录已变化。", "The saves or replacement history changed."),
				L("等游戏同步完成后刷新，再确认读档。", "Wait for sync, refresh and confirm loading again."))
		};
		ShowWarning(AppLanguage.C("无法保存验证状态"), new(message,
			L("游戏存档未改动。", "Game saves are unchanged."), action), NoticeTask.Verify);
	}

	private async void MessageAction_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || _pendingPlan != null || _context is not { } context || GameList.SelectedItem is not GameItem game ||
			sender is not Button button || !ReferenceEquals(button.DataContext, game) || !game.HasPendingVerification ||
			_selectedUser?.Location.Dir != context.UserContainer.Dir || !GameCatalog.PackageEquals(context.Game.Package, game.Package)) return;
		if (!await ConfirmAsync(game.Name, game.VerificationTip, L("已正常读档", "Loaded in game")) ||
			_busy || _pendingPlan != null || !ReferenceEquals(_context, context) || !ReferenceEquals(GameList.SelectedItem, game)) return;
		var history = game.LastReplacement;
		if (history == null)
		{
			ShowVerificationFailure(VerificationResult.MissingHistory);
			return;
		}
		VerifiedGameNames? names = null;
		SetBusy(true);
		try
		{
			var config = context.Game;
			if (config is UnregisteredGameInfo && GameSaveHandlerRegistry.IsRegistered(history.Handler))
				config = config with { Handler = history.Handler!, HandlerArgs = history.HandlerArgs };
			var source = _sources.Resolve(config);
			GameSaveContext ReadCurrent() => source.CreateContext(config, context.UserContainer);
			var review = await Task.Run(() =>
			{
				var current = ReadCurrent();
				var result = VerificationResult.MissingBaseline;
				string fingerprint = "";
				var root = IoExtensions.BackupOutput;
				foreach (var candidate in BackupRoots())
				{
					root = candidate;
					result = ReplacementVerification.Check(current, history, root, out fingerprint);
					if (result != VerificationResult.MissingBaseline) break;
				}
				return (result, fingerprint, root);
			});
			if (review.result is not (VerificationResult.Ready or VerificationResult.NeedsConfirmation))
			{
				ShowVerificationFailure(review.result);
				return;
			}
			if (review.result == VerificationResult.NeedsConfirmation &&
				!await ConfirmAsync(AppLanguage.C("存档新增了文件"),
					AppLanguage.C("原有文件仍在，新增文件的映射兼容。请确认已在游戏中成功读取替换后的存档，再更新验证记录。"),
					AppLanguage.T("Verified"))) return;
			if (!game.IsConfigured)
			{
				names = await RequestVerifiedGameNamesAsync(game);
				if (names == null) return;
			}
			if (!ReferenceEquals(_context, context) || !ReferenceEquals(GameList.SelectedItem, game)) return;
			var fresh = await Task.Run(ReadCurrent);
			var saved = await Task.Run(() => _operationHistory.VerifyReplacement(
				fresh, history, review.fingerprint, review.root));
			if (saved != VerificationResult.Saved)
			{
				ShowVerificationFailure(saved);
				return;
			}
			ResolveNotice(NoticeTask.Verify);
			ClearPendingPlan();
			_context = fresh;
			game.SetCurrentStructureFingerprint(review.fingerprint);
			game.SetLastReplacement(_operationHistory.FindReplacement(game.Package, fresh.UserContainer.UserTag));
			UpdateSaveInfo(fresh);
			await LoadExportPreviewAsync(fresh);
			if (GameVerificationPolicy.IsConfigurationVerified(game.Game))
			{
				UpdateSelectedGameStatus(game);
				ShowSuccess(L("读档已确认", "Load confirmed"), game.Name, task: NoticeTask.Verify);
				return;
			}
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("无法保存验证状态"), ex, NoticeTask.Verify);
			return;
		}
		finally
		{
			SetBusy(false);
		}

		SetBusy(true, AppLanguage.C("正在保存本机游戏配置..."));
		try
		{
			var update = await PromoteVerifiedConfigurationAsync(game, names);
			if (_context != null) _context = _context with { Game = update.Game };
			UpdateSelectedGameStatus(game);
			SetStatus(AppLanguage.IsChinese
				? (update.Persisted ? $"已验证并保存 {game.Name} 的本机配置" : $"已验证 {game.Name}")
				: (update.Persisted ? $"Verified and saved local configuration for {game.Name}" : $"Verified {game.Name}"));
			ShowSuccess(
				update.Persisted ? AppLanguage.C("已验证并保存配置") : AppLanguage.C("验证状态已保存"),
				update.Persisted
					? AppLanguage.IsChinese
						? $"本机游戏配置已{(update.Added ? "新增" : "更新")}，后续版本会自动读取。"
						: $"The local game configuration was {(update.Added ? "added" : "updated")} and will be read automatically by later versions."
					: AppLanguage.C("该游戏已有内置配置，无需重复保存。"),
				task: NoticeTask.Verify);
		}
		catch (Exception ex)
		{
			UpdateSelectedGameStatus(game);
			ShowWarning(AppLanguage.C("验证已保存，但本机配置保存失败"),
				PlayerNotice.Failure(NoticeTask.Configuration, ex, AppLanguage.IsChinese), NoticeTask.Configuration);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async Task<GameConfigurationUpdate> PromoteVerifiedConfigurationAsync(
		GameItem game,
		VerifiedGameNames? names = null)
	{
		var configurationGame = game.Game;
		if (!game.IsConfigured)
		{
			if (names == null) throw new InvalidOperationException("The localized game names were not confirmed.");
			var detectedGame = _context?.Game;
			if (detectedGame == null ||
				!XgpSaveAssistant.Core.Common.GameList.PackageEquals(detectedGame.Package, game.Package) ||
				!GameSaveHandlerRegistry.IsRegistered(detectedGame.Handler))
				throw new InvalidOperationException("The verified replacement has no concrete save handler.");
			configurationGame = detectedGame with
			{
				Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
				{
					[GameDisplayNameResolver.ChineseNameKey] = names.Chinese,
					[GameDisplayNameResolver.EnglishNameKey] = names.English
				}
			};
		}
		var update = await Task.Run(() => GameConfigurationStore.PromoteLocalVerified(
			IoExtensions.GameListPath,
			IoExtensions.LocalGameListPath,
			configurationGame));
		game.PromoteToConfigured(update.Game);
		if (ReferenceEquals(GameList.SelectedItem, game))
		{
			SelectedGameName.Text = game.Name;
			ToolTipService.SetToolTip(SelectedGameName, game.Package);
		}
		_registeredGames = GameCatalog.ReadEffectiveGameList();
		return update;
	}

	private async Task<VerifiedGameNames?> RequestVerifiedGameNamesAsync(GameItem game)
	{
		var detectedName = game.Name.Trim();
		var localizedNames = _packageNames.FindLocalized(game.Package);
		var hasChineseCharacters = detectedName.Any(character =>
			character is >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF');
		var chineseName = game.Game.Names != null &&
			game.Game.Names.TryGetValue(GameDisplayNameResolver.ChineseNameKey, out var configuredChinese)
				? configuredChinese
				: localizedNames?.Chinese ?? (hasChineseCharacters ? detectedName : string.Empty);
		var englishName = game.Game.Names != null &&
			game.Game.Names.TryGetValue(GameDisplayNameResolver.EnglishNameKey, out var configuredEnglish)
				? configuredEnglish
				: localizedNames?.English ?? (hasChineseCharacters ? string.Empty : detectedName);
		var chineseBox = new TextBox
		{
			Header = AppLanguage.T("Chinese name"),
			Text = chineseName,
			PlaceholderText = AppLanguage.T("Enter Chinese name"),
			CornerRadius = new CornerRadius(7)
		};
		var englishBox = new TextBox
		{
			Header = AppLanguage.T("English name"),
			Text = englishName,
			PlaceholderText = AppLanguage.T("Enter English name"),
			CornerRadius = new CornerRadius(7)
		};
		var content = new StackPanel { Spacing = 12, MinWidth = 360 };
		content.Children.Add(chineseBox);
		content.Children.Add(englishBox);
		content.Children.Add(new TextBlock
		{
			Text = game.Package,
			Style = (Style)Application.Current.Resources["CaptionStyle"],
			TextWrapping = TextWrapping.Wrap
		});
		var dialog = new ContentDialog
		{
			XamlRoot = RootGrid.XamlRoot,
			Title = AppLanguage.T("Confirm game name"),
			Content = content,
			PrimaryButtonText = AppLanguage.T("Save configuration"),
			CloseButtonText = AppLanguage.T("Cancel"),
			DefaultButton = ContentDialogButton.Primary
		};
		void UpdatePrimaryButton(object sender, TextChangedEventArgs args) =>
			dialog.IsPrimaryButtonEnabled =
				!string.IsNullOrWhiteSpace(chineseBox.Text) &&
				!string.IsNullOrWhiteSpace(englishBox.Text);
		chineseBox.TextChanged += UpdatePrimaryButton;
		englishBox.TextChanged += UpdatePrimaryButton;
		dialog.IsPrimaryButtonEnabled =
			!string.IsNullOrWhiteSpace(chineseBox.Text) &&
			!string.IsNullOrWhiteSpace(englishBox.Text);

		var result = await dialog.ShowAsync();
		return result == ContentDialogResult.Primary
			? new VerifiedGameNames(chineseBox.Text.Trim(), englishBox.Text.Trim())
			: null;
	}

	private static void AddDetailsSection(StackPanel content, string heading, string? text)
	{
		if (string.IsNullOrWhiteSpace(text)) return;
		content.Children.Add(new TextBlock
		{
			Text = heading,
			FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
			Margin = new Thickness(0, 6, 0, 0)
		});
		content.Children.Add(new TextBlock
		{
			Text = text,
			TextWrapping = TextWrapping.Wrap,
			IsTextSelectionEnabled = true
		});
	}

	private UserItem CreateUserItem(UserContainerFolder location) =>
		new(location, _accountLabels.Format(location));

	private void UpdateSelectedGameStatus(GameItem game)
	{
		var text = game.DetailStatusLabel;
		SelectedGameStatus.Text = text;
		SelectedGameStatus.Visibility = string.IsNullOrWhiteSpace(text)
			? Visibility.Collapsed
			: Visibility.Visible;
	}

	private async Task<bool> ConfirmAsync(string title, string message, string primaryButton)
	{
		var dialog = new ContentDialog
		{
			XamlRoot = RootGrid.XamlRoot,
			Title = title,
			Content = message,
			PrimaryButtonText = primaryButton,
			CloseButtonText = AppLanguage.T("Cancel"),
			DefaultButton = ContentDialogButton.Close
		};
		return await dialog.ShowAsync() == ContentDialogResult.Primary;
	}

	private async Task ShowDialogAsync(string title, string message)
	{
		var dialog = new ContentDialog
		{
			XamlRoot = RootGrid.XamlRoot,
			Title = title,
			Content = message,
			CloseButtonText = AppLanguage.T("Done"),
			DefaultButton = ContentDialogButton.Close
		};
		await dialog.ShowAsync();
	}

	[DllImport("user32.dll")]
	private static extern uint GetDpiForWindow(IntPtr windowHandle);

	[ComImport]
	[Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IFileDialog
	{
		[PreserveSig] int Show(IntPtr parent);
		void SetFileTypes(uint count, IntPtr filters);
		void SetFileTypeIndex(uint index);
		void GetFileTypeIndex(out uint index);
		void Advise(IntPtr events, out uint cookie);
		void Unadvise(uint cookie);
		void SetOptions(FileDialogOptions options);
		void GetOptions(out FileDialogOptions options);
		void SetDefaultFolder(IShellItem folder);
		void SetFolder(IShellItem folder);
		void GetFolder(out IShellItem folder);
		void GetCurrentSelection(out IShellItem item);
		void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
		void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
		void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
		void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
		void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
		void GetResult(out IShellItem item);
		void AddPlace(IShellItem place, int placement);
		void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
		void Close(int result);
		void SetClientGuid(ref Guid guid);
		void ClearClientData();
		void SetFilter(IntPtr filter);
	}

	[ComImport]
	[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IShellItem
	{
		void BindToHandler(IntPtr bindCtx, ref Guid handler, ref Guid riid, out IntPtr result);
		void GetParent(out IShellItem parent);
		void GetDisplayName(ShellItemDisplayName nameType, out IntPtr name);
		void GetAttributes(uint attributes, out uint result);
		void Compare(IShellItem item, uint hint, out int order);
	}

	[ComImport]
	[Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
	private class FileOpenDialog
	{
	}

	[Flags]
	private enum FileDialogOptions : uint
	{
		PickFolders = 0x00000020,
		ForceFileSystem = 0x00000040,
		PathMustExist = 0x00000800
	}

	private enum ShellItemDisplayName : uint
	{
		FileSystemPath = 0x80058000
	}

	private static class NativeMethods
	{
		public const int ErrorCancelled = unchecked((int)0x800704C7);

		[DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
		public static extern int SHCreateItemFromParsingName(
			string path,
			IntPtr bindContext,
			ref Guid riid,
			[MarshalAs(UnmanagedType.Interface)] out IShellItem item);
	}

	private sealed class GameItem : INotifyPropertyChanged
	{
		public GameItem(
			GameInfo game,
			string? overrideWgsPath,
			bool isInstalled,
			LocalSaveState saveState,
			ReplacementHistory? lastReplacement, string? logo = null)
		{
			Game = game;
			OverrideWgsPath = overrideWgsPath;
			IsInstalled = isInstalled;
			SaveState = saveState;
			LastReplacement = lastReplacement;
			if (logo != null)
			{
				try
				{
					using var stream = File.OpenRead(logo);
					if (stream.Length > 4 * 1024 * 1024) return;
					var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 80 };
					bitmap.SetSource(stream.AsRandomAccessStream());
					Logo = bitmap;
				}
				catch (Exception) { /* A missing package logo must not block the save list. */ }
			}
		}

		public Microsoft.UI.Xaml.Media.Imaging.BitmapImage? Logo { get; }
		public Visibility FallbackVisibility => Logo == null ? Visibility.Visible : Visibility.Collapsed;
		public event PropertyChangedEventHandler? PropertyChanged;

		public GameInfo Game { get; private set; }
		public string? OverrideWgsPath { get; }
		public bool IsInstalled { get; }
		public LocalSaveState SaveState { get; }
		public bool HasLocalSave => SaveState == LocalSaveState.Available;
		public bool IsConfigured => Game is not UnregisteredGameInfo;
		public ReplacementHistory? LastReplacement { get; private set; }
		public string? CurrentStructureFingerprint { get; private set; }
		public bool IsLocallyVerified => GameVerificationPolicy.IsReplacementVerified(
			LastReplacement,
			CurrentStructureFingerprint);
		public bool HasPendingVerification => LastReplacement?.Account != null
			? LastReplacement.VerifiedAtUtc == null && Game.SupportStatus != GameSupportStatuses.Unsupported
			: GameVerificationPolicy.HasPendingVerification(Game, LastReplacement, CurrentStructureFingerprint);
		private Visibility _libraryCheck = Visibility.Collapsed;
		public Visibility LibraryCheck
		{
			get => _libraryCheck;
			set
			{
				if (_libraryCheck == value) return;
				_libraryCheck = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LibraryCheck)));
			}
		}
		private Visibility _verificationVisibility = Visibility.Collapsed;
		public Visibility VerificationVisibility
		{
			get => _verificationVisibility;
			set
			{
				if (_verificationVisibility == value) return;
				_verificationVisibility = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VerificationVisibility)));
			}
		}
		public string VerificationText => L("待验证", "Verify");
		public string VerificationTip => AppLanguage.C("请确认游戏能够正常读取替换后的存档，再标记验证通过。");
		private bool? _canReplace;
		private bool? _canExport;

		public void SetCapabilities(bool replace, bool export)
		{
			_canReplace = replace;
			_canExport = export;
			NotifyStatusChanged();
		}
		public string Name => Game.Name;
		public override string ToString() => Name;
		public string Package => Game.Package ?? string.Empty;
		public string SummaryStatusLabel
		{
			get
			{
				if (SaveState == LocalSaveState.Unreadable) return L("无法读取存档", "Save inaccessible");
				if (SaveState == LocalSaveState.Invalid) return AppLanguage.C("存档异常");
				if (!HasLocalSave) return AppLanguage.C("未发现存档");
				if (string.Equals(Game.SupportStatus, GameSupportStatuses.Unsupported, StringComparison.OrdinalIgnoreCase))
					return AppLanguage.C("不支持");
				if (HasPendingVerification) return L("待读档确认", "Check in game");
				if (_canReplace == false && _canExport == false) return L("不可用", "Unavailable");
				if (_canReplace == false || Game.Source == "pgs") return L("仅导出", "Export only");
				if (OverrideWgsPath != null) return L("自选目录", "Custom folder");
				var other = Game.Names?.GetValueOrDefault(L("en-US", "zh-CN"));
				return !string.IsNullOrWhiteSpace(other) && other != Name ? other : L("本地存档", "Local save");
			}
		}
		public string SaveStateLabel
		{
			get
			{
				var source = string.Equals(Game.Source, "pgs", StringComparison.OrdinalIgnoreCase) ? "PGS" : "WGS";
				var save = SaveState switch
				{
					LocalSaveState.Available => AppLanguage.C("已有存档"),
					LocalSaveState.Unreadable => SummaryStatusLabel,
					LocalSaveState.Invalid => AppLanguage.C("存档异常"),
					_ => AppLanguage.C("未生成存档")
				};
				return $"{source} · {save}";
			}
		}

		public string ConfigStatusLabel => IsLocallyVerified ? AppLanguage.C("本机已验证") : Game.SupportStatus.ToLowerInvariant() switch
		{
			GameSupportStatuses.Candidate when !IsConfigured => AppLanguage.C("未配置"),
			GameSupportStatuses.Candidate => AppLanguage.C("候选配置"),
			GameSupportStatuses.Untested => AppLanguage.C("配置未验证"),
			GameSupportStatuses.Verified => AppLanguage.C("配置已验证"),
			GameSupportStatuses.Unsupported => AppLanguage.C("配置不支持"),
			_ => AppLanguage.IsChinese ? $"配置 {Game.SupportStatus}" : $"Configuration {Game.SupportStatus}"
		};

		public string DetailStatusLabel
		{
			get
			{
				return LastReplacement == null
					? string.Empty
					: AppLanguage.F("Recently replaced: {0}", LastReplacement.CompletedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", AppLanguage.Culture));
			}
		}

		public void SetLastReplacement(ReplacementHistory? history)
		{
			LastReplacement = history;
			NotifyStatusChanged();
		}

		public void SetCurrentStructureFingerprint(string fingerprint)
		{
			CurrentStructureFingerprint = fingerprint;
			NotifyStatusChanged();
		}

		public void PromoteToConfigured(GameInfo game)
		{
			Game = game;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Package)));
			NotifyStatusChanged();
		}

		public void UseCandidateConfiguration(GameInfo game)
		{
			Game = game;
			NotifyStatusChanged();
		}

		public void ApplyLanguage(InstalledPackageNameCatalog packageNames)
		{
			Game = IsConfigured
				? GameDisplayNameResolver.ResolveConfigured(Game, AppLanguage.Culture)
				: GameDisplayNameResolver.ResolveUnregistered(Game, packageNames.Find);
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
			NotifyStatusChanged();
		}

		private void NotifyStatusChanged()
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VerificationText)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VerificationTip)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SummaryStatusLabel)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SaveStateLabel)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ConfigStatusLabel)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailStatusLabel)));
		}
	}

	private bool IsInsideActiveReplacePane(DragEventArgs e)
	{
		return ReferenceEquals(WorkspaceTabs.SelectedItem, ReplaceTab) &&
			Workspace.Visibility == Visibility.Visible && RightPane.ActualWidth > 0;
	}

	private sealed record UserItem(UserContainerFolder Location, string Label) { public override string ToString() => Label; }
	private sealed record VerifiedGameNames(string Chinese, string English);

	private sealed record ExportPreviewItem(string OutputName)
	{
		public override string ToString() => OutputName;
		public string TypeLabel
		{
			get
			{
				var extension = Path.GetExtension(OutputName);
				return string.IsNullOrWhiteSpace(extension)
					? AppLanguage.C("文件")
					: extension.TrimStart('.').ToUpperInvariant();
			}
		}
	}

}
