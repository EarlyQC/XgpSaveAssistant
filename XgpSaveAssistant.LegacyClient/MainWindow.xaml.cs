using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using XgpSaveAssistant.Core;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;
using XgpSaveAssistant.Core.SaveSources;
using GameCatalog = XgpSaveAssistant.Core.Common.GameList;

namespace XgpSaveAssistant.LegacyClient;

public partial class MainWindow : Window
{
	private readonly XboxContainerRepository _repository = new();
	private readonly GameSaveSourceResolver _sources;
	private readonly ObservableCollection<GameItem> _visibleGames = new();
	private readonly ObservableCollection<UserItem> _users = new();
	private readonly ObservableCollection<PreviewItem> _preview = new();
	private readonly List<GameItem> _allGames = new();
	private List<GameInfo> _registeredGames = new();
	private GameSaveContext? _context;
	private TempWorkspace? _pendingWorkspace;
	private ImportPlan? _pendingPlan;
	private bool _busy;
	private bool _suppressUserSelection;
	private bool _supportsBatch;

	public MainWindow()
	{
		InitializeComponent();
		_sources = new GameSaveSourceResolver(new WgsGameSaveSource(_repository));
		GameList.ItemsSource = _visibleGames;
		UserCombo.ItemsSource = _users;
		PreviewGrid.ItemsSource = _preview;
		BackupPathBox.Text = IoExtensions.BackupOutput;
	}

	private async void Window_Loaded(object sender, RoutedEventArgs e)
	{
		if (Environment.GetEnvironmentVariable("XGP_SAVE_ASSISTANT_CLIENT_DEMO") == "1")
		{
			LoadDemoState();
			return;
		}
		await RefreshGamesAsync();
	}

	private void Window_Closing(object? sender, CancelEventArgs e)
	{
		ClearPendingPlan();
	}

	private async Task RefreshGamesAsync()
	{
		if (_busy) return;
		SetBusy(true, "正在扫描游戏...");
		try
		{
			ClearPendingPlan();
			_repository.OverrideWgsPath = null;
			var result = await Task.Run(() =>
			{
				var registered = GameCatalog.ReadGameList();
				var discovered = GameCatalog.DiscoverUserGames(registered, _sources)
					.OrderBy(x => x.Source)
					.ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
					.ToList();
				return (registered, discovered);
			});

			_registeredGames = result.registered;
			_allGames.Clear();
			_allGames.AddRange(result.discovered.Select(x => new GameItem(x, null)));
			ApplyGameFilter();
			GameCountText.Text = _allGames.Count.ToString();
			SetStatus(_allGames.Count == 0 ? "未检测到游戏" : $"已检测到 {_allGames.Count} 个游戏");
		}
		catch (Exception ex)
		{
			ShowError("扫描游戏失败", ex);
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
		SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
		ApplyGameFilter();
	}

	private void LoadDemoState()
	{
		_busy = true;
		var samples = new[]
		{
			new GameItem(new GameInfo("Forza Horizon 5", "Microsoft.624F8B84B80_8wekyb3d8bbwe", "forza", null), null),
			new GameItem(new GameInfo("Sea of Stars", "SabotageStudio.SeaofStars_p3aneehax6csy", "1cnf", null), null),
			new GameItem(new GameInfo("Palworld", "PocketpairInc.Palworld_ad4psfrxyesvt", "palworld", null), null)
		};
		_allGames.AddRange(samples);
		ApplyGameFilter();
		GameList.SelectedIndex = 0;
		GameCountText.Text = samples.Length.ToString();
		_users.Add(new UserItem(new UserContainerFolder("00000001", @"C:\Demo\wgs\00000001_1")));
		_suppressUserSelection = true;
		UserCombo.SelectedIndex = 0;
		_suppressUserSelection = false;
		SelectedGameName.Text = samples[0].Name;
		SelectedGamePackage.Text = samples[0].Package;
		SavePathBox.Text = @"C:\Demo\wgs\00000001_1";
		TargetCountText.Text = "8 个 WGS 文件";
		_preview.Add(new PreviewItem("Profile/ProfileData", ImportPreviewStatus.Replace));
		_preview.Add(new PreviewItem("SaveGame/Slot01.sav", ImportPreviewStatus.Replace));
		_preview.Add(new PreviewItem("Settings/UserSettings", ImportPreviewStatus.Keep));
		_preview.Add(new PreviewItem("screenshots/preview.png", ImportPreviewStatus.Ignore));
		UpdatePreviewCounts();
		SourcePathBox.Text = @"D:\Saves\ForzaHorizon5.zip";
		PreviewHint.Text = "演示预览：尚未写入存档";
		Workspace.Visibility = Visibility.Visible;
		EmptyState.Visibility = Visibility.Collapsed;
		BrowseZipButton.IsEnabled = false;
		BrowseFolderButton.IsEnabled = false;
		ApplyButton.IsEnabled = false;
		ExportButton.IsEnabled = false;
		_busy = false;
		SetStatus("视觉检查模式");
	}

	private async void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_busy) return;
		if (GameList.SelectedItem is not GameItem item)
		{
			Workspace.Visibility = Visibility.Collapsed;
			EmptyState.Visibility = Visibility.Visible;
			return;
		}

