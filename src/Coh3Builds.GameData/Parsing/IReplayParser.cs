using Coh3Builds.GameData.Replay;

namespace Coh3Builds.GameData.Parsing;

public interface IReplayParser
{
    Task<ReplayData> ParseAsync(string recFilePath, CancellationToken cancellationToken = default);
}

public sealed class ReplayParseException : Exception
{
    public ReplayParseException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
