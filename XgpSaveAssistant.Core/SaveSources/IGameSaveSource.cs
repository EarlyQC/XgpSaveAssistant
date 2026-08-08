using XgpSaveAssistant.Core.Operations;
using XgpSaveAssistant.Core.Records;

namespace XgpSaveAssistant.Core.SaveSources;

public interface IGameSaveSource
{
	string Id { get; }
	IReadOnlyList<UserContainerFolder> FindUserContainers(GameInfo game);
	GameSaveContext CreateContext(GameInfo game, UserContainerFolder location);
}
