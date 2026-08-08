using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Cli;

namespace XgpSaveAssistant.Cli.Operations;

public sealed class ConsoleOperationPresenter
{
	private readonly ConsoleHelper _helper;

	public ConsoleOperationPresenter(ConsoleHelper helper)
	{
		_helper = helper;
	}

	public bool PresentAndConfirm(OperationPlan plan)
	{
		Console.WriteLine();
		switch (plan)
		{
			case ExportPlan export:
				foreach (var warning in export.Warnings ?? Array.Empty<string>()) _helper.WriteWarning(UiText.T(warning));
				Console.WriteLine(UiText.F("Files to export: {0}", export.Files.Count));
				foreach (var file in export.Files)
				{
					var size = File.Exists(file.PreparedFile)
						? IoExtensions.GetReadableFileSize(new FileInfo(file.PreparedFile).Length)
						: "missing";
					Console.WriteLine($"  - {file.OutputName} ({size})");
				}
				if (export.Warnings == null || export.Warnings.Count == 0) return true;
				Console.WriteLine();
				var exportChoice = _helper.SelectOption(
					new[] { UiText.T("Continue"), UiText.T("Cancel") },
					UiText.T("Create this archive?"),
					x => x,
					disableGoBack: true);
				return exportChoice.Key == 0;

			case ImportPlan import:
				foreach (var warning in import.Warnings) _helper.WriteWarning(UiText.T(warning));
				Console.WriteLine(UiText.F("WGS changes: {0}", import.Mutations.Count));
				if (import.Preview != null)
				{
					var replace = import.Preview.Count(x => x.Status == ImportPreviewStatus.Replace);
					var keep = import.Preview.Count(x => x.Status == ImportPreviewStatus.Keep);
					var ignore = import.Preview.Count(x => x.Status == ImportPreviewStatus.Ignore);
					Console.WriteLine(UiText.F("Batch preview: replace {0} / keep {1} / ignore {2}", replace, keep, ignore));
					foreach (var entry in import.Preview)
						Console.WriteLine($"  - {UiText.T(entry.Status.ToString())} {entry.LogicalPath}");
				}
				else
				{
					foreach (var mutation in import.Mutations)
					{
						var action = mutation is PlannedDeletion ? UiText.T("Delete") : UiText.T("Replace");
						Console.WriteLine($"  - {action} {mutation.Target.ContainerName}/{mutation.Target.FileName}");
					}
				}
				Console.WriteLine();
				var choice = _helper.SelectOption(
					new[] { UiText.T("Continue"), UiText.T("Cancel") },
					UiText.T("Apply these changes?"),
					x => x,
					disableGoBack: true);
				return choice.Key == 0;

			default:
				throw new NotSupportedException($"Unsupported operation plan: {plan.GetType().Name}");
		}
	}
}
