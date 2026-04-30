using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PERA360.Application.BackgroundJobs.VideoFolderProcessing;
using PERA360.Application.Common.Interfaces;
using PERA360.Domain.Entities;

namespace PERA360.Api.BackgroundServices;

/// <summary>
/// Long-running hosted service. On a configurable interval it scans the
/// folders listed in <see cref="VideoFolderWatcherOptions.WatchFolders"/>
/// and processes any new video/audio files it finds, ONE AT A TIME, end
/// to end:
///
///   discover → insert ProcessedFiles row (PENDING)
///            → mark PROCESSING
///            → ffmpeg extract audio
///            → upload + analyse via Gemini
///            → save Recording + AnalysisResult + Violations
///            → mark COMPLETED (or FAILED + retry next loop)
///
/// "Already processed?" is decided by the unique index on
/// (FilePath, FileSizeBytes, LastWriteTimeUtc) in the processed_files
/// table — so editing or replacing a file picks it up again, while
/// untouched files are skipped on every subsequent scan.
///
/// The service serialises work: only one file is processed at a time,
/// even when multiple folders are configured. This keeps Gemini quota
/// + ffmpeg CPU under control and matches the user requirement to
/// "upload and analyse one by one".
/// </summary>
public class VideoFolderWatcherService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IOptionsMonitor<VideoFolderWatcherOptions> _opts;
    private readonly ILogger<VideoFolderWatcherService> _log;

    public VideoFolderWatcherService(
        IServiceProvider services,
        IOptionsMonitor<VideoFolderWatcherOptions> opts,
        ILogger<VideoFolderWatcherService> log)
    {
        _services = services;
        _opts = opts;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var startupOpts = _opts.CurrentValue;
        if (!startupOpts.Enabled)
        {
            _log.LogInformation("[FolderWatcher] Disabled (VideoFolderWatcher.Enabled=false). Background service is idle.");
            return;
        }

        // A small startup delay — gives the API time to finish migrations
        // and warm up before we start hitting the DB / Gemini.
        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }

        _log.LogInformation(
            "[FolderWatcher] Started. Folders={Folders} Interval={Sec}s Extensions={Ext}",
            string.Join(", ", startupOpts.WatchFolders),
            startupOpts.PollIntervalSeconds,
            string.Join(",", startupOpts.AllowedExtensions));

        while (!stoppingToken.IsCancellationRequested)
        {
            var opts = _opts.CurrentValue;
            try
            {
                await ScanAndProcessOnceAsync(opts, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "[FolderWatcher] Unhandled error in scan loop — will retry next interval");
            }

            try
            {
                var interval = Math.Max(5, opts.PollIntervalSeconds);
                await Task.Delay(TimeSpan.FromSeconds(interval), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
        }

        _log.LogInformation("[FolderWatcher] Shutting down");
    }

    /// <summary>
    /// One sweep of all configured folders. Each discovered file is queued
    /// (inserted into processed_files) then processed sequentially through
    /// IVideoFolderProcessor, with a fresh DI scope per file so the EF
    /// DbContext does not accumulate state across files.
    /// </summary>
    private async Task ScanAndProcessOnceAsync(VideoFolderWatcherOptions opts, CancellationToken ct)
    {
        if (opts.WatchFolders is null || opts.WatchFolders.Count == 0)
        {
            _log.LogDebug("[FolderWatcher] No watch folders configured — sleeping");
            return;
        }

        var allowedExt = new HashSet<string>(opts.AllowedExtensions, StringComparer.OrdinalIgnoreCase);
        var minAge = TimeSpan.FromSeconds(Math.Max(0, opts.MinFileAgeSeconds));
        var nowUtc = DateTime.UtcNow;

        // Step 1: enumerate candidate files across all folders.
        var candidates = new List<FileInfo>();
        foreach (var folder in opts.WatchFolders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            if (!Directory.Exists(folder))
            {
                _log.LogWarning("[FolderWatcher] Watch folder does not exist: {Folder}", folder);
                continue;
            }

            try
            {
                var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                    .Select(p => new FileInfo(p))
                    .Where(fi => allowedExt.Contains(fi.Extension))
                    // Skip files still being written to (recently modified).
                    .Where(fi => (nowUtc - fi.LastWriteTimeUtc) >= minAge);

                candidates.AddRange(files);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "[FolderWatcher] Failed to enumerate {Folder}", folder);
            }
        }

        if (candidates.Count == 0) return;

        _log.LogDebug("[FolderWatcher] {Count} candidate file(s) discovered across {Folders} folder(s)",
            candidates.Count, opts.WatchFolders.Count);

        // Step 2: process candidates one by one.
        foreach (var fi in candidates)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                await TryProcessOneAsync(fi, opts, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "[FolderWatcher] Failed processing {File}", fi.FullName);
            }
        }
    }

    /// <summary>
    /// Decide whether <paramref name="fi"/> needs processing, queue it,
    /// then run the processor in a fresh DI scope.
    /// </summary>
    private async Task TryProcessOneAsync(FileInfo fi, VideoFolderWatcherOptions opts, CancellationToken ct)
    {
        // Each file gets its own DI scope so the DbContext doesn't pile up
        // change-tracker state across many recordings.
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IBodycamDbContext>();

        var lastWriteUtc = fi.LastWriteTimeUtc;
        var sizeBytes    = fi.Length;
        var fullPath     = fi.FullName;

        // Have we processed this exact (path, size, mtime) tuple before?
        var existing = await db.ProcessedFiles
            .FirstOrDefaultAsync(
                p => p.FilePath == fullPath
                  && p.FileSizeBytes == sizeBytes
                  && p.LastWriteTimeUtc == lastWriteUtc,
                ct);

        if (existing is not null)
        {
            // Already finished, or in progress, or a previous failure that has
            // exhausted its retry budget — skip.
            if (existing.Status == ProcessingStatus.Completed) return;
            if (existing.Status == ProcessingStatus.Processing) return;
            if (existing.Status == ProcessingStatus.Failed && existing.AttemptCount >= opts.MaxAttempts)
            {
                _log.LogDebug("[FolderWatcher] Skipping {File} — failed {Attempts}× (max {Max})",
                    fi.Name, existing.AttemptCount, opts.MaxAttempts);
                return;
            }
        }

        var officerId = ResolveOfficerId(fi, opts);

        // Queue (or re-queue) the file: status = PROCESSING, increment attempts.
        ProcessedFile row;
        if (existing is null)
        {
            row = new ProcessedFile
            {
                FilePath          = fullPath,
                FileName          = fi.Name,
                SourceFolder      = fi.DirectoryName ?? string.Empty,
                FileSizeBytes     = sizeBytes,
                LastWriteTimeUtc  = lastWriteUtc,
                Status            = ProcessingStatus.Processing,
                DiscoveredAt      = DateTime.UtcNow,
                StartedAt         = DateTime.UtcNow,
                AttemptCount      = 1,
                OfficerId         = officerId,
            };
            db.ProcessedFiles.Add(row);
        }
        else
        {
            row = existing;
            row.Status         = ProcessingStatus.Processing;
            row.StartedAt      = DateTime.UtcNow;
            row.AttemptCount  += 1;
            row.OfficerId      = officerId;
            row.ErrorMessage   = null;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (existing is null)
        {
            // Another thread / process inserted the same row — race we can ignore.
            _log.LogDebug(ex, "[FolderWatcher] Race inserting ProcessedFile for {File}, skipping this loop", fi.Name);
            return;
        }

        // Hand off to the processor (also resolved from this scope so it
        // shares the same DbContext).
        var processor = scope.ServiceProvider.GetRequiredService<IVideoFolderProcessor>();
        var result = await processor.ProcessFileAsync(fi.FullName, officerId, row.Id, ct);

        if (result.Success)
        {
            _log.LogInformation("[FolderWatcher] OK    {File} → recording {RecId} ({Sec:F1}s)",
                fi.Name, result.RecordingId, result.ProcessingTimeSec);
        }
        else
        {
            _log.LogWarning("[FolderWatcher] FAIL  {File} — {Error} (attempt {N}/{Max})",
                fi.Name, result.ErrorMessage, row.AttemptCount, opts.MaxAttempts);
        }
    }

    /// <summary>
    /// Try to extract an officer id from the filename or its parent folder.
    /// Convention: "EO_001_ ..." (filename prefix) OR a parent directory
    /// literally named like an officer id ("EO_001"). Falls back to the
    /// configured DefaultOfficerId.
    /// </summary>
    private static string ResolveOfficerId(FileInfo fi, VideoFolderWatcherOptions opts)
    {
        // Filename prefix: "EO_001_clip.mp4" → "EO_001"
        var name = Path.GetFileNameWithoutExtension(fi.Name);
        var first = name.Split(new[] { '_', '-', ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
        if (first.Length >= 2 && first[0].Equals("EO", StringComparison.OrdinalIgnoreCase))
        {
            return $"EO_{first[1]}".ToUpperInvariant();
        }

        // Parent folder named like an officer id ("EO_001").
        var parent = fi.Directory?.Name;
        if (!string.IsNullOrWhiteSpace(parent) && parent.StartsWith("EO_", StringComparison.OrdinalIgnoreCase))
        {
            return parent.ToUpperInvariant();
        }

        return string.IsNullOrWhiteSpace(opts.DefaultOfficerId) ? "EO_UNKNOWN" : opts.DefaultOfficerId;
    }
}
