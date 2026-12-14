using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal static class XgpSaveAssistantUpdater
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            int waitPid = GetInt(args, "--wait-pid");
            string installer = GetString(args, "--installer");
            string application = GetString(args, "--application");
            string language = GetString(args, "--language");
            string expectedHash = GetString(args, "--sha256");
            // This helper is an internal update entry point. A direct double-click should do nothing.
            if (waitPid <= 0 || string.IsNullOrWhiteSpace(installer) || string.IsNullOrWhiteSpace(application)) return 0;
            // The installer replaces the updater too. Run a temporary copy so the updater itself is not locked.
            if (!HasFlag(args, "--relocated"))
            {
                RelaunchFromTemp(args);
                return 0;
            }
            WaitForProcess(waitPid);
            if (!File.Exists(installer)) throw new FileNotFoundException("更新包不存在。", installer);
            string installRoot = Path.GetDirectoryName(Path.GetFullPath(application)) ?? AppDomain.CurrentDomain.BaseDirectory;
            ProcessStartInfo startInfo = new ProcessStartInfo { FileName = installer, Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /DIR=" + Quote(installRoot) + " /NORESTART", UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installer) ?? AppDomain.CurrentDomain.BaseDirectory };
            Process startedProcess;
            using (var stream = File.OpenRead(installer))
            using (var sha256 = SHA256.Create())
            {
                string hash = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", "");
                if (!hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    ShowError(language, "安装包校验失败，已停止更新。", "Installer verification failed. Update stopped.");
                    return 1;
                }
                startedProcess = Process.Start(startInfo);
            }
            if (startedProcess == null) throw new InvalidOperationException("无法启动更新安装器。");
            using (Process process = startedProcess)
            {
                if (!process.WaitForExit(120000))
                {
                    try { process.Kill(); } catch (Exception) { }
                    throw new TimeoutException("更新安装器在 120 秒内未完成。 ");
                }
                if (process.ExitCode != 0)
                {
                    ShowError(language, "更新失败，安装器退出码：" + process.ExitCode + "。", "Update failed. Installer exit code: " + process.ExitCode + ".");
                    return process.ExitCode;
                }
            }
            Process.Start(new ProcessStartInfo(application) { UseShellExecute = true, WorkingDirectory = installRoot });
            return 0;
        }
        catch (Exception ex)
        {
            string language = GetString(args, "--language");
            MessageBox(IntPtr.Zero, ex.Message, IsEnglish(language) ? "XGP Save Assistant Update Failed" : "XGP 存档助手更新失败", 0x10U);
            return 1;
        }
    }

    private static void WaitForProcess(int pid)
    {
        try { using (Process process = Process.GetProcessById(pid)) { if (!process.HasExited && !process.WaitForExit(30000)) throw new TimeoutException("等待 XGP 存档助手退出超时，未执行更新。"); } }
        catch (ArgumentException) { }
    }

    private static string GetString(string[] args, string name) { int index = Array.FindIndex(args, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase)); return index >= 0 && index + 1 < args.Length ? args[index + 1] : string.Empty; }
    private static int GetInt(string[] args, string name) { int value; return int.TryParse(GetString(args, name), out value) ? value : 0; }
    private static string Quote(string value) { return "\"" + value.Replace("\"", "\\\"") + "\""; }
    private static bool HasFlag(string[] args, string name) { return Array.Exists(args, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase)); }

    private static void RelaunchFromTemp(string[] args)
    {
        string source = Process.GetCurrentProcess().MainModule.FileName;
        string directory = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant", "updater");
        Directory.CreateDirectory(directory);
        string copy = Path.Combine(directory, "XgpSaveAssistant.Updater-" + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(source, copy, false);

        var commandLine = new StringBuilder();
        foreach (string argument in args)
        {
            if (commandLine.Length > 0) commandLine.Append(' ');
            commandLine.Append(Quote(argument));
        }
        if (commandLine.Length > 0) commandLine.Append(' ');
        commandLine.Append("--relocated");

        var startInfo = new ProcessStartInfo
        {
            FileName = copy,
            Arguments = commandLine.ToString(),
            UseShellExecute = true,
            WorkingDirectory = directory
        };
        if (Process.Start(startInfo) == null) throw new InvalidOperationException("无法启动临时更新器。 ");
    }
    private static void ShowError(string language, string chinese, string english)
    {
        MessageBox(IntPtr.Zero, IsEnglish(language) ? english : chinese, IsEnglish(language) ? "XGP Save Assistant Update Failed" : "XGP 存档助手更新失败", 0x10U);
    }

    private static bool IsEnglish(string language)
    {
        return language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr window, string text, string caption, uint type);
}