		var loadSelectedUser = false;
		SetBusy(true, "正在读取存档账户...");
		try
		{
			ClearPendingPlan();
			_context = null;
			_repository.OverrideWgsPath = item.OverrideWgsPath;
			SelectedGameName.Text = item.Name;
			SelectedGamePackage.Text = item.Package;
			Workspace.Visibility = Visibility.Visible;
			EmptyState.Visibility = Visibility.Collapsed;

			var source = _sources.Resolve(item.Game);
			var locations = await Task.Run(() => source.FindUserContainers(item.Game).ToList());
			_suppressUserSelection = true;
			_users.Clear();
			foreach (var location in locations) _users.Add(new UserItem(location));
			if (_users.Count == 0) throw new InvalidDataException("没有找到可用的存档账户目录。");
			UserCombo.SelectedIndex = 0;
			_suppressUserSelection = false;
			loadSelectedUser = true;
			SetStatus($"已读取 {locations.Count} 个存档账户");
		}
		catch (Exception ex)
		{
			ShowError("读取存档失败", ex);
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
		if (UserCombo.SelectedItem is not UserItem user || GameList.SelectedItem is not GameItem game) return;
		SetBusy(true, "正在解析 WGS 结构...");
		try
		{
			ClearPendingPlan();
			var source = _sources.Resolve(game.Game);
			var context = await Task.Run(() => source.CreateContext(game.Game, user.Location));
			_context = context;
			SavePathBox.Text = context.UserContainer.Dir;
			var targetCount = context.Containers.Sum(x => x.Files.Count);
			TargetCountText.Text = $"{targetCount} 个 {context.Source.ToUpperInvariant()} 文件";
			_supportsBatch = GameSaveHandlerRegistry.Resolve(context.Game)
				.GetOperations(context)
				.Any(x => x.Definition.Id == "replace-entries");
			BrowseZipButton.IsEnabled = _supportsBatch;
			BrowseFolderButton.IsEnabled = _supportsBatch;
			PreviewHint.Text = _supportsBatch ? "尚未选择来源" : "该游戏使用专用处理器，不支持通用批量替换";
			SetStatus($"已加载 {targetCount} 个存档文件");
		}
		catch (Exception ex)
		{
			ShowError("解析存档失败", ex);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async void BrowseZip_Click(object sender, RoutedEventArgs e)
	{
		var dialog = new OpenFileDialog
		{
			Title = "选择替换来源 ZIP",
			Filter = "ZIP 存档包 (*.zip)|*.zip",
			CheckFileExists = true
		};
		if (dialog.ShowDialog(this) == true)
			await PreparePreviewAsync(dialog.FileName);
	}

	private async void BrowseFolder_Click(object sender, RoutedEventArgs e)
	{
		var dialog = new OpenFolderDialog { Title = "选择替换来源目录" };
		if (dialog.ShowDialog(this) == true)
			await PreparePreviewAsync(dialog.FolderName);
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
			ShowError("无法批量替换", new NotSupportedException("当前游戏没有通用批量替换操作。"));
			return;
		}

		SetBusy(true, "正在匹配目标文件...");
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
			_pendingWorkspace = prepared.workspace;
			_pendingPlan = prepared.plan;
			_preview.Clear();
			foreach (var entry in prepared.plan.Preview ?? Array.Empty<ImportPreviewEntry>())
				_preview.Add(new PreviewItem(entry));
			UpdatePreviewCounts();
			ApplyButton.IsEnabled = prepared.plan.Mutations.Count > 0;
			PreviewHint.Text = $"已匹配 {prepared.plan.Mutations.Count} 个目标文件";
			SetStatus("预览已生成，尚未写入存档");
		}
		catch (Exception ex)
		{
			ResetPreview();
			ShowError("无法生成替换预览", ex);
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
		var confirmation = MessageBox.Show(
			this,
			$"将替换 {replaceCount} 个文件，并保留 {keepCount} 个现有文件。\n\n继续前请关闭游戏和 Xbox 应用。",
			"确认批量替换",
			MessageBoxButton.OKCancel,
			MessageBoxImage.Warning);
		if (confirmation != MessageBoxResult.OK) return;

		var context = _context;
		var plan = _pendingPlan;
		SetBusy(true, "正在备份并替换存档...");
		try
		{
			var result = await Task.Run(() => new OperationExecutor(_repository).ExecuteImport(context, plan));
			SetStatus($"已替换 {result.AffectedFiles} 个文件");
			MessageBox.Show(
				this,
				$"替换完成。\n\n备份位置：\n{result.BackupPath}",
				"操作完成",
				MessageBoxButton.OK,
				MessageBoxImage.Information);
			ClearPendingPlan();
			SourcePathBox.Clear();
		}
		catch (Exception ex)
		{
			ShowError("批量替换失败", ex);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async void Export_Click(object sender, RoutedEventArgs e)
	{
		if (_context == null || _busy) return;
		var dialog = new OpenFolderDialog { Title = "选择导出目录" };
		if (dialog.ShowDialog(this) != true) return;
		var context = _context;
		var operation = GameSaveHandlerRegistry.Resolve(context.Game)
			.GetOperations(context)
			.FirstOrDefault(x => x.Definition.Id == "extract")
			?? GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context)
				.FirstOrDefault(x => x.Definition.Kind == OperationKind.Export);
		if (operation == null)
		{
			ShowError("无法导出", new NotSupportedException("当前游戏没有可用的导出操作。"));
			return;
		}
		if (operation.GetParameters(context).Count > 0)
		{
			ShowError("无法导出", new NotSupportedException("该游戏需要专用导出参数，请使用控制台版本。"));
			return;
		}

		SetBusy(true, "正在导出存档...");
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
				return new OperationExecutor(_repository).ExecuteExport(plan, dialog.FolderName);
			});
			SetStatus($"已导出 {result.AffectedFiles} 个文件");
			MessageBox.Show(this, $"导出完成：\n{result.OutputPath}", "操作完成", MessageBoxButton.OK, MessageBoxImage.Information);
		}
		catch (Exception ex)
		{
			ShowError("导出失败", ex);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async void CustomPath_Click(object sender, RoutedEventArgs e)
	{
		if (_busy) return;
		var dialog = new OpenFolderDialog { Title = "选择 WGS 根目录或账户目录" };
		if (dialog.ShowDialog(this) != true) return;
		var path = dialog.FolderName;
		if (File.Exists(Path.Combine(path, "containers.index")))
			path = Directory.GetParent(path)?.FullName ?? path;

		GameItem? selectedItem = null;
		SetBusy(true, "正在识别自定义 WGS 路径...");
		try
		{
			_repository.OverrideWgsPath = path;
			var game = await Task.Run(() => _repository.DiscoverGameInfoFromPath(path, _registeredGames))
				?? throw new InvalidDataException("无法识别这个 WGS 路径。");
			var item = new GameItem(game, path);
			_allGames.RemoveAll(x => x.OverrideWgsPath != null && x.Game.Package == game.Package);
			_allGames.Insert(0, item);
			ApplyGameFilter();
			GameCountText.Text = _allGames.Count.ToString();
			selectedItem = item;
		}
		catch (Exception ex)
		{
			ShowError("识别路径失败", ex);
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
		ApplyButton.IsEnabled = false;
		PreviewHint.Text = "尚未生成有效预览";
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
		BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
		GameList.IsEnabled = !busy;
		UserCombo.IsEnabled = !busy;
		BrowseZipButton.IsEnabled = !busy && _context != null && _supportsBatch;
		BrowseFolderButton.IsEnabled = !busy && _context != null && _supportsBatch;
		ExportButton.IsEnabled = !busy && _context != null;
		ApplyButton.IsEnabled = !busy && _pendingPlan?.Mutations.Count > 0;
		if (!string.IsNullOrWhiteSpace(message)) SetStatus(message);
	}

	private void SetStatus(string message)
	{
		StatusText.Text = message;
		StatusText.Foreground = (Brush)FindResource("MutedBrush");
	}

	private void ShowError(string title, Exception exception)
	{
		StatusText.Text = title;
		StatusText.Foreground = new SolidColorBrush(Color.FromRgb(194, 65, 59));
		MessageBox.Show(this, exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
	}

	private sealed record GameItem(GameInfo Game, string? OverrideWgsPath)
	{
		public string Name => Game.Name;
		public string Package => Game.Package ?? string.Empty;
		public string SourceLabel => string.Equals(Game.Source, "pgs", StringComparison.OrdinalIgnoreCase) ? "PGS" : "WGS";
	}

	private sealed record UserItem(UserContainerFolder Location)
	{
		public string Label => string.IsNullOrWhiteSpace(Location.SnapshotId)
			? Location.UserTag
			: $"{Location.UserTag} / {Location.SnapshotId}";
	}

	private sealed record PreviewItem(string LogicalPath, ImportPreviewStatus Status)
	{
		public PreviewItem(ImportPreviewEntry entry) : this(entry.LogicalPath, entry.Status) { }

		public string StatusLabel => Status switch
		{
			ImportPreviewStatus.Replace => "替换",
			ImportPreviewStatus.Keep => "保留",
			ImportPreviewStatus.Ignore => "忽略",
			_ => Status.ToString()
		};
	}
}
