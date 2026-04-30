using PERA360.Domain.Entities;

namespace PERA360.Application.BackgroundJobs.VideoFolderProcessing;

/// <summary>
/// Read-side service that powers the "Video Processing" tab in the React UI.
/// Joins ProcessedFile (the watcher's queue table) with the resulting Recording
/// + AnalysisResult so the front-end can render one row per video the
/// background watcher has seen, with status, severity, score, durations,
/// and token usage in a single call.
/// </summary>
public interface IVideoProcessingService
{
    Task<VideoProcessingListResult> ListAsync(
        string? status,
        string? severity,
        int page,
        int pageSize,
        CancellationToken ct = default);

    /// <summary>Full detail for one ProcessedFile row, including the analysis result and violations.</summary>
    Task<VideoProcessingDetailResult?> DetailAsync(long id, CancellationToken ct = default);
}

// ─── Data shapes returned to the controller ────────────────────────────────

public class VideoProcessingListResult
{
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public List<VideoProcessingListItem> Items { get; set; } = new();
}

public class VideoProcessingListItem
{
    public long Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string SourceFolder { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string Status { get; set; } = "PENDING";

    public DateTime DiscoveredAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public double? ProcessingTimeSec { get; set; }

    public string? OfficerId { get; set; }
    public int AttemptCount { get; set; }
    public string? ErrorMessage { get; set; }

    public long? RecordingId { get; set; }
    public string? MediaType { get; set; }
    public double? DurationSeconds { get; set; }

    /// <summary>"NORMAL" / "WARNING" / "CRITICAL" — null when not yet analysed.</summary>
    public string? Severity { get; set; }
    public int? TotalScore { get; set; }
    public string? ToneLabel { get; set; }
    public int? ViolationCount { get; set; }

    // Token usage (handy for cost dashboards in the list view).
    public int TotalTokenCount { get; set; }
}

public class VideoProcessingDetailResult
{
    // ProcessedFile metadata
    public long Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string SourceFolder { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public DateTime LastWriteTimeUtc { get; set; }
    public string Status { get; set; } = "PENDING";
    public DateTime DiscoveredAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public double? ProcessingTimeSec { get; set; }
    public int AttemptCount { get; set; }
    public string? ErrorMessage { get; set; }

    // Officer / recording link
    public string? OfficerId { get; set; }
    public string? OfficerName { get; set; }
    public string? OfficerBadge { get; set; }
    public long? RecordingId { get; set; }
    public string? MediaType { get; set; }
    public double? DurationSeconds { get; set; }
    public DateTime? UploadedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }

    // Token usage
    public int PromptTokenCount { get; set; }
    public int CandidatesTokenCount { get; set; }
    public int TotalTokenCount { get; set; }

    // Full analysis (transcripts, emotions, narrative, etc.) and violations.
    public AnalysisResult? Analysis { get; set; }
    public List<Violation> Violations { get; set; } = new();
}
