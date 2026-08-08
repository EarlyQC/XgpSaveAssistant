using XgpSaveAssistant.Core.Common;
using XgpSaveAssistant.Core.Records;
using XgpSaveAssistant.Core.SaveHandlers;

namespace XgpSaveAssistant.Tests;

public sealed class OperationHistoryStoreTests
{
	[Fact]
	public void ReplacementHistory_PersistsAcrossReloadsAndNormalizesPackageIdentity()
	{
		using var fixture = new HistoryFixture();
		var completedAt = new DateTimeOffset(2026, 8, 8, 1, 2, 3, TimeSpan.Zero);
		var store = new OperationHistoryStore(fixture.Path);

		Assert.True(store.TryRecordReplacement("Game.Package_pub!Game", completedAt, 7));

		var reloaded = new OperationHistoryStore(fixture.Path);
		var history = reloaded.FindReplacement("Game.Package_pub");
		Assert.NotNull(history);
		Assert.Equal(completedAt, history.CompletedAtUtc);
		Assert.Equal(7, history.AffectedFiles);
	}

	[Fact]
	public void MalformedHistory_IsIgnored()
	{
		using var fixture = new HistoryFixture();
		Directory.CreateDirectory(Path.GetDirectoryName(fixture.Path)!);
		File.WriteAllText(fixture.Path, "not json");

		var store = new OperationHistoryStore(fixture.Path);

		Assert.Null(store.FindReplacement("Game.Package_pub"));
	}

	[Fact]
	public void LegacyReplacementHistory_RemainsReadableAndPending()
	{
		using var fixture = new HistoryFixture();
		Directory.CreateDirectory(Path.GetDirectoryName(fixture.Path)!);
		File.WriteAllText(
			fixture.Path,
			"{\"Game.Package_pub\":{\"CompletedAtUtc\":\"2026-08-08T01:02:03Z\",\"AffectedFiles\":7}}");

		var history = new OperationHistoryStore(fixture.Path).FindReplacement("Game.Package_pub");

		Assert.NotNull(history);
		Assert.Equal(7, history.AffectedFiles);
		Assert.False(history.IsVerifiedFor("ANY"));
	}

	[Fact]
	public void Verification_PersistsAndIsBoundToStructureFingerprint()
	{
		using var fixture = new HistoryFixture();
		var store = new OperationHistoryStore(fixture.Path);
		Assert.True(store.TryRecordReplacement(
			"Game.Package_pub",
			new DateTimeOffset(2026, 8, 8, 1, 2, 3, TimeSpan.Zero),
			2,
			"STRUCTURE-A",
			GameSaveHandlerIds.OneFilePerContainer,
			new HandlerArgs(".sav", null)));

		Assert.True(store.TryMarkReplacementVerified(
			"Game.Package_pub",
			"STRUCTURE-A",
			new DateTimeOffset(2026, 8, 8, 2, 3, 4, TimeSpan.Zero)));

		var history = new OperationHistoryStore(fixture.Path).FindReplacement("Game.Package_pub");
		Assert.NotNull(history);
		Assert.True(history.IsVerifiedFor("STRUCTURE-A"));
		Assert.False(history.IsVerifiedFor("STRUCTURE-B"));
		Assert.Equal(GameSaveHandlerIds.OneFilePerContainer, history.Handler);
		Assert.Equal(".sav", history.HandlerArgs?.Suffix);
	}

	[Fact]
	public void Verification_RejectsChangedStructureWithoutOverwritingHistory()
	{
		using var fixture = new HistoryFixture();
		var store = new OperationHistoryStore(fixture.Path);
		Assert.True(store.TryRecordReplacement(
			"Game.Package_pub",
			DateTimeOffset.UtcNow,
			1,
			"STRUCTURE-A",
			GameSaveHandlerIds.OneFilePerContainer));

		Assert.False(store.TryMarkReplacementVerified(
			"Game.Package_pub", "STRUCTURE-B", DateTimeOffset.UtcNow));
		var history = store.FindReplacement("Game.Package_pub");
		Assert.NotNull(history);
		Assert.Equal("STRUCTURE-A", history.StructureFingerprint);
		Assert.Null(history.VerifiedAtUtc);
	}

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
