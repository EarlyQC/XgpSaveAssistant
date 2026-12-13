using System.Diagnostics;
using System.Text;
using XgpSaveAssistant.Core;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Tests;

public sealed class BackupLibraryTests : IDisposable
{
	private const string Package = "Test.Package";
	private const string Account = "00000000000000AB";
	private readonly TempWorkspace _fixture = new();
	private readonly GameSaveContext _context;
	private string Root => Path.Combine(_fixture.RootPath, "Backups");

	public BackupLibraryTests()
	{
		var live = Path.Combine(_fixture.RootPath, "live");
		WriteAccount(live, Package, "current", "save", "extra");
		_context = new XboxContainerRepository().CreateGameSaveContext(
			new GameInfo("English name", Package, "entry-name", null), new UserContainerFolder(Account, live));
	}

	[Fact]
	public void List_UsesLegacyLayoutAndIndexPackage_NotLocalizedNameOrCopyTime()
	{
		Assert.Empty(BackupLibrary.List(_context, Root));
		var newer = Backup(time: "14-00-00-123", package: "TEST.PACKAGE");
		var older = Backup(time: "12-30-00-000");
		Backup(account: "00000000000000AC");
		Backup(package: "Test.Package.Other");
		Backup(time: "not-an-operation");
		var malformed = Backup();
		File.WriteAllBytes(Path.Combine(malformed, "containers.index"), new byte[] { 1 });
		var corruptLength = Backup();
		using (var stream = File.OpenWrite(Path.Combine(corruptLength, "containers.index")))
		{
			stream.Position = 8;
			stream.Write(BitConverter.GetBytes(1_000_000_000));
		}

		var list = BackupLibrary.List(_context, Root);
		Assert.Equal(new[] { newer, older }, list.Select(x => x.DirectoryPath));
		Assert.Equal(new DateTime(2026, 8, 6, 14, 0, 0, 123, DateTimeKind.Local), list[0].CreatedLocal);
		Assert.Equal(DateTimeKind.Local, list[0].CreatedLocal.Kind);
		Assert.Equal(3, list[0].FileCount);
		Assert.Equal(Directory.GetFiles(newer, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length),
			list[0].SizeBytes);
		Assert.Empty(BackupLibrary.List(_context with { Game = _context.Game with { Source = "pgs" } }, Root));
	}

	[Fact]
	public void PrepareRestore_StagesByExactKeyAndKeepsNewerEntriesWithoutWritingToEitherAccount()
	{
		var folder = Backup();
		var backup = Assert.Single(BackupLibrary.List(_context, Root));
		var snapshot = BackupLibrary.ReadBackup(_context, Root, backup);
		Assert.Equal(folder, snapshot.UserContainer.Dir);
		Assert.Equal(Account, snapshot.UserContainer.UserTag);
		var source = Assert.Single(Assert.Single(snapshot.Containers).Files);
		var live = _context.Containers.Single().Files[0];
		Assert.NotEqual(Path.GetFileName(live.Path), Path.GetFileName(source.Path));
		var index = Path.Combine(_context.UserContainer.Dir, "containers.index");
		var original = File.ReadAllBytes(index);

		using var staging = new TempWorkspace();
		var plan = BackupLibrary.PrepareRestore(_context, Root, backup, staging);
		var replace = Assert.IsType<PlannedReplacement>(Assert.Single(plan.Mutations));
		Assert.Equal(new WgsEntryKey("slot", "save"), replace.Target);
		Assert.Equal(staging.RootPath, Path.GetDirectoryName(replace.PreparedFile));
		Assert.Collection(plan.Preview!,
			entry => { Assert.Equal("slot/save", entry.LogicalPath); Assert.Equal(ImportPreviewStatus.Replace, entry.Status); },
			entry => { Assert.Equal("slot/extra", entry.LogicalPath); Assert.Equal(ImportPreviewStatus.Keep, entry.Status); });
		Assert.Equal("current", File.ReadAllText(live.Path));
		Assert.Equal(original, File.ReadAllBytes(index));
		Assert.Equal("previous", File.ReadAllText(source.Path));
		File.WriteAllText(source.Path, "changed later");
		Assert.Equal("previous", File.ReadAllText(replace.PreparedFile));
	}

	[Fact]
	public void ReadBackup_RevalidatesRootAccountPackageAndChangedContents()
	{
		var folder = Backup();
		var backup = Assert.Single(BackupLibrary.List(_context, Root));
		var wrongAccount = Backup(account: "another");
		var wrongGame = Backup(package: "Other.Package");
		var outside = Path.Combine(_fixture.RootPath, "Backups2", Path.GetRelativePath(Root, folder));
		WriteAccount(outside, Package, "previous", "save");
		foreach (var forged in new[] { wrongAccount, wrongGame, outside })
			Assert.Throws<InvalidDataException>(() =>
				BackupLibrary.ReadBackup(_context, Root, backup with { DirectoryPath = forged }));

		File.WriteAllText(Path.Combine(folder, "added"), "changed");
		Assert.Throws<InvalidDataException>(() => BackupLibrary.ReadBackup(_context, Root, backup));
	}

