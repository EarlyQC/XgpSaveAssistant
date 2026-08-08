using XgpSaveAssistant.Core.Extensions;

namespace XgpSaveAssistant.Cli
{
    public class ConsoleHelper
    {
        public virtual KeyValuePair<int, T> SelectOption<T>(IList<T> options, Func<T, string>? getLabelFunc = null, bool disableGoBack = false) => SelectOption(options, UiText.T("Select Option"), getLabelFunc, disableGoBack);

        public virtual KeyValuePair<int, T> SelectOption<T>(
        IList<T> options,
        string prompt,
        Func<T, string>? getLabelFunc = null, bool disableGoBack = false)
        {
            getLabelFunc ??= ((x) => x.ToString());

            Console.WriteLine(prompt);
            for (int i = 0; i < options.Count; i++)
            {
                Console.WriteLine($"{i + 1}) {getLabelFunc(options[i])}");
            }

            while (true)
            {
				Console.Write(UiText.IsChinese
					? $"输入序号{(disableGoBack ? "" : "（输入 0 返回）")}："
					: $"Enter selection{(disableGoBack ? "" : " (or '0' to go back)")}: ");
                var input = Console.ReadLine();

                if (input == "0" && !disableGoBack) return new KeyValuePair<int, T>(-1, default!);

                if (int.TryParse(input, out int result))
                {
                    if (result > 0 && result <= options.Count)
                    {
                        return new KeyValuePair<int, T>(result - 1, options[result - 1]);
                    }
                }
                WriteError(UiText.T("Invalid selection"));
            }
        }

        public virtual void DisplayHeader(string title, int width)
        {
            Console.Clear();
            var separator = new string('=', width);
            Console.WriteLine(separator);
            Console.WriteLine(title);
            Console.WriteLine(separator);
            Console.WriteLine();
        }

        public virtual FileInfo ReadValidFile(string prompt)
        {
            while (true)
            {
                Console.Write(prompt + " ");
                var path = Console.ReadLine()?.Unquote();
                if (File.Exists(path)) return new FileInfo(path);
                WriteError(UiText.T("File not found"));
            }
        }

        public virtual string ReadValidDirectory(string prompt)
        {
            while (true)
            {
                Console.Write(prompt + " ");
                var path = Console.ReadLine()?.Unquote();
                if (Directory.Exists(path)) return path;
                WriteError(UiText.T("Directory not found"));
            }
        }

        public virtual string ReadValidArchiveOrDirectory(string prompt)
        {
            while (true)
            {
                Console.Write(prompt + " ");
                var path = Console.ReadLine()?.Unquote();
                if (Directory.Exists(path)) return Path.GetFullPath(path);
                if (File.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(path);
                WriteError(UiText.T("Enter an existing ZIP archive or directory"));
            }
        }

        public virtual void WriteError(string message)
        {
            var originalColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[!] {message}");
            Console.ForegroundColor = originalColor;
        }

        public virtual void WriteSuccess(string message)
        {
            var originalColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[OK] {message}");
            Console.ForegroundColor = originalColor;
        }

        public virtual void WriteWarning(string message)
        {
            var originalColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[WARNING]: {message}");
            Console.ForegroundColor = originalColor;
        }

        public virtual void WaitInput()
        {
            Console.WriteLine("\n" + UiText.T("Press any key to continue..."));
            Console.ReadKey();
        }

        public virtual void WaitForExit(int code = 0)
        {
            WaitInput();
            Environment.Exit(code);
        }
    }
}
