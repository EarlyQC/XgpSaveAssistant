using System.Security.Cryptography;
using System.Text;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.SaveHandlers;

public enum SaveStructureState
{
	Detected,
	Ambiguous,
	Invalid
}

public enum DetectionConfidence
{
	None,
	Medium,
	High
}

public sealed record SaveStructureAssessment(
	string Fingerprint,
	SaveStructureState State,
	string? DetectedHandler,
	HandlerArgs? DetectedHandlerArgs,
	DetectionConfidence Confidence,
	bool AllowsCandidateReplacement,
	string DetectionReason,
	string? RejectionReason = null)
{
	public bool IsDetected => State == SaveStructureState.Detected &&
		!string.IsNullOrWhiteSpace(DetectedHandler);

	public GameInfo ApplyDetectedConfiguration(GameInfo game)
	{
		if (!IsDetected)
			throw new InvalidOperationException("The save structure has no concrete handler.");
		return game with
		{
			Handler = DetectedHandler!,
			HandlerArgs = DetectedHandlerArgs,
			Category = GameCategories.Standard
		};
	}
}

public static class SaveStructureAnalyzer
{
	public static SaveStructureAssessment Inspect(GameSaveContext context)
	{
		ArgumentNullException.ThrowIfNull(context);
		if (!context.Source.Equals("wgs", StringComparison.OrdinalIgnoreCase))
			return Rejected(context, SaveStructureState.Ambiguous, "当前来源不是 WGS 存档。");
		if (context.Containers.Count == 0)
			return Rejected(context, SaveStructureState.Invalid, "存档没有可读取的容器。");
		if (context.Containers.Any(container => container.Files.Count == 0))
			return Rejected(context, SaveStructureState.Invalid, "存档容器为空或缺少实际文件。");
		if (context.Containers.Any(container => string.IsNullOrWhiteSpace(container.Name)))
			return Rejected(context, SaveStructureState.Invalid, "存档包含无名称容器。");
		if (context.Containers.GroupBy(container => container.Name, StringComparer.OrdinalIgnoreCase)
			.Any(group => group.Count() > 1))
			return Rejected(context, SaveStructureState.Ambiguous, "多个存档容器使用了相同名称。");
		if (context.Containers.SelectMany(container => container.Files)
			.Any(entry => string.IsNullOrWhiteSpace(entry.Name) || !File.Exists(entry.Path)))
			return Rejected(context, SaveStructureState.Invalid, "存档索引引用了无名称或缺失的文件。");
		if (context.Containers.SelectMany(container => container.Files.Select(file =>
				$"{container.Name}\n{file.Name}"))
			.GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
			.Any(group => group.Count() > 1))
			return Rejected(context, SaveStructureState.Invalid, "存档索引包含重复目标。");
		if (context.Game is not UnregisteredGameInfo)
		{
			var configuredFingerprint = CreateFingerprint(context, context.Game.Handler, context.Game.HandlerArgs);
			return new SaveStructureAssessment(
				configuredFingerprint,
				SaveStructureState.Detected,
				context.Game.Handler,
				context.Game.HandlerArgs,
				DetectionConfidence.High,
				AllowsCandidateReplacement: false,
				"使用已配置的具体存档处理器。");
		}
		if (!string.Equals(context.Game.Handler, GameSaveHandlerIds.Auto, StringComparison.OrdinalIgnoreCase))
		{
			try
			{
				var selectedEntries = MapStandardEntries(context, context.Game.Handler).ToList();
				var selectedRejection = ValidateMappings(selectedEntries);
				if (selectedRejection != null)
					return Rejected(
						context,
						SaveStructureState.Ambiguous,
						selectedRejection,
						context.Game.Handler,
						context.Game.HandlerArgs);
				return new SaveStructureAssessment(
					CreateFingerprint(context, context.Game.Handler, context.Game.HandlerArgs),
					SaveStructureState.Detected,
					context.Game.Handler,
					context.Game.HandlerArgs,
					DetectionConfidence.High,
					AllowsCandidateReplacement: true,
					"使用本次来源辅助识别出的临时候选处理器。");
			}
			catch (InvalidOperationException ex)
			{
				return Rejected(context, SaveStructureState.Ambiguous, ex.Message);
			}
		}

		string handler;
		DetectionConfidence confidence;
		string reason;
		if (context.Containers.All(container => container.Files.Count == 1))
		{
			handler = GameSaveHandlerIds.OneFilePerContainer;
			confidence = DetectionConfidence.High;
			reason = "每个容器恰好包含一个实际文件。";
		}
		else if (context.Containers.Count == 1)
		{
			handler = GameSaveHandlerIds.FirstContainer;
			confidence = DetectionConfidence.High;
			reason = "唯一容器包含多个实际文件。";
		}
		else
		{
			handler = GameSaveHandlerIds.ContainerFolders;
			confidence = DetectionConfidence.Medium;
			reason = "多个容器包含多个文件，使用容器名保持目录边界。";
		}

		var args = InferHandlerArgs(context, handler);
		var detectedContext = context with
		{
			Game = context.Game with { Handler = handler, HandlerArgs = args }
		};
		var entries = MapStandardEntries(detectedContext, handler).ToList();
		var rejection = ValidateMappings(entries);
		if (rejection != null)
			return Rejected(context, SaveStructureState.Ambiguous, rejection, handler, args);

		var fingerprint = CreateFingerprint(context, handler, args);
		return new SaveStructureAssessment(
			fingerprint,
			SaveStructureState.Detected,
			handler,
			args,
			confidence,
			AllowsCandidateReplacement: true,
			reason + DescribeInferredSuffix(args));
	}

