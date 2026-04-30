namespace PERA360.Domain.Entities;

/// <summary>
/// Tracks every video/audio file that the folder-watcher background job has
/// seen so we never re-process the same file twice. The watcher periodically
/// scans configured input folders; for each new file it finds, it inserts a
/// row here in <see cref="ProcessingStatus.Pending"/>, processes it, then
/// updates the row to <see cref="ProcessingStatus.Completed"/> /
/// <see cref="ProcessingStatus.Failed"/>.
///
/// Because the file lives in the input folder forever (the user chose
/// "leave file in place, track in DB"), the unique <see cref="FilePath"/>
/// + <see cref="FileSizeBytes"/> + <see cref="LastWriteTimeUtc"/> tuple is
/// what we use to decide "already processed".
/// </summary>
public class ProcessedFile
{
    public long Id { get; set; }

    /// <summary>Absolute path on disk where the file was discovered.</summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>File name only (no directory) — handy for dashboards.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Folder the file was discovered in (for grouping reports).</summary>
    public string SourceFolder { get; set; } = string.Empty;

    /// <summary>Size of the source video file in bytes.</summary>
    public long FileSizeBytes { get; set; }

    /// <summary>
    /// File's last-write-time when we picked it up. If the same path is
    /// re-discovered later with a different LastWriteTime we treat it as a
    /// new file and re-process it.
    /// </summary>
    public DateTime LastWriteTimeUtc { get; set; }

    /// <summary>Pending / Processing / Completed / Failed.</summary>
    public string Status { get; set; } = ProcessingStatus.Pending;

    public DateTime DiscoveredAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    /// <summary>Officer the watcher attributed this file to (from filename / folder convention).</summary>
    public string? OfficerId { get; set; }

    /// <summary>If processing succeeded, the Recording row we wrote.</summary>
    public long? RecordingId { get; set; }
    public Recording? Recording { get; set; }

    /// <summary>How many times we've attempted to process this file.</summary>
    public int AttemptCount { get; set; }

    /// <summary>If <see cref="Status"/> = Failed, the last error message.</summary>
    public string? ErrorMessage { get; set; }

    public double? ProcessingTimeSec { get; set; }

    // ── GEMINI TOKEN USAGE (per-file copy of AnalysisResult.*TokenCount) ──
    // Duplicated here so cost / quota dashboards can group by source folder
    // or officer without joining through Recording → AnalysisResult.
    public int PromptTokenCount { get; set; }
    public int CandidatesTokenCount { get; set; }
    public int TotalTokenCount { get; set; }
}

/// <summary>String constants to keep status values consistent across the codebase.</summary>
public static class ProcessingStatus
{
    public const string Pending    = "PENDING";
    public const string Processing = "PROCESSING";
    public const string Completed  = "COMPLETED";
    public const string Failed     = "FAILED";
}
