using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.Extensions;
using XgpSaveAssistant.Core.Common;

namespace XgpSaveAssistant.Core.SaveSources;

public sealed class WgsGameSaveSource : IGameSaveSource
{
	private readonly XboxContainerRepository _repository;

	public WgsGameSaveSource(XboxContainerRepository? repository = null)
	{
		_repository = repository ?? new XboxContainerRepository();
	}

	public string Id => "wgs";

	public IEnumerable<string> EnumeratePackageNames()
	{
		foreach (var inspection in InspectPackages())
			if (inspection.State == LocalSaveState.Available)
				yield return inspection.Package;
	}

	public IReadOnlyList<LocalSaveInspection> InspectPackages()
	{
		var root = new DirectoryInfo(_repository.PackagesRoot);
		if (!root.Exists) return Array.Empty<LocalSaveInspection>();
		var results = new Dictionary<string, LocalSaveInspection>(StringComparer.OrdinalIgnoreCase);
		foreach (var wgsDir in root.GetDirectories("wgs", SearchOption.AllDirectories))
		{
			var packageName = wgsDir.Parent?.Parent?.Name;
			if (string.IsNullOrWhiteSpace(packageName)) continue;
			results[packageName] = InspectPackage(packageName, wgsDir.FullName);
		}
		return results.Values.ToList();
	}

	private LocalSaveInspection InspectPackage(string packageName, string wgsPath)
	{
		var potentialAccounts = Directory.GetDirectories(wgsPath)
			.Where(path => !Path.GetFileName(path).Equals("t", StringComparison.OrdinalIgnoreCase))
			.Where(path => !Path.GetFileName(path).Contains("backup", StringComparison.OrdinalIgnoreCase))
			.ToList();
		if (potentialAccounts.Count == 0)
			return new LocalSaveInspection(packageName, LocalSaveState.Missing);

		foreach (var location in _repository.FindUserContainersAtPath(wgsPath))
		{
			try
			{
				var parsed = _repository.ReadUserContainers(location.Dir);
				if (GameList.PackageEquals(packageName, parsed.StorePkg) &&
					parsed.Containers.SelectMany(container => container.Files).Any(f => File.Exists(f.Path)))
					return new LocalSaveInspection(packageName, LocalSaveState.Available);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
			{
				// A broken account must not mask a valid sibling.
			}
		}

		return new LocalSaveInspection(packageName, LocalSaveState.Invalid);
	}

	public IReadOnlyList<UserContainerFolder> FindUserContainers(GameInfo game) =>
		_repository.FindUserContainers(game.Package)
			.Select(x => x with { Source = Id })
			.ToList();

	public GameSaveContext CreateContext(GameInfo game, UserContainerFolder location) =>
		_repository.CreateGameSaveContext(game, location with { Source = Id });
}
