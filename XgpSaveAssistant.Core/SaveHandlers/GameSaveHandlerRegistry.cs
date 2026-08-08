using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers.Impl;
using XgpSaveAssistant.Core.SaveHandlers.Impl.DoomDarkAges;

namespace XgpSaveAssistant.Core.SaveHandlers;

public static class GameSaveHandlerRegistry
{
	private static readonly IGameSaveHandler Candidate = new CandidateGameSaveHandler();

	private static readonly IReadOnlyDictionary<string, IGameSaveHandler> Handlers =
		new Dictionary<string, IGameSaveHandler>(StringComparer.OrdinalIgnoreCase)
		{
			[GameSaveHandlerIds.EntryName] = new StandardGameSaveHandler(
				GameSaveHandlerIds.EntryName, StandardGameMappings.EntryNames),
			["1c1f"] = new StandardGameSaveHandler("1c1f", StandardGameMappings.OneFilePerContainer),
			["1cnf"] = new StandardGameSaveHandler("1cnf", StandardGameMappings.FirstContainer),
			["1cnf-folder"] = new StandardGameSaveHandler("1cnf-folder", StandardGameMappings.ContainerFolders),
			["arcade-paradise"] = new StandardGameSaveHandler("arcade-paradise", StandardGameMappings.ArcadeParadise),
			["balatro"] = new StandardGameSaveHandler("balatro", StandardGameMappings.Balatro),
			["coral-island"] = new StandardGameSaveHandler("coral-island", StandardGameMappings.CoralIsland),
			["cricket-24"] = new StandardGameSaveHandler("cricket-24", StandardGameMappings.Cricket24),
			["forza"] = new StandardGameSaveHandler("forza", StandardGameMappings.Forza),
			["galacticare"] = new StandardGameSaveHandler("galacticare", StandardGameMappings.Galacticare),
			["lies-of-p"] = new StandardGameSaveHandler("lies-of-p", StandardGameMappings.LiesOfP),
			["like-a-dragon"] = new StandardGameSaveHandler("like-a-dragon", StandardGameMappings.LikeADragon),
			["metaphor-refantazio"] = new StandardGameSaveHandler("metaphor-refantazio", StandardGameMappings.MetaphorRefantazio),
			["ninja-gaiden-2-black"] = new StandardGameSaveHandler("ninja-gaiden-2-black", StandardGameMappings.NinjaGaiden2Black),
			["palworld"] = new StandardGameSaveHandler("palworld", StandardGameMappings.Palworld),
			["railway-empire-2"] = new StandardGameSaveHandler("railway-empire-2", StandardGameMappings.RailwayEmpire2),
			["scorn"] = new StandardGameSaveHandler("scorn", StandardGameMappings.Scorn),
			["silksong"] = new StandardGameSaveHandler("silksong", StandardGameMappings.Silksong),
			["state-of-decay-2"] = new StandardGameSaveHandler("state-of-decay-2", StandardGameMappings.StateOfDecay2),
			["control"] = new ControlHandler(),
			["fallout-4"] = new Fallout4Handler(),
			["one-lonely-outpost"] = new OneLonelyOutpostHandler(),
			["persona-3-reload"] = new Persona3ReloadHandler(),
			["abiotic-factor-raw"] = new RawWgsExportHandler("abiotic-factor-raw"),
			["dragon-ball-xenoverse-2-raw"] = new RawWgsExportHandler("dragon-ball-xenoverse-2-raw"),
			[BrotatoHandler.HandlerId] = new BrotatoHandler(),
			["pgs-files"] = new PgsGameSaveHandler(),
			[PgsForzaHandler.HandlerId] = new PgsForzaHandler(),
			["starfield"] = new StarfieldHandler(),
			[DoomDarkAgesHandler.HandlerId] = new DoomDarkAgesHandler(),
			[DoomEternalHandler.HandlerId] = new DoomEternalHandler()
		};

	public static bool IsRegistered(string? handlerId) =>
		!string.IsNullOrWhiteSpace(handlerId) && Handlers.ContainsKey(handlerId);

	public static IGameSaveHandler Resolve(GameInfo game)
	{
		ArgumentNullException.ThrowIfNull(game);
		if (!GameSupportStatuses.IsKnown(game.SupportStatus))
			throw new InvalidDataException(
				$"Game '{game.Name}' has invalid support status '{game.SupportStatus}'.");
		if (game is UnregisteredGameInfo &&
			string.Equals(game.SupportStatus, GameSupportStatuses.Candidate, StringComparison.OrdinalIgnoreCase))
			return Candidate;
		if (!Handlers.TryGetValue(game.Handler, out var handler))
			throw new InvalidDataException(
				$"Game '{game.Name}' references unknown save handler '{game.Handler}'.");

		if (string.Equals(game.SupportStatus, GameSupportStatuses.Unsupported, StringComparison.OrdinalIgnoreCase))
			return new RestrictedGameSaveHandler(handler, allowExports: false);
		if (!GameSupportStatuses.AllowsMutation(game.SupportStatus))
			return new RestrictedGameSaveHandler(handler, allowExports: true);
		return handler;
	}

	internal static IGameSaveHandler ResolveConcrete(string handlerId) =>
		Handlers.TryGetValue(handlerId, out var handler)
			? handler
			: throw new InvalidDataException($"Unknown concrete save handler '{handlerId}'.");

	private sealed class RestrictedGameSaveHandler : IGameSaveHandler
	{
		private readonly IGameSaveHandler _inner;
		private readonly bool _allowExports;

		public RestrictedGameSaveHandler(IGameSaveHandler inner, bool allowExports)
		{
			_inner = inner;
			_allowExports = allowExports;
		}

		public string Id => _inner.Id;

		public IReadOnlyList<IGameSaveOperation> GetOperations(GameSaveContext context) =>
			_allowExports
				? _inner.GetOperations(context)
					.Where(x => x.Definition.Kind == OperationKind.Export)
					.ToList()
				: Array.Empty<IGameSaveOperation>();
	}
}