	private static HandlerArgs? InferHandlerArgs(GameSaveContext context, string handler)
	{
		if (!handler.Equals(GameSaveHandlerIds.OneFilePerContainer, StringComparison.OrdinalIgnoreCase))
			return null;
		if (context.Containers.Any(container => Path.HasExtension(container.Name)))
			return null;

		var files = context.Containers.SelectMany(container => container.Files).ToList();
		var hasGvas = files.Any(file => StartsWithAscii(file.Path, "GVAS"));
		return hasGvas
			? new HandlerArgs(".sav", null)
			: null;
	}

	private static string DescribeInferredSuffix(HandlerArgs? args) =>
		string.IsNullOrWhiteSpace(args?.Suffix)
			? string.Empty
			: $" 根据内容签名推断扩展名为 '{args.Suffix}'。";

	private static bool StartsWithAscii(string path, string signature)
	{
		var expected = Encoding.ASCII.GetBytes(signature);
		using var stream = File.OpenRead(path);
		if (stream.Length < expected.Length) return false;
		Span<byte> actual = stackalloc byte[expected.Length];
		return stream.Read(actual) == expected.Length && actual.SequenceEqual(expected);
	}

	private static IEnumerable<MappedSaveEntry> MapStandardEntries(GameSaveContext context, string handler) =>
		handler switch
		{
			GameSaveHandlerIds.EntryName => StandardGameMappings.EntryNames(context),
			GameSaveHandlerIds.OneFilePerContainer => StandardGameMappings.OneFilePerContainer(context),
			GameSaveHandlerIds.FirstContainer => StandardGameMappings.FirstContainer(context),
			GameSaveHandlerIds.ContainerFolders => StandardGameMappings.ContainerFolders(context),
			_ => throw new InvalidOperationException($"Unsupported inferred handler '{handler}'.")
		};

	private static string? ValidateMappings(IReadOnlyList<MappedSaveEntry> entries)
	{
		if (entries.Count == 0) return "没有可建立映射的存档文件。";
		if (entries.Any(entry => !IsSafeRelativePath(entry.OutputName)))
			return "存档包含无法安全映射的文件路径。";
		if (entries.GroupBy(entry => entry.OutputName, StringComparer.OrdinalIgnoreCase)
			.Any(group => group.Count() > 1))
			return "自动识别结果包含重复输出路径。";
		return null;
	}

	private static SaveStructureAssessment Rejected(
		GameSaveContext context,
		SaveStructureState state,
		string reason,
		string? handler = null,
		HandlerArgs? args = null) =>
		new(
			CreateFingerprint(context, handler ?? "unknown", args),
			state,
			handler,
			args,
			DetectionConfidence.None,
			AllowsCandidateReplacement: false,
			reason,
			reason);

	internal static WgsEntryKey[] Targets(GameSaveContext context) =>
		context.Containers.SelectMany(c => c.Files.Select(f => new WgsEntryKey(c.Name, f.Name))).ToArray();

	internal static bool HasCompleteMapping(GameSaveContext context)
	{
		if (context.Game.Handler is not (GameSaveHandlerIds.EntryName or GameSaveHandlerIds.OneFilePerContainer
			or GameSaveHandlerIds.FirstContainer or GameSaveHandlerIds.ContainerFolders)) return false;
		var entries = MapStandardEntries(context, context.Game.Handler).ToList();
		return entries.Count == context.Containers.Sum(c => c.Files.Count) && ValidateMappings(entries) == null;
	}

	internal static string CreateFingerprint(GameSaveContext context, string handler, HandlerArgs? args,
		WgsEntryKey[]? targets = null)
	{
		var values = new List<string>
		{
			context.Source.ToLowerInvariant(),
			handler.ToLowerInvariant(),
			args?.Suffix?.ToLowerInvariant() ?? string.Empty,
			args?.IconFormat?.ToLowerInvariant() ?? string.Empty,
			context.UserContainer.UserTag.ToLowerInvariant()
		};
		if (context.PgsSnapshot != null)
		{
			values.AddRange(context.PgsSnapshot.Files
				.Select(file => $"pgs:{file.RelativePath}")
				.OrderBy(value => value, StringComparer.OrdinalIgnoreCase));
		}
		else
		{
			values.AddRange((targets ?? Targets(context))
				.Select(target => $"wgs:{target.ContainerName}/{target.FileName}")
				.OrderBy(value => value, StringComparer.OrdinalIgnoreCase));
		}

		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', values))));
	}

	private static bool IsSafeRelativePath(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)) return false;
		var parts = path.Replace('\\', '/').Split('/');
		return parts.Length > 0 && parts.All(part =>
			!string.IsNullOrWhiteSpace(part) && part is not "." and not "..");
	}
}
