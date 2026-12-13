using System.Globalization;
using System.Text.Json;

namespace XgpSaveAssistant.App;

internal static class AppLanguage
{
	private const string Chinese = "zh-CN";
	private const string English = "en-US";
	private static readonly string SettingsPath = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		"XgpSaveAssistant",
		"language.json");

	private static readonly IReadOnlyDictionary<string, string> Text =
		new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["XGP Save Assistant"] = "XGP 存档助手",
			["Local save management"] = "本地存档管理",
			["View details"] = "查看详情",
			["Verified"] = "验证通过",
			["Dismiss notification"] = "关闭提示",
			["Rescan games"] = "重新扫描游戏",
			["More"] = "更多",
			["Instructions"] = "使用说明",
			["Check for updates"] = "检查更新",
			["GitHub project"] = "GitHub 项目主页",
			["About"] = "关于",
			["Language"] = "语言",
			["Xbox games"] = "Xbox 游戏",
			["Search games or package names"] = "搜索游戏或包名",
			["Add WGS path..."] = "添加 WGS 路径...",
			["Select a game to begin"] = "选择一个游戏开始",
			["View installation, configuration, and local save status"] = "选择后查看安装、配置与本地存档状态",
			["Save account"] = "存档账户",
			["Replace"] = "替换",
			["Export"] = "导出",
			["Saves and backups"] = "存档与备份",
			["Select a file or drag in a file/folder"] = "选择文件，或拖入文件/文件夹",
			["Select source"] = "选择来源",
			["Keep"] = "保留",
			["Ignore source"] = "忽略来源",
			["Status"] = "状态",
			["Logical path"] = "逻辑路径",
			["No source selected"] = "尚未选择来源",
			["Apply replacement"] = "执行替换",
			["Export current save"] = "导出当前存档",
			["Export does not modify the local save. Keep an original copy before replacing."] = "导出不会修改本机存档，建议在替换前先保留一份原始副本。",
			["Export folder"] = "导出到文件夹",
			["Type"] = "类型",
			["Export path"] = "导出路径",
			["Open"] = "打开",
			["Current save"] = "当前存档",
			["Save not selected"] = "尚未选择存档",
			["Automatic backup folder"] = "自动备份目录",
			["A separate backup is created before every write; one-click restore is not available."] = "每次写入前都会创建独立备份；当前版本不提供一键恢复。",
			["Ready"] = "就绪",
			["Problem description"] = "问题说明",
			["Possible cause"] = "可能原因",
			["Suggested action"] = "建议操作",
			["Diagnostic information"] = "诊断信息",
			["Technical details"] = "技术详情",
			["Close"] = "关闭",
			["Done"] = "完成",
			["Cancel"] = "取消",
			["Confirm replacement"] = "确认替换",
			["Continue replacement"] = "继续替换",
			["Save configuration"] = "保存配置",
			["Confirm game name"] = "确认游戏名称",
			["Chinese name"] = "中文名称",
			["English name"] = "英文名称",
			["Enter Chinese name"] = "请输入中文名称",
			["Enter English name"] = "请输入英文名称",
			["Confirm both Chinese and English names before saving the local configuration."] = "确认中英文名称后才能保存本机游戏配置。",
			["About description"] = "用于管理 Xbox PC 本地存档。",
			["About XGP Save Assistant"] = "关于 XGP 存档助手",
			["Version: {0}"] = "版本：{0}",
			["GitHub:"] = "GitHub：",
			["Latest version"] = "当前已是最新版本（{0}）。",
			["New version available"] = "发现新版本",
			["Current version: {0}\nLatest version: {1}"] = "当前版本：{0}\n最新版本：{1}",
			["A new version is available and can be downloaded and installed."] = "发现新版本，可以直接下载并更新。",
			["Install update"] = "立即更新",
			["Download again"] = "重新下载",
			["Restart now"] = "立即重启",
			["Update is ready"] = "更新已准备好",
			["Confirm update"] = "确认更新",
			["The update package passed validation. Update now?"] = "更新包校验通过，是否立即更新？",
			["Starting update..."] = "正在启动更新...",
			["Later"] = "稍后",
			["No update package"] = "已发现 {0}，但当前 Release 没有可下载的安装包。",
			["Checking for updates..."] = "正在检查更新...",
			["Downloading update..."] = "正在下载更新...",
			["Update check failed"] = "检查更新失败",
			["Update failed"] = "更新失败",
			["Current version is up to date"] = "当前已是最新版本",
			["An update is available"] = "有可用更新",
			["New version available: update ready"] = "发现新版本：有可用更新",
			["No update installer is available"] = "当前没有可用的更新安装包",
			["Update completed"] = "本次更新已完成",
			["Update improvements"] = "优化了更新检查、下载和安装流程。",
			["Update notes"] = "更新内容",
			["Downloading update {0}%"] = "正在下载更新 {0}%",
			["Instructions not found"] = "找不到使用说明",
			["Instructions file is missing from the current directory."] = "当前目录没有使用说明文件。",
			["Detected {0} games, {1} with local saves"] = "已检测到 {0} 个游戏，其中 {1} 个有本地存档",
			["Read {0} save accounts"] = "已读取 {0} 个存档账户",
			["Loaded {0} save files"] = "已加载 {0} 个存档文件",
			["{0} WGS files"] = "{0} 个 WGS 文件",
			["{0} exportable files"] = "{0} 个可导出文件",
			["Replaced {0} files"] = "已替换 {0} 个文件",
			["Exported {0} files"] = "已导出 {0} 个文件",
			["Backup location:\n{0}"] = "备份位置：\n{0}",
			["Location:\n{0}"] = "位置：\n{0}",
			["Save structure is invalid for {0}"] = "{0} 的本地存档结构异常",
			["{0} is installed, but no local save was found"] = "{0} 已安装，未发现本地存档",
			["Automatically detected and matched {0} target files"] = "已自动识别并匹配 {0} 个目标文件",
			["Source file: {0}"] = "来源文件：{0}",
			["Recently replaced: {0}"] = "最近替换：{0}",
			["Configuration {0}"] = "配置 {0}"
		};

	private static readonly IReadOnlyDictionary<string, string> RuntimeText =
		new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["找不到使用说明"] = "Instructions not found",
			["当前目录没有使用说明文件。"] = "Instructions file is missing from the current directory.",
			["检查更新"] = "Check for updates",
			["确认更新"] = "Confirm update",
			["更新包校验通过，是否立即更新？"] = "The update package passed validation. Update now?",
			["正在启动更新..."] = "Starting update...",
			["发现新版本"] = "New version available",
			["更新已准备好"] = "Update is ready",
			["更新失败"] = "Update failed",
			["重新下载"] = "Download again",
			["当前已是最新版本"] = "Current version is up to date",
			["有可用更新"] = "An update is available",
			["发现新版本：有可用更新"] = "New version available: update ready",
			["当前没有可用的更新安装包"] = "No update installer is available",
			["本次更新已完成"] = "Update completed",
			["优化了更新检查、下载和安装流程。"] = "Update checks, downloads, and installation were improved.",
			["更新内容"] = "Update notes",
			["本机游戏配置异常"] = "Local game configuration problem",
			["未检测到游戏"] = "No games detected",
			["未找到有效的 Xbox 游戏安装或本地存档。"] = "No valid Xbox game installation or local save was found.",
			["视觉检查模式"] = "Visual inspection mode",
			["演示数据不会读取或写入真实存档。"] = "Demo data does not read or write real saves.",
			["正在扫描游戏..."] = "Scanning games...",
			["正在读取存档账户..."] = "Reading save accounts...",
			["正在读取本地存档"] = "Reading local save",
			["未发现本地存档"] = "No local save found",
			["尚未发现可用存档"] = "No usable save was found",
			["存档结构异常"] = "Save structure is invalid",
			["游戏已安装，尚未发现存档"] = "Game installed, no local save found",
			["游戏已安装，但尚未配置"] = "Game installed but not configured",
			["读取存档失败"] = "Read save failed",
			["正在解析 WGS 结构..."] = "Parsing WGS structure...",
			["当前游戏不受支持"] = "Unsupported game",
			["验证记录有效，但配置更新失败"] = "Configuration update failed",
			["尚未更新游戏配置"] = "Game configuration not updated",
			["已临时识别存档格式"] = "Temporary save format detected",
			["候选结构只读"] = "Candidate structure is read-only",
			["当前存档只读"] = "Current save is read-only",
			["配置尚未验证"] = "Configuration is unverified",
			["已更新游戏配置"] = "Updated game configuration",
			["预览已生成"] = "Preview generated",
			["无法生成替换预览"] = "Unable to create replacement preview",
			["确认替换"] = "Confirm replacement",
			["继续替换"] = "Continue replacement",
			["操作完成"] = "Operation completed",
			["导出完成"] = "Export completed",
			["替换完成，待游戏内验证"] = "Replacement completed; waiting for in-game verification",
			["替换失败"] = "Replacement failed",
			["导出失败"] = "Export failed",
			["无法保存验证状态"] = "Unable to save verification state",
			["验证已保存，但本机配置保存失败"] = "Verification saved, but local configuration could not be saved",
			["已验证并保存配置"] = "Verified and local configuration saved",
			["验证状态已保存"] = "Verification state saved",
			["最近替换待验证"] = "Recently replaced; verification required",
			["确认游戏名称"] = "Confirm game name",
			["问题说明"] = "Problem description",
			["技术详情"] = "Technical details",
			["无法导入来源"] = "Unable to import source",
			["无法替换"] = "Unable to replace",
			["无法导出"] = "Unable to export",
			["添加 WGS 路径失败"] = "Unable to add WGS path",
			["正在匹配目标文件..."] = "Matching target files...",
			["正在备份并替换存档..."] = "Backing up and replacing saves...",
			["正在导出存档..."] = "Exporting save...",
			["正在保存本机游戏配置..."] = "Saving local game configuration...",
			["正在添加 WGS 路径..."] = "Adding WGS path...",
			["无法识别这个 WGS 路径。"] = "Unable to identify this WGS path.",
			["请只拖入一个文件或文件夹。"] = "File or folder must be selected",
			["尚未找到可用存档，请先启动游戏并完成一次存档。"] = "No usable save was found. Start the game and create a save first.",
			["无法识别来源存档结构"] = "Unable to identify source save structure",
			["替换"] = "Replace",
			["保留"] = "Keep",
			["忽略"] = "Ignore",
			["存档异常"] = "Invalid save",
			["未发现存档"] = "No save found",
			["不支持"] = "Unsupported",
			["待游戏验证"] = "Verification required",
			["未配置"] = "Unconfigured",
			["候选配置"] = "Candidate configuration",
			["配置未验证"] = "Configuration unverified",
			["本机已验证"] = "Verified locally",
			["配置已验证"] = "Configuration verified",
			["配置不支持"] = "Unsupported configuration",
			["未生成存档"] = "No save created",
			["已有存档"] = "Save exists",
			["来源文件："] = "Source file: ",
			["备份位置："] = "Backup location: ",
			["位置："] = "Location: ",
			["文件"] = "File",
			["释放以生成替换预览"] = "Release to generate a replacement preview",
			["尚未生成有效预览"] = "No valid preview has been generated",
			["已结合来源文件核对存档格式；尚未写入，请检查替换、保留和忽略来源的数量。"] = "The source was checked against the save format; nothing has been written. Review the counts.",
			["预览已生成，尚未写入存档"] = "Preview generated; nothing has been written yet",
			["启动游戏并完成一次存档，然后重新扫描。"] = "Start the game and create a save, then scan again.",
			["请使用保留原始目录结构的文件夹或 ZIP。"] = "Use a folder or ZIP that preserves the original directory structure.",
			["确认来源属于同一游戏，并选择完整存档文件夹或 ZIP。"] = "Confirm the source belongs to this game and select the complete folder or ZIP.",
			["该游戏使用专用处理器，请使用控制台版本完成专用操作。"] = "This game uses a dedicated handler; use the console version for this operation.",
			["可以继续使用现有功能；请保留自动备份并在游戏中检查结果。"] = "Existing functions remain available; keep the automatic backup and check the result in the game.",
			["配置已明确标记为不支持，未提供导出或替换操作。"] = "The configuration explicitly marks this game as unsupported; export and replacement are unavailable.",
			["本机验证结果已持久保存，后续版本会自动读取。"] = "The local verification result was saved and will be read automatically by later versions.",
			["内置配置保持原样；请检查本机应用数据目录的写入权限。"] = "The built-in configuration is unchanged. Check write permission for the local application data folder.",
			["最近操作已记录。请启动游戏检查存档，并保留本次自动备份。"] = "The operation was recorded. Start the game to check the save and keep this backup.",
			["请启动游戏检查存档；本次替换历史未能保存，但不影响已经完成的替换。"] = "Start the game to check the save; the replacement history could not be saved, but the replacement completed.",
			["请确认游戏能够正常读取替换后的存档，再标记验证通过。"] = "Confirm that the game can read the replaced save, then mark it as verified.",
			["未找到该游戏的替换记录，请刷新列表。"] = "No replacement record for this game. Refresh the list.",
			["无法写入本机替换记录，请检查应用数据目录的写入权限。"] = "Cannot write the local replacement history. Check app data folder permissions.",
			["找不到与原记录匹配的自动备份，请检查存档账户和备份目录。"] = "No matching automatic backup. Check the save account and backup folder.",
			["游戏包或存档映射无效，请检查存档文件并刷新。"] = "Invalid package or mapping. Check the save files and refresh.",
			["账户、存档格式或原有文件不匹配，不能沿用此次替换记录。"] = "The account, save format or original files do not match the replacement record.",
			["存档或替换记录已变化，请刷新后重新验证。"] = "The saves or replacement history changed. Refresh and verify again.",
			["存档新增了文件"] = "New save files detected",
			["原有文件仍在，新增文件的映射兼容。请确认已在游戏中成功读取替换后的存档，再更新验证记录。"] = "All original files are present and the new mappings are compatible. Confirm the game loaded the replaced saves before updating verification.",
			["该游戏已有内置配置，无需重复保存。"] = "This game already has a built-in configuration; no local copy was needed.",
			["当前游戏没有通用替换操作。"] = "A generic replacement operation is not available for this game.",
			["当前游戏没有可用的导出操作。"] = "No export operation is available for this game.",
			["该游戏需要专用导出参数，请使用控制台版本。"] = "This game requires dedicated export parameters; use the console version.",
			["来源辅助识别结果无法应用到当前 WGS 结构。"] = "The source-assisted detection result cannot be applied to the current WGS structure.",
			["正在检查更新..."] = "Checking for updates...",
			["正在下载更新..."] = "Downloading update...",
			["扫描游戏失败"] = "Game scan failed",
			["解析存档失败"] = "Save parsing failed",
			["尚未选择来源"] = "No source selected",
			["该游戏使用专用处理器，不支持通用替换"] = "This game uses a dedicated handler and does not support generic replacement",
			["检测到了 WGS 账户目录，但索引缺失、损坏或没有可读取的存档文件。"] = "A WGS account directory was found, but its index is missing, damaged, or contains no readable save files.",
			["请先启动游戏并完成一次存档，然后返回刷新。"] = "Start the game and create a save, then return and refresh.",
			["当前 games.json 没有该游戏的配置；生成存档后仍可作为候选项目检测。"] = "The current games.json has no entry for this game; after a save is created it can still be detected as a candidate.",
			["当前操作未完成。"] = "The current operation did not complete.",
			["请根据问题说明检查后重试。"] = "Check the problem description and try again.",
			["来源文件无法与当前 XGP 存档建立唯一对应关系。"] = "The source files cannot be mapped uniquely to the current XGP save.",
			["来源可能不属于当前游戏，或缺少用于识别的原始文件名和目录结构。"] = "The source may belong to another game or may lack original file and directory information.",
			["当前来源结构可以对应多个候选位置。"] = "The source structure corresponds to multiple candidate locations.",
			["请保留来源的完整目录结构后重新选择，或使用该游戏已验证的配置。"] = "Preserve the complete source directory structure and try again, or use the verified configuration.",
			["该文件可能不是存档文件、属于其他游戏，或文件名与目标存档结构不一致。"] = "The file may not be a save, may belong to another game, or may not match the target structure.",
			["请选择该游戏实际导出的存档文件；包含多个文件时，建议选择完整文件夹或 ZIP。"] = "Select a file exported from this game; for multiple files, select the complete folder or ZIP.",
			["单个文件缺少原始目录信息，匹配结果不唯一。"] = "A single file does not include its original directory information, so the match is ambiguous.",
			["软件没有在当前游戏的 WGS 存档中找到与该文件对应的位置。"] = "No location in the current WGS save matches this file.",
			["当前批量来源不是有效的 ZIP 压缩包。"] = "The batch source is not a valid ZIP archive.",
			["批量导入仅能读取 ZIP 或保留目录结构的文件夹。"] = "Batch import accepts only ZIP archives or folders that preserve directory structure.",
			["请选择 ZIP 文件，或直接选择对应的存档文件夹。"] = "Select a ZIP archive or the corresponding save folder.",
			["尚未找到可用存档"] = "No usable save was found",
			["当前游戏目录中没有可读取的 WGS 存档。"] = "No readable WGS save was found in the current game directory.",
			["游戏尚未创建存档，或当前选择的目录不是有效的 WGS 账户目录。"] = "The game has not created a save, or the selected directory is not a valid WGS account directory.",
			["存档路径存在冲突"] = "Save path conflict",
			["多个存档文件被映射到了同一个输出路径，操作已停止。"] = "Multiple save files were mapped to the same output path; the operation was stopped.",
			["当前游戏配置或自动识别结果无法唯一确定文件位置。"] = "The game configuration or automatic detection result cannot determine a unique file location.",
			["请重新扫描；如果问题持续出现，需要校正该游戏的存档配置。"] = "Scan again. If the problem continues, the save configuration for this game needs correction.",
			["所选文件格式不支持"] = "Selected file format is unsupported",
			["所选文件无法匹配当前存档"] = "Selected file does not match the current save",
			["无法确定文件的替换位置"] = "Unable to determine replacement location",
			["当前存档中存在多个可匹配的同名文件，软件无法安全选择目标。"] = "Multiple same-named files can match and the target cannot be selected safely.",
			["来源存档存在多个匹配结果"] = "Source save has multiple matches",
			["软件无法唯一确定来源文件应写入的 WGS 位置，因此没有执行写入。"] = "The source cannot be mapped to a unique WGS location, so nothing was written.",
			["操作未完成"] = "Operation not completed",
			["软件遇到未识别的问题，操作已停止。"] = "The software encountered an unclassified problem and stopped.",
			["当前错误尚未归类，无法自动给出确定原因。"] = "The error is not classified, so no definite cause can be provided automatically.",
			["来源文件存在多个匹配结果"] = "The source has multiple matches",
			["来源文件无法唯一确定目标位置。"] = "The source cannot determine a unique target location.",
			["请保留来源的完整目录结构后重新选择。"] = "Preserve the complete source directory structure and try again."
		};

	private static bool _initialized;
	private static string _language = Chinese;

	public static event EventHandler? Changed;
	public static string Language => _language;
	public static bool IsChinese => string.Equals(_language, Chinese, StringComparison.OrdinalIgnoreCase);
	public static CultureInfo Culture => IsChinese ? CultureInfo.GetCultureInfo(Chinese) : CultureInfo.GetCultureInfo(English);

	public static void Initialize()
	{
		if (_initialized) return;
		_initialized = true;
		var saved = ReadSavedLanguage();
		var system = CultureInfo.InstalledUICulture.Name;
		SetInternal(saved ?? (system.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? Chinese : English), false);
	}

	public static void Set(string language)
	{
		var normalized = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? Chinese : English;
		if (string.Equals(_language, normalized, StringComparison.OrdinalIgnoreCase)) return;
		SetInternal(normalized, true);
	}

	public static string T(string key) => IsChinese && Text.TryGetValue(key, out var translated) ? translated : key;

	public static string C(string chinese) => IsChinese
		? chinese
		: RuntimeText.TryGetValue(chinese, out var translated) ? translated
		: Text.FirstOrDefault(pair => string.Equals(pair.Value, chinese, StringComparison.Ordinal)).Key ?? chinese;

	public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

	private static void SetInternal(string language, bool persist)
	{
		_language = language;
		CultureInfo.CurrentCulture = Culture;
		CultureInfo.CurrentUICulture = Culture;
		if (persist) SaveLanguage();
		Changed?.Invoke(null, EventArgs.Empty);
	}

	private static string? ReadSavedLanguage()
	{
		try
		{
			if (!File.Exists(SettingsPath)) return null;
			using var document = JsonDocument.Parse(File.ReadAllText(SettingsPath));
			return document.RootElement.TryGetProperty("language", out var value) && value.ValueKind == JsonValueKind.String
				? value.GetString()
				: null;
		}
		catch { return null; }
	}

	private static void SaveLanguage()
	{
		try
		{
			var directory = Path.GetDirectoryName(SettingsPath)!;
			Directory.CreateDirectory(directory);
			var temporaryPath = SettingsPath + ".tmp";
			File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new { language = _language }));
			File.Move(temporaryPath, SettingsPath, true);
		}
		catch
		{
			// The selected language remains active for this process if persistence is unavailable.
		}
	}
}
