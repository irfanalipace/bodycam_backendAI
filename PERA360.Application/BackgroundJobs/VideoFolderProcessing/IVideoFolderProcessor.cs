namespace PERA360.Application.BackgroundJobs.VideoFolderProcessing;

/// <summary>
/// Processes one video file end-to-end: ffmpeg audio extraction → Gemini
/// upload + analysis → save Recording / AnalysisResult / Violations rows.
/// Scoped service — the hosted folder-watcher creates a new DI scope for
/// each file so the DbContext is fresh per file.
/// </summary>
public interface IVideoFolderProcessor
{
    /// <summary>
    /// Process a single discovered file. Returns a result describing whether
    /// the analysis succeeded, the new Recording id (if any), and any error.
    /// </summary>
    /// <param name="filePath">Absolute path to the video/audio file on disk.</param>
    /// <param name="officerId">Officer to attribute the recording to.</param>
    /// <param name="processedFileId">
    /// Id of the pre-inserted ProcessedFiles row (in PROCESSING state) that
    /// the caller already created. The processor updates that same row to
    /// COMPLETED or FAILED.
    /// </param>
    Task<VideoFolderProcessResult> ProcessFileAsync(
        string filePath,
        string officerId,
        long processedFileId,
        CancellationToken ct = default);
}

/// <summary>Outcome of processing a single video.</summary>
public class VideoFolderProcessResult
{
    public bool Success { get; set; }
    public long? RecordingId { get; set; }
    public string? ErrorMessage { get; set; }
    public double ProcessingTimeSec { get; set; }

    public static VideoFolderProcessResult Ok(long recordingId, double sec) =>
        new() { Success = true, RecordingId = recordingId, ProcessingTimeSec = sec };

    public static VideoFolderProcessResult Fail(string message, double sec) =>
        new() { Success = false, ErrorMessage = message, ProcessingTimeSec = sec };
}
