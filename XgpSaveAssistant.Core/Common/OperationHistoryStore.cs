using System.Text.Json;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.Common;

public sealed record ReplacementHistory(
	DateTimeOffset CompletedAtUtc,
	int AffectedFiles,
	string? StructureFingerprint = null,
	DateTimeOffset? VerifiedAtUtc = null,
	string? Handler = null,
	HandlerArgs? HandlerArgs = null)
{
	public bool IsVerifiedFor(string? structureFingerprint) =>
		VerifiedAtUtc.HasValue &&
		!string.IsNullOrWhiteSpace(StructureFingerprint) &&
		string.Equals(StructureFingerprint, structureFingerprint, StringComparison.OrdinalIgnoreCase);
}

public sealed class OperationHistoryStore
{
	private readonly string _path;
	private readonly Dictionary<string, ReplacementHistory> _replacements;
	private readonly object _gate = new();

	public OperationHistoryStore(string path)
	{
		_path = Path.GetFullPath(path);
		_replacements = Load(_path);
	}

	public static string DefaultPath => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		"XgpSaveAssistant",
		"operation-history.json");

	public ReplacementHistory? FindReplacement(string package)
	{
		lock (_gate)
			return _replacements.TryGetValue(NormalizePackage(package), out var history)
				? history
				: null;
	}

	public bool TryRecordReplacement(
		string package,
		DateTimeOffset completedAtUtc,
		int affectedFiles,
		string? structureFingerprint = null,
		string? handler = null,
		HandlerArgs? handlerArgs = null)
	{
		lock (_gate)
		{
			_replacements[NormalizePackage(package)] = new ReplacementHistory(
				completedAtUtc.ToUniversalTime(),
				affectedFiles,
				structureFingerprint,
				Handler: handler,
				HandlerArgs: handlerArgs);
			return TrySave();
		}
	}

	public bool TryMarkReplacementVerified(
		string package,
		string structureFingerprint,
		DateTimeOffset verifiedAtUtc)
	{
		if (string.IsNullOrWhiteSpace(structureFingerprint)) return false;
		lock (_gate)
		{
			var key = NormalizePackage(package);
			if (!_replacements.TryGetValue(key, out var history)) return false;
			if (!string.Equals(
				history.StructureFingerprint,
				structureFingerprint,
				StringComparison.OrdinalIgnoreCase)) return false;
			_replacements[key] = history with
			{
				StructureFingerprint = structureFingerprint,
				VerifiedAtUtc = verifiedAtUtc.ToUniversalTime()
			};
			return TrySave();
		}
	}

	private bool TrySave()
	{
		string? temporaryPath = null;
		try
		{
			var directory = Path.GetDirectoryName(_path)
				?? throw new InvalidOperationException("Operation history path has no parent directory.");
			Directory.CreateDirectory(directory);
			temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
			File.WriteAllText(temporaryPath, JsonSerializer.Serialize(
				_replacements,
				new JsonSerializerOptions { WriteIndented = true }));
			File.Move(temporaryPath, _path, true);
			return true;
		}
		catch
		{
			if (temporaryPath != null)
			{
				try { File.Delete(temporaryPath); } catch { }
			}
			return false;
		}
	}

	private static Dictionary<string, ReplacementHistory> Load(string path)
	{
		try
		{
			if (!File.Exists(path))
				return new Dictionary<string, ReplacementHistory>(StringComparer.OrdinalIgnoreCase);
			var values = JsonSerializer.Deserialize<Dictionary<string, ReplacementHistory>>(
				File.ReadAllText(path));
			return values == null
				? new Dictionary<string, ReplacementHistory>(StringComparer.OrdinalIgnoreCase)
				: new Dictionary<string, ReplacementHistory>(values, StringComparer.OrdinalIgnoreCase);
		}
		catch
		{
			return new Dictionary<string, ReplacementHistory>(StringComparer.OrdinalIgnoreCase);
		}
	}

	private static string NormalizePackage(string package) =>
		(package ?? string.Empty).Split('!', 2)[0].Trim();
}
