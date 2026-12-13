using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using System;
using static XgpSaveAssistant.Core.Extensions.BinaryReaderExtensions;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;
using static XgpSaveAssistant.Core.Common.GameList;
using XgpSaveAssistant.Core.BinaryStructures;
using static XgpSaveAssistant.Core.Extensions.IoExtensions;
using XgpSaveAssistant.Core.Extensions;
using System.Runtime.Versioning;
using System.IO;
using XgpSaveAssistant.Core.Operations;

namespace XgpSaveAssistant.Core
{
	public class XboxContainerRepository
	{
		public XboxContainerRepository(string? packagesRoot = null)
		{
			PackagesRoot = Path.GetFullPath(packagesRoot ?? IoExtensions.PackagesRoot);
		}

		public string PackagesRoot { get; }
		public string? OverrideWgsPath { get; set; }


		public List<UserContainerFolder> FindUserContainers(string pkg)
		{
			if (OverrideWgsPath != null) return InnerFindUserContainers(OverrideWgsPath);
			if (!IsLocalDirectory(PackagesRoot) || !HasLocalWgsDirectory(pkg)) return new();
			return InnerFindUserContainers(GetWgsPath(pkg));
		}

		public string GetWgsPath(string pkg) =>
			Path.Combine(PackagesRoot, pkg, "SystemAppData", "wgs");

		internal bool HasLocalWgsDirectory(string package)
		{
			var folder = Path.Combine(PackagesRoot, package);
			return IsLocalDirectory(folder) && IsLocalDirectory(Path.Combine(folder, "SystemAppData"))
				&& IsLocalDirectory(GetWgsPath(package));
		}

		// Exists() hides access failures. Check each component before looking beneath it.
		private static bool IsLocalEntry(string path, bool directory)
		{
			FileAttributes attributes;
			try { attributes = File.GetAttributes(path); }
			catch (FileNotFoundException) { return false; }
			catch (DirectoryNotFoundException) { return false; }
			if ((attributes & FileAttributes.ReparsePoint) != 0)
				throw new UnauthorizedAccessException($"Skipped a linked WGS path: {path}");
			if (((attributes & FileAttributes.Directory) != 0) != directory)
				throw new IOException($"Unexpected WGS path type: {path}");
			return true;
		}

		internal static bool IsLocalDirectory(string path) => IsLocalEntry(path, directory: true);
		private static bool IsLocalFile(string path) => IsLocalEntry(path, directory: false);

		public List<UserContainerFolder> FindUserContainersAtPath(string wgsPath) =>
			InnerFindUserContainers(Path.GetFullPath(wgsPath));

		public GameInfo? DiscoverGameInfoFromPath(string path, IEnumerable<GameInfo>? registeredGames = null)
		{
			var userContainers = FindUserContainers(path);
			if (!userContainers.Any()) throw new Exception("No user container found, directory is not on wgs format");
			// read first to discover package
			var result = ReadUserContainers(userContainers.FirstOrDefault().Dir);
			var found = (registeredGames ?? ReadEffectiveGameList()).FirstOrDefault(x => PackageEquals(x.Package, result.StorePkg));
			if (found == null)
			{
				return new UnregisteredGameInfo(result.StorePkg, result.StorePkg, HandlerArgs: null);
			}
			return found;
		}

