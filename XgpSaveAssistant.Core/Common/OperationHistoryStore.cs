using System.Text.Json;
using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Core.Common;

public sealed record ReplacementHistory(
	DateTimeOffset CompletedAtUtc,
	int AffectedFiles,
	string? StructureFingerprint = null,
	DateTimeOffset? VerifiedAtUtc = null,
	string? Handler = null,
	HandlerArgs? HandlerArgs = null,
	WgsEntryKey[]? Targets = null,
	string? Account = null)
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

	private static string AccountKey(string package, string? account) =>
		NormalizePackage(package) + (string.IsNullOrWhiteSpace(account) ? "" : "|" + account);

	public ReplacementHistory? FindReplacement(string package, string? account = null)
	{
		lock (_gate)
		{
			if (account == null)
				return _replacements.Where(p => p.Key.Split('|')[0].Equals(NormalizePackage(package),
					StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Value.CompletedAtUtc)
					.Select(p => p.Value).FirstOrDefault();
			return _replacements.GetValueOrDefault(AccountKey(package, account)) ??
				_replacements.GetValueOrDefault(NormalizePackage(package));
		}
	}

	public bool TryRecordReplacement(
		string package,
		DateTimeOffset completedAtUtc,
		int affectedFiles,
		string? structureFingerprint = null,
		string? handler = null,
		HandlerArgs? handlerArgs = null,
		GameSaveContext? context = null)
	{
		lock (_gate)
		{
			var account = context?.UserContainer.UserTag;
			var existing = Load(_path);
			if (existing.Count == 0 && File.Exists(_path) && _replacements.Count > 0) return false;
			return TrySave(AccountKey(package, account), new ReplacementHistory(
				completedAtUtc.ToUniversalTime(),
				affectedFiles,
				structureFingerprint,
				Handler: handler,
				HandlerArgs: handlerArgs,
				Targets: context?.Source == "wgs" ? SaveStructureAnalyzer.Targets(context) : null,
				Account: account), existing);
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
			return TrySave(key, history with
			{
				StructureFingerprint = structureFingerprint,
				VerifiedAtUtc = verifiedAtUtc.ToUniversalTime()
			});
		}
	}

	public VerificationResult VerifyReplacement(GameSaveContext context, ReplacementHistory? expected,
		string? confirmedFingerprint, string backupRoot)
	{
		lock (_gate)
		{
			var key = AccountKey(context.Game.Package, expected?.Account);
			var latest = Load(_path);
			if (expected == null || !latest.TryGetValue(key, out var history))
				return VerificationResult.MissingHistory;
			if (history.CompletedAtUtc != expected.CompletedAtUtc ||
				history.VerifiedAtUtc != expected.VerifiedAtUtc ||
				history.StructureFingerprint != expected.StructureFingerprint)
				return VerificationResult.Stale;
			var check = ReplacementVerification.Check(context, history, backupRoot, out var fingerprint);
			if (check is not (VerificationResult.Ready or VerificationResult.NeedsConfirmation)) return check;
			if (confirmedFingerprint == null) return check;
			if (confirmedFingerprint != fingerprint) return VerificationResult.Stale;
			var saved = TrySave(key, history with
			{
				StructureFingerprint = fingerprint,
				VerifiedAtUtc = DateTimeOffset.UtcNow,
				Targets = SaveStructureAnalyzer.Targets(context)
			}, latest);
			return saved ? VerificationResult.Saved : VerificationResult.WriteFailed;
		}
	}

	private bool TrySave(string key, ReplacementHistory updated,
		Dictionary<string, ReplacementHistory>? latest = null)
	{
		string? temporaryPath = null;
		try
		{
			var directory = Path.GetDirectoryName(_path)
				?? throw new InvalidOperationException("Operation history path has no parent directory.");
			Directory.CreateDirectory(directory);
			temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
			var next = new Dictionary<string, ReplacementHistory>(latest ?? _replacements, _replacements.Comparer)
			{
				[key] = updated
			};
			File.WriteAllText(temporaryPath, JsonSerializer.Serialize(
				next,
				new JsonSerializerOptions { WriteIndented = true }));
			File.Move(temporaryPath, _path, true);
			_replacements.Clear();
			foreach (var pair in next) _replacements.Add(pair.Key, pair.Value);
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
