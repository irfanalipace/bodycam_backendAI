namespace PERA360.Application.BackgroundJobs.VideoFolderProcessing;

/// <summary>
/// Bound from the "VideoFolderWatcher" section of appsettings.json. Drives
/// the folder-watching background service: which folders to scan, how often,
/// and what counts as a video file.
/// </summary>
public class VideoFolderWatcherOptions
{
    public const string SectionName = "VideoFolderWatcher";

    /// <summary>Master switch. If false, the background service exits immediately at startup.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// One or more absolute folder paths to scan. Subfolders are scanned too.
    /// Example: ["C:/Pera/Inbox", "D:/CameraDrops"].
    /// </summary>
    public List<string> WatchFolders { get; set; } = new();

    /// <summary>How often (seconds) to re-scan the folders for new files. Default 30s.</summary>
    public int PollIntervalSeconds { get; set; } = 30;

    /// <summary>
    /// File extensions that count as a "video to process". Audio extensions are
    /// allowed too — the audio extractor handles both.
    /// </summary>
    public List<string> AllowedExtensions { get; set; } = new()
    {
        ".mp4", ".mov", ".webm", ".mkv", ".avi", ".3gp", ".flv", ".wmv", ".m4v",
        ".wav", ".mp3", ".m4a", ".ogg", ".flac",
    };

    /// <summary>
    /// If a file's last-write time is younger than this many seconds, skip it.
    /// Prevents picking up a file that is still being copied/written to.
    /// Default 10s.
    /// </summary>
    public int MinFileAgeSeconds { get; set; } = 10;

    /// <summary>
    /// Default officer id to attribute discoveries to when we can't determine
    /// it from filename / folder convention. The watcher first tries to read
    /// it from the filename prefix (e.g. "EO_001_clip.mp4" → "EO_001"); if no
    /// match, falls back to this value.
    /// </summary>
    public string DefaultOfficerId { get; set; } = "EO_UNKNOWN";

    /// <summary>
    /// When a previous attempt failed, retry it this many times before giving up.
    /// </summary>
    public int MaxAttempts { get; set; } = 3;
}
