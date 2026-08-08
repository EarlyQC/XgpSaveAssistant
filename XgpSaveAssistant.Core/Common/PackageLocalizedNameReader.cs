using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace XgpSaveAssistant.Core.Common;

public sealed record LocalizedPackageNames(string? Chinese, string? English)
{
	public string? Preferred(CultureInfo? culture = null)
	{
		culture ??= CultureInfo.CurrentUICulture;
		return culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
			? Chinese ?? English
			: English ?? Chinese;
	}
}

public static class PackageLocalizedNameReader
{
	private static readonly string[] ChineseResourceLanguages = { "zh-Hans", "zh-CN", "zh" };
	private static readonly string[] EnglishResourceLanguages = { "en-US", "en" };

	public static LocalizedPackageNames Read(string? installLocation, string? packageDisplayName)
	{
		var fallback = CleanName(packageDisplayName);
		if (string.IsNullOrWhiteSpace(installLocation) || !Directory.Exists(installLocation))
			return ClassifyFallback(fallback);

		try
		{
			var manifestPath = Path.Combine(installLocation, "AppxManifest.xml");
			if (!File.Exists(manifestPath)) return ClassifyFallback(fallback);

			var manifestName = ReadManifestDisplayName(manifestPath);
			var directName = CleanName(manifestName);
			var resourceKey = ExtractResourceKey(manifestName);
			var resourcesRoot = FindDirectory(installLocation, "Resources");
			if (resourceKey == null || resourcesRoot == null)
				return MergeDirectAndFallback(directName, fallback);

			var chinese = ReadFirstLocalizedValue(resourcesRoot, ChineseResourceLanguages, resourceKey);
			var english = ReadFirstLocalizedValue(resourcesRoot, EnglishResourceLanguages, resourceKey);
			var neutral = ReadReswValue(Path.Combine(resourcesRoot, "resources.resw"), resourceKey);
			chinese ??= HasChineseCharacters(neutral) ? neutral : null;
			english ??= !HasChineseCharacters(neutral) ? neutral : null;
			chinese ??= HasChineseCharacters(fallback) ? fallback : null;
			english ??= !HasChineseCharacters(fallback) ? fallback : null;
			return new LocalizedPackageNames(chinese, english);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
		{
			return ClassifyFallback(fallback);
		}
	}

	private static string? ReadManifestDisplayName(string path)
	{
		using var stream = File.OpenRead(path);
		using var reader = XmlReader.Create(stream, new XmlReaderSettings
		{
			DtdProcessing = DtdProcessing.Prohibit,
			XmlResolver = null
		});
		var document = XDocument.Load(reader, LoadOptions.None);
		var visualName = document.Descendants()
			.Where(element => element.Name.LocalName == "VisualElements")
			.Select(element => element.Attributes().FirstOrDefault(attribute =>
				attribute.Name.LocalName == "DisplayName")?.Value)
			.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
		if (!string.IsNullOrWhiteSpace(visualName)) return visualName;

		return document.Descendants()
			.Where(element => element.Name.LocalName == "Properties")
			.Elements()
			.FirstOrDefault(element => element.Name.LocalName == "DisplayName")
			?.Value;
	}

	private static string? ReadFirstLocalizedValue(
		string resourcesRoot,
		IEnumerable<string> languages,
		string resourceKey)
	{
		foreach (var language in languages)
		{
			var directory = FindDirectory(resourcesRoot, language);
			if (directory == null) continue;
			var value = ReadReswValue(Path.Combine(directory, "resources.resw"), resourceKey);
			if (value != null) return value;
		}
		return null;
	}

	private static string? ReadReswValue(string path, string resourceKey)
	{
		if (!File.Exists(path)) return null;
		try
		{
			using var stream = File.OpenRead(path);
			using var reader = XmlReader.Create(stream, new XmlReaderSettings
			{
				DtdProcessing = DtdProcessing.Prohibit,
				XmlResolver = null
			});
			var document = XDocument.Load(reader, LoadOptions.None);
			var value = document.Descendants("data")
				.FirstOrDefault(element => string.Equals(
					element.Attribute("name")?.Value,
					resourceKey,
					StringComparison.OrdinalIgnoreCase))
				?.Elements("value")
				.FirstOrDefault()
				?.Value;
			return CleanName(value);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
		{
			return null;
		}
	}

	private static string? FindDirectory(string parent, string name)
	{
		try
		{
			return Directory.EnumerateDirectories(parent)
				.FirstOrDefault(path => string.Equals(
					Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static string? ExtractResourceKey(string? value)
	{
		if (string.IsNullOrWhiteSpace(value) ||
			!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
			return null;
		var normalized = value.Replace('\\', '/').TrimEnd('/');
		var slash = normalized.LastIndexOf('/');
		var colon = normalized.LastIndexOf(':');
		var separator = Math.Max(slash, colon);
		return separator >= 0 && separator < normalized.Length - 1
			? normalized[(separator + 1)..]
			: null;
	}

	private static LocalizedPackageNames MergeDirectAndFallback(string? directName, string? fallback)
	{
		var direct = ClassifyFallback(directName);
		var classifiedFallback = ClassifyFallback(fallback);
		return new LocalizedPackageNames(
			direct.Chinese ?? classifiedFallback.Chinese,
			direct.English ?? classifiedFallback.English);
	}

	private static LocalizedPackageNames ClassifyFallback(string? value) =>
		HasChineseCharacters(value)
			? new LocalizedPackageNames(value, null)
			: new LocalizedPackageNames(null, value);

	private static string? CleanName(string? value)
	{
		var candidate = value?.Trim();
		return string.IsNullOrWhiteSpace(candidate) ||
			candidate.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ||
			candidate.StartsWith("@{", StringComparison.Ordinal)
				? null
				: candidate;
	}

	private static bool HasChineseCharacters(string? value) =>
		!string.IsNullOrWhiteSpace(value) && value.Any(character =>
			character is >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF');
}
