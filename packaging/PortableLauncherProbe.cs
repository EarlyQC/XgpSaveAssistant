using System;
using System.IO;

internal static class PortableLauncherProbe
{
    private static void Main()
    {
        string resultPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "probe-result.txt");
        string[] lines =
        {
            Environment.GetEnvironmentVariable("XGP_SAVE_ASSISTANT_PORTABLE_ROOT") ?? string.Empty,
            Directory.GetCurrentDirectory(),
            AppDomain.CurrentDomain.BaseDirectory
        };
        File.WriteAllLines(resultPath, lines);
    }
}
