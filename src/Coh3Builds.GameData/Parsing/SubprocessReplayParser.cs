using System.Diagnostics;
using System.Text.Json;
using Coh3Builds.GameData.Replay;

namespace Coh3Builds.GameData.Parsing;

/// <summary>
/// Calls tools/replay-cli (Rust, built on the MIT-licensed vault crate) as a subprocess
/// and deserializes its stdout JSON. See CLAUDE.md "Parser de replay" for why parsing
/// itself isn't reimplemented in C#.
/// </summary>
public sealed class SubprocessReplayParser : IReplayParser
{
    private readonly string _replayCliPath;

    public SubprocessReplayParser(string replayCliPath)
    {
        if (string.IsNullOrWhiteSpace(replayCliPath))
            throw new ArgumentException("replayCliPath must be provided.", nameof(replayCliPath));

        _replayCliPath = replayCliPath;
    }

    public async Task<ReplayData> ParseAsync(string recFilePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(recFilePath))
            throw new FileNotFoundException("Replay file not found.", recFilePath);

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _replayCliPath,
                ArgumentList = { recFilePath },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Cancelled or timed out (the Build site gives an uploaded replay a time limit): never leave replay-cli running.
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new ReplayParseException(
                $"replay-cli exited with code {process.ExitCode} for '{recFilePath}': {stderr}");
        }

        try
        {
            var replay = JsonSerializer.Deserialize<ReplayData>(stdout)
                ?? throw new ReplayParseException($"replay-cli produced empty/null output for '{recFilePath}'.");
            return replay;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // A shape vault emits that our model doesn't expect must fail this one file, not the batch.
            throw new ReplayParseException($"Failed to deserialize replay-cli output for '{recFilePath}': {ex.Message}", ex);
        }
    }
}
