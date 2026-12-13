using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

[assembly: System.Reflection.AssemblyTitle("XGP 存档助手")]
[assembly: System.Reflection.AssemblyDescription("XGP 存档助手")]
[assembly: System.Reflection.AssemblyProduct("XGP 存档助手")]
[assembly: System.Reflection.AssemblyVersion("0.2.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.2.1.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("0.2.1")]

internal static class PortableLauncher
{
    private const string RootEnvironmentVariable = "XGP_SAVE_ASSISTANT_PORTABLE_ROOT";

    [STAThread]
    private static void Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string applicationPath = Path.Combine(root, "App", "XgpSaveAssistant.exe");

        if (!File.Exists(applicationPath))
        {
            ShowError("找不到 App\\XgpSaveAssistant.exe。请保留完整的 App 文件夹。", "XGP 存档助手");
            return;
        }

        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo();
            startInfo.FileName = applicationPath;
            startInfo.WorkingDirectory = root;
            startInfo.UseShellExecute = false;
            startInfo.EnvironmentVariables[RootEnvironmentVariable] = root;
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            ShowError("启动失败：" + GetUsefulMessage(ex), "XGP 存档助手");
        }
    }

    private static string GetUsefulMessage(Exception exception)
    {
        Win32Exception win32 = exception as Win32Exception;
        if (win32 != null && win32.NativeErrorCode != 0)
        {
            return win32.Message + " (" + win32.NativeErrorCode + ")";
        }

        return exception.Message;
    }

    private static void ShowError(string message, string title)
    {
        MessageBox(IntPtr.Zero, message, title, 0x10U);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr window, string text, string caption, uint type);
}
