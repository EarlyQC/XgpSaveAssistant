using System.Globalization;
using System.Text.Json;

namespace XgpSaveAssistant.Cli;

internal static class UiText
{
	private const string Chinese = "zh-CN";
	private const string English = "en";
	private static readonly string SettingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
	private static bool _isChinese = true;

	private static readonly IReadOnlyDictionary<string, string> ChineseText =
		new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["Xbox Game Pass Save Tools - Batch"] = "Xbox Game Pass 存档工具 - 批量版",
			["Scan Games"] = "扫描游戏",
			["Enter Path"] = "输入存档路径",
			["Switch to English"] = "切换到 English",
			["Exit"] = "退出",
			["Select Option"] = "请选择",
			["Select a game:"] = "选择游戏：",
			["Select PGS save:"] = "选择 PGS 存档：",
			["Select user folder:"] = "选择存档账户：",
			["Select operation:"] = "选择操作：",
			["Open Directory"] = "打开存档目录",
			["Enter wgs or PGS folder path:"] = "输入 WGS 或 PGS 存档目录：",
			["Extract Files"] = "导出存档文件",
			["Extract Game Files"] = "导出游戏文件",
			["Export Complete PGS Backup"] = "导出完整 PGS 备份",
			["Export Raw Xbox Data"] = "导出原始 Xbox 数据",
			["Export for Steam"] = "导出为 Steam 存档",
			["Export to Steam"] = "导出到 Steam",
			["Import from Steam"] = "从 Steam 导入",
			["Replace Entry"] = "替换单个文件",
			["Replace Multiple Entries"] = "批量替换核心文件",
			["Delete Entry"] = "删除存档文件",
			["Select WGS entry"] = "选择 WGS 目标文件",
			["Replacement file"] = "替换来源文件",
		["Save file, Extract Files ZIP, or directory"] = "存档文件、导出 ZIP 或存档目录",
			["Only source files matching current WGS target paths will be replaced."] = "只替换与当前 WGS 目标路径匹配的来源文件。",
			["Continue"] = "继续",
			["Cancel"] = "取消",
			["Yes"] = "是",
			["No"] = "否",
			["Replace"] = "替换",
			["Delete"] = "删除",
			["Keep"] = "保留",
			["Ignore"] = "忽略",
			["Files to export: {0}"] = "将导出 {0} 个文件",
			["Create this archive?"] = "确认创建这个存档包？",
			["WGS changes: {0}"] = "WGS 变更：{0} 个文件",
			["Batch preview: replace {0} / keep {1} / ignore {2}"] = "批量预览：替换 {0} 个 / 保留 {1} 个 / 忽略来源 {2} 个",
			["Apply these changes?"] = "确认应用这些变更？",
			["Files written to {0}"] = "文件已保存到：{0}",
			["Backup created at {0}"] = "备份已创建：{0}",
			["Operation completed ({0} files)."] = "操作完成，共处理 {0} 个文件。",
			["No games found"] = "未找到可用游戏",
			["No user containers found"] = "未找到存档账户目录",
			["Unknown error"] = "未知错误",
			["Invalid selection"] = "选择无效，请重新输入",
			["File not found"] = "未找到文件",
			["Directory not found"] = "未找到目录",
			["Enter an existing ZIP archive or directory"] = "请输入存在的 ZIP 文件或目录",
			["Press any key to continue..."] = "按任意键继续...",
			["Close the game and Xbox app before continuing. Cloud synchronization may overwrite imported files."] = "继续前请关闭游戏和 Xbox 应用，云同步可能覆盖导入后的文件。",
			["A complete WGS backup will be created before any file is replaced."] = "替换任何文件前都会创建完整 WGS 备份。",
			["Deleting save data can make a slot unavailable. Keep the backup until the game has been verified."] = "删除存档可能导致槽位不可用，请保留备份直到游戏验证完成。"
		};

	private static readonly IReadOnlyDictionary<string, string> ErrorPrefixes =
		new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["No source files match the current WGS target paths."] = "来源中没有文件匹配当前 WGS 目标路径。",
			["Duplicate batch source path: "] = "来源中存在重复路径：",
			["Invalid batch source path: "] = "来源路径无效：",
			["Batch source escapes the selected directory: "] = "来源文件超出所选目录：",
			["Duplicate mapped output path: "] = "WGS 映射存在重复输出路径："
		};

	public static bool IsChinese => _isChinese;

	public static void Initialize()
	{
		var environment = Environment.GetEnvironmentVariable("XGP_SAVE_ASSISTANT_LANG");
		if (!string.IsNullOrWhiteSpace(environment))
		{
			_isChinese = !environment.StartsWith("en", StringComparison.OrdinalIgnoreCase);
			return;
		}
		try
		{
			if (!File.Exists(SettingsPath)) return;
			var settings = JsonSerializer.Deserialize<LanguageSettings>(File.ReadAllText(SettingsPath));
			_isChinese = !string.Equals(settings?.Language, English, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			_isChinese = true;
		}
	}

	public static void Toggle()
	{
		_isChinese = !_isChinese;
		try
		{
			var tempPath = SettingsPath + ".tmp";
			var json = JsonSerializer.Serialize(
				new LanguageSettings(_isChinese ? Chinese : English),
				new JsonSerializerOptions { WriteIndented = true });
			File.WriteAllText(tempPath, json);
			File.Move(tempPath, SettingsPath, overwrite: true);
		}
		catch
		{
			// Language switching still works for the current process when settings cannot be saved.
		}
	}

	public static string T(string english) =>
		_isChinese && ChineseText.TryGetValue(english, out var translated) ? translated : english;

	public static string F(string englishFormat, params object?[] values) =>
		string.Format(CultureInfo.CurrentCulture, T(englishFormat), values);

	public static string Error(string english)
	{
		if (!_isChinese) return english;
		if (ChineseText.TryGetValue(english, out var translated)) return translated;
		foreach (var pair in ErrorPrefixes)
		{
			if (english.StartsWith(pair.Key, StringComparison.Ordinal))
				return pair.Value + english[pair.Key.Length..];
		}
		return english;
	}

	private sealed record LanguageSettings(string Language);
}
