using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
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
	private readonly XboxAccountLabelResolver _accountLabels = new();
	private readonly OperationHistoryStore _operationHistory = new(OperationHistoryStore.DefaultPath);
	private readonly UpdateService _updateService = new();
	private readonly ObservableCollection<GameItem> _visibleGames = new();
	private readonly ObservableCollection<UserItem> _users = new();
	private readonly ObservableCollection<PreviewItem> _preview = new();
	private readonly ObservableCollection<ExportPreviewItem> _exportPreview = new();
	private readonly List<GameItem> _allGames = new();
	private readonly DispatcherTimer _successMessageTimer = new() { Interval = TimeSpan.FromSeconds(5) };
	private List<GameInfo> _registeredGames = new();
	private InstalledPackageNameCatalog _packageNames = InstalledPackageNameCatalog.Load();
	private GameSaveContext? _context;
	private TempWorkspace? _pendingWorkspace;
	private ImportPlan? _pendingPlan;
	private AppWindow? _appWindow;
	private bool _busy;
	private bool _suppressUserSelection;
	private bool _supportsBatch;
	private bool _supportsExport;
	private bool _updateActionPending;
	private AppUpdateInfo? _availableUpdate;
	private string? _downloadedInstallerPath;
	private CancellationTokenSource? _updateDownloadCancellation;
	private bool _updateDownloadCompleted;
	private bool _enforcingMinimumSize;
	private int _minimumWidth;
	private int _minimumHeight;
	private string? _messageDetailsTitle;
	private string? _messageDetailsDescription;
	private string? _messageDetailsCause;
	private string? _messageDetailsAction;
	private string? _messageDetailsDiagnostic;

	public MainWindow()
	{
		InitializeComponent();
		AppLanguage.Changed += AppLanguage_Changed;
		RootGrid.AddHandler(UIElement.DragOverEvent, new DragEventHandler(ReplaceArea_DragOver), true);
		RootGrid.AddHandler(UIElement.DropEvent, new DragEventHandler(ReplaceArea_Drop), true);
		_successMessageTimer.Tick += SuccessMessageTimer_Tick;
		_sources = new GameSaveSourceResolver(new WgsGameSaveSource(_repository));
		GameList.ItemsSource = _visibleGames;
		UserCombo.ItemsSource = _users;
		PreviewList.ItemsSource = _preview;
		ExportPreviewList.ItemsSource = _exportPreview;
		BackupPathBox.Text = IoExtensions.BackupOutput;
		Closed += MainWindow_Closed;
		ConfigureWindow();
		ApplyLanguage();
	}

	private void ConfigureWindow()
	{
		var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
		var windowId = Win32Interop.GetWindowIdFromWindow(windowHandle);
		_appWindow = AppWindow.GetFromWindowId(windowId);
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
		if (Environment.GetEnvironmentVariable("XGP_SAVE_ASSISTANT_CLIENT_DEMO") == "1")
		{
			LoadDemoState();
			return;
		}
		await RefreshGamesAsync();
		_ = CheckForUpdatesAsync(showLatest: false);
	}

	private void OpenInstructions_Click(object sender, RoutedEventArgs e)
	{
		var fileName = AppLanguage.IsChinese ? "使用说明.txt" : "Instructions.txt";
		var path = Path.Combine(ResolvePackageRoot(), AppLanguage.IsChinese ? fileName : Path.Combine("App", fileName));
		if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
		else ShowMessage(AppLanguage.C("找不到使用说明"), AppLanguage.C("当前目录没有使用说明文件。"), InfoBarSeverity.Warning);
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
		if (_busy) return;
		_downloadedInstallerPath = null;
		_updateDownloadCompleted = false;
		_updateActionPending = false;
		_availableUpdate = null;
		UpdatePanel.Visibility = Visibility.Collapsed;
		SetStatus(AppLanguage.T("Ready"));
		SetBusy(true);
		try
		{
			var update = await _updateService.CheckAsync();
			if (update == null || update.Version <= UpdateService.CurrentVersion)
			{
				if (showLatest)
					ShowMessage(AppLanguage.C("检查更新"), AppLanguage.C("当前已是最新版本"), InfoBarSeverity.Success);
				return;
			}
			if (string.IsNullOrWhiteSpace(update.DownloadUrl))
			{
				ShowMessage(AppLanguage.C("发现新版本"), AppLanguage.C("当前没有可用的更新安装包"), InfoBarSeverity.Warning);
				return;
			}
			ShowUpdateAvailable(update);
		}
		catch (Exception ex)
		{
			if (showLatest) ShowError(AppLanguage.C("检查更新失败"), ex);
		}
		finally
		{
			SetBusy(false);
			SetStatus(AppLanguage.T("Ready"));
		}
	}

	private void ShowUpdateAvailable(AppUpdateInfo update)
	{
		_availableUpdate = update;
		_updateActionPending = true;
		_downloadedInstallerPath = null;
		_updateDownloadCompleted = false;
		UpdateSummaryText.Text = AppLanguage.T("New version available: update ready");
		UpdateActionButton.Content = AppLanguage.T("Install update");
		UpdateActionButton.IsEnabled = true;
		UpdateActionButton.Visibility = Visibility.Visible;
		UpdateDismissButton.IsEnabled = true;
		UpdateDismissButton.Visibility = Visibility.Visible;
		ApplyUpdateSeverity(InfoBarSeverity.Informational);
		UpdatePanel.Visibility = Visibility.Visible;
	}

	private void ShowUpdateProgress(string message)
	{
		if (_updateDownloadCompleted || !_updateActionPending || _availableUpdate == null) return;
		UpdateSummaryText.Text = message;
		UpdateActionButton.Visibility = Visibility.Collapsed;
		UpdateDismissButton.Visibility = Visibility.Collapsed;
		ApplyUpdateSeverity(InfoBarSeverity.Informational);
		UpdatePanel.Visibility = Visibility.Visible;
	}

	private void ShowUpdateReady()
	{
		if (!_updateActionPending || _availableUpdate == null) return;
		UpdateSummaryText.Text = AppLanguage.T("Update is ready");
		UpdateActionButton.Content = AppLanguage.T("Restart now");
		UpdateActionButton.IsEnabled = true;
		UpdateActionButton.Visibility = Visibility.Visible;
		UpdateDismissButton.IsEnabled = true;
		UpdateDismissButton.Visibility = Visibility.Visible;
		ApplyUpdateSeverity(InfoBarSeverity.Success);
		UpdatePanel.Visibility = Visibility.Visible;
	}

	private void ApplyUpdateSeverity(InfoBarSeverity severity)
	{
		var (background, border, foreground, glyph) = severity switch
		{
			InfoBarSeverity.Success => ("#DDF3EC", "#93D2C0", "#176A55", "\uE73E"),
			InfoBarSeverity.Error => ("#FDE7E9", "#F1AEB5", "#B42318", "\uE783"),
			_ => ("#E8EEF5", "#B6C3D1", "#334155", "\uE946")
		};
		UpdatePanel.Background = new SolidColorBrush(ColorHelper.FromArgb(255,
			Convert.ToByte(background[1..3], 16), Convert.ToByte(background[3..5], 16), Convert.ToByte(background[5..7], 16)));
		UpdatePanel.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255,
			Convert.ToByte(border[1..3], 16), Convert.ToByte(border[3..5], 16), Convert.ToByte(border[5..7], 16)));
		var brush = new SolidColorBrush(ColorHelper.FromArgb(255,
			Convert.ToByte(foreground[1..3], 16), Convert.ToByte(foreground[3..5], 16), Convert.ToByte(foreground[5..7], 16)));
		UpdateIcon.Glyph = glyph;
		UpdateIcon.Foreground = brush;
		UpdateSummaryText.Foreground = brush;
	}

	private void UpdateDismiss_Click(object sender, RoutedEventArgs e)
	{
		_updateDownloadCancellation?.Cancel();
		UpdatePanel.Visibility = Visibility.Collapsed;
		UpdateActionButton.Visibility = Visibility.Collapsed;
		_updateActionPending = false;
		_availableUpdate = null;
		_downloadedInstallerPath = null;
		_updateDownloadCompleted = false;
		SetBusy(false);
	}

	private async void UpdateAction_Click(object sender, RoutedEventArgs e)
	{
		if (_availableUpdate == null || _busy) return;
		if (!string.IsNullOrWhiteSpace(_downloadedInstallerPath))
		{
			try
			{
				_updateService.ValidateDownloadedInstaller(_availableUpdate, _downloadedInstallerPath);
				var confirmed = await ConfirmAsync(
					AppLanguage.C("确认更新"),
					AppLanguage.C("更新包校验通过，是否立即更新？"),
					AppLanguage.C("立即更新"));
				if (!confirmed)
				{
					ShowUpdateReady();
					return;
				}
				UpdateActionButton.IsEnabled = false;
				ShowUpdateProgress(AppLanguage.C("正在启动更新..."));
				_updateService.LaunchUpdater(_availableUpdate, _downloadedInstallerPath);
			}
			catch (Exception ex) { ShowUpdateError(ex); }
			return;
		}
		_updateDownloadCancellation = new CancellationTokenSource();
		UpdateActionButton.IsEnabled = false;
		SetBusy(true);
		try
		{
			ShowUpdateProgress(AppLanguage.C("正在下载更新..."));
			_updateDownloadCompleted = false;
			var progress = new Progress<double>(value =>
			{
				if (!_updateDownloadCompleted)
					ShowUpdateProgress(AppLanguage.F("Downloading update {0}%", Math.Round(value)));
			});
			_downloadedInstallerPath = await _updateService.DownloadAsync(_availableUpdate, progress, _updateDownloadCancellation.Token);
			_updateDownloadCompleted = true;
			ShowUpdateReady();
		}
		catch (OperationCanceledException)
		{
			UpdatePanel.Visibility = Visibility.Collapsed;
		}
		catch (Exception ex)
		{
			ShowUpdateError(ex);
		}
		finally
		{
			_updateDownloadCancellation.Dispose();
			_updateDownloadCancellation = null;
			SetBusy(false);
		}
	}

	private void ShowUpdateError(Exception exception)
	{
		if (!_updateActionPending || _availableUpdate == null) return;
		_downloadedInstallerPath = null;
		_updateDownloadCompleted = false;
		UpdateSummaryText.Text = AppLanguage.C("更新失败");
		UpdateActionButton.Content = AppLanguage.T("Download again");
		UpdateActionButton.IsEnabled = true;
		UpdateActionButton.Visibility = Visibility.Visible;
		ApplyUpdateSeverity(InfoBarSeverity.Error);
		UpdatePanel.Visibility = Visibility.Visible;
		UpdateDismissButton.IsEnabled = true;
		UpdateDismissButton.Visibility = Visibility.Visible;
		SetErrorStatus(exception.Message);
	}

	private void MainWindow_Closed(object sender, WindowEventArgs args)
	{
		AppLanguage.Changed -= AppLanguage_Changed;
		_successMessageTimer.Stop();
		ClearPendingPlan();
		if (_appWindow != null) _appWindow.Changed -= AppWindow_Changed;
	}

	private async Task RefreshGamesAsync()
	{
		if (_busy) return;
		SetBusy(true, AppLanguage.C("正在扫描游戏..."));
		HideMessage();
		try
		{
			ClearPendingPlan();
			_context = null;
			_supportsBatch = false;
			_supportsExport = false;
			_repository.OverrideWgsPath = null;
			_users.Clear();
			_exportPreview.Clear();
			GameList.SelectedItem = null;
			Workspace.Visibility = Visibility.Collapsed;
			EmptyState.Visibility = Visibility.Visible;

			var result = await Task.Run(() =>
			{
			var catalog = GameCatalog.ReadEffectiveGameCatalog(AppLanguage.Culture);
				var registered = catalog.Games;
				var packageNames = InstalledPackageNameCatalog.Load();
				var saveGames = GameCatalog.DiscoverUserGames(registered, _sources)
					.Select(x => GameDisplayNameResolver.ResolveUnregistered(x, packageNames.Find))
					.ToList();
				var inspections = _sources.Wgs.InspectPackages();
				var games = GamePresenceDiscovery.Merge(registered, saveGames, packageNames.Games, inspections);
				return (registered, games, packageNames, catalog.Warning);
			});

			_registeredGames = result.registered;
			_packageNames = result.packageNames;
			_allGames.Clear();
			_allGames.AddRange(result.games.Select(x => new GameItem(
				x.Game,
				null,
				x.IsInstalled,
				x.SaveState,
				_operationHistory.FindReplacement(x.Game.Package))));
			ApplyGameFilter();
			GameCountText.Text = _allGames.Count.ToString();
			var saveCount = _allGames.Count(x => x.HasLocalSave);
			SetStatus(_allGames.Count == 0
				? AppLanguage.C("未检测到游戏")
				: AppLanguage.F("Detected {0} games, {1} with local saves", _allGames.Count, saveCount));
			if (!string.IsNullOrWhiteSpace(result.Warning))
				ShowMessage(AppLanguage.C("本机游戏配置异常"), result.Warning, InfoBarSeverity.Warning);
			else if (_allGames.Count == 0)
				ShowMessage(AppLanguage.C("未检测到游戏"), AppLanguage.C("未找到有效的 Xbox 游戏安装或本地存档。"), InfoBarSeverity.Informational);
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("扫描游戏失败"), ex);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private void ApplyGameFilter()
	{
		var query = SearchBox.Text.Trim();
		_visibleGames.Clear();
		foreach (var item in _allGames.Where(x =>
			string.IsNullOrWhiteSpace(query) ||
			x.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
			x.Package.Contains(query, StringComparison.OrdinalIgnoreCase)))
		{
			_visibleGames.Add(item);
		}
	}

	private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
	{
		ApplyGameFilter();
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
		ApplyGameFilter();
		GameList.SelectedIndex = 0;
		GameCountText.Text = samples.Length.ToString();
		_users.Add(CreateUserItem(new UserContainerFolder("00000001", @"C:\Demo\wgs\00000001_1")));
		_suppressUserSelection = true;
		UserCombo.SelectedIndex = 0;
		_suppressUserSelection = false;
		SelectedGameName.Text = samples[0].Name;
		SelectedGamePackage.Text = samples[0].Package;
		UpdateSelectedGameStatus(samples[0]);
		SavePathBox.Text = @"C:\Demo\wgs\00000001_1";
		TargetCountText.Text = AppLanguage.F("{0} exportable files", 8);
		_preview.Add(new PreviewItem("Profile/ProfileData", ImportPreviewStatus.Replace));
		_preview.Add(new PreviewItem("SaveGame/Slot01.sav", ImportPreviewStatus.Replace));
		_preview.Add(new PreviewItem("Settings/UserSettings", ImportPreviewStatus.Keep));
		_preview.Add(new PreviewItem("screenshots/preview.png", ImportPreviewStatus.Ignore));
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
		PreviewHint.Text = AppLanguage.IsChinese ? "演示预览：尚未写入存档" : "Demo preview: nothing has been written";
		Workspace.Visibility = Visibility.Visible;
		EmptyState.Visibility = Visibility.Collapsed;
		_busy = false;
		SetBusy(false);
		BrowseSourceButton.IsEnabled = false;
		ApplyButton.IsEnabled = false;
		ExportButton.IsEnabled = false;
		ShowMessage(AppLanguage.C("视觉检查模式"), AppLanguage.C("演示数据不会读取或写入真实存档。"), InfoBarSeverity.Informational);
		SetStatus(AppLanguage.C("视觉检查模式"));
	}

	private void ChineseLanguage_Click(object sender, RoutedEventArgs e) => AppLanguage.Set("zh-CN");

	private void EnglishLanguage_Click(object sender, RoutedEventArgs e) => AppLanguage.Set("en-US");

	private void AppLanguage_Changed(object? sender, EventArgs e)
	{
		ApplyLanguage();
		_packageNames = InstalledPackageNameCatalog.Load();
		foreach (var game in _allGames) game.ApplyLanguage(_packageNames);
		ApplyGameFilter();
		if (GameList.SelectedItem is GameItem selectedGame)
		{
			SelectedGameName.Text = selectedGame.Name;
			UpdateSelectedGameStatus(selectedGame);
		}
		if (!string.IsNullOrWhiteSpace(_messageDetailsTitle))
			HideMessage();
	}

	private void ApplyLanguage()
	{
		Title = AppLanguage.T("XGP Save Assistant");
		AppTitleText.Text = AppLanguage.T("XGP Save Assistant");
		AppSubtitleText.Text = AppLanguage.T("Local save management");
		MessageDetailsButton.Content = AppLanguage.T("View details");
		MessageActionButton.Content = _updateActionPending ? AppLanguage.T("Install update") : AppLanguage.T("Verified");
		UpdateActionButton.Content = !string.IsNullOrWhiteSpace(_downloadedInstallerPath)
			? AppLanguage.T("Restart now")
			: AppLanguage.T("Install update");
		if (_updateActionPending && string.IsNullOrWhiteSpace(_downloadedInstallerPath))
			UpdateSummaryText.Text = AppLanguage.T("New version available: update ready");
		UpdateDismissButton.SetValue(ToolTipService.ToolTipProperty, AppLanguage.T("Dismiss notification"));
		DismissMessageButton.SetValue(ToolTipService.ToolTipProperty, AppLanguage.T("Dismiss notification"));
		RefreshButton.SetValue(ToolTipService.ToolTipProperty, AppLanguage.T("Rescan games"));
		MoreButton.SetValue(ToolTipService.ToolTipProperty, AppLanguage.T("More"));
		InstructionsMenuItem.Text = AppLanguage.T("Instructions");
		CheckUpdatesMenuItem.Text = AppLanguage.T("Check for updates");
		LanguageMenuItem.Text = AppLanguage.T("Language");
		ChineseLanguageMenuItem.Text = AppLanguage.IsChinese ? "简体中文 ✓" : "简体中文";
		EnglishLanguageMenuItem.Text = AppLanguage.IsChinese ? "English" : "English ✓";
		AboutMenuItem.Text = AppLanguage.T("About");
		GamesHeadingText.Text = AppLanguage.T("Xbox games");
		SearchBox.PlaceholderText = AppLanguage.T("Search games or package names");
		AddPathText.Text = AppLanguage.T("Add WGS path...");
		EmptyTitleText.Text = AppLanguage.T("Select a game to begin");
		EmptyDescriptionText.Text = AppLanguage.T("View installation, configuration, and local save status");
		UserCombo.Header = AppLanguage.T("Save account");
		ReplaceTab.Header = AppLanguage.T("Replace");
		ExportTab.Header = AppLanguage.T("Export");
		SavesTab.Header = AppLanguage.T("Saves and backups");
		SourcePathBox.PlaceholderText = AppLanguage.T("Select a file or drag in a file/folder");
		BrowseSourceButton.Content = AppLanguage.T("Select source");
		ReplaceLabelText.Text = AppLanguage.T("Replace");
		KeepLabelText.Text = AppLanguage.T("Keep");
		IgnoreLabelText.Text = AppLanguage.T("Ignore source");
		PreviewStatusHeaderText.Text = AppLanguage.T("Status");
		PreviewPathHeaderText.Text = AppLanguage.T("Logical path");
		ApplyButton.Content = AppLanguage.T("Apply replacement");
		ExportTitleText.Text = AppLanguage.T("Export current save");
		ExportDescriptionText.Text = AppLanguage.T("Export does not modify the local save. Keep an original copy before replacing.");
		ExportButton.Content = AppLanguage.T("Export folder");
		ExportTypeHeaderText.Text = AppLanguage.T("Type");
		ExportPathHeaderText.Text = AppLanguage.T("Export path");
		CurrentSaveTitleText.Text = AppLanguage.T("Current save");
		OpenSaveButton.Content = AppLanguage.T("Open");
		BackupTitleText.Text = AppLanguage.T("Automatic backup folder");
		BackupDescriptionText.Text = AppLanguage.T("A separate backup is created before every write; one-click restore is not available.");
		OpenBackupsButton.Content = AppLanguage.T("Open");
		StatusText.Text = AppLanguage.T("Ready");
		if (string.IsNullOrWhiteSpace(SourcePathBox.Text)) PreviewHint.Text = AppLanguage.T("No source selected");
		if (string.IsNullOrWhiteSpace(SavePathBox.Text)) SavePathBox.Text = AppLanguage.T("Save not selected");
	}

	private async void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_busy) return;
		if (GameList.SelectedItem is not GameItem item)
		{
			_exportPreview.Clear();
			Workspace.Visibility = Visibility.Collapsed;
			EmptyState.Visibility = Visibility.Visible;
			return;
		}

		var loadSelectedUser = false;
		SetBusy(true, AppLanguage.C("正在读取存档账户..."));
		HideMessage();
		try
		{
			ClearPendingPlan();
			_context = null;
			_supportsBatch = false;
			_supportsExport = false;
			_repository.OverrideWgsPath = item.OverrideWgsPath;
			SelectedGameName.Text = item.Name;
			SelectedGamePackage.Text = item.Package;
			UpdateSelectedGameStatus(item);
			Workspace.Visibility = Visibility.Visible;
			EmptyState.Visibility = Visibility.Collapsed;
			_suppressUserSelection = true;
			_users.Clear();
			UserCombo.SelectedItem = null;
			_suppressUserSelection = false;
			SavePathBox.Text = string.Empty;
			TargetCountText.Text = item.HasLocalSave ? AppLanguage.C("正在读取本地存档") : AppLanguage.C("未发现本地存档");

			if (!item.HasLocalSave)
			{
				PreviewHint.Text = AppLanguage.C("尚未发现可用存档");
				if (item.SaveState == LocalSaveState.Invalid)
				{
					ShowMessage(
						AppLanguage.C("存档结构异常"),
						"检测到了 WGS 账户目录，但索引缺失、损坏或没有可读取的存档文件。",
						InfoBarSeverity.Warning);
					SetStatus(AppLanguage.F("Save structure is invalid for {0}", item.Name));
					return;
				}
				if (item.IsConfigured)
					ShowMessage(
						AppLanguage.C("游戏已安装，尚未发现存档"),
						"请先启动游戏并完成一次存档，然后返回刷新。",
						InfoBarSeverity.Informational);
				else
					ShowMessage(
						AppLanguage.C("游戏已安装，但尚未配置"),
						"当前 games.json 没有该游戏的配置；生成存档后仍可作为候选项目检测。",
						InfoBarSeverity.Warning);
				SetStatus(AppLanguage.IsChinese ? $"{item.Name} 已安装，未发现本地存档" : $"{item.Name} is installed, but no local save was found");
				return;
			}

			var source = _sources.Resolve(item.Game);
			var locations = await Task.Run(() => source.FindUserContainers(item.Game).ToList());
			_suppressUserSelection = true;
			_users.Clear();
			foreach (var location in locations) _users.Add(CreateUserItem(location));
			if (_users.Count == 0)
				throw new InvalidDataException("尚未找到可用存档，请先启动游戏并完成一次存档。");
			UserCombo.SelectedIndex = 0;
			_suppressUserSelection = false;
			loadSelectedUser = true;
			SetStatus(AppLanguage.F("Read {0} save accounts", locations.Count));
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("读取存档失败"), ex);
		}
		finally
		{
			_suppressUserSelection = false;
			SetBusy(false);
		}
		if (loadSelectedUser) await LoadSelectedUserAsync();
	}

	private async void UserCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_suppressUserSelection || _busy) return;
		await LoadSelectedUserAsync();
	}

	private async Task LoadSelectedUserAsync()
	{
		_exportPreview.Clear();
		if (UserCombo.SelectedItem is not UserItem user || GameList.SelectedItem is not GameItem game) return;
		SetBusy(true, AppLanguage.C("正在解析 WGS 结构..."));
		try
		{
			ClearPendingPlan();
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
			SavePathBox.Text = context.UserContainer.Dir;
			var targetCount = context.Containers.Sum(x => x.Files.Count);
			TargetCountText.Text = AppLanguage.IsChinese
				? $"{targetCount} 个 {context.Source.ToUpperInvariant()} 文件"
				: $"{targetCount} {context.Source.ToUpperInvariant()} files";
			await LoadExportPreviewAsync(context);
			var operations = GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context);
			_supportsBatch = operations.Any(x => x.Definition.Id == "replace-entries");
			_supportsExport = operations.Any(x => x.Definition.Kind == OperationKind.Export);
			PreviewHint.Text = _supportsBatch
				? AppLanguage.C("尚未选择来源")
				: structure.RejectionReason ?? AppLanguage.C("该游戏使用专用处理器，不支持通用替换");
			if (game.HasPendingVerification)
				ShowPendingVerification(game);
			else if (string.Equals(context.Game.SupportStatus, GameSupportStatuses.Unsupported, StringComparison.OrdinalIgnoreCase))
				ShowMessage(AppLanguage.C("当前游戏不受支持"), AppLanguage.C("配置已明确标记为不支持，未提供导出或替换操作。"), InfoBarSeverity.Warning);
			else if (configurationError != null)
				ShowMessage(
					AppLanguage.C("验证记录有效，但配置更新失败"),
					AppLanguage.C("内置配置保持原样；请检查本机应用数据目录的写入权限。"),
					InfoBarSeverity.Warning,
					configurationError.Message);
			else if (configurationNameCanceled)
				ShowMessage(
					AppLanguage.C("尚未更新游戏配置"),
					AppLanguage.C("确认中英文名称后才能保存本机游戏配置。"),
					InfoBarSeverity.Warning);
			else if (!game.IsLocallyVerified &&
				string.Equals(context.Game.SupportStatus, GameSupportStatuses.Candidate, StringComparison.OrdinalIgnoreCase))
			{
				if (_supportsBatch)
					ShowMessage(
						AppLanguage.C("已临时识别存档格式"),
						AppLanguage.C("当前结果可用于导出；选择替换来源后会再次核对所有安全映射，验证通过前不会保存配置。"),
						InfoBarSeverity.Informational);
				else
					ShowMessage(AppLanguage.C("候选结构只读"), structure.RejectionReason ?? AppLanguage.C("当前结构无法建立唯一替换映射。"), InfoBarSeverity.Warning);
			}
			else if (!_supportsBatch)
				ShowMessage(AppLanguage.C("当前存档只读"), AppLanguage.C("该游戏使用专用处理器，请使用控制台版本完成专用操作。"), InfoBarSeverity.Warning);
			else if (!game.IsLocallyVerified &&
				string.Equals(context.Game.SupportStatus, GameSupportStatuses.Untested, StringComparison.OrdinalIgnoreCase))
				ShowMessage(AppLanguage.C("配置尚未验证"), AppLanguage.C("可以继续使用现有功能；请保留自动备份并在游戏中检查结果。"), InfoBarSeverity.Warning);
			else if (promotedConfiguration != null)
				ShowMessage(AppLanguage.C("已更新游戏配置"), AppLanguage.C("本机验证结果已持久保存，后续版本会自动读取。"), InfoBarSeverity.Success);
		SetStatus(AppLanguage.F("Loaded {0} save files", targetCount));
		}
		catch (Exception ex)
		{
			_context = null;
			_supportsBatch = false;
			_supportsExport = false;
			ShowError(AppLanguage.C("解析存档失败"), ex);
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

	private async Task LoadExportPreviewAsync(GameSaveContext context)
	{
		_exportPreview.Clear();
		var operation = FindExportOperation(context);
		if (operation == null || operation.GetParameters(context).Count > 0) return;

		try
		{
			var outputNames = await Task.Run(async () =>
			{
				using var workspace = new TempWorkspace();
				var plan = (ExportPlan)await operation.PrepareAsync(
					context,
					new OperationArguments(new Dictionary<string, object?>()),
					workspace,
					CancellationToken.None);
				return plan.Files.Select(file => file.OutputName).ToList();
			});

			if (!ReferenceEquals(_context, context)) return;
			foreach (var outputName in outputNames) _exportPreview.Add(new ExportPreviewItem(outputName));
			TargetCountText.Text = AppLanguage.F("{0} exportable files", outputNames.Count);
		}
		catch
		{
			if (ReferenceEquals(_context, context)) _exportPreview.Clear();
		}
	}

	private async void BrowseSource_Click(object sender, RoutedEventArgs e)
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
		if (file != null) await PreparePreviewAsync(file.Path);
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
			var sourcePath = await TryGetDroppedSourceAsync(e.DataView);
			if (sourcePath == null)
			{
				ShowError(AppLanguage.C("无法导入来源"), new InvalidDataException(AppLanguage.C("请只拖入一个文件或文件夹。")));
				return;
			}

			await PreparePreviewAsync(sourcePath);
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("无法导入来源"), ex);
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

	private async Task PreparePreviewAsync(string sourcePath)
	{
		if (_context == null || _busy) return;
		var context = _context;
		var operation = GameSaveHandlerRegistry.Resolve(context.Game)
			.GetOperations(context)
			.FirstOrDefault(x => x.Definition.Id == "replace-entries");
		if (operation == null)
		{
			ShowError(AppLanguage.C("无法替换"), new NotSupportedException(AppLanguage.C("当前游戏没有通用替换操作。")));
			return;
		}

		SetBusy(true, AppLanguage.C("正在匹配目标文件..."));
		ClearPendingPlan();
		SourcePathBox.Text = sourcePath;
		try
		{
			var prepared = await Task.Run(async () =>
			{
				var workspace = new TempWorkspace();
				try
				{
					var arguments = new OperationArguments(
						new Dictionary<string, object?> { ["batch-source"] = sourcePath });
					var plan = (ImportPlan)await operation.PrepareAsync(
						context, arguments, workspace, CancellationToken.None);
					return (workspace, plan);
				}
				catch
				{
					workspace.Dispose();
					throw;
				}
			});

			if (!ReferenceEquals(_context, context))
			{
				prepared.workspace.Dispose();
				return;
			}
			if (context.Game is UnregisteredGameInfo &&
				!string.IsNullOrWhiteSpace(prepared.plan.DetectedHandler) &&
				GameList.SelectedItem is GameItem selectedGame)
			{
				var detectedGame = context.Game with
				{
					Handler = prepared.plan.DetectedHandler!,
					HandlerArgs = prepared.plan.DetectedHandlerArgs
				};
				var detectedContext = context with { Game = detectedGame };
				var assessment = SaveStructureAnalyzer.Inspect(detectedContext);
				if (!assessment.IsDetected ||
					!string.Equals(
						assessment.DetectedHandler,
						prepared.plan.DetectedHandler,
						StringComparison.OrdinalIgnoreCase))
				{
					prepared.workspace.Dispose();
					throw new InvalidDataException(
						assessment.RejectionReason ?? AppLanguage.C("来源辅助识别结果无法应用到当前 WGS 结构。"));
				}

				context = detectedContext;
				_context = detectedContext;
				selectedGame.UseCandidateConfiguration(detectedGame);
				selectedGame.SetCurrentStructureFingerprint(assessment.Fingerprint);
				UpdateSelectedGameStatus(selectedGame);
				await LoadExportPreviewAsync(detectedContext);
			}
			_pendingWorkspace = prepared.workspace;
			_pendingPlan = prepared.plan;
			_preview.Clear();
			foreach (var entry in prepared.plan.Preview ?? Array.Empty<ImportPreviewEntry>())
				_preview.Add(new PreviewItem(entry));
			UpdatePreviewCounts();
			PreviewHint.Text = AppLanguage.F("Automatically detected and matched {0} target files", prepared.plan.Mutations.Count);
			ShowMessage(AppLanguage.C("预览已生成"), AppLanguage.C("已结合来源文件核对存档格式；尚未写入，请检查替换、保留和忽略来源的数量。"), InfoBarSeverity.Success);
			SetStatus(AppLanguage.C("预览已生成，尚未写入存档"));
		}
		catch (Exception ex)
		{
			ResetPreview();
			ShowError(AppLanguage.C("无法生成替换预览"), ex);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async void Apply_Click(object sender, RoutedEventArgs e)
	{
		if (_context == null || _pendingPlan == null || _pendingWorkspace == null || _busy) return;
		var replaceCount = _pendingPlan.Mutations.Count;
		var keepCount = _pendingPlan.Preview?.Count(x => x.Status == ImportPreviewStatus.Keep) ?? 0;
		var confirmed = await ConfirmAsync(
			AppLanguage.T("Confirm replacement"),
			AppLanguage.IsChinese
				? $"将替换 {replaceCount} 个文件，并保留 {keepCount} 个现有文件。\n\n继续前请关闭游戏和 Xbox 应用。"
				: $"Replace {replaceCount} files and keep {keepCount} existing files.\n\nClose the game and Xbox app before continuing.",
			AppLanguage.T("Continue replacement"));
		if (!confirmed) return;

		var context = _context;
		var plan = _pendingPlan;
		SetBusy(true, AppLanguage.C("正在备份并替换存档..."));
		try
		{
			var result = await Task.Run(() => new OperationExecutor(_repository).ExecuteImport(context, plan));
			var completedAt = DateTimeOffset.UtcNow;
			var structureFingerprint = SaveStructureAnalyzer.Inspect(context).Fingerprint;
			var historySaved = _operationHistory.TryRecordReplacement(
				context.Game.Package,
				completedAt,
				result.AffectedFiles,
				structureFingerprint,
				context.Game.Handler,
				context.Game.HandlerArgs);
			if (GameList.SelectedItem is GameItem selectedGame)
			{
				selectedGame.SetLastReplacement(new ReplacementHistory(
					completedAt,
					result.AffectedFiles,
					structureFingerprint,
					Handler: context.Game.Handler,
					HandlerArgs: context.Game.HandlerArgs));
				UpdateSelectedGameStatus(selectedGame);
			}
		SetStatus(AppLanguage.F("Replaced {0} files", result.AffectedFiles));
		await ShowDialogAsync(AppLanguage.C("操作完成"), AppLanguage.IsChinese
			? $"已替换 {result.AffectedFiles} 个文件。\n\n备份位置：\n{result.BackupPath}"
			: $"Replaced {result.AffectedFiles} files.\n\nBackup location:\n{result.BackupPath}");
			ClearPendingPlan();
			SourcePathBox.Text = string.Empty;
			ShowMessage(
				AppLanguage.C("替换完成，待游戏内验证"),
					historySaved
					? AppLanguage.C("最近操作已记录。请启动游戏检查存档，并保留本次自动备份。")
					: AppLanguage.C("请启动游戏检查存档；本次替换历史未能保存，但不影响已经完成的替换。"),
				historySaved ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("替换失败"), ex);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async void Export_Click(object sender, RoutedEventArgs e)
	{
		if (_context == null || _busy) return;
		var destination = await PickExportFolderAsync();
		if (destination == null) return;
		var context = _context;
		var operation = FindExportOperation(context);
		if (operation == null)
		{
			ShowError(AppLanguage.C("无法导出"), new NotSupportedException(AppLanguage.C("当前游戏没有可用的导出操作。")));
			return;
		}
		if (operation.GetParameters(context).Count > 0)
		{
			ShowError(AppLanguage.C("无法导出"), new NotSupportedException(AppLanguage.C("该游戏需要专用导出参数，请使用控制台版本。")));
			return;
		}

		SetBusy(true, AppLanguage.C("正在导出存档..."));
		try
		{
			var result = await Task.Run(async () =>
			{
				using var workspace = new TempWorkspace();
				var plan = (ExportPlan)await operation.PrepareAsync(
					context,
					new OperationArguments(new Dictionary<string, object?>()),
					workspace,
					CancellationToken.None);
				return new OperationExecutor(_repository).ExecuteExport(plan, destination);
			});
		SetStatus(AppLanguage.F("Exported {0} files", result.AffectedFiles));
		await ShowDialogAsync(AppLanguage.C("导出完成"), AppLanguage.IsChinese
			? $"已导出 {result.AffectedFiles} 个文件。\n\n位置：\n{result.OutputPath}"
			: $"Exported {result.AffectedFiles} files.\n\nLocation:\n{result.OutputPath}");
		}
		catch (Exception ex)
		{
			ShowError(AppLanguage.C("导出失败"), ex);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async void CustomPath_Click(object sender, RoutedEventArgs e)
	{
		if (_busy) return;
		var selectedPath = await PickFolderAsync();
		if (selectedPath == null) return;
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
			ApplyGameFilter();
			GameCountText.Text = _allGames.Count.ToString();
			selectedItem = item;
		}
		catch (Exception ex)
		{
			_repository.OverrideWgsPath = previousOverrideWgsPath;
			ShowError(AppLanguage.C("添加 WGS 路径失败"), ex);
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
		OpenDirectory(SavePathBox.Text);
	}

	private void OpenBackups_Click(object sender, RoutedEventArgs e)
	{
		Directory.CreateDirectory(IoExtensions.BackupOutput);
		OpenDirectory(IoExtensions.BackupOutput);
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

	private static void OpenDirectory(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
		Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
	}

	private void UpdatePreviewCounts()
	{
		ReplaceCount.Text = _preview.Count(x => x.Status == ImportPreviewStatus.Replace).ToString();
		KeepCount.Text = _preview.Count(x => x.Status == ImportPreviewStatus.Keep).ToString();
		IgnoreCount.Text = _preview.Count(x => x.Status == ImportPreviewStatus.Ignore).ToString();
	}

	private void ResetPreview()
	{
		_preview.Clear();
		UpdatePreviewCounts();
		PreviewHint.Text = AppLanguage.C("尚未生成有效预览");
	}

	private void ClearPendingPlan()
	{
		_pendingPlan = null;
		_pendingWorkspace?.Dispose();
		_pendingWorkspace = null;
		ResetPreview();
	}

	private void SetBusy(bool busy, string? message = null)
	{
		_busy = busy;
		BusyRing.IsActive = busy;
		BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
		RefreshButton.IsEnabled = !busy;
		GameList.IsEnabled = !busy;
		UserCombo.IsEnabled = !busy && _users.Count > 0;
		CustomPathButton.IsEnabled = !busy;
		BrowseSourceButton.IsEnabled = !busy && _context != null && _supportsBatch;
		ExportButton.IsEnabled = !busy && _context != null && _supportsExport;
		ApplyButton.IsEnabled = !busy && _pendingPlan?.Mutations.Count > 0;
		if (!string.IsNullOrWhiteSpace(message)) SetStatus(message);
	}

	private void SetStatus(string message)
	{
		StatusText.Text = message;
		StatusText.ClearValue(TextBlock.ForegroundProperty);
	}

	private void SetErrorStatus(string message)
	{
		StatusText.Text = message;
		StatusText.Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 196, 43, 28));
	}

	private void ShowMessage(string title, string message, InfoBarSeverity severity)
	{
		ShowMessageCore(title, message, severity, null);
	}

	private void ShowError(string title, Exception exception)
	{
		SetErrorStatus(title);
		var details = DescribeError(exception);
		ShowMessageCore(title, details.Summary, InfoBarSeverity.Error, details);
	}

	private void ShowMessage(string title, string message, InfoBarSeverity severity, string? technicalDetails)
	{
		var details = technicalDetails == null
			? null
			: new ErrorPresentation(message, message, AppLanguage.C("当前操作未完成。"), AppLanguage.C("请根据问题说明检查后重试。"), technicalDetails);
		ShowMessageCore(title, message, severity, details);
	}

	private void ShowMessageCore(string title, string message, InfoBarSeverity severity, ErrorPresentation? details)
	{
		_successMessageTimer.Stop();
		var summary = NormalizeMessage(message);
		MessageSummaryText.Text = $"{title}：{summary}";
		_messageDetailsTitle = details == null ? null : title;
		_messageDetailsDescription = details?.Description;
		_messageDetailsCause = details?.Cause;
		_messageDetailsAction = details?.Action;
		_messageDetailsDiagnostic = details?.Diagnostic;
		MessageDetailsButton.Visibility = details == null ? Visibility.Collapsed : Visibility.Visible;
		MessageActionButton.Visibility = Visibility.Collapsed;
		MessageActionButton.IsEnabled = true;
		ApplyMessageSeverity(severity);
		MessagePanel.Visibility = Visibility.Visible;
		if (severity == InfoBarSeverity.Success) _successMessageTimer.Start();
	}

	private static string NormalizeMessage(string message)
	{
		var parts = message.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		return string.Join(" ", parts);
	}

	private void ApplyMessageSeverity(InfoBarSeverity severity)
	{
		var (background, border, foreground, glyph) = severity switch
		{
			InfoBarSeverity.Error => ("#FDE7E9", "#F1AEB5", "#B42318", "\uE783"),
			InfoBarSeverity.Warning => ("#FFF4CE", "#E5C365", "#8A5B17", "\uE7BA"),
			InfoBarSeverity.Success => ("#DDF3EC", "#93D2C0", "#176A55", "\uE73E"),
			_ => ("#E8EEF5", "#B6C3D1", "#334155", "\uE946")
		};

		MessagePanel.Background = new SolidColorBrush(ColorHelper.FromArgb(255,
			Convert.ToByte(background[1..3], 16), Convert.ToByte(background[3..5], 16), Convert.ToByte(background[5..7], 16)));
		MessagePanel.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255,
			Convert.ToByte(border[1..3], 16), Convert.ToByte(border[3..5], 16), Convert.ToByte(border[5..7], 16)));
		var foregroundBrush = new SolidColorBrush(ColorHelper.FromArgb(255,
			Convert.ToByte(foreground[1..3], 16), Convert.ToByte(foreground[3..5], 16), Convert.ToByte(foreground[5..7], 16)));
		MessageIcon.Glyph = glyph;
		MessageIcon.Foreground = foregroundBrush;
		MessageSummaryText.Foreground = foregroundBrush;
	}

	private void HideMessage()
	{
		_successMessageTimer.Stop();
		MessagePanel.Visibility = Visibility.Collapsed;
		MessageSummaryText.Text = string.Empty;
		MessageDetailsButton.Visibility = Visibility.Collapsed;
		MessageActionButton.Visibility = Visibility.Collapsed;
		_updateActionPending = false;
		_availableUpdate = null;
		_messageDetailsTitle = null;
		_messageDetailsDescription = null;
		_messageDetailsCause = null;
		_messageDetailsAction = null;
		_messageDetailsDiagnostic = null;
	}

	private void DismissMessage_Click(object sender, RoutedEventArgs e)
	{
		HideMessage();
	}

	private void SuccessMessageTimer_Tick(object? sender, object e)
	{
		HideMessage();
		if (GameList.SelectedItem is GameItem game && game.HasPendingVerification && _context != null)
			ShowPendingVerification(game);
	}

	private void ShowPendingVerification(GameItem game)
	{
		ShowMessage(
			AppLanguage.C("最近替换待验证"),
			AppLanguage.C("请确认游戏能够正常读取替换后的存档，再标记验证通过。"),
			InfoBarSeverity.Warning);
		MessageActionButton.Content = AppLanguage.T("Verified");
		MessageActionButton.Visibility = Visibility.Visible;
	}

	private async void MessageAction_Click(object sender, RoutedEventArgs e)
	{
		if (_busy || _context == null || GameList.SelectedItem is not GameItem game) return;
		VerifiedGameNames? names = null;
		if (!game.IsConfigured)
		{
			names = await RequestVerifiedGameNamesAsync(game);
			if (names == null) return;
		}
		var fingerprint = SaveStructureAnalyzer.Inspect(_context).Fingerprint;
		var verifiedAt = DateTimeOffset.UtcNow;
		if (!_operationHistory.TryMarkReplacementVerified(game.Package, fingerprint, verifiedAt))
		{
			ShowMessage(AppLanguage.C("无法保存验证状态"), AppLanguage.C("替换记录不存在或本机验证状态无法写入。"), InfoBarSeverity.Warning);
			return;
		}

		game.MarkReplacementVerified(fingerprint, verifiedAt);
		SetBusy(true, AppLanguage.C("正在保存本机游戏配置..."));
		try
		{
			var update = await PromoteVerifiedConfigurationAsync(game, names);
			if (_context != null) _context = _context with { Game = update.Game };
			UpdateSelectedGameStatus(game);
			SetStatus(AppLanguage.IsChinese
				? (update.Persisted ? $"已验证并保存 {game.Name} 的本机配置" : $"已验证 {game.Name}")
				: (update.Persisted ? $"Verified and saved local configuration for {game.Name}" : $"Verified {game.Name}"));
			ShowMessage(
				update.Persisted ? AppLanguage.C("已验证并保存配置") : AppLanguage.C("验证状态已保存"),
				update.Persisted
					? AppLanguage.IsChinese
						? $"本机游戏配置已{(update.Added ? "新增" : "更新")}，后续版本会自动读取。"
						: $"The local game configuration was {(update.Added ? "added" : "updated")} and will be read automatically by later versions."
					: AppLanguage.C("该游戏已有内置配置，无需重复保存。"),
				InfoBarSeverity.Success);
		}
		catch (Exception ex)
		{
			UpdateSelectedGameStatus(game);
			ShowMessage(
				AppLanguage.C("验证已保存，但本机配置保存失败"),
				AppLanguage.C("内置配置保持原样；请检查本机应用数据目录的写入权限。"),
				InfoBarSeverity.Warning,
				ex.Message);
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
			SelectedGamePackage.Text = game.Package;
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

	private async void MessageDetails_Click(object sender, RoutedEventArgs e)
	{
		if (string.IsNullOrWhiteSpace(_messageDetailsDescription)) return;

		var content = new StackPanel { Spacing = 12, MaxWidth = 620 };
		content.Children.Add(new TextBlock { Text = AppLanguage.T("Problem description"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
		content.Children.Add(new TextBlock
		{
			Text = _messageDetailsDescription ?? string.Empty,
			TextWrapping = TextWrapping.Wrap,
			IsTextSelectionEnabled = true
		});
		AddDetailsSection(content, AppLanguage.T("Suggested action"), _messageDetailsAction);

		var scrollViewer = new ScrollViewer
		{
			Content = content,
			MaxHeight = 420,
			HorizontalScrollMode = ScrollMode.Disabled,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto
		};
		var dialog = new ContentDialog
		{
			XamlRoot = RootGrid.XamlRoot,
			Title = _messageDetailsTitle ?? AppLanguage.T("Technical details"),
			Content = scrollViewer,
			CloseButtonText = AppLanguage.T("Close"),
			DefaultButton = ContentDialogButton.Close
		};
		await dialog.ShowAsync();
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

	private static ErrorPresentation DescribeError(Exception exception)
	{
		if (exception.Message.Equals("No user container found, directory is not on wgs format", StringComparison.OrdinalIgnoreCase))
			return new(AppLanguage.C("尚未找到可用存档"), AppLanguage.C("当前游戏目录中没有可读取的 WGS 存档。"), AppLanguage.C("游戏尚未创建存档，或当前选择的目录不是有效的 WGS 账户目录。"), AppLanguage.C("启动游戏并完成一次存档，然后重新扫描。"), null);

		if (exception.Message.StartsWith("Duplicate export path:", StringComparison.OrdinalIgnoreCase) ||
			exception.Message.StartsWith("Duplicate mapped output path:", StringComparison.OrdinalIgnoreCase))
		{
			return new(AppLanguage.C("存档路径存在冲突"), AppLanguage.C("多个存档文件被映射到了同一个输出路径，操作已停止。"), AppLanguage.C("当前游戏配置或自动识别结果无法唯一确定文件位置。"), AppLanguage.C("请重新扫描；如果问题持续出现，需要校正该游戏的存档配置。"), ExtractDiagnosticValue(exception.Message));
		}

		if (exception.Message.StartsWith("Batch source file must be a ZIP archive:", StringComparison.OrdinalIgnoreCase))
			return new(AppLanguage.C("所选文件格式不支持"), AppLanguage.C("当前批量来源不是有效的 ZIP 压缩包。"), AppLanguage.C("批量导入仅能读取 ZIP 或保留目录结构的文件夹。"), AppLanguage.C("请选择 ZIP 文件，或直接选择对应的存档文件夹。"), ExtractDiagnosticValue(exception.Message));

		if (exception.Message.StartsWith("Single source file does not match", StringComparison.OrdinalIgnoreCase))
			return new(AppLanguage.C("所选文件无法匹配当前存档"), AppLanguage.C("软件没有在当前游戏的 WGS 存档中找到与该文件对应的位置。"), AppLanguage.C("该文件可能不是存档文件、属于其他游戏，或文件名与目标存档结构不一致。"), AppLanguage.C("请选择该游戏实际导出的存档文件；包含多个文件时，建议选择完整文件夹或 ZIP。"), AppLanguage.F("Source file: {0}", ExtractDiagnosticValue(exception.Message)));

		if (exception.Message.StartsWith("Single source file name is ambiguous", StringComparison.OrdinalIgnoreCase))
			return new(AppLanguage.C("无法确定文件的替换位置"), AppLanguage.C("当前存档中存在多个可匹配的同名文件，软件无法安全选择目标。"), AppLanguage.C("单个文件缺少原始目录信息，匹配结果不唯一。"), AppLanguage.C("请使用保留原始目录结构的文件夹或 ZIP。"), AppLanguage.F("Source file: {0}", ExtractDiagnosticValue(exception.Message)));

		if (exception.Message.StartsWith("No unique source-assisted WGS mapping", StringComparison.OrdinalIgnoreCase))
			return new(AppLanguage.C("无法识别来源存档结构"), AppLanguage.C("来源文件无法与当前 XGP 存档建立唯一对应关系。"), AppLanguage.C("来源可能不属于当前游戏，或缺少用于识别的原始文件名和目录结构。"), AppLanguage.C("确认来源属于同一游戏，并选择完整存档文件夹或 ZIP。"), ExtractDiagnosticValue(exception.Message));

		if (exception.Message.StartsWith("The selected source matches multiple WGS mappings", StringComparison.OrdinalIgnoreCase))
			return new(AppLanguage.C("来源存档存在多个匹配结果"), AppLanguage.C("软件无法唯一确定来源文件应写入的 WGS 位置，因此没有执行写入。"), AppLanguage.C("当前来源结构可以对应多个候选位置。"), AppLanguage.C("请保留来源的完整目录结构后重新选择，或使用该游戏已验证的配置。"), ExtractDiagnosticValue(exception.Message));

		var description = NormalizeMessage(exception.Message);
		return new(
			AppLanguage.C("操作未完成"),
			AppLanguage.IsChinese
				? (string.IsNullOrWhiteSpace(description) ? AppLanguage.C("软件遇到未识别的问题，操作已停止。") : description)
				: (string.IsNullOrWhiteSpace(description) ? "The software encountered an unclassified problem and stopped." : description),
			AppLanguage.C("当前错误尚未归类，无法自动给出确定原因。"),
			AppLanguage.C("确认所选游戏、账户和来源文件后重试；问题持续出现时请保留诊断信息。"),
			exception.GetType().Name);
	}

	private static string ExtractDiagnosticValue(string message)
	{
		var separator = message.IndexOf(':');
		return separator >= 0 && separator + 1 < message.Length
			? message[(separator + 1)..].Trim()
			: message.Trim();
	}

	private sealed record ErrorPresentation(
		string Summary,
		string Description,
		string Cause,
		string Action,
		string? Diagnostic);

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
		int Show(IntPtr parent);
		int SetFileTypes(uint count, IntPtr filters);
		int SetFileTypeIndex(uint index);
		int GetFileTypeIndex(out uint index);
		int Advise(IntPtr events, out uint cookie);
		int Unadvise(uint cookie);
		int SetOptions(FileDialogOptions options);
		int GetOptions(out FileDialogOptions options);
		int SetDefaultFolder(IShellItem folder);
		int SetFolder(IShellItem folder);
		int GetFolder(out IShellItem folder);
		int GetCurrentSelection(out IShellItem item);
		int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
		int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
		int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
		int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
		int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
		int GetResult(out IShellItem item);
		int AddPlace(IShellItem place, int placement);
		int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
		int Close(int result);
		int SetClientGuid(ref Guid guid);
		int ClearClientData();
		int SetFilter(IntPtr filter);
	}

	[ComImport]
	[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IShellItem
	{
		int BindToHandler(IntPtr bindCtx, ref Guid handler, ref Guid riid, out IntPtr result);
		int GetParent(out IShellItem parent);
		int GetDisplayName(ShellItemDisplayName nameType, out IntPtr name);
		int GetAttributes(uint attributes, out uint result);
		int Compare(IShellItem item, uint hint, out int order);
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
			ReplacementHistory? lastReplacement)
		{
			Game = game;
			OverrideWgsPath = overrideWgsPath;
			IsInstalled = isInstalled;
			SaveState = saveState;
			LastReplacement = lastReplacement;
		}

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
		public bool HasPendingVerification => GameVerificationPolicy.HasPendingVerification(
			Game,
			LastReplacement,
			CurrentStructureFingerprint);
		public string Name => Game.Name;
		public string Package => Game.Package ?? string.Empty;
		public string SummaryStatusLabel
		{
			get
			{
				if (SaveState == LocalSaveState.Invalid) return AppLanguage.C("存档异常");
				if (!HasLocalSave) return AppLanguage.C("未发现存档");
				if (string.Equals(Game.SupportStatus, GameSupportStatuses.Unsupported, StringComparison.OrdinalIgnoreCase))
					return AppLanguage.C("不支持");
				if (HasPendingVerification) return AppLanguage.C("待游戏验证");
				if (IsLocallyVerified) return string.Empty;
				if (!IsConfigured) return AppLanguage.C("未配置");
				if (string.Equals(Game.SupportStatus, GameSupportStatuses.Candidate, StringComparison.OrdinalIgnoreCase))
					return AppLanguage.C("候选配置");
				if (string.Equals(Game.SupportStatus, GameSupportStatuses.Untested, StringComparison.OrdinalIgnoreCase))
					return AppLanguage.C("配置未验证");
				return string.Empty;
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

		public void SetLastReplacement(ReplacementHistory history)
		{
			LastReplacement = history;
			NotifyStatusChanged();
		}

		public void SetCurrentStructureFingerprint(string fingerprint)
		{
			CurrentStructureFingerprint = fingerprint;
			NotifyStatusChanged();
		}

		public void MarkReplacementVerified(string fingerprint, DateTimeOffset verifiedAtUtc)
		{
			if (LastReplacement == null) return;
			CurrentStructureFingerprint = fingerprint;
			LastReplacement = LastReplacement with
			{
				StructureFingerprint = fingerprint,
				VerifiedAtUtc = verifiedAtUtc.ToUniversalTime()
			};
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
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SummaryStatusLabel)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SaveStateLabel)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ConfigStatusLabel)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailStatusLabel)));
		}
	}

	private bool IsInsideActiveReplacePane(DragEventArgs e)
	{
		if (!ReferenceEquals(WorkspaceTabs.SelectedItem, ReplaceTab) ||
			RightPane.ActualWidth <= 0)
			return false;
		var position = e.GetPosition(RightPane);
		return position.X >= 0 && position.X <= RightPane.ActualWidth;
	}

	private sealed record UserItem(UserContainerFolder Location, string Label);
	private sealed record VerifiedGameNames(string Chinese, string English);

	private sealed record ExportPreviewItem(string OutputName)
	{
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

	private sealed record PreviewItem(string LogicalPath, ImportPreviewStatus Status)
	{
		public PreviewItem(ImportPreviewEntry entry) : this(entry.LogicalPath, entry.Status) { }

		public string StatusLabel => Status switch
		{
			ImportPreviewStatus.Replace => AppLanguage.C("替换"),
			ImportPreviewStatus.Keep => AppLanguage.C("保留"),
			ImportPreviewStatus.Ignore => AppLanguage.C("忽略"),
			_ => Status.ToString()
		};

		public string StatusGlyph => Status switch
		{
			ImportPreviewStatus.Replace => "\uE73E",
			ImportPreviewStatus.Keep => "\uE7C3",
			ImportPreviewStatus.Ignore => "\uE711",
			_ => "\uE946"
		};

		public SolidColorBrush StatusBrush => Status switch
		{
			ImportPreviewStatus.Replace => new SolidColorBrush(ColorHelper.FromArgb(255, 23, 106, 85)),
			ImportPreviewStatus.Keep => new SolidColorBrush(ColorHelper.FromArgb(255, 83, 98, 115)),
			ImportPreviewStatus.Ignore => new SolidColorBrush(ColorHelper.FromArgb(255, 138, 91, 23)),
			_ => new SolidColorBrush(Colors.Gray)
		};
	}
}
