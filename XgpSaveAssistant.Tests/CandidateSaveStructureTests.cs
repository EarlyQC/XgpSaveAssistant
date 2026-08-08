using System.Text;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public sealed class CandidateSaveStructureTests
{
	[Fact]
	public void OneFilePerContainer_IsDetectedAndEnablesGuardedReplacement()
	{
		using var fixture = new StructureFixture();
		var context = fixture.CreateContext(("save1", "Data"), ("shared", "Data"));

		var assessment = SaveStructureAnalyzer.Inspect(context);
		var operationIds = GameSaveHandlerRegistry.Resolve(context.Game)
			.GetOperations(context)
			.Select(operation => operation.Definition.Id)
			.ToArray();

		Assert.True(assessment.IsDetected);
		Assert.Equal(GameSaveHandlerIds.OneFilePerContainer, assessment.DetectedHandler);
		Assert.True(assessment.AllowsCandidateReplacement);
		Assert.Equal(new[] { "extract", "replace-entries" }, operationIds);
	}

	[Fact]
	public void SingleContainerWithMultipleFiles_IsDetectedAsFirstContainer()
	{
		using var fixture = new StructureFixture();
		var context = fixture.CreateContext(("slot", "first.dat"), ("slot", "second.dat"));

		var assessment = SaveStructureAnalyzer.Inspect(context);

		Assert.Equal(GameSaveHandlerIds.FirstContainer, assessment.DetectedHandler);
		Assert.Equal(DetectionConfidence.High, assessment.Confidence);
	}

	[Fact]
	public void MultipleContainersWithMultipleFiles_PreserveContainerFolders()
	{
		using var fixture = new StructureFixture();
		var context = fixture.CreateContext(
			("slot-a", "first.dat"), ("slot-a", "second.dat"),
			("slot-b", "first.dat"), ("slot-b", "second.dat"));

		var assessment = SaveStructureAnalyzer.Inspect(context);

		Assert.Equal(GameSaveHandlerIds.ContainerFolders, assessment.DetectedHandler);
		Assert.Equal(DetectionConfidence.Medium, assessment.Confidence);
	}

	[Fact]
	public async Task DuplicateContainerNames_AreAmbiguousAndExposeOnlyRawBackup()
	{
		using var fixture = new StructureFixture();
		var context = fixture.CreateDuplicateContainerContext();

		var assessment = SaveStructureAnalyzer.Inspect(context);

		Assert.Equal(SaveStructureState.Ambiguous, assessment.State);
		Assert.False(assessment.AllowsCandidateReplacement);
		var operation = Assert.Single(GameSaveHandlerRegistry.Resolve(context.Game).GetOperations(context));
		Assert.Equal("backup-wgs", operation.Definition.Id);
		using var workspace = new TempWorkspace();
		var plan = Assert.IsType<ExportPlan>(await operation.PrepareAsync(
			context,
			new OperationArguments(new Dictionary<string, object?>()),
			workspace,
			CancellationToken.None));
		Assert.Equal(2, plan.Files.Count);
		Assert.Contains("original WGS backup", Assert.Single(plan.Warnings!));
	}

	[Fact]
	public async Task UnrealSignatures_InferSavSuffixAndBindItToCandidateExport()
	{
		using var fixture = new StructureFixture();
		var context = fixture.CreateContextWithData(
			("GameSave0000", "Data", Encoding.UTF8.GetBytes("12345678{\"slotName\":\"GameSave0000\"}")),
			("OptionSettings", "Data", Encoding.ASCII.GetBytes("GVAS++UE4+Release-4.27")));
		var assessment = SaveStructureAnalyzer.Inspect(context);
		var operation = GameSaveHandlerRegistry.Resolve(context.Game)
			.GetOperations(context)
			.Single(item => item.Definition.Id == "extract");
		using var workspace = new TempWorkspace();

		var plan = Assert.IsType<ExportPlan>(await operation.PrepareAsync(
			context,
			new OperationArguments(new Dictionary<string, object?>()),
			workspace,
			CancellationToken.None));

		Assert.Equal(".sav", assessment.DetectedHandlerArgs?.Suffix);
		Assert.Equal(
			new[] { "GameSave0000.sav", "OptionSettings.sav" },
			plan.Files.Select(file => file.OutputName));
	}

	[Fact]
	public void FingerprintChangesWhenMappedStructureChanges()
	{
		using var fixture = new StructureFixture();
		var first = fixture.CreateContext(("slot", "save.dat"));
		var second = fixture.CreateContext(("slot", "save2.dat"));

		Assert.NotEqual(
			SaveStructureAnalyzer.Inspect(first).Fingerprint,
			SaveStructureAnalyzer.Inspect(second).Fingerprint);
	}

	[Fact]
	public void FingerprintIsBoundToSelectedSaveAccount()
	{
		using var fixture = new StructureFixture();
		var first = fixture.CreateContext(("slot", "save.dat"));
		var second = first with
		{
			UserContainer = first.UserContainer with { UserTag = "OTHER-USER" }
		};

		Assert.NotEqual(
			SaveStructureAnalyzer.Inspect(first).Fingerprint,
			SaveStructureAnalyzer.Inspect(second).Fingerprint);
	}

	[Fact]
	public void ConfiguredCustomHandler_IsNotReclassifiedFromItsPhysicalShape()
	{
		using var fixture = new StructureFixture();
		var context = fixture.CreateContext(("slot", "Data")) with
		{
			Game = new GameInfo("Custom", "Custom.Package", "control", null)
		};

		var assessment = SaveStructureAnalyzer.Inspect(context);

		Assert.Equal("control", assessment.DetectedHandler);
		Assert.Equal("使用已配置的具体存档处理器。", assessment.DetectionReason);
	}

	private sealed class StructureFixture : IDisposable
	{
		private readonly string _root = Directory.CreateDirectory(Path.Combine(
			Path.GetTempPath(), "XgpSaveAssistant.Tests", Guid.NewGuid().ToString("N"))).FullName;

		public GameSaveContext CreateContext(params (string Container, string File)[] entries) =>
			CreateContextWithData(entries.Select(entry =>
				(entry.Container, entry.File, new byte[] { 1, 2, 3 })).ToArray());

		public GameSaveContext CreateContextWithData(
			params (string Container, string File, byte[] Data)[] entries)
		{
			var containers = entries
				.GroupBy(entry => entry.Container, StringComparer.Ordinal)
				.Select((group, index) => new ContainerMetaFile(
					group.Key,
					index,
					group.Select(entry => new ContainerEntry(
						entry.File,
						WritePayload(entry.Data))).ToList()))
				.ToList();
			return CreateContext(containers);
		}

		public GameSaveContext CreateDuplicateContainerContext() => CreateContext(new List<ContainerMetaFile>
		{
			new("slot", 1, new List<ContainerEntry> { new("a", WritePayload(new byte[] { 1 })) }),
			new("slot", 2, new List<ContainerEntry> { new("b", WritePayload(new byte[] { 2 })) })
		});

		private GameSaveContext CreateContext(List<ContainerMetaFile> containers)
		{
			var game = new UnregisteredGameInfo("Candidate", "Candidate.Package");
			return new GameSaveContext(
				game,
				new UserContainerFolder("USER", _root),
				game.Package,
				containers);
		}

		private string WritePayload(byte[] data)
		{
			var path = Path.Combine(_root, Guid.NewGuid().ToString("N"));
			File.WriteAllBytes(path, data);
			return path;
		}

		public void Dispose()
		{
			if (Directory.Exists(_root)) Directory.Delete(_root, true);
		}
	}
}
