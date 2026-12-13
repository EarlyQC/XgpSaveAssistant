using System.Text;
using XgpSaveAssistant.Core;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.SaveSources;

namespace XgpSaveAssistant.Tests;

public sealed class WgsSaveInspectionTests
{
	[Fact]
	public void DiscoveryIgnoresWgsNamesOutsideTheStandardPackageLayout()
	{
		using var fixture = new InspectionFixture();
		fixture.CreateValidSave("Ready.Package");
		var otherPackage = Path.Combine(fixture.Root, "Other.Package");
		Directory.CreateDirectory(Path.Combine(otherPackage, "AC", "wgs"));
		Directory.CreateDirectory(Path.Combine(otherPackage, "Cache", "Ready.Package", "SystemAppData", "wgs"));

		var only = Assert.Single(fixture.CreateSource().InspectPackages());
		Assert.Equal("Ready.Package", only.Package);
		Assert.Equal(LocalSaveState.Available, only.State);
	}

	[Fact]
	public void UnreadablePackageDoesNotBlockHealthyPackagesOrBecomeMissing()
	{
		using var fixture = new InspectionFixture();
		var blocked = fixture.CreateSaveWithDistinctPayloads("Busy.Package", true, false);
		fixture.CreateValidSave("Healthy.Package");
		using var held = File.Open(Path.Combine(blocked, "containers.index"), FileMode.Open, FileAccess.Read, FileShare.None);

		var states = fixture.CreateSource().InspectPackages().ToDictionary(i => i.Package, i => i.State);
		Assert.Equal(LocalSaveState.Unreadable, states["Busy.Package"]);
		Assert.Equal(LocalSaveState.Available, states["Healthy.Package"]);
		held.Dispose();
		Assert.Equal(2, fixture.CreateSource().EnumeratePackageNames().Count());
	}

	[Fact]
	public void UnreadableDirectoryIsIsolatedToTheAffectedGame()
	{
		using var fixture = new InspectionFixture();
		var bad = Directory.CreateDirectory(Path.Combine(fixture.Root, "Blocked.Package"));
		File.WriteAllText(Path.Combine(bad.FullName, "SystemAppData"), "not a directory");
		fixture.CreateValidSave("Ready.Package");

		var states = fixture.CreateSource().InspectPackages().ToDictionary(i => i.Package, i => i.State);
		Assert.Equal(LocalSaveState.Unreadable, states["Blocked.Package"]);
		Assert.Equal(LocalSaveState.Available, states["Ready.Package"]);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void TruncatedGuidOrInvalidLengthDoesNotAbortDiscovery(bool truncateGuid)
	{
		using var fixture = new InspectionFixture();
		var broken = fixture.CreateSaveWithDistinctPayloads("Broken.Package", true, false);
		using (var index = File.OpenWrite(Path.Combine(broken, "containers.index")))
		{
			if (truncateGuid) index.SetLength(index.Length - 24 - 1);
			else
			{
				index.Position = 8;
				index.Write(BitConverter.GetBytes(int.MaxValue));
			}
		}
		fixture.CreateValidSave("Ready.Package");
		var source = fixture.CreateSource();
		var states = source.InspectPackages().ToDictionary(i => i.Package, i => i.State);
		Assert.Equal(LocalSaveState.Invalid, states["Broken.Package"]);
		Assert.Equal(LocalSaveState.Available, states["Ready.Package"]);

		Directory.Move(broken, Path.Combine(Path.GetDirectoryName(broken)!, "0000000000000002_0000000000000002"));
		fixture.CreateValidSave("Broken.Package");
		Assert.All(source.InspectPackages(), item => Assert.Equal(LocalSaveState.Available, item.State));
	}

	[Fact]
	public void EmptyCompatibilityDirectory_IsNotReportedAsSave()
	{
		using var fixture = new InspectionFixture();
		fixture.CreateWgs("Empty.Package");
		var source = fixture.CreateSource();

		var inspection = Assert.Single(source.InspectPackages());

		Assert.Equal(LocalSaveState.Missing, inspection.State);
		Assert.Empty(source.EnumeratePackageNames());
	}

	[Fact]
	public void AccountWithoutContainerIndex_IsReportedAsInvalid()
	{
		using var fixture = new InspectionFixture();
		var wgs = fixture.CreateWgs("Broken.Package");
		Directory.CreateDirectory(Path.Combine(wgs, "0000000000000001_0000000000000001"));

		var inspection = Assert.Single(fixture.CreateSource().InspectPackages());

		Assert.Equal(LocalSaveState.Invalid, inspection.State);
	}

	[Fact]
	public void ParseableIndexWithRealFile_IsReportedAsAvailable()
	{
		using var fixture = new InspectionFixture();
		fixture.CreateValidSave("Ready.Package");
		var source = fixture.CreateSource();

		var inspection = Assert.Single(source.InspectPackages());

		Assert.Equal(LocalSaveState.Available, inspection.State);
		Assert.Equal(new[] { "Ready.Package" }, source.EnumeratePackageNames());
	}

	[Fact]
	public void DistinctPayloadGuids_SelectTheOnlyExistingPayload()
	{
		using var fixture = new InspectionFixture();
		var userRoot = fixture.CreateSaveWithDistinctPayloads(
			"Sync.Package", firstExists: false, secondExists: true);

		var parsed = fixture.Repository.ReadUserContainers(userRoot);

		Assert.Single(Assert.Single(parsed.Containers).Files);
		Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(parsed.Containers[0].Files[0].Path));
	}

