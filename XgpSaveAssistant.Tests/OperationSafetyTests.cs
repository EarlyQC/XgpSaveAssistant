using System.IO.Compression;
using System.Text;
using XgpSaveAssistant.Core;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;
using XgpSaveAssistant.Core.Common;
using Xunit;

namespace XgpSaveAssistant.Tests;

public sealed class OperationSafetyTests : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant.Tests", Guid.NewGuid().ToString("N"));
	private readonly XboxContainerRepository _repository;
	private readonly GameSaveContext _context;
	private readonly string _slot;
	private readonly Guid _second = Guid.NewGuid();
	private readonly ImportPlan _plan;
	private string Backup => Path.Combine(_root, "backups");
	private string Source => Path.Combine(_root, "prepared");
	private string First => _context.Containers.Single().Files[0].Path;
	private string Second => _context.Containers.Single().Files[1].Path;
	private OperationExecutor Executor(Action<int>? hook = null) => new(_repository, Backup, hook);

	public OperationSafetyTests()
	{
		_repository = new XboxContainerRepository(_root);
		var user = Directory.CreateDirectory(Path.Combine(_root, "account")).FullName;
		var slot = Guid.NewGuid();
		_slot = Directory.CreateDirectory(Path.Combine(user, slot.ToString("N").ToUpperInvariant())).FullName;
		using (var writer = new BinaryWriter(File.Create(Path.Combine(user, "containers.index"))))
		{
			writer.Write(14);
			writer.Write(1);
			writer.WriteUtf16("");
			writer.WriteUtf16("Test.Package!Game");
			writer.Write(new byte[12]);
			writer.WriteUtf16("");
			writer.Write(new byte[8]);
			writer.WriteUtf16("slot");
			writer.WriteUtf16("slot");
			writer.WriteUtf16("\"0x0\"");
			writer.Write((byte)1);
			writer.Write(1);
			writer.Write(slot.ToByteArray());
			writer.Write(new byte[24]);
		}
		WriteSlot(Guid.NewGuid());
		File.WriteAllText(Source, "new");
		_context = _repository.CreateGameSaveContext(new GameInfo("Test", "test.package!Game", "entry-name", null),
			new UserContainerFolder("USER", user));
		_plan = new ImportPlan(new PlannedWgsMutation[]
		{
			new PlannedReplacement(new("slot", "first"), Source),
			new PlannedReplacement(new("slot", "second"), Source)
		}, Array.Empty<string>());
	}

	private async Task<ExportPlan> Export(TempWorkspace workspace)
	{
		var export = GameSaveHandlerRegistry.Resolve(_context.Game).GetOperations(_context)
			.Single(x => x.Definition.Id == "extract");
		return (ExportPlan)await export.PrepareAsync(_context,
			new OperationArguments(new Dictionary<string, object?>()), workspace, CancellationToken.None);
	}

	[Fact]
	public async Task ChangedIdenticalSiblingInvalidatesReviewBeforeWriting()
	{
		using var source = new TempWorkspace();
		File.Copy(First, source.GetPath("first"));
		File.WriteAllText(source.GetPath("second"), "different");
		using var staged = new TempWorkspace();
		var plan = ImportPlanGuard.CaptureReview(_context,
			await SaveExchange.PrepareAsync(_context, source.RootPath, staged, default, true));
		var before = File.ReadAllBytes(Second);
		File.WriteAllText(First, "changed after preview");
		Assert.Throws<InvalidOperationException>(() => Executor().ExecuteImport(_context, plan));
		Assert.Equal(before, File.ReadAllBytes(Second));
		Assert.False(Directory.Exists(Backup));
	}

	[Fact]
	public async Task ReviewWritesOnlyChangesAndKeepsGuard()
	{
		using var source = new TempWorkspace();
		File.Copy(First, source.GetPath("first"));
		File.WriteAllText(source.GetPath("second"), "different");
		using var staged = new TempWorkspace();
		var plan = ImportPlanGuard.CaptureReview(_context,
			await SaveExchange.PrepareAsync(_context, source.RootPath, staged, default, true));
		Assert.Equal("second", Assert.Single(plan.Mutations).Target.FileName);
		var timestamp = File.GetLastWriteTimeUtc(First);
		Assert.Equal(1, Executor().ExecuteImport(_context, plan).AffectedFiles);
		Assert.Equal("different", File.ReadAllText(Second));
		Assert.Equal(timestamp, File.GetLastWriteTimeUtc(First));
		Assert.Throws<InvalidOperationException>(() => Executor().ExecuteImport(_context, plan));
	}

	[Theory]
	[InlineData("zip")]
	[InlineData("unzipped")]
	[InlineData("folder")]
	public async Task TransferToAnotherDeviceAndRestorePreviousProgress(string mode)
	{
		using var workspace = new TempWorkspace();
		var export = await Export(workspace);
		string path;
		if (mode == "folder")
		{
			path = workspace.GetPath("pc");
			Executor().ExecuteExportFiles(export, path);
			Assert.False(File.Exists(Path.Combine(path, SaveExchange.ManifestName)));
			File.WriteAllText(Path.Combine(path, "first"), "pc-progress");
		}
		else
		{
			var transfer = SaveExchange.WithManifest(_context, export, workspace);
			path = Executor().ExecuteExport(transfer, _root).OutputPath!;
			using var zip = ZipFile.OpenRead(path);
			using var reader = new StreamReader(zip.GetEntry(SaveExchange.ManifestName)!.Open());
			var metadata = await reader.ReadToEndAsync();
			Assert.DoesNotContain(_root, metadata);
			Assert.DoesNotContain(_context.UserContainer.UserTag, metadata);
			if (mode == "unzipped")
			{
				var folder = workspace.GetPath("source");
				ZipFile.ExtractToDirectory(path, Path.Combine(folder, "wrapper", "saves"));
				path = folder;
			}
		}
		using var device = new OperationSafetyTests();
		var destination = device._context with
		{
			UserContainer = device._context.UserContainer with { UserTag = "NEW" },
			Game = device._context.Game with { HandlerArgs = mode == "folder" ? null : new HandlerArgs(".sav", null) }
		};
		File.WriteAllText(device.First, "recent-progress");
		using var prepared = new TempWorkspace();
		var plan = await SaveExchange.PrepareAsync(destination, path, prepared, CancellationToken.None);
		Assert.Equal(2, plan.Mutations.Count);
		Assert.Equal(2, plan.Preview!.Count);
		Assert.Equal("recent-progress", File.ReadAllText(device.First));
		device.Executor().ExecuteImport(destination, ImportPlanGuard.Capture(destination, plan));
		Assert.Equal(mode == "folder" ? "pc-progress" : "old", File.ReadAllText(device.First));
		using var rollback = new TempWorkspace();
		var previous = Assert.Single(BackupLibrary.List(destination, device.Backup));
		var restore = BackupLibrary.PrepareRestore(destination, device.Backup, previous, rollback);
		device.Executor().ExecuteImport(destination, ImportPlanGuard.Capture(destination, restore));
		Assert.Equal("recent-progress", File.ReadAllText(device.First));
		Assert.Equal(2, BackupLibrary.List(destination, device.Backup).Count);
	}

	[Theory]
	[InlineData("package")]
	[InlineData("payload")]
	[InlineData("missing")]
	[InlineData("index")]
	public async Task InvalidTransferDoesNotReachConfirmation(string change)
	{
		using var workspace = new TempWorkspace();
		var path = Executor().ExecuteExport(SaveExchange.WithManifest(_context, await Export(workspace), workspace), _root).OutputPath!;
		var destination = _context;
		if (change == "package")
			destination = _context with { Game = _context.Game with { Package = "Other" }, StorePackage = "Other" };
		else
		{
			using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
			var name = change == "index" ? SaveExchange.ManifestName : "first";
			zip.GetEntry(name)!.Delete();
			if (change != "missing")
			{
				using var writer = new StreamWriter(zip.CreateEntry(name).Open());
				writer.Write("bad data");
			}
		}
		await Assert.ThrowsAsync<InvalidDataException>(() =>
			SaveExchange.PrepareAsync(destination, path, workspace, CancellationToken.None));
		Assert.Equal("old", File.ReadAllText(First));
	}

	[Fact]
	public void AccountHistoriesDoNotOverrideEachOther()
	{
		var path = Path.Combine(_root, "history.json");
		var history = new OperationHistoryStore(path);
		foreach (var tag in new[] { "A", "B" })
		{
			var ctx = _context with { UserContainer = _context.UserContainer with { UserTag = tag } };
			Assert.True(history.TryRecordReplacement(ctx.Game.Package, DateTimeOffset.UtcNow, 1,
				SaveStructureAnalyzer.Inspect(ctx).Fingerprint, ctx.Game.Handler, null, ctx));
		}
		var later = new OperationHistoryStore(path);
		Assert.Equal("A", later.FindReplacement(_context.Game.Package, "A")!.Account);
		Assert.Equal("B", later.FindReplacement(_context.Game.Package, "B")!.Account);
		Assert.Null(later.FindReplacement(_context.Game.Package, "C"));
	}

	private void WriteSlot(Guid first, Guid? alternate = null)
	{
		using var writer = new BinaryWriter(File.Create(Path.Combine(_slot, "container.1")));
		writer.Write(0);
		writer.Write(2);
		foreach (var (name, id) in new[] { ("first", first), ("second", _second) })
		{
			writer.Write(Encoding.Unicode.GetBytes(name.PadRight(64, '\0')));
			writer.Write(id.ToByteArray());
			writer.Write((id == first ? alternate ?? id : id).ToByteArray());
			File.WriteAllText(Path.Combine(_slot, id.ToString("N").ToUpperInvariant()), "old");
		}
	}

	[Theory]
	[InlineData("target")]
	[InlineData("source")]
	[InlineData("remap")]
	[InlineData("user")]
	[InlineData("package")]
	public void RejectsStalePreviewBeforeBackup(string change)
	{
		var context = _context;
		var plan = ImportPlanGuard.Capture(context, _plan);
		switch (change)
		{
			case "target": File.WriteAllText(First, "abc"); break;
			case "source": File.WriteAllText(Source, "abc"); break;
			case "remap": WriteSlot(Guid.NewGuid()); break;
			case "user": context = context with { UserContainer = context.UserContainer with { UserTag = "OTHER" } }; break;
			case "package":
				context = context with { Game = context.Game with { Package = "Other" } };
				plan = _plan; // Even legacy callers without a preview must match the game.
				break;
		}
		Assert.Throws<InvalidOperationException>(() => Executor().ExecuteImport(context, plan));
		Assert.False(Directory.Exists(Backup));
	}

	[Fact]
	public void UnchangedGuardedBatchCommits()
	{
		var result = Executor().ExecuteImport(_context, ImportPlanGuard.Capture(_context, _plan));
		Assert.Equal(2, result.AffectedFiles);
		Assert.True(Directory.Exists(result.BackupPath));
		Assert.Equal("new", File.ReadAllText(First));
		Assert.Equal("new", File.ReadAllText(Second));
	}

	[Fact]
	public void SecondLiveGuidAppearingAfterStagingStopsCommit()
	{
		var alternate = Guid.NewGuid();
		WriteSlot(Guid.Parse(Path.GetFileName(First)), alternate);
		var plan = ImportPlanGuard.Capture(_context, _plan);
		var alternatePath = Path.Combine(_slot, alternate.ToString("N").ToUpperInvariant());
		var executor = Executor(_ => File.WriteAllText(alternatePath, "cloud"));
		var failure = Assert.Throws<InvalidOperationException>(() => executor.ExecuteImport(_context, plan));
		Assert.Equal(WriteOutcome.NotCommitted, WriteFailure.From(failure)?.Outcome);
		Assert.Equal("old", File.ReadAllText(First));
		Assert.Equal("cloud", File.ReadAllText(alternatePath));
	}

	[Theory]
	[InlineData("../outside")]
	[InlineData(@"sub\..\outside")]
	[InlineData("save:stream")]
	public void InvalidFolderExportLeavesNoDestination(string path)
	{
		var plan = new ExportPlan(new[] { new ExportArtifact(path, Source) }, "out.zip");
		var destination = Path.Combine(_root, "export");
		Assert.Throws<InvalidOperationException>(() => Executor().ExecuteExportFiles(plan, destination));
		Assert.False(Directory.Exists(destination));
		Assert.False(File.Exists(Path.Combine(_root, "outside")));
	}

	[Fact]
	public void ChangesBetweenCommitsDoNotOverwriteConcurrentSave()
	{
		var plan = ImportPlanGuard.Capture(_context, _plan);
		var executor = Executor(i => { if (i == 1) File.WriteAllText(Second, "concurrent"); });
		var failure = Assert.Throws<InvalidOperationException>(() => executor.ExecuteImport(_context, plan));
		Assert.Equal(WriteOutcome.RolledBack, WriteFailure.From(failure)?.Outcome);
		Assert.True(Directory.Exists(WriteFailure.From(failure)?.BackupPath));
		Assert.Equal("old", File.ReadAllText(First));
		Assert.Equal("concurrent", File.ReadAllText(Second));
		Assert.Empty(Directory.GetFiles(_slot, "*.xgp-save-assistant-*"));
	}

	[Fact]
	public void MissingRollbackCopyPreservesEvidenceAndReportsBackup()
	{
		var executor = Executor(i =>
		{
			if (i != 1) return;
			File.Delete(Directory.GetFiles(_slot, Path.GetFileName(First) + "*.rollback").Single());
			throw new IOException("Injected failure");
		});
		var error = Assert.Throws<AggregateException>(() => executor.ExecuteImport(_context, _plan));
		var backupIndex = Directory.GetFiles(Backup, "containers.index", SearchOption.AllDirectories).Single();
		Assert.Contains(Path.GetDirectoryName(backupIndex)!, error.Message);
		Assert.Equal(WriteOutcome.RollbackIncomplete, WriteFailure.From(error)?.Outcome);
		Assert.Equal(Path.GetDirectoryName(backupIndex), WriteFailure.From(error)?.BackupPath);
		Assert.Single(Directory.GetFiles(_slot, "*.rollback"));
		Assert.Single(Directory.GetFiles(_slot, "*.stage"));
	}

	[Fact]
	public void FolderExportPublishesOnlyNewCompleteTrees()
	{
		var destination = Path.Combine(_root, "export");
		var plan = new ExportPlan(new[] { new ExportArtifact(@"sub\save", Source) }, "out.zip");
		Executor().ExecuteExportFiles(plan, destination);
		File.WriteAllText(Source, "changed");
		Assert.Throws<IOException>(() => Executor().ExecuteExportFiles(plan, destination));
		Assert.Equal("new", File.ReadAllText(Path.Combine(destination, "sub", "save")));

		var conflict = new ExportPlan(new[] { new ExportArtifact("sub", Source), plan.Files[0] }, "out.zip");
		Assert.ThrowsAny<IOException>(() => Executor().ExecuteExportFiles(conflict, destination + "2"));
		Assert.False(Directory.Exists(destination + "2"));
		Assert.Empty(Directory.GetDirectories(_root, "*.stage"));
	}

	[Fact]
	public void ConcurrentArchiveExportsLeaveOneCompleteWinner()
	{
		var plan = new ExportPlan(new[] { new ExportArtifact("save", Source) }, "out.zip");
		var successes = 0;
		Parallel.For(0, 8, _ =>
		{
			try
			{
				Executor().ExecuteExport(plan, _root);
				Interlocked.Increment(ref successes);
			}
			catch (IOException) { }
		});
		Assert.Equal(1, successes);
		using var zip = ZipFile.OpenRead(Path.Combine(_root, "out.zip"));
		Assert.Equal("save", Assert.Single(zip.Entries).FullName);
		Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
	}

	public void Dispose() => Directory.Delete(_root, recursive: true);
}
