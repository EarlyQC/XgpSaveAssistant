using System.IO.Compression;
using System.Globalization;
using System.Text;
using XgpSaveAssistant.Core;
using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;
using XgpSaveAssistant.Core.SaveHandlers.Impl;

namespace XgpSaveAssistant.Tests;

public sealed class OperationsTests
{
	[Fact]
	public void OperationArguments_UsesDeclaredParameterValidation()
	{
		var parameter = new TextParameter(
			"id",
			"Identifier",
			Validator: value => value == "valid" ? null : "Identifier is invalid.");
		var arguments = new OperationArguments(new Dictionary<string, object?> { ["id"] = "invalid" });

		var error = Assert.Throws<ArgumentException>(() => arguments.Validate(new[] { parameter }));

		Assert.Contains("Identifier is invalid", error.Message);
	}

	[Fact]
	public void TempWorkspace_RejectsPathTraversal()
	{
		using var workspace = new TempWorkspace();

		Assert.Throws<InvalidOperationException>(() => workspace.GetPath("../escape.bin"));
	}

	[Fact]
	public void TransformedHandler_AdvertisesExportOnly()
	{
		var handler = new Persona3ReloadHandler();
		var context = CreateEmptyContext();

		var operations = handler.GetOperations(context);

		Assert.Single(operations);
		Assert.Equal("extract", operations[0].Definition.Id);
	}

	[Fact]
	public void StandardHandler_AdvertisesExplicitReplaceAndDeleteOperations()
	{
		var context = CreateEmptyContext();
		var handler = GameSaveHandlerRegistry.Resolve(context.Game);

		var operationIds = handler.GetOperations(context).Select(x => x.Definition.Id).ToArray();

		Assert.Equal(new[] { "extract", "replace-entry", "replace-entries", "delete-entry" }, operationIds);
	}

	[Fact]
	public void StandardHandler_HidesMutationOperationsForPgs()
	{
		var game = new GameInfo("Test", "Test.Package", GameSaveHandlerIds.EntryName, null, Source: "pgs");
		var context = new GameSaveContext(
			game,
			new UserContainerFolder("TEST", Path.GetTempPath(), Source: "pgs"),
			"Test.Package",
			Array.Empty<ContainerMetaFile>());
		var handler = GameSaveHandlerRegistry.Resolve(game);

		var operation = Assert.Single(handler.GetOperations(context));

		Assert.Equal("extract", operation.Definition.Id);
	}

	[Fact]
	public void HandlerRegistry_ResolvesEveryConfiguredHandler()
	{
		foreach (var game in GameList.ReadGameList())
			Assert.Equal(game.Handler, GameSaveHandlerRegistry.Resolve(game).Id);

		var unknown = new GameInfo("Unknown", "Unknown.Package", "not-registered", null);
		Assert.Throws<InvalidDataException>(() => GameSaveHandlerRegistry.Resolve(unknown));
	}

	[Theory]
	[InlineData("Test.Package", "Test.Package")]
	[InlineData("Test.Package!Game", "Test.Package")]
	[InlineData("test.package", "TEST.PACKAGE!Game")]
	[InlineData(" Test.Package!Game ", "Test.Package")]
	public void GameList_PackageEquals_NormalizesStorePackageSuffix(string left, string right)
	{
		Assert.True(GameList.PackageEquals(left, right));
	}

