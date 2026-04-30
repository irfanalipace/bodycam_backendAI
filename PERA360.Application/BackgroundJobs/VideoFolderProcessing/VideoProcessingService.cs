using Microsoft.EntityFrameworkCore;
using PERA360.Application.Common.Interfaces;
using PERA360.Domain.Entities;

namespace PERA360.Application.BackgroundJobs.VideoFolderProcessing;

/// <summary>
/// Reads from <see cref="IBodycamDbContext.ProcessedFiles"/> and joins to
/// the resulting Recording + AnalysisResult so the React "Video Processing"
/// tab can render the queue with status / score / severity / tokens in one
/// shot. Pure read-side — never writes.
/// </summary>
public class VideoProcessingService : IVideoProcessingService
{
    private readonly IBodycamDbContext _db;

    public VideoProcessingService(IBodycamDbContext db) => _db = db;

    public async Task<VideoProcessingListResult> ListAsync(
        string? status,
        string? severity,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        var q = _db.ProcessedFiles.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            var s = status.Trim().ToUpperInvariant();
            q = q.Where(p => p.Status == s);
        }

        // Order: most-recently-discovered first so the latest drops bubble up.
        q = q.OrderByDescending(p => p.DiscoveredAt);

        // Severity filter is applied through the joined Recording.AnalysisResult.
        // We do this by filtering after the join below — keep it inline so
        // EF generates a single query.
        var joined =
            from pf in q
            join rec in _db.Recordings.AsNoTracking()
                on pf.RecordingId equals rec.Id into recGrp
            from rec in recGrp.DefaultIfEmpty()
            join ar in _db.AnalysisResults.AsNoTracking()
                on (rec != null ? (long?)rec.Id : null) equals (long?)ar.RecordingId into arGrp
            from ar in arGrp.DefaultIfEmpty()
            select new { pf, rec, ar };

        if (!string.IsNullOrWhiteSpace(severity))
        {
            var sev = severity.Trim().ToUpperInvariant();
            joined = joined.Where(x => x.ar != null && x.ar.Severity == sev);
        }

        var total = await joined.CountAsync(ct);

        var rows = await joined
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new VideoProcessingListItem
            {
                Id                = x.pf.Id,
                FileName          = x.pf.FileName,
                SourceFolder      = x.pf.SourceFolder,
                FileSizeBytes     = x.pf.FileSizeBytes,
                Status            = x.pf.Status,
                DiscoveredAt      = x.pf.DiscoveredAt,
                StartedAt         = x.pf.StartedAt,
                FinishedAt        = x.pf.FinishedAt,
                ProcessingTimeSec = x.pf.ProcessingTimeSec,
                OfficerId         = x.pf.OfficerId,
                AttemptCount      = x.pf.AttemptCount,
                ErrorMessage      = x.pf.ErrorMessage,
                RecordingId       = x.pf.RecordingId,
                MediaType         = x.rec != null ? x.rec.MediaType : null,
                DurationSeconds   = x.rec != null ? (double?)x.rec.DurationSeconds : null,
                Severity          = x.ar != null ? x.ar.Severity : null,
                TotalScore        = x.ar != null ? (int?)x.ar.TotalScore : null,
                ToneLabel         = x.ar != null ? x.ar.ToneLabel : null,
                TotalTokenCount   = x.pf.TotalTokenCount,
            })
            .ToListAsync(ct);

        // Violation count is a separate query so EF doesn't need to do a
        // sub-aggregation per row in the projection above (cleaner SQL).
        var recIds = rows.Where(r => r.RecordingId.HasValue).Select(r => r.RecordingId!.Value).ToList();
        if (recIds.Count > 0)
        {
            var counts = await _db.Violations.AsNoTracking()
                .Where(v => recIds.Contains(v.RecordingId))
                .GroupBy(v => v.RecordingId)
                .Select(g => new { RecordingId = g.Key, Count = g.Count() })
                .ToListAsync(ct);

            var byRec = counts.ToDictionary(c => c.RecordingId, c => c.Count);
            foreach (var r in rows)
                if (r.RecordingId.HasValue && byRec.TryGetValue(r.RecordingId.Value, out var c))
                    r.ViolationCount = c;
        }

        return new VideoProcessingListResult
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Items = rows,
        };
    }

    public async Task<VideoProcessingDetailResult?> DetailAsync(long id, CancellationToken ct = default)
    {
        var pf = await _db.ProcessedFiles.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (pf is null) return null;

        Recording? rec = null;
        AnalysisResult? analysis = null;
        Officer? officer = null;
        List<Violation> violations = new();

        if (pf.RecordingId.HasValue)
        {
            rec = await _db.Recordings.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == pf.RecordingId.Value, ct);

            analysis = await _db.AnalysisResults.AsNoTracking()
                .FirstOrDefaultAsync(a => a.RecordingId == pf.RecordingId.Value, ct);

            violations = await _db.Violations.AsNoTracking()
                .Where(v => v.RecordingId == pf.RecordingId.Value)
                .OrderByDescending(v => v.Score)
                .ToListAsync(ct);
        }

        if (!string.IsNullOrEmpty(pf.OfficerId))
        {
            officer = await _db.Officers.AsNoTracking()
                .FirstOrDefaultAsync(o => o.Id == pf.OfficerId, ct);
        }

        return new VideoProcessingDetailResult
        {
            Id                   = pf.Id,
            FilePath             = pf.FilePath,
            FileName             = pf.FileName,
            SourceFolder         = pf.SourceFolder,
            FileSizeBytes        = pf.FileSizeBytes,
            LastWriteTimeUtc     = pf.LastWriteTimeUtc,
            Status               = pf.Status,
            DiscoveredAt         = pf.DiscoveredAt,
            StartedAt            = pf.StartedAt,
            FinishedAt           = pf.FinishedAt,
            ProcessingTimeSec    = pf.ProcessingTimeSec,
            AttemptCount         = pf.AttemptCount,
            ErrorMessage         = pf.ErrorMessage,
            OfficerId            = pf.OfficerId,
            OfficerName          = officer?.Name,
            OfficerBadge         = officer?.Badge,
            RecordingId          = pf.RecordingId,
            MediaType            = rec?.MediaType,
            DurationSeconds      = rec?.DurationSeconds,
            UploadedAt           = rec?.UploadedAt,
            ProcessedAt          = rec?.ProcessedAt,
            PromptTokenCount     = pf.PromptTokenCount,
            CandidatesTokenCount = pf.CandidatesTokenCount,
            TotalTokenCount      = pf.TotalTokenCount,
            Analysis             = analysis,
            Violations           = violations,
        };
    }
}