		public (string StorePkg, List<ContainerMetaFile> Containers) ReadUserContainers(string userWgsDir)
		{
			// parse file structure info from container index content
			var idxPath = Path.Combine(userWgsDir, "containers.index");
			if (!IsLocalDirectory(userWgsDir) || !IsLocalFile(idxPath))
				throw new FileNotFoundException("The WGS index is missing.", idxPath);
			var idxModel = ContainerIndexBinaryStructure.Parse(idxPath);
			var storePkg = idxModel.StorePackage.Split('!')[0];
			var containers = new List<ContainerMetaFile>();

			// map into model
			foreach (var slot in idxModel.Entries)
			{
				// the folder is named by the GUID
				var containerFolder = Path.Combine(
					userWgsDir,
					slot.FileId.ToString("N").ToUpper()
				);

				// container blob file is named 'container.{slot.ContainerNum}'
				var blobPath = Path.Combine(containerFolder, $"container.{slot.ContainerNum}");
				if (!IsLocalDirectory(containerFolder) || !IsLocalFile(blobPath))
				{
					Console.WriteLine($"!! Missing container for slot {slot.Name1}");
					continue;
				}
				var files = ReadContainerBlob(containerFolder, slot.ContainerNum);

				containers.Add(new ContainerMetaFile(
					slot.Name1,
					slot.ContainerNum,
				 files
				));
			}

			return (storePkg, containers);
		}

		public GameSaveContext CreateGameSaveContext(GameInfo info, UserContainerFolder userContainer)
		{
			var (storePackage, containers) = ReadUserContainers(userContainer.Dir);
			return new GameSaveContext(info, userContainer, storePackage, containers);
		}

		#region PRIVATE
		internal static IEnumerable<string> AccountDirectories(string baseDir) =>
			Directory.EnumerateDirectories(baseDir)
				.Where(d => !Path.GetFileName(d).Equals("t", StringComparison.OrdinalIgnoreCase))
				.Where(d => !Path.GetFileName(d).Contains("backup", StringComparison.OrdinalIgnoreCase));

		internal static UserContainerFolder? GetAccount(string directory)
		{
			var parts = Path.GetFileName(directory).Split('_');
			if (parts.Length != 2 || !ulong.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out _))
				return null;
			return IsLocalDirectory(directory) && IsLocalFile(Path.Combine(directory, "containers.index"))
				? new UserContainerFolder(parts[0], directory) : null;
		}

		private static List<UserContainerFolder> InnerFindUserContainers(string baseDir)
		{
			var result = new List<UserContainerFolder>();
			if (!IsLocalDirectory(baseDir)) return result;
			foreach (var directory in AccountDirectories(baseDir))
			{
				try
				{
					if (GetAccount(directory) is { } account) result.Add(account);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// Skip just this account, as in the package scan.
				}
			}
			return result;
		}

		private List<ContainerEntry> ReadContainerBlob(string containerFolder, int containerNum)
		{
			var results = new List<ContainerEntry>();
			var blobPath = Path.Combine(containerFolder, $"container.{containerNum}");
			using var fs = File.OpenRead(blobPath);
			using var br = new BinaryReader(fs, Encoding.Unicode);

			// skip the 4‑byte unknown header
			br.ReadBytes(4);

			// number of files
			int fileCount = br.ReadInt32();

			for (int i = 0; i < fileCount; i++)
			{
				// 128‑char UTF‑16 file name
				string fileName = br.ReadUtf16(64);

				// two GUID entries
				var g1 = new Guid(br.ReadBytes(16));
				var g2 = new Guid(br.ReadBytes(16));

				// find which GUID file actually exists
				string path1 = Path.Combine(containerFolder, g1.ToString("N").ToUpper());
				string path2 = Path.Combine(containerFolder, g2.ToString("N").ToUpper());

				var path1Exists = IsLocalFile(path1);
				var path2Exists = g1 == g2 ? path1Exists : IsLocalFile(path2);
				string chosen;
				if (g1 == g2 && path1Exists)
					chosen = path1;
				else if (g1 != g2 && path1Exists && !path2Exists)
					chosen = path1;
				else if (g1 != g2 && !path1Exists && path2Exists)
					chosen = path2;
				else if (g1 != g2 && path1Exists && path2Exists)
					throw new InvalidDataException(
						$"WGS entry '{fileName}' has two live payloads; cloud synchronization is incomplete.");
				else
					throw new InvalidDataException($"Missing WGS payload for '{fileName}'.");

				results.Add(new ContainerEntry(fileName, chosen));
			}

			return results;
		}

		#endregion

	}

}