	[Fact]
	public void GameList_MatchesReferenceCatalog()
	{
		var games = GameList.ReadGameList(CultureInfo.GetCultureInfo("en-US"));

		Assert.Equal(80, games.Count);
		var littleNightmares = Assert.Single(games, x =>
			x.Package == "NAMCOBANDAIGamesInc.LittleNightmares3_gdy2aq6ez762w");
		Assert.Equal("Little Nightmares III", littleNightmares.Name);
		Assert.Equal(GameSaveHandlerIds.OneFilePerContainer, littleNightmares.Handler);
		Assert.Equal(".sav", littleNightmares.HandlerArgs?.Suffix);
		Assert.Equal(GameSupportStatuses.Verified, littleNightmares.SupportStatus);
		Assert.Equal(GameConfigurationSources.Bundled, littleNightmares.ConfigSource);
		var beast = Assert.Single(games, x => x.Package == "Fictions.ProjectAibou_qj8vnfjar8dk2");
		Assert.Equal("Beast of Reincarnation", beast.Name);
		Assert.Equal("1c1f", beast.Handler);
		Assert.Equal(".sav", beast.HandlerArgs?.Suffix);
		Assert.Equal(GameSupportStatuses.Untested, beast.SupportStatus);
		Assert.Equal("bundled", beast.ConfigSource);

		var hollowKnight = Assert.Single(games, x => x.Package == "TeamCherry.15373CD61C66B_y4jvztpgccj42");
		Assert.Equal("Hollow Knight", hollowKnight.Name);
		Assert.Equal(GameSaveHandlerIds.EntryName, hollowKnight.Handler);
		Assert.Equal(GameSupportStatuses.Verified, hollowKnight.SupportStatus);
		Assert.Equal("bundled", hollowKnight.ConfigSource);
	}

	[Fact]
	public async Task StandardHandler_PreparesDirectMappedExportPlan()
	{
		using var fixture = new WgsFixture();
		var handler = GameSaveHandlerRegistry.Resolve(fixture.Context.Game);
		var operation = handler.GetOperations(fixture.Context).Single(x => x.Definition.Id == "extract");
		using var workspace = new TempWorkspace();

		var plan = Assert.IsType<ExportPlan>(await operation.PrepareAsync(
			fixture.Context,
			new OperationArguments(new Dictionary<string, object?>()),
			workspace,
			CancellationToken.None));

		Assert.Equal(new[] { "first", "second" }, plan.Files.Select(x => x.OutputName));
		Assert.Equal(
			new[] { fixture.FirstEntry.Path, fixture.SecondEntry.Path },
			plan.Files.Select(x => x.PreparedFile));
	}

