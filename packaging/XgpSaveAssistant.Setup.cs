using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("XGP 存档助手安装程序")]
[assembly: System.Reflection.AssemblyDescription("XGP 存档助手安装程序")]
[assembly: System.Reflection.AssemblyProduct("XGP 存档助手")]
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.1.0")]

internal static class XgpSaveAssistantSetup
{
    private static readonly byte[] Marker = System.Text.Encoding.UTF8.GetBytes("XGP_SAVE_ASSISTANT_PAYLOAD_V1\0");

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (HasFlag(args, "/SILENT")) return InstallSilently(GetString(args, "/APPLICATION"));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallForm());
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "XGP 存档助手安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static int InstallSilently(string application)
    {
        string installRoot = ResolveInstallRoot(application);
        if (IsInstalledProcessRunning(installRoot)) throw new InvalidOperationException("请先关闭正在运行的 XGP 存档助手，再继续更新。");
        InstallPayload(installRoot);
        return 0;
    }

    private static void InstallPayload(string installRoot)
    {
        InstallPayload(installRoot, null);
    }

    private static void InstallPayload(string installRoot, Action<int> reportProgress)
    {
        string payload = ExtractPayloadToTemp();
        try
        {
            Directory.CreateDirectory(installRoot);
            if (reportProgress != null) reportProgress(5);
            ExtractZip(payload, installRoot, reportProgress);
        }
        finally
        {
            if (File.Exists(payload)) File.Delete(payload);
        }
    }

    private static string ExtractPayloadToTemp()
    {
        string setupPath = Process.GetCurrentProcess().MainModule.FileName;
        byte[] data = File.ReadAllBytes(setupPath);
        int markerIndex = LastIndexOf(data, Marker);
        if (markerIndex < 0) throw new InvalidDataException("安装包内容不完整。");
        string zipPath = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant", "payload-" + Process.GetCurrentProcess().Id + ".zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath));
        using (FileStream output = File.Create(zipPath)) output.Write(data, markerIndex + Marker.Length, data.Length - markerIndex - Marker.Length);
        return zipPath;
    }

    private static void ExtractZip(string zipPath, string root, Action<int> reportProgress)
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            for (int index = 0; index < archive.Entries.Count; index++)
            {
                ZipArchiveEntry entry = archive.Entries[index];
                string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("安装包包含无效路径。");
                if (string.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(target);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (Stream input = entry.Open()) using (FileStream output = File.Create(target)) input.CopyTo(output);
                }
                if (reportProgress != null) reportProgress(5 + (90 * (index + 1) / Math.Max(archive.Entries.Count, 1)));
            }
        }
    }

    private static string ResolveInstallRoot(string application)
    {
        if (string.IsNullOrWhiteSpace(application)) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "XgpSaveAssistant");
        string directory = Path.GetDirectoryName(Path.GetFullPath(application));
        DirectoryInfo info = new DirectoryInfo(directory);
        return string.Equals(info.Name, "App", StringComparison.OrdinalIgnoreCase) && info.Parent != null ? info.Parent.FullName : info.FullName;
    }

    private static bool IsInstalledProcessRunning(string root)
    {
        foreach (Process process in Process.GetProcessesByName("XgpSaveAssistant"))
        {
            try { string path = process.MainModule.FileName; if (path != null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true; }
            catch (Exception) { }
            finally { process.Dispose(); }
        }
        return false;
    }

    private static void CreateShortcuts(string root, bool desktop, bool startMenu)
    {
        string launcher = Path.Combine(root, "XgpSaveAssistant.exe");
        if (startMenu)
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "XGP 存档助手");
            Directory.CreateDirectory(directory);
            CreateShortcut(Path.Combine(directory, "XGP 存档助手.lnk"), launcher, root);
        }
        if (desktop) CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "XGP 存档助手.lnk"), launcher, root);
    }

    private static void CreateShortcut(string path, string target, string workingDirectory)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = target; shortcut.WorkingDirectory = workingDirectory; shortcut.IconLocation = target + ",0"; shortcut.Description = "XGP 存档助手"; shortcut.Save();
    }

    private static void StartApplication(string path) { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) }); }
    private static bool HasFlag(string[] args, string value) { return Array.Exists(args, arg => string.Equals(arg, value, StringComparison.OrdinalIgnoreCase)); }
    private static string GetString(string[] args, string name) { int i = Array.FindIndex(args, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : string.Empty; }
    private static int LastIndexOf(byte[] source, byte[] value) { for (int i = source.Length - value.Length; i >= 0; i--) { bool match = true; for (int j = 0; j < value.Length; j++) if (source[i + j] != value[j]) { match = false; break; } if (match) return i; } return -1; }

    private sealed class InstallForm : Form
    {
        private readonly TextBox _pathBox = new TextBox();
        private readonly CheckBox _desktopBox = new CheckBox();
        private readonly CheckBox _startMenuBox = new CheckBox();
        private readonly CheckBox _launchBox = new CheckBox();
        private readonly Button _installButton = new Button();
        private readonly Button _cancelButton = new Button();
        private readonly ProgressBar _progress = new ProgressBar();
        private readonly BackgroundWorker _installerWorker = new BackgroundWorker();

        public InstallForm()
        {
            Text = "XGP 存档助手安装程序";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new System.Drawing.Size(620, 360);
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName);

            Label title = new Label { Text = "安装 XGP 存档助手", AutoSize = true, Font = new System.Drawing.Font("Segoe UI", 16, System.Drawing.FontStyle.Bold), Location = new System.Drawing.Point(28, 24) };
            Label intro = new Label { Text = "选择安装位置和快捷方式，然后点击“安装”。", AutoSize = true, Location = new System.Drawing.Point(30, 62) };
            Label pathLabel = new Label { Text = "安装目录", AutoSize = true, Location = new System.Drawing.Point(30, 105) };
            _pathBox.Text = ResolveInstallRoot(string.Empty);
            _pathBox.Location = new System.Drawing.Point(30, 128); _pathBox.Size = new System.Drawing.Size(470, 28);
            Button browse = new Button { Text = "浏览...", Location = new System.Drawing.Point(510, 126), Size = new System.Drawing.Size(80, 30) };
            browse.Click += Browse_Click;

            _desktopBox.Text = "创建桌面快捷方式"; _desktopBox.AutoSize = true; _desktopBox.Checked = true; _desktopBox.Location = new System.Drawing.Point(30, 180);
            _startMenuBox.Text = "创建开始菜单快捷方式"; _startMenuBox.AutoSize = true; _startMenuBox.Checked = true; _startMenuBox.Location = new System.Drawing.Point(30, 212);
            _launchBox.Text = "安装完成后启动 XGP 存档助手"; _launchBox.AutoSize = true; _launchBox.Checked = true; _launchBox.Location = new System.Drawing.Point(30, 244);

            _progress.Location = new System.Drawing.Point(30, 285); _progress.Size = new System.Drawing.Size(560, 18); _progress.Visible = false;
            _cancelButton.Text = "取消"; _cancelButton.DialogResult = DialogResult.Cancel; _cancelButton.Location = new System.Drawing.Point(410, 320); _cancelButton.Size = new System.Drawing.Size(80, 30);
            _installButton.Text = "安装"; _installButton.Location = new System.Drawing.Point(510, 320); _installButton.Size = new System.Drawing.Size(80, 30); _installButton.Click += Install_Click;
            AcceptButton = _installButton; CancelButton = _cancelButton;
            Controls.AddRange(new Control[] { title, intro, pathLabel, _pathBox, browse, _desktopBox, _startMenuBox, _launchBox, _progress, _cancelButton, _installButton });

            _installerWorker.WorkerReportsProgress = true;
            _installerWorker.DoWork += InstallerWorker_DoWork;
            _installerWorker.ProgressChanged += InstallerWorker_ProgressChanged;
            _installerWorker.RunWorkerCompleted += InstallerWorker_RunWorkerCompleted;
        }

        private void Browse_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog { Description = "选择 XGP 存档助手的安装目录", SelectedPath = _pathBox.Text })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) _pathBox.Text = dialog.SelectedPath;
            }
        }

        private void Install_Click(object sender, EventArgs e)
        {
            string root;
            try { root = Path.GetFullPath(_pathBox.Text.Trim()); } catch (Exception) { MessageBox.Show(this, "安装目录无效。", "无法安装", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (string.IsNullOrWhiteSpace(root)) { MessageBox.Show(this, "请选择安装目录。", "无法安装", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (IsInstalledProcessRunning(root)) { MessageBox.Show(this, "请先关闭正在运行的 XGP 存档助手。", "无法安装", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (Directory.Exists(root) && Directory.GetFileSystemEntries(root).Length > 0)
            {
                if (MessageBox.Show(this, "该目录已有文件，继续安装会覆盖同名程序文件，但不会删除本机配置和备份。是否继续？", "确认安装", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }
            try
            {
                _installButton.Enabled = false; _cancelButton.Enabled = false; _progress.Visible = true; _progress.Style = ProgressBarStyle.Continuous; _progress.Value = 0;
                _installerWorker.RunWorkerAsync(new InstallRequest(root, _desktopBox.Checked, _startMenuBox.Checked, _launchBox.Checked));
            }
            catch (Exception ex)
            {
                _installButton.Enabled = true; _cancelButton.Enabled = true; _progress.Visible = false;
                MessageBox.Show(this, ex.Message, "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void InstallerWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            InstallRequest request = (InstallRequest)e.Argument;
            InstallPayload(request.Root, percent => _installerWorker.ReportProgress(percent));
            CreateShortcuts(request.Root, request.Desktop, request.StartMenu);
            _installerWorker.ReportProgress(100);
            e.Result = request;
        }

        private void InstallerWorker_ProgressChanged(object sender, ProgressChangedEventArgs e)
        {
            _progress.Value = Math.Max(_progress.Minimum, Math.Min(_progress.Maximum, e.ProgressPercentage));
        }

        private void InstallerWorker_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Error != null)
            {
                _installButton.Enabled = true; _cancelButton.Enabled = true; _progress.Visible = false;
                MessageBox.Show(this, e.Error.Message, "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            InstallRequest request = (InstallRequest)e.Result;
            if (request.Launch) StartApplication(Path.Combine(request.Root, "XgpSaveAssistant.exe"));
            MessageBox.Show(this, "XGP 存档助手安装完成。", "安装完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }

        private sealed class InstallRequest
        {
            public InstallRequest(string root, bool desktop, bool startMenu, bool launch)
            {
                Root = root; Desktop = desktop; StartMenu = startMenu; Launch = launch;
            }

            public string Root { get; private set; }
            public bool Desktop { get; private set; }
            public bool StartMenu { get; private set; }
            public bool Launch { get; private set; }
        }
    }

}