	[Theory]
	[InlineData("SAVE")]
	[InlineData("missing")]
	public void PrepareRestore_RejectsPartialOrCaseFoldedMatchesBeforeStaging(string unmatched)
	{
		Backup(entries: new[] { "extra", unmatched });
		var backup = Assert.Single(BackupLibrary.List(_context, Root));
		using var staging = new TempWorkspace();
		Assert.Throws<InvalidDataException>(() => BackupLibrary.PrepareRestore(_context, Root, backup, staging));
		Assert.Empty(Directory.EnumerateFileSystemEntries(staging.RootPath));
	}

	[Fact]
	public void PrepareRestore_RechecksMissingCurrentPayloadBeforeStaging()
	{
		Backup();
		var backup = Assert.Single(BackupLibrary.List(_context, Root));
		File.Delete(_context.Containers.Single().Files[0].Path);
		using var staging = new TempWorkspace();
		Assert.Throws<InvalidDataException>(() => BackupLibrary.PrepareRestore(_context, Root, backup, staging));
		Assert.Empty(Directory.EnumerateFileSystemEntries(staging.RootPath));
	}

	[Fact]
	public void List_SkipsDuplicateKeysMissingBlobsAndMissingPayloads()
	{
		Backup(entries: new[] { "save", "save" });
		var missingBlob = Backup();
		File.Delete(Directory.GetFiles(missingBlob, "container.1", SearchOption.AllDirectories).Single());
		var missingFile = Backup();
		File.Delete(Directory.GetFiles(missingFile, "*", SearchOption.AllDirectories)
			.Single(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _)));
		Assert.Empty(BackupLibrary.List(_context, Root));
	}

	[Fact]
	public void ReparsePoint_IsNotFollowedDuringListingOrReread()
	{
		var folder = Backup();
		var backup = Assert.Single(BackupLibrary.List(_context, Root));
		if (OperatingSystem.IsWindows())
		{
			// Junctions exercise the reparse check without requiring symlink privileges.
			using var junction = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c mklink /j linked .")
			{
				WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true
			})!;
			junction.WaitForExit();
			Assert.Equal(0, junction.ExitCode);
		}
		else
		{
			Directory.CreateSymbolicLink(Path.Combine(folder, "linked"), _context.UserContainer.Dir);
		}
		Assert.Empty(BackupLibrary.List(_context, Root));
		Assert.Throws<InvalidDataException>(() => BackupLibrary.ReadBackup(_context, Root, backup));
	}

	private string Backup(string time = "12-00-00-123", string package = Package,
		string account = Account, string[]? entries = null)
	{
		var path = Path.Combine(Root, "2026.08.06", "\u30b2\u30fc\u30e0", account, $"{time}-{Guid.NewGuid():N}");
		WriteAccount(path, package, "previous", entries ?? new[] { "save" });
		return path;
	}

	private static void WriteAccount(string root, string package, string data, params string[] names)
	{
		var slot = Guid.NewGuid();
		var folder = Directory.CreateDirectory(Path.Combine(root, slot.ToString("N").ToUpperInvariant()));
		using (var writer = new BinaryWriter(File.Create(Path.Combine(root, "containers.index")), Encoding.Unicode))
		{
			writer.Write(14);
			writer.Write(1);
			writer.WriteUtf16("Name");
			writer.WriteUtf16(package + "!Game");
			writer.Write(new byte[12]);
			writer.WriteUtf16("");
			writer.Write(new byte[8]);
			writer.WriteUtf16("slot");
			writer.WriteUtf16("slot");
			writer.WriteUtf16("0x0");
			writer.Write((byte)1);
			writer.Write(1);
			writer.Write(slot.ToByteArray());
			writer.Write(new byte[24]);
		}

		using var blob = new BinaryWriter(File.Create(Path.Combine(folder.FullName, "container.1")));
		blob.Write(0);
		blob.Write(names.Length);
		foreach (var name in names)
		{
			var id = Guid.NewGuid();
			blob.Write(Encoding.Unicode.GetBytes(name.PadRight(64, '\0')));
			blob.Write(id.ToByteArray());
			blob.Write(id.ToByteArray());
			File.WriteAllText(Path.Combine(folder.FullName, id.ToString("N").ToUpperInvariant()), data);
		}
	}

	public void Dispose() => _fixture.Dispose();
}