	[Fact]
	public void ExportExecutor_CreatesArchiveFromPreparedArtifacts()
	{
		var root = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant.Tests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try
		{
			var prepared = Path.Combine(root, "prepared.bin");
			File.WriteAllBytes(prepared, new byte[] { 1, 2, 3 });
			var plan = new ExportPlan(
				new[] { new ExportArtifact("folder/save.bin", prepared) },
				"test-export.zip");
			var executor = new OperationExecutor(new XboxContainerRepository());

			var result = executor.ExecuteExport(plan, root);

			Assert.Equal(1, result.AffectedFiles);
			Assert.True(File.Exists(result.OutputPath));
			using var zip = ZipFile.OpenRead(result.OutputPath!);
			Assert.Equal("folder/save.bin", Assert.Single(zip.Entries).FullName);
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[Fact]
	public void ExportExecutor_RejectsPathTraversal()
	{
		var root = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant.Tests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try
		{
			var prepared = Path.Combine(root, "prepared.bin");
			File.WriteAllBytes(prepared, new byte[] { 1 });
			var plan = new ExportPlan(
				new[] { new ExportArtifact("../escape.bin", prepared) },
				"unsafe.zip");
			var executor = new OperationExecutor(new XboxContainerRepository());

			Assert.Throws<InvalidOperationException>(() => executor.ExecuteExport(plan, root));
			Assert.False(File.Exists(Path.Combine(root, "unsafe.zip")));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[Fact]
	public void ImportExecutor_RollsBackAlreadyCommittedFiles()
	{
		using var fixture = new WgsFixture();
		var firstOriginal = File.ReadAllBytes(fixture.FirstEntry.Path);
		var secondOriginal = File.ReadAllBytes(fixture.SecondEntry.Path);
		var replacement1 = fixture.WriteFile("replacement-1", new byte[] { 9, 9, 9 });
		var replacement2 = fixture.WriteFile("replacement-2", new byte[] { 8, 8, 8 });
		var plan = new ImportPlan(
			new PlannedWgsMutation[]
			{
				new PlannedReplacement(new WgsEntryKey("TEST-SLOT", "first"), replacement1),
				new PlannedReplacement(new WgsEntryKey("TEST-SLOT", "second"), replacement2)
			},
			Array.Empty<string>());
		var executor = new OperationExecutor(
			fixture.Repository,
			fixture.BackupRoot,
			commitIndex =>
			{
				if (commitIndex == 1) throw new IOException("Injected commit failure.");
			});

		Assert.Throws<InvalidOperationException>(() => executor.ExecuteImport(fixture.Context, plan));
		Assert.Equal(firstOriginal, File.ReadAllBytes(fixture.FirstEntry.Path));
		Assert.Equal(secondOriginal, File.ReadAllBytes(fixture.SecondEntry.Path));
		Assert.Empty(Directory.GetFiles(fixture.UserRoot, "*.xgp-save-assistant-*", SearchOption.AllDirectories));
	}

	[Fact]
	public async Task StandardHandler_PreparesBatchReplacementFromDirectory()
	{
		using var fixture = new WgsFixture();
		var source = fixture.CreateDirectory("batch-directory");
		File.WriteAllBytes(Path.Combine(source, "first"), new byte[] { 9, 1 });
		File.WriteAllBytes(Path.Combine(source, "second"), new byte[] { 9, 2 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var plan = Assert.IsType<ImportPlan>(await operation.PrepareAsync(
			fixture.Context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		Assert.Equal(2, plan.Mutations.Count);
		Assert.Equal(new[] { "first", "second" }, plan.Mutations.Select(x => x.Target.FileName));
		Assert.Equal(
			new[] { ImportPreviewStatus.Replace, ImportPreviewStatus.Replace },
			plan.Preview!.Select(x => x.Status));
		Assert.Equal(
			new[] { new byte[] { 9, 1 }, new byte[] { 9, 2 } },
			plan.Mutations.Cast<PlannedReplacement>().Select(x => File.ReadAllBytes(x.PreparedFile)));
	}

	[Fact]
	public async Task StandardHandler_ExecutesBatchReplacementAndCreatesBackup()
	{
		using var fixture = new WgsFixture();
		var firstOriginal = File.ReadAllBytes(fixture.FirstEntry.Path);
		var secondOriginal = File.ReadAllBytes(fixture.SecondEntry.Path);
		var source = fixture.CreateDirectory("batch-execute");
		File.WriteAllBytes(Path.Combine(source, "first"), new byte[] { 6, 1 });
		File.WriteAllBytes(Path.Combine(source, "second"), new byte[] { 6, 2 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();
		var plan = Assert.IsType<ImportPlan>(await operation.PrepareAsync(
			fixture.Context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		var result = new OperationExecutor(fixture.Repository, fixture.BackupRoot)
			.ExecuteImport(fixture.Context, plan);

		Assert.Equal(2, result.AffectedFiles);
		Assert.Equal(new byte[] { 6, 1 }, File.ReadAllBytes(fixture.FirstEntry.Path));
		Assert.Equal(new byte[] { 6, 2 }, File.ReadAllBytes(fixture.SecondEntry.Path));
		Assert.NotNull(result.BackupPath);
		Assert.True(Directory.Exists(result.BackupPath));
		Assert.Contains(Directory.GetFiles(result.BackupPath!, "*", SearchOption.AllDirectories),
			x => File.ReadAllBytes(x).SequenceEqual(firstOriginal));
		Assert.Contains(Directory.GetFiles(result.BackupPath!, "*", SearchOption.AllDirectories),
			x => File.ReadAllBytes(x).SequenceEqual(secondOriginal));
		Assert.Empty(Directory.GetFiles(fixture.UserRoot, "*.xgp-save-assistant-*", SearchOption.AllDirectories));
	}

	[Fact]
	public async Task StandardHandler_PreparesBatchReplacementFromZip()
	{
		using var fixture = new WgsFixture();
		var archivePath = fixture.WriteZip(
			"batch.zip",
			("first", new byte[] { 8, 1 }),
			("second", new byte[] { 8, 2 }));
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var plan = Assert.IsType<ImportPlan>(await operation.PrepareAsync(
			fixture.Context,
			BatchArguments(archivePath),
			workspace,
			CancellationToken.None));

		Assert.Equal(2, plan.Mutations.Count);
		Assert.All(plan.Mutations, x => Assert.True(File.Exists(Assert.IsType<PlannedReplacement>(x).PreparedFile)));
	}

	[Fact]
	public async Task StandardHandler_PreparesSingleFileReplacementByUniqueName()
	{
		using var fixture = new WgsFixture();
		var source = fixture.WriteFile("first", new byte[] { 4, 2 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var plan = Assert.IsType<ImportPlan>(await operation.PrepareAsync(
			fixture.Context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		Assert.Equal("first", Assert.Single(plan.Mutations).Target.FileName);
		Assert.Collection(
			plan.Preview!,
			x => { Assert.Equal("first", x.LogicalPath); Assert.Equal(ImportPreviewStatus.Replace, x.Status); },
			x => { Assert.Equal("second", x.LogicalPath); Assert.Equal(ImportPreviewStatus.Keep, x.Status); });
		Assert.Equal(new byte[] { 4, 2 }, File.ReadAllBytes(
			Assert.IsType<PlannedReplacement>(plan.Mutations[0]).PreparedFile));
	}

	[Fact]
	public async Task StandardHandler_RejectsSingleFileWithoutMatchingName()
	{
		using var fixture = new WgsFixture();
		var source = fixture.WriteFile("unknown.dat", new byte[] { 1 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => operation.PrepareAsync(
			fixture.Context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		Assert.Contains("does not match", error.Message);
	}

	[Fact]
	public async Task StandardHandler_RejectsAmbiguousSingleFileName()
	{
		using var fixture = new WgsFixture();
		var first = fixture.WriteFile("target-a.bin", new byte[] { 1 });
		var second = fixture.WriteFile("target-b.bin", new byte[] { 2 });
		var source = fixture.WriteFile("save.dat", new byte[] { 3 });
		var game = new GameInfo("Nested", "Nested.Package", "1cnf-folder", null);
		var context = new GameSaveContext(
			game,
			new UserContainerFolder("USER", fixture.UserRoot),
			game.Package,
			new[]
			{
				new ContainerMetaFile("folder-a", 1, new List<ContainerEntry> { new("save.dat", first) }),
				new ContainerMetaFile("folder-b", 2, new List<ContainerEntry> { new("save.dat", second) })
			});
		var operation = GameSaveHandlerRegistry.Resolve(game)
			.GetOperations(context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => operation.PrepareAsync(
			context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		Assert.Contains("ambiguous", error.Message);
	}

	[Fact]
	public async Task StandardHandler_ReplacesMatchingTargetAndKeepsUnmatchedTarget()
	{
		using var fixture = new WgsFixture();
		var source = fixture.CreateDirectory("batch-subset");
		File.WriteAllBytes(Path.Combine(source, "first"), new byte[] { 7 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var plan = Assert.IsType<ImportPlan>(await operation.PrepareAsync(
			fixture.Context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		Assert.Equal("first", Assert.Single(plan.Mutations).Target.FileName);
		Assert.Collection(
			plan.Preview!,
			x => { Assert.Equal("first", x.LogicalPath); Assert.Equal(ImportPreviewStatus.Replace, x.Status); },
			x => { Assert.Equal("second", x.LogicalPath); Assert.Equal(ImportPreviewStatus.Keep, x.Status); });
	}

	[Fact]
	public async Task StandardHandler_IgnoresSourceFilesWithoutTargets()
	{
		using var fixture = new WgsFixture();
		var source = fixture.CreateDirectory("batch-extra");
		File.WriteAllBytes(Path.Combine(source, "first"), new byte[] { 7 });
		File.WriteAllBytes(Path.Combine(source, "extra"), new byte[] { 9 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var plan = Assert.IsType<ImportPlan>(await operation.PrepareAsync(
			fixture.Context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		Assert.Single(plan.Mutations);
		var ignored = Assert.Single(plan.Preview!, x => x.Status == ImportPreviewStatus.Ignore);
		Assert.Equal("extra", ignored.LogicalPath);
		Assert.False(File.Exists(Path.Combine(workspace.RootPath, "batch", "000001.bin")));
	}

	[Fact]
	public async Task StandardHandler_RejectsSourceWithNoMatchingTargets()
	{
		using var fixture = new WgsFixture();
		var source = fixture.CreateDirectory("batch-no-match");
		File.WriteAllBytes(Path.Combine(source, "extra"), new byte[] { 9 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => operation.PrepareAsync(
			fixture.Context,
			BatchArguments(source),
			workspace,
			CancellationToken.None));

		Assert.Contains("No source files match", error.Message);
	}

	[Fact]
	public async Task StandardHandler_RejectsDuplicateZipPaths()
	{
		using var fixture = new WgsFixture();
		var archivePath = fixture.WriteZip(
			"duplicate.zip",
			("first", new byte[] { 1 }),
			("FIRST", new byte[] { 2 }),
			("second", new byte[] { 3 }));
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => operation.PrepareAsync(
			fixture.Context,
			BatchArguments(archivePath),
			workspace,
			CancellationToken.None));

		Assert.Contains("Duplicate batch source path", error.Message);
	}

	[Fact]
	public async Task StandardHandler_RejectsZipPathTraversal()
	{
		using var fixture = new WgsFixture();
		var archivePath = fixture.WriteZip(
			"traversal.zip",
			("../first", new byte[] { 1 }),
			("second", new byte[] { 2 }));
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => operation.PrepareAsync(
			fixture.Context,
			BatchArguments(archivePath),
			workspace,
			CancellationToken.None));

		Assert.Contains("Invalid batch source path", error.Message);
	}

	[Fact]
	public async Task StandardHandler_RejectsMalformedZip()
	{
		using var fixture = new WgsFixture();
		var archivePath = fixture.WriteFile("malformed.zip", new byte[] { 1, 2, 3 });
		var operation = GameSaveHandlerRegistry.Resolve(fixture.Context.Game)
			.GetOperations(fixture.Context)
			.Single(x => x.Definition.Id == "replace-entries");
		using var workspace = new TempWorkspace();

		await Assert.ThrowsAsync<InvalidDataException>(() => operation.PrepareAsync(
			fixture.Context,
			BatchArguments(archivePath),
			workspace,
			CancellationToken.None));
	}

	private static OperationArguments BatchArguments(string path) =>
		new(new Dictionary<string, object?> { ["batch-source"] = path });

	private static GameSaveContext CreateEmptyContext()
	{
		var game = new GameInfo("Test", "Test.Package", GameSaveHandlerIds.EntryName, null);
		var user = new UserContainerFolder("TEST", Path.GetTempPath());
		return new GameSaveContext(game, user, "Test.Package", Array.Empty<ContainerMetaFile>());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Verification_RequiresProofOfOriginalTargetsAndConfirmation(bool legacy)
	{
		using var fixture = new WgsFixture();
		var original = fixture.Context;
		var package = original.Game.Package;
		var historyPath = Path.Combine(fixture.UserRoot, "history.json");
		var store = new OperationHistoryStore(historyPath);
		var initial = SaveStructureAnalyzer.Inspect(original).Fingerprint;
		Assert.True(store.TryRecordReplacement(package, DateTimeOffset.UtcNow, 1, initial,
			original.Game.Handler, null, legacy ? null : original));
		store = new OperationHistoryStore(historyPath);
		var history = store.FindReplacement(package)!;
		var current = original with
		{
			Containers = original.Containers.Append(new ContainerMetaFile("extra", 2,
				new() { new("new-file", fixture.FirstEntry.Path) })).ToList()
		};
		var fingerprint = SaveStructureAnalyzer.Inspect(current).Fingerprint;
		VerificationResult Verify(GameSaveContext ctx, string? confirmed) =>
			store.VerifyReplacement(ctx, history, confirmed, fixture.BackupRoot);

		if (legacy)
		{
			Assert.Equal(VerificationResult.MissingBaseline, Verify(current, fingerprint));
			IoExtensions.CopyDirectory(fixture.UserRoot, Path.Combine(
				fixture.BackupRoot, "date", "game", original.UserContainer.UserTag, "operation"));
		}
		Assert.Equal(VerificationResult.NeedsConfirmation, Verify(current, null));
		Assert.Equal(VerificationResult.Stale, Verify(current, initial));
		var otherUser = current with { UserContainer = current.UserContainer with { UserTag = "OTHER" } };
		Assert.Equal(legacy ? VerificationResult.MissingBaseline : VerificationResult.Incompatible,
			Verify(otherUser, SaveStructureAnalyzer.Inspect(otherUser).Fingerprint));
		Assert.Equal(VerificationResult.InvalidMapping, Verify(current with { StorePackage = "Other" }, fingerprint));
		var missing = current with { Containers = current.Containers.Skip(1).ToList() };
		Assert.Equal(VerificationResult.Incompatible, Verify(missing, SaveStructureAnalyzer.Inspect(missing).Fingerprint));
		Assert.Equal(VerificationResult.Incompatible, Verify(current with
		{
			Game = current.Game with { HandlerArgs = new HandlerArgs(".sav", null) }
		}, fingerprint));
		var collision = current with { Containers = original.Containers.Append(
			new ContainerMetaFile("extra", 2, new() { fixture.FirstEntry })).ToList() };
		Assert.Equal(VerificationResult.Incompatible, Verify(collision, SaveStructureAnalyzer.Inspect(collision).Fingerprint));
		Assert.Null(store.FindReplacement(package)!.VerifiedAtUtc);
		Assert.Null(new OperationHistoryStore(historyPath).FindReplacement(package)!.VerifiedAtUtc);
		Assert.Equal(VerificationResult.Saved, Verify(current, fingerprint));
		var saved = new OperationHistoryStore(historyPath).FindReplacement(package)!;
		Assert.True(saved.IsVerifiedFor(fingerprint));
		Assert.Equal(3, saved.Targets!.Length);
		Assert.Equal(1, saved.AffectedFiles);
		Assert.Equal(VerificationResult.Stale, Verify(current, fingerprint));
	}

	[Fact]
	public void Verification_FailedWriteDoesNotMarkInMemoryHistory()
	{
		using var fixture = new WgsFixture();
		var path = Path.Combine(fixture.UserRoot, "history.json");
		var store = new OperationHistoryStore(path);
		var context = fixture.Context;
		var fingerprint = SaveStructureAnalyzer.Inspect(context).Fingerprint;
		Assert.True(store.TryRecordReplacement(context.Game.Package, DateTimeOffset.UtcNow, 1, fingerprint));
		var history = store.FindReplacement(context.Game.Package)!;
		if (OperatingSystem.IsWindows())
		{
			using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			Assert.Equal(VerificationResult.WriteFailed,
				store.VerifyReplacement(context, history, fingerprint, fixture.BackupRoot));
			Assert.Null(store.FindReplacement(context.Game.Package)!.VerifiedAtUtc);
		}
		Assert.Equal(VerificationResult.Saved, store.VerifyReplacement(context, history, fingerprint, fixture.BackupRoot));
	}

	private sealed class WgsFixture : IDisposable
	{
		private readonly string _root;
		public string UserRoot { get; }
		public string BackupRoot { get; }
		public XboxContainerRepository Repository { get; } = new();
		public GameSaveContext Context { get; }
		public ContainerEntry FirstEntry { get; }
		public ContainerEntry SecondEntry { get; }

		public WgsFixture()
		{
			_root = Path.Combine(Path.GetTempPath(), "XgpSaveAssistant.Tests", Guid.NewGuid().ToString("N"));
			UserRoot = Directory.CreateDirectory(Path.Combine(_root, "wgs-user")).FullName;
			BackupRoot = Path.Combine(_root, "backups");
			var containerId = Guid.NewGuid();
			var firstId = Guid.NewGuid();
			var secondId = Guid.NewGuid();
			WriteIndex(containerId);
			var containerDirectory = Directory.CreateDirectory(
				Path.Combine(UserRoot, containerId.ToString("N").ToUpperInvariant())).FullName;
			WriteContainer(containerDirectory, firstId, secondId);
			File.WriteAllBytes(Path.Combine(containerDirectory, firstId.ToString("N").ToUpperInvariant()), new byte[] { 1, 2, 3 });
			File.WriteAllBytes(Path.Combine(containerDirectory, secondId.ToString("N").ToUpperInvariant()), new byte[] { 4, 5, 6 });

			var game = new GameInfo("Test", "Test.Package", GameSaveHandlerIds.EntryName, null);
			var user = new UserContainerFolder("TESTUSER", UserRoot);
			Context = Repository.CreateGameSaveContext(game, user);
			var container = Assert.Single(Context.Containers);
			FirstEntry = container.Files.Single(x => x.Name == "first");
			SecondEntry = container.Files.Single(x => x.Name == "second");
		}

		public string WriteFile(string name, byte[] data)
		{
			var path = Path.Combine(_root, name);
			File.WriteAllBytes(path, data);
			return path;
		}

		public string CreateDirectory(string name) =>
			Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

		public string WriteZip(string name, params (string Path, byte[] Data)[] entries)
		{
			var path = Path.Combine(_root, name);
			using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
			foreach (var item in entries)
			{
				var entry = archive.CreateEntry(item.Path);
				using var stream = entry.Open();
				stream.Write(item.Data);
			}
			return path;
		}

		private void WriteIndex(Guid containerId)
		{
			using var stream = File.Create(Path.Combine(UserRoot, "containers.index"));
			using var writer = new BinaryWriter(stream, Encoding.Unicode);
			writer.Write(14);
			writer.Write(1);
			writer.WriteUtf16(string.Empty);
			writer.WriteUtf16("Test.Package!Game");
			writer.Write(new byte[8]);
			writer.Write(new byte[4]);
			writer.WriteUtf16(string.Empty);
			writer.Write(new byte[8]);
			writer.WriteUtf16("TEST-SLOT");
			writer.WriteUtf16("TEST-SLOT");
			writer.WriteUtf16("\"0x0\"");
			writer.Write((byte)1);
			writer.Write(1);
			writer.Write(containerId.ToByteArray());
			writer.Write(new byte[24]);
		}

		private static void WriteContainer(string directory, Guid firstId, Guid secondId)
		{
			using var stream = File.Create(Path.Combine(directory, "container.1"));
			using var writer = new BinaryWriter(stream, Encoding.Unicode);
			writer.Write(new byte[4]);
			writer.Write(2);
			WriteContainerEntry(writer, "first", firstId);
			WriteContainerEntry(writer, "second", secondId);
		}

		private static void WriteContainerEntry(BinaryWriter writer, string name, Guid id)
		{
			var nameBytes = new byte[64 * 2];
			Encoding.Unicode.GetBytes(name).CopyTo(nameBytes, 0);
			writer.Write(nameBytes);
			writer.Write(id.ToByteArray());
			writer.Write(id.ToByteArray());
		}

		public void Dispose()
		{
			if (Directory.Exists(_root)) Directory.Delete(_root, true);
		}
	}
}
