using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public sealed class GameVerificationPolicyTests
{
	[Theory]
	[InlineData(GameConfigurationSources.Bundled)]
	[InlineData(GameConfigurationSources.LocalVerified)]
	public void VerifiedConfiguration_DoesNotBecomePendingAfterReplacement(string configurationSource)
	{
		var game = CreateGame(GameSupportStatuses.Verified, configurationSource);
		var replacement = CreateReplacement();

		Assert.True(GameVerificationPolicy.IsConfigurationVerified(game));
		Assert.False(GameVerificationPolicy.HasPendingVerification(game, replacement, "STRUCTURE-A"));
	}

	[Theory]
	[InlineData(GameSupportStatuses.Candidate)]
	[InlineData(GameSupportStatuses.Untested)]
	public void UnverifiedConfiguration_WithReplacement_IsPending(string supportStatus)
	{
		var game = CreateGame(supportStatus, GameConfigurationSources.Bundled);

		Assert.True(GameVerificationPolicy.HasPendingVerification(
			game,
			CreateReplacement(),
			"STRUCTURE-A"));
	}

	[Fact]
	public void LocallyVerifiedReplacement_IsNotPendingForSameStructure()
	{
		var game = CreateGame(GameSupportStatuses.Candidate, "local-scan");
		var replacement = CreateReplacement() with
		{
			VerifiedAtUtc = new DateTimeOffset(2026, 8, 8, 2, 3, 4, TimeSpan.Zero)
		};

		Assert.False(GameVerificationPolicy.HasPendingVerification(
			game,
			replacement,
			"STRUCTURE-A"));
		Assert.True(GameVerificationPolicy.HasPendingVerification(
			game,
			replacement,
			"STRUCTURE-B"));
	}

	[Fact]
	public void PromotedLocalConfiguration_RemainsVerifiedAfterAnotherReplacementAndReload()
	{
		using var fixture = new HistoryFixture();
		var game = CreateGame(GameSupportStatuses.Verified, GameConfigurationSources.LocalVerified);
		var store = new OperationHistoryStore(fixture.Path);
		Assert.True(store.TryRecordReplacement(
			game.Package,
			new DateTimeOffset(2026, 8, 8, 3, 4, 5, TimeSpan.Zero),
			2,
			"STRUCTURE-B",
			GameSaveHandlerIds.OneFilePerContainer));

		var reloaded = new OperationHistoryStore(fixture.Path).FindReplacement(game.Package);

		Assert.NotNull(reloaded);
		Assert.Null(reloaded.VerifiedAtUtc);
		Assert.False(GameVerificationPolicy.HasPendingVerification(game, reloaded, "STRUCTURE-B"));
	}

	[Fact]
	public void UnsupportedConfiguration_NeverRequestsVerification()
	{
		var game = CreateGame(GameSupportStatuses.Unsupported, GameConfigurationSources.Bundled);

		Assert.False(GameVerificationPolicy.HasPendingVerification(
			game,
			CreateReplacement(),
			"STRUCTURE-A"));
		Assert.False(GameSupportStatuses.AllowsMutation(game.SupportStatus));
	}

	[Fact]
	public void MissingReplacement_NeverRequestsVerification()
	{
		var game = CreateGame(GameSupportStatuses.Candidate, "local-scan");

		Assert.False(GameVerificationPolicy.HasPendingVerification(game, null, "STRUCTURE-A"));
	}

	private static GameInfo CreateGame(string supportStatus, string configurationSource) => new(
		"Game",
		"Game.Package_pub",
		GameSaveHandlerIds.OneFilePerContainer,
		new HandlerArgs(".sav", null),
		SupportStatus: supportStatus,
		ConfigSource: configurationSource);

	private static ReplacementHistory CreateReplacement() => new(
		new DateTimeOffset(2026, 8, 8, 1, 2, 3, TimeSpan.Zero),
		2,
		"STRUCTURE-A",
		Handler: GameSaveHandlerIds.OneFilePerContainer);

	private sealed class HistoryFixture : IDisposable
	{
		private readonly string _root = System.IO.Path.Combine(
			System.IO.Path.GetTempPath(),
			"XgpSaveAssistant.Tests",
			Guid.NewGuid().ToString("N"));

		public string Path => System.IO.Path.Combine(_root, "history.json");

		public void Dispose()
		{
			if (Directory.Exists(_root)) Directory.Delete(_root, true);
		}
	}
}
