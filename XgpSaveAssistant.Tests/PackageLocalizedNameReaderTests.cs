using System.Xml.Linq;
using XgpSaveAssistant.Core.Common;

namespace XgpSaveAssistant.Tests;

public sealed class PackageLocalizedNameReaderTests
{
	[Fact]
	public void ResourceDisplayName_ReadsSimplifiedChineseAndNeutralEnglish()
	{
		using var fixture = new PackageFixture("ms-resource:AppDisplayName");
		fixture.WriteResw("zh-Hans", "AppDisplayName", "小小梦魇3");
		fixture.WriteResw(null, "AppDisplayName", "Little Nightmares III");

		var names = PackageLocalizedNameReader.Read(fixture.Path, "Package fallback");

		Assert.Equal("小小梦魇3", names.Chinese);
		Assert.Equal("Little Nightmares III", names.English);
	}

	[Fact]
	public void ResourceDisplayName_FallsBackFromZhHansToZhCn()
	{
		using var fixture = new PackageFixture("ms-resource:///Resources/GameTitle");
		fixture.WriteResw("zh-CN", "GameTitle", "中文游戏名");
		fixture.WriteResw("en", "GameTitle", "English game name");

		var names = PackageLocalizedNameReader.Read(fixture.Path, null);

		Assert.Equal("中文游戏名", names.Chinese);
		Assert.Equal("English game name", names.English);
	}

	[Fact]
	public void LiteralDisplayName_IsClassifiedWithoutResourceFiles()
	{
		using var fixture = new PackageFixture("本地游戏名");

		var names = PackageLocalizedNameReader.Read(fixture.Path, "English fallback");

		Assert.Equal("本地游戏名", names.Chinese);
		Assert.Equal("English fallback", names.English);
	}

	[Fact]
	public void MissingInstallLocation_PreservesSafePackageFallback()
	{
		var names = PackageLocalizedNameReader.Read(
			Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
			"Fallback name");

		Assert.Null(names.Chinese);
		Assert.Equal("Fallback name", names.English);
	}

	[Fact]
	public void MalformedManifest_DoesNotBreakPackageScan()
	{
		using var fixture = new PackageFixture("ms-resource:AppDisplayName");
		File.WriteAllText(Path.Combine(fixture.Path, "AppxManifest.xml"), "<Package>");

		var names = PackageLocalizedNameReader.Read(fixture.Path, "Fallback name");

		Assert.Null(names.Chinese);
		Assert.Equal("Fallback name", names.English);
	}

	[Fact]
	public void MalformedLocalizedResource_FallsBackWithoutLosingOtherLanguage()
	{
		using var fixture = new PackageFixture("ms-resource:AppDisplayName");
		fixture.WriteRawResw("zh-Hans", "<root>");
		fixture.WriteResw("en", "AppDisplayName", "English title");

		var names = PackageLocalizedNameReader.Read(fixture.Path, "Fallback name");

		Assert.Null(names.Chinese);
		Assert.Equal("English title", names.English);
	}

	private sealed class PackageFixture : IDisposable
	{
		public PackageFixture(string displayName)
		{
			Path = System.IO.Path.Combine(
				System.IO.Path.GetTempPath(),
				"xgp-package-names-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Path);
			WriteManifest(displayName);
		}

		public string Path { get; }

		public void WriteResw(string? language, string key, string value)
		{
			var document = new XDocument(
				new XElement("root",
					new XElement("data",
						new XAttribute("name", key),
						new XElement("value", value))));
			var path = ResourcePath(language);
			Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
			document.Save(path);
		}

		public void WriteRawResw(string? language, string content)
		{
			var path = ResourcePath(language);
			Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
		}

		private string ResourcePath(string? language) => System.IO.Path.Combine(
			Path,
			"Resources",
			language ?? string.Empty,
			"resources.resw");

		private void WriteManifest(string displayName)
		{
			XNamespace foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
			XNamespace uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
			var document = new XDocument(
				new XElement(foundation + "Package",
					new XAttribute(XNamespace.Xmlns + "uap", uap),
					new XElement(foundation + "Applications",
						new XElement(foundation + "Application",
							new XElement(uap + "VisualElements",
								new XAttribute("DisplayName", displayName))))));
			document.Save(System.IO.Path.Combine(Path, "AppxManifest.xml"));
		}

		public void Dispose() => Directory.Delete(Path, recursive: true);
	}
}
