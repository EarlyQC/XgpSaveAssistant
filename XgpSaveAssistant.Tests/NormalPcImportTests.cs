using System.IO.Compression;
using XgpSaveAssistant.Core;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public sealed class NormalPcImportTests : IDisposable
{
	private readonly TempWorkspace _fixture = new();
	private readonly TempWorkspace _staging = new();

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task EmptySourcesExplainWhichSelectionNeedsFiles(bool zip)
	{
		var ctx = Context("entry-name", ("slot", "user1.dat"));
		var path = Source(zip);
		if (!zip) Directory.CreateDirectory(path);
		var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
			SaveExchange.PrepareAsync(ctx, path, _staging, default, allowUnmatchedReview: true));
		var notice = App.PlayerNotice.Failure(App.NoticeTask.Preview, error, true);
		Assert.Contains(zip ? "所选 ZIP" : "所选文件夹", notice.Summary);
		Assert.Null(notice.Diagnostic);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ReviewSeparatesIdenticalMissingAndChangedAndArchivesOnlyUnmatched(bool zip)
	{
		var ctx = Context("entry-name", ("slot", "user1.dat"), ("slot", "same.dat"), ("slot", "localOnly.dat"));
		var path = Source(zip, "same.dat", "user1.dat", "user2.dat", "Restore_Points1/old.dat",
			"Restore_Points2/old.dat", "user1.dat.bak1", "user2_1.1.999.dat", "steam_autocloud.vdf", "other.bin");
		File.WriteAllText(ctx.Containers[0].Files[0].Path, "userX.dat");
		File.WriteAllText(ctx.Containers[0].Files[1].Path, "same.dat");
		var plan = ImportPlanGuard.CaptureReview(ctx, await SaveExchange.PrepareAsync(ctx, path, _staging, default, true));
		Assert.Equal("user1.dat", Assert.Single(plan.Mutations).Target.FileName);
		Assert.Equal("same.dat", Assert.Single(plan.Preview!, x => x.Status == ImportPreviewStatus.Same).LogicalPath);
		Assert.Equal("localOnly.dat", Assert.Single(plan.Preview!, x => x.Status == ImportPreviewStatus.Keep).LogicalPath);
		var extra = UnmatchedFiles.Inspect(ctx, plan, path);
		Assert.Equal(7, extra.Count);
		Assert.Equal("2", Assert.Single(extra, x => x.Reason == UnmatchedReason.MissingSlot).Slot);
		Assert.Equal(2, extra.Count(x => x.Reason == UnmatchedReason.RestorePoint));
		Assert.Equal(2, extra.Count(x => x.Reason == UnmatchedReason.Backup));
		Assert.Single(extra, x => x.Reason == UnmatchedReason.Platform);
		Assert.Single(extra, x => x.Reason == UnmatchedReason.Unknown);
		using var export = new TempWorkspace();
		var archive = await UnmatchedFiles.PrepareExportAsync(path, extra, export, default);
		var result = new OperationExecutor(new XboxContainerRepository(_fixture.RootPath)).ExecuteExport(archive, _fixture.RootPath);
		using var read = ZipFile.OpenRead(result.OutputPath!);
		Assert.Equal(extra.Select(x => x.Path), read.Entries.Select(x => x.FullName));
		foreach (var entry in read.Entries)
		{
			using var reader = new StreamReader(entry.Open());
			Assert.Equal(entry.FullName, reader.ReadToEnd());
		}
		Assert.Equal("userX.dat", File.ReadAllText(ctx.Containers[0].Files[0].Path));
	}

	[Fact]
	public async Task NoWriteReviewForUnmatchedSlotCanRematchAfterCreation()
	{
		var path = FileWith("user2.dat", "next");
		var original = Context("entry-name", ("slot", "user1.dat"));
		var first = ImportPlanGuard.CaptureReview(original,
			await SaveExchange.PrepareAsync(original, path, _staging, default, true));
		Assert.Empty(first.Mutations);
		Assert.Equal("2", Assert.Single(UnmatchedFiles.Inspect(original, first, path)).Slot);
		var updated = Context("entry-name", ("slot", "user1.dat"), ("slot", "user2.dat"));
		using var again = new TempWorkspace();
		var next = ImportPlanGuard.CaptureReview(updated,
			await SaveExchange.PrepareAsync(updated, path, again, default, true));
		Assert.Equal("user2.dat", Assert.Single(next.Mutations).Target.FileName);
	}

	[Fact]
	public async Task UnmatchedCandidateDoesNotPromoteAProfile()
	{
		var context = Context("auto", ("slot", "user1.dat"));
		var path = FileWith("other.bin", "unmapped");
		var plan = await SaveExchange.PrepareAsync(context, path, _staging, default, true);
		Assert.Empty(plan.Mutations);
		Assert.Null(plan.DetectedHandler);
		Assert.Equal("other.bin", Assert.Single(UnmatchedFiles.Inspect(context, plan, path)).Path);
	}

	[Fact]
	public async Task SimilarNamesWithDifferentFormatsAreNeverAliased()
	{
		var context = Context("entry-name", ("slot", "sharedData.dat"));
		File.WriteAllText(context.Containers[0].Files[0].Path, "{\"pairs\":[]}");
		var path = FileWith("shared.dat", "\0binary");
		var plan = await SaveExchange.PrepareAsync(context, path, _staging, default, true);
		Assert.Empty(plan.Mutations);
		var entry = Assert.Single(UnmatchedFiles.Inspect(context, plan, path));
		Assert.Equal(UnmatchedReason.DifferentFormat, entry.Reason);
		File.Delete(path);
		await Assert.ThrowsAnyAsync<IOException>(() =>
			UnmatchedFiles.PrepareExportAsync(path, new[] { entry }, _staging, default));
	}

	[Fact]
	public async Task IdenticalContentDoesNotCreateAnyWrites()
	{
		var ctx = Context("entry-name", ("slot", "same.dat"));
		var path = FileWith("same.dat", "original");
		var plan = ImportPlanGuard.CaptureReview(ctx, await SaveExchange.PrepareAsync(ctx, path, _staging, default, true));
		Assert.Equal(ImportPreviewStatus.Same, Assert.Single(plan.Preview!).Status);
		Assert.Empty(plan.Mutations);
	}

	[Theory]
	[InlineData(false, "1cnf-folder")]
	[InlineData(true, "1cnf-folder")]
	[InlineData(false, "auto")]
	[InlineData(true, "auto")]
	public async Task WrappedPartialImportKeepsOriginalNamesAndStagesOnlyMatches(bool zip, string handler)
	{
		var context = Context(handler, ("A", "save.dat"), ("B", "save.dat"));
		var source = Source(zip, "backup/user/A/SAVE.dat", "backup/user/notes.txt", "readme.txt");
		var plan = await Import(context, source);
		var mutation = Assert.IsType<PlannedReplacement>(Assert.Single(plan.Mutations));
		Assert.Equal("A", mutation.Target.ContainerName);
		Assert.Equal("backup/user/A/SAVE.dat", File.ReadAllText(mutation.PreparedFile));
		var replaced = Assert.Single(plan.Preview!, p => p.Status == ImportPreviewStatus.Replace);
		Assert.Equal("A/save.dat", replaced.LogicalPath);
		Assert.Equal("backup/user/A/SAVE.dat", replaced.SourceName);
		Assert.Equal("B/save.dat", Assert.Single(plan.Preview!, p => p.Status == ImportPreviewStatus.Keep).LogicalPath);
		Assert.Equal(new[] { "backup/user/notes.txt", "readme.txt" },
			plan.Preview!.Where(p => p.Status == ImportPreviewStatus.Ignore).Select(p => p.LogicalPath));
		Assert.Single(Directory.GetFiles(_staging.RootPath, "*", SearchOption.AllDirectories));
	}

	[Fact]
	public async Task QualifiedCandidateExplainsBothSlotsUnderOneWrapper()
	{
		var context = Context("auto", ("A", "one"), ("B", "two"));
		var plan = await Import(context, Source(true, "backup/A/one", "backup/B/two"));
		Assert.Equal("1cnf-folder", plan.DetectedHandler);
		Assert.Equal(2, plan.Mutations.Count);
	}

	[Theory]
	[InlineData("auto")]
	[InlineData("entry-name")]
	public async Task ExactMatchExcludesLargerWrappedSet(string handler)
	{
		var context = Context(handler, ("A", "one"), ("B", "two"));
		var plan = await Import(context, Source(true, "one", "old/A/one", "old/B/two"));
		Assert.Equal("one", Assert.Single(plan.Mutations).Target.FileName);
		Assert.Equal(2, plan.Preview!.Count(p => p.Status == ImportPreviewStatus.Ignore));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NeverMergeDifferentBackupRoots(bool zip)
	{
		var context = Context("1cnf", ("A", "one"), ("A", "two"));
		var source = Source(zip, "old/one", "new/two");
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => Import(context, source));
		Assert.Contains("Multiple source folders", error.Message);
		Assert.Empty(Directory.GetFileSystemEntries(_staging.RootPath));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task RootAndNestedTargetsWithSameLeafAreAmbiguous(bool single)
	{
		var context = Context("balatro", ("common", "save.dat"), ("slot", "save.dat"));
		var source = single ? FileWith("save.dat", "new") : Source(true, "backup/slot/save.dat");
		await Assert.ThrowsAsync<InvalidDataException>(() => Import(context, source));
	}

	[Fact]
	public async Task SingleFileMatchesUniqueNestedTargetAndReportsActualName()
	{
		var context = Context("1cnf-folder", ("A", "save.dat"));
		var plan = await Import(context, FileWith("SAVE.dat", "new"));
		Assert.Equal("SAVE.dat", Assert.Single(plan.Preview!).SourceName);
	}

	[Theory]
	[InlineData("1c1f", "A", "two")]
	[InlineData("1cnf", "B", "two")]
	[InlineData("entry-name", "B", "ONE")]
	public async Task LayoutDriftOrDuplicateOutputsBlockBothDirections(string handler, string folder, string name)
	{
		var context = Context(handler, ("A", "one"), (folder, name));
		var source = Source(false, "one", "A");
		await Assert.ThrowsAsync<InvalidDataException>(() => Import(context, source));
		await Assert.ThrowsAsync<InvalidDataException>(() => Operation(context, "extract").PrepareAsync(
			context, new OperationArguments(new Dictionary<string, object?>()), _staging, CancellationToken.None));
	}

	[Theory]
	[InlineData("GVAS-current", "wrong")]
	[InlineData("SQLite format 3\0", "wrong")]
	[InlineData("PK\u0003\u0004", "wrong")]
	[InlineData("opaque", "")]
	[InlineData("GVAS-current", "")]
	public async Task ConfiguredDirectAndBatchReplacementProtectExistingContent(string current, string incoming)
	{
		var context = Context("1cnf", ("A", "save.dat"));
		var target = context.Containers[0].Files[0].Path;
		File.WriteAllText(target, current);
		var file = FileWith("save.dat", incoming);
		await Assert.ThrowsAsync<InvalidDataException>(() => Import(context, file));
		var operation = Operation(context, "replace-entry");
		var choice = Assert.IsType<ChoiceParameter>(operation.GetParameters(context)[0]);
		var arguments = new OperationArguments(new Dictionary<string, object?>
		{
			["target"] = choice.Options.Single().Value,
			["replacement"] = file
		});
		using var workspace = new TempWorkspace();
		await Assert.ThrowsAsync<InvalidDataException>(() =>
			operation.PrepareAsync(context, arguments, workspace, CancellationToken.None));
		Assert.Equal(current, File.ReadAllText(target));
	}

	[Theory]
	[InlineData("GVAS-current", "GVAS-new")]
	[InlineData("opaque", "different")]
	[InlineData("", "")]
	public async Task CompatibleFilesAndEmptyMarkersRoundTrip(string current, string incoming)
	{
		var context = Context("1c1f", ("slot", "data"));
		File.WriteAllText(context.Containers[0].Files[0].Path, current);
		var export = Assert.IsType<ExportPlan>(await Operation(context, "extract").PrepareAsync(context,
			new OperationArguments(new Dictionary<string, object?>()), _staging, CancellationToken.None));
		var file = FileWith("pc/profile/" + Assert.Single(export.Files).OutputName, incoming);
		var plan = await Import(context, _fixture.GetPath("pc"));
		var prepared = Assert.IsType<PlannedReplacement>(Assert.Single(plan.Mutations)).PreparedFile;
		Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(prepared));
	}

	[Theory]
	[InlineData("backup/../file")]
	[InlineData("backup/a:file")]
	[InlineData("backup/FILE")]
	[InlineData("backup/.. /file")]
	public async Task InvalidArchiveFailsBeforeExtraction(string bad)
	{
		var context = Context("1cnf", ("A", "file"));
		var source = Source(true, "backup/file", bad);
		await Assert.ThrowsAsync<InvalidDataException>(() => Import(context, source));
		Assert.Empty(Directory.GetFileSystemEntries(_staging.RootPath));
	}

	private GameSaveContext Context(string handler, params (string Folder, string File)[] entries)
	{
		GameInfo game = handler == "auto"
			? new UnregisteredGameInfo("Test", "Package")
			: new GameInfo("Test", "Package", handler, null);
		var containers = entries.GroupBy(item => item.Folder)
			.Select((group, i) => new ContainerMetaFile(group.Key, i,
				group.Select(item => new ContainerEntry(item.File,
					FileWith(Guid.NewGuid().ToString("N"), "original"))).ToList())).ToList();
		return new GameSaveContext(game, new UserContainerFolder("USER", _fixture.RootPath), game.Package, containers);
	}

	private static IGameSaveOperation Operation(GameSaveContext context, string id) =>
		GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context).Single(op => op.Definition.Id == id);

	private async Task<ImportPlan> Import(GameSaveContext context, string source) =>
		Assert.IsType<ImportPlan>(await Operation(context, "replace-entries").PrepareAsync(context,
			new OperationArguments(new Dictionary<string, object?> { ["batch-source"] = source }),
			_staging, CancellationToken.None));

	private string FileWith(string name, string content)
	{
		var path = _fixture.GetPath(name);
		File.WriteAllText(path, content);
		return path;
	}

	private string Source(bool zip, params string[] names)
	{
		if (!zip)
		{
			foreach (var name in names) FileWith("pc/" + name, name);
			return _fixture.GetPath("pc");
		}
		var path = _fixture.GetPath("pc.zip");
		using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
		foreach (var name in names)
		{
			using var writer = new StreamWriter(archive.CreateEntry(name).Open());
			writer.Write(name);
		}
		return path;
	}

	public void Dispose()
	{
		_staging.Dispose();
		_fixture.Dispose();
	}
}
