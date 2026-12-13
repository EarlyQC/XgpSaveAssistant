using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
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
		var root = _repository.PackagesRoot;
		if (!XboxContainerRepository.IsLocalDirectory(root)) return Array.Empty<LocalSaveInspection>();
		var results = new List<LocalSaveInspection>();
		// Only probe the WGS layout. Other package subtrees (e.g. AC) can be protected junctions.
		foreach (var package in new DirectoryInfo(root).EnumerateDirectories())
		{
			try
			{
				if (!_repository.HasLocalWgsDirectory(package.Name)) continue;
				results.Add(new(package.Name, InspectPackage(package.Name, _repository.GetWgsPath(package.Name))));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				results.Add(new(package.Name, LocalSaveState.Unreadable));
			}
		}
		return results;
	}

	private LocalSaveState InspectPackage(string packageName, string wgsPath)
	{
		var state = LocalSaveState.Missing;
		foreach (var directory in XboxContainerRepository.AccountDirectories(wgsPath))
		{
			if (state == LocalSaveState.Missing) state = LocalSaveState.Invalid;
			try
			{
				var location = XboxContainerRepository.GetAccount(directory);
				if (location == null) continue;
				var parsed = _repository.ReadUserContainers(location.Dir);
				if (GameList.PackageEquals(packageName, parsed.StorePkg) &&
					parsed.Containers.Any(container => container.Files.Count > 0))
					return LocalSaveState.Available;
			}
			catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException)
			{
				// A broken account must not mask a valid sibling.
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				state = LocalSaveState.Unreadable;
			}
		}
		return state;
	}

	public IReadOnlyList<UserContainerFolder> FindUserContainers(GameInfo game) =>
		_repository.FindUserContainers(game.Package)
			.Select(x => x with { Source = Id })
			.ToList();

	public GameSaveContext CreateContext(GameInfo game, UserContainerFolder location) =>
		_repository.CreateGameSaveContext(game, location with { Source = Id });
}
