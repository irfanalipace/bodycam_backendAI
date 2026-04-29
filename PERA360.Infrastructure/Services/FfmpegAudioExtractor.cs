using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PERA360.Application.Common.Interfaces;

namespace PERA360.Infrastructure.Services;

/// <summary>
/// IAudioExtractor implementation that shells out to a system-installed
/// ffmpeg binary. Produces a 16 kHz mono MP3 at 64 kbps — enough fidelity
/// for speech transcription and tone analysis, while keeping the file
/// small enough to fit downstream upload limits even for long recordings.
///
/// Resolution order for the ffmpeg binary:
///   1. Ffmpeg:Path from appsettings.json   (most reliable on Windows)
///   2. FFMPEG_PATH environment variable
///   3. Plain "ffmpeg" (PATH lookup by the OS)
/// </summary>
public class FfmpegAudioExtractor : IAudioExtractor
{
    private readonly ILogger<FfmpegAudioExtractor> _log;
    private readonly FfmpegOptions _opts;

    public FfmpegAudioExtractor(ILogger<FfmpegAudioExtractor> log, IOptions<FfmpegOptions> opts)
    {
        _log = log;
        _opts = opts.Value;
    }

    public async Task<AudioExtractionResult> ExtractAsync(string inputMediaPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inputMediaPath) || !File.Exists(inputMediaPath))
            return AudioExtractionResult.Fail($"Input media file does not exist: {inputMediaPath}");

        // Pick a fresh temp output path. ffmpeg refuses to overwrite without -y,
        // so we generate a name we know is unused.
        var outputPath = Path.Combine(Path.GetTempPath(),
            $"pera_audio_{Guid.NewGuid():N}.mp3");

        // Resolve ffmpeg location — config wins, then env var, then PATH lookup.
        string ffmpegPath;
        string ffmpegSource;
        if (!string.IsNullOrWhiteSpace(_opts.Path))
        {
            ffmpegPath = _opts.Path;
            ffmpegSource = "appsettings:Ffmpeg.Path";
        }
        else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FFMPEG_PATH")))
        {
            ffmpegPath = Environment.GetEnvironmentVariable("FFMPEG_PATH")!;
            ffmpegSource = "FFMPEG_PATH env var";
        }
        else
        {
            ffmpegPath = "ffmpeg";
            ffmpegSource = "PATH lookup";
        }
        _log.LogInformation("Using ffmpeg at \"{Path}\" (resolved via {Source})", ffmpegPath, ffmpegSource);

        // -i input
        // -vn  drop video stream
        // -ac 1  mono
        // -ar 16000  16 kHz (matches what speech models prefer)
        // -codec:a libmp3lame -b:a 64k  small mp3 — ~8 KB/sec
        // -y  overwrite if exists
        // -hide_banner -loglevel error  keep stderr clean for log capture
        var args = $"-hide_banner -loglevel error " +
                   $"-i \"{inputMediaPath}\" " +
                   $"-vn -ac 1 -ar 16000 -codec:a libmp3lame -b:a 64k " +
                   $"-y \"{outputPath}\"";

        var psi = new ProcessStartInfo
        {
            FileName               = ffmpegPath,
            Arguments              = args,
            RedirectStandardError  = true,
            RedirectStandardOutput = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
        };

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return AudioExtractionResult.Fail("Failed to start ffmpeg process");

            // Read stderr in parallel so a verbose ffmpeg can't deadlock the pipe.
            var stderrTask = proc.StandardError.ReadToEndAsync();

            await proc.WaitForExitAsync(ct);
            var stderr = await stderrTask;

            if (proc.ExitCode != 0)
            {
                _log.LogWarning("ffmpeg exited with code {Code}. stderr={Stderr}",
                    proc.ExitCode, Truncate(stderr, 800));
                TryDelete(outputPath);
                return AudioExtractionResult.Fail(
                    $"ffmpeg failed (exit {proc.ExitCode}): {Truncate(stderr, 300)}");
            }

            if (!File.Exists(outputPath))
                return AudioExtractionResult.Fail("ffmpeg reported success but produced no output file");

            var size = new FileInfo(outputPath).Length;
            if (size == 0)
            {
                TryDelete(outputPath);
                return AudioExtractionResult.Fail("ffmpeg produced an empty audio file — does the source have an audio track?");
            }

            _log.LogInformation("ffmpeg extracted audio: {InputSize} bytes → {OutSize} bytes ({OutPath})",
                new FileInfo(inputMediaPath).Length, size, outputPath);

            return AudioExtractionResult.Ok(outputPath, size);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Thrown when the binary itself can't be located.
            return AudioExtractionResult.Fail(
                $"ffmpeg was not found at \"{ffmpegPath}\" (resolved via {ffmpegSource}). " +
                "Set Ffmpeg:Path in appsettings.json to the full ffmpeg.exe location, " +
                "or set the FFMPEG_PATH environment variable, or add ffmpeg to PATH.");
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Unexpected error while extracting audio with ffmpeg");
            TryDelete(outputPath);
            return AudioExtractionResult.Fail($"Unexpected ffmpeg error: {ex.Message}");
        }
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? string.Empty : (s.Length <= max ? s : s[..max] + "...");

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* swallow */ }
    }
}
