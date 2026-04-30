using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PERA360.Application.Analysis.Mapping;
using PERA360.Application.Common.Interfaces;
using PERA360.Domain.Entities;

namespace PERA360.Application.BackgroundJobs.VideoFolderProcessing;

/// <summary>
/// Concrete pipeline for one file:
///   1. ensure the Officer exists,
///   2. ffmpeg-extract a small 16 kHz mono MP3 (so we stay under Gemini's
///      ~20 MB inline cap and never ship raw video off the box),
///   3. send the audio to Gemini via <see cref="IGeminiAnalysisService"/>,
///   4. map the Gemini DTO into AnalysisResult + Violations,
///   5. persist a new Recording (with the original video path stored in
///      <see cref="Recording.StoragePath"/> so it can be re-located later),
///   6. update the ProcessedFiles row to COMPLETED / FAILED.
///
/// All DB work happens through <see cref="IBodycamDbContext"/> so this
/// service stays in the Application layer.
/// </summary>
public class VideoFolderProcessor : IVideoFolderProcessor
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".webm", ".mkv", ".avi", ".3gp", ".flv", ".wmv", ".m4v",
    };

    private readonly IBodycamDbContext _db;
    private readonly IAudioExtractor _audio;
    private readonly IGeminiAnalysisService _gemini;
    private readonly ILogger<VideoFolderProcessor> _log;

    public VideoFolderProcessor(
        IBodycamDbContext db,
        IAudioExtractor audio,
        IGeminiAnalysisService gemini,
        ILogger<VideoFolderProcessor> log)
    {
        _db = db;
        _audio = audio;
        _gemini = gemini;
        _log = log;
    }

    public async Task<VideoFolderProcessResult> ProcessFileAsync(
        string filePath,
        string officerId,
        long processedFileId,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var fileName = Path.GetFileName(filePath);

        // Look up the ProcessedFile row we're going to update at the end.
        var pf = await _db.ProcessedFiles.FirstOrDefaultAsync(p => p.Id == processedFileId, ct);
        if (pf is null)
        {
            _log.LogWarning("ProcessedFile id={Id} not found — refusing to process", processedFileId);
            return VideoFolderProcessResult.Fail("ProcessedFile row was deleted before processing started", 0);
        }

        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return await FinishFailed(pf, "Source file is missing or unreadable", sw, ct);

            var ext = Path.GetExtension(fileName);

            // ── Step 1: ensure the officer row exists (cheap upsert) ──
            var officer = await EnsureOfficerExistsAsync(officerId, ct);

            // ── Step 2: extract audio with ffmpeg ──
            _log.LogInformation("[FolderWatcher] Extracting audio: {File} (officer {Officer})", fileName, officerId);

            var extracted = await _audio.ExtractAsync(filePath, ct);
            if (!extracted.Success)
                return await FinishFailed(pf, $"Audio extraction failed: {extracted.ErrorMessage}", sw, ct);

            var audioPath = extracted.OutputPath;
            try
            {
                // ── Step 3: upload audio to Gemini and get analysis ──
                // IMPORTANT: pass the AUDIO file's name (e.g. "xyz.mp3"), not the
                // original video name. GuessMimeType keys off this string to set
                // the inlineData mimeType — if we passed the .mp4 name here the
                // bytes (which are MP3 audio) would be labelled as video/mp4
                // and Gemini would either reject the call or interpret it wrong.
                var audioFileName = Path.GetFileName(audioPath);
                _log.LogInformation("[FolderWatcher] Uploading audio to Gemini: {AudioFile} ({Bytes} bytes)",
                    audioFileName, extracted.OutputBytes);

                var gemini = await _gemini.AnalyseMediaAsync(audioPath, audioFileName, officerId, ct);
                if (gemini is null)
                    return await FinishFailed(pf, "Gemini returned no result", sw, ct);

                // ── Step 4: map Gemini DTO → AnalysisResult + Violations ──
                var (analysis, violations) = GeminiToAnalysisResultMapper.Map(gemini);

                // ── Step 5: persist Recording (video file stays in place; path stored) ──
                var fi = new FileInfo(filePath);
                var recording = new Recording
                {
                    OfficerId   = officerId,
                    Filename    = fileName,
                    MediaType   = VideoExtensions.Contains(ext) ? "video" : "audio",
                    SizeBytes   = fi.Exists ? fi.Length : 0,
                    UploadedAt  = DateTime.UtcNow,
                    ProcessedAt = DateTime.UtcNow,
                    StoragePath = filePath,                 // file is left in the watch folder
                    AnalysisResult = analysis,
                    Violations  = violations,
                };

                _db.Recordings.Add(recording);
                await _db.SaveChangesAsync(ct);

                sw.Stop();

                // ── Step 6: mark the ProcessedFile row COMPLETED + record token usage ──
                pf.Status               = ProcessingStatus.Completed;
                pf.RecordingId          = recording.Id;
                pf.OfficerId            = officerId;
                pf.FinishedAt           = DateTime.UtcNow;
                pf.ErrorMessage         = null;
                pf.ProcessingTimeSec    = Math.Round(sw.Elapsed.TotalSeconds, 2);
                pf.PromptTokenCount     = gemini.PromptTokenCount;
                pf.CandidatesTokenCount = gemini.CandidatesTokenCount;
                pf.TotalTokenCount      = gemini.TotalTokenCount;
                await _db.SaveChangesAsync(ct);

                _log.LogInformation(
                    "[FolderWatcher] Done {File} → recordingId={RecId} score={Score} severity={Sev} violations={N} tokens={Tokens} (prompt={Prompt}+cand={Cand}) elapsed={Sec:F2}s",
                    fileName, recording.Id, analysis.TotalScore, analysis.Severity, violations.Count,
                    gemini.TotalTokenCount, gemini.PromptTokenCount, gemini.CandidatesTokenCount,
                    sw.Elapsed.TotalSeconds);

                return VideoFolderProcessResult.Ok(recording.Id, sw.Elapsed.TotalSeconds);
            }
            finally
            {
                // Always clean up the temp audio file ffmpeg produced. The
                // *source* video stays in the watch folder by design.
                TryDelete(audioPath);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Service is shutting down — leave the row in PROCESSING; on next
            // startup the watcher will pick it up again.
            _log.LogWarning("[FolderWatcher] Cancelled mid-processing: {File}", fileName);
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[FolderWatcher] Unhandled error processing {File}", fileName);
            return await FinishFailed(pf, ex.Message, sw, ct);
        }
    }

    private async Task<VideoFolderProcessResult> FinishFailed(
        ProcessedFile pf,
        string message,
        Stopwatch sw,
        CancellationToken ct)
    {
        sw.Stop();
        pf.Status            = ProcessingStatus.Failed;
        pf.ErrorMessage      = Truncate(message, 4000);
        pf.FinishedAt        = DateTime.UtcNow;
        pf.ProcessingTimeSec = Math.Round(sw.Elapsed.TotalSeconds, 2);
        try { await _db.SaveChangesAsync(ct); } catch { /* swallow — we're already on the failure path */ }
        return VideoFolderProcessResult.Fail(message, sw.Elapsed.TotalSeconds);
    }

    private async Task<Officer> EnsureOfficerExistsAsync(string officerId, CancellationToken ct)
    {
        var existing = await _db.Officers.FirstOrDefaultAsync(o => o.Id == officerId, ct);
        if (existing is not null) return existing;

        var newOfficer = new Officer
        {
            Id = officerId,
            Name = officerId,
            Badge = officerId,
            Enrolled = false,
        };
        _db.Officers.Add(newOfficer);
        await _db.SaveChangesAsync(ct);
        return newOfficer;
    }

    private static void TryDelete(string path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
        catch { /* swallow */ }
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max);
}