	[Fact]
	public void DistinctPayloadGuids_RejectTwoLivePayloads()
	{
		using var fixture = new InspectionFixture();
		var userRoot = fixture.CreateSaveWithDistinctPayloads(
			"Sync.Package", firstExists: true, secondExists: true);

		var error = Assert.Throws<InvalidDataException>(() => fixture.Repository.ReadUserContainers(userRoot));

		Assert.Contains("two live payloads", error.Message);
	}

	[Fact]
	public void DistinctPayloadGuids_RejectMissingPayloads()
	{
		using var fixture = new InspectionFixture();
		var userRoot = fixture.CreateSaveWithDistinctPayloads(
			"Sync.Package", firstExists: false, secondExists: false);

		var error = Assert.Throws<InvalidDataException>(() => fixture.Repository.ReadUserContainers(userRoot));

		Assert.Contains("Missing WGS payload", error.Message);
	}

	private sealed class InspectionFixture : IDisposable
	{
		private readonly string _root = Path.Combine(
			Path.GetTempPath(), "XgpSaveAssistant.Tests", Guid.NewGuid().ToString("N"));
		public string Root => _root;

		public string CreateWgs(string package) => Directory.CreateDirectory(
			Path.Combine(_root, package, "SystemAppData", "wgs")).FullName;

		public WgsGameSaveSource CreateSource() => new(new XboxContainerRepository(_root));
		public XboxContainerRepository Repository => new(_root);

		public void CreateValidSave(string package)
		{
			CreateSave(package, distinctGuids: false, firstExists: true, secondExists: false);
		}

		public string CreateSaveWithDistinctPayloads(string package, bool firstExists, bool secondExists) =>
			CreateSave(package, distinctGuids: true, firstExists, secondExists);

		private string CreateSave(string package, bool distinctGuids, bool firstExists, bool secondExists)
		{
			var wgs = CreateWgs(package);
			var userRoot = Directory.CreateDirectory(Path.Combine(
				wgs, "0000000000000001_0000000000000001")).FullName;
			var containerId = Guid.NewGuid();
			var firstFileId = Guid.NewGuid();
			var secondFileId = distinctGuids ? Guid.NewGuid() : firstFileId;
			using (var stream = File.Create(Path.Combine(userRoot, "containers.index")))
			using (var writer = new BinaryWriter(stream, Encoding.Unicode))
			{
				writer.Write(14);
				writer.Write(1);
				writer.WriteUtf16(string.Empty);
				writer.WriteUtf16(package + "!Game");
				writer.Write(new byte[8]);
				writer.Write(new byte[4]);
				writer.WriteUtf16(string.Empty);
				writer.Write(new byte[8]);
				writer.WriteUtf16("slot");
				writer.WriteUtf16("slot");
				writer.WriteUtf16("0x0");
				writer.Write((byte)1);
				writer.Write(1);
				writer.Write(containerId.ToByteArray());
				writer.Write(new byte[24]);
			}

			var containerRoot = Directory.CreateDirectory(
				Path.Combine(userRoot, containerId.ToString("N").ToUpperInvariant())).FullName;
			using (var stream = File.Create(Path.Combine(containerRoot, "container.1")))
			using (var writer = new BinaryWriter(stream, Encoding.Unicode))
			{
				writer.Write(new byte[4]);
				writer.Write(1);
				var name = new byte[64 * 2];
				Encoding.Unicode.GetBytes("save.dat").CopyTo(name, 0);
				writer.Write(name);
				writer.Write(firstFileId.ToByteArray());
				writer.Write(secondFileId.ToByteArray());
			}
			if (firstExists)
				File.WriteAllBytes(
					Path.Combine(containerRoot, firstFileId.ToString("N").ToUpperInvariant()),
					new byte[] { 1 });
			if (secondExists)
				File.WriteAllBytes(
					Path.Combine(containerRoot, secondFileId.ToString("N").ToUpperInvariant()),
					new byte[] { 2 });
			return userRoot;
		}

		public void Dispose()
		{
			if (Directory.Exists(_root)) Directory.Delete(_root, true);
		}
	}
}
