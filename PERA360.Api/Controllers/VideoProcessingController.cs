using Microsoft.AspNetCore.Mvc;
using PERA360.Application.BackgroundJobs.VideoFolderProcessing;

namespace PERA360.Api.Controllers;

/// <summary>
/// Read endpoints powering the React "Video Processing" tab — surfaces the
/// folder-watcher's queue, status, and results.
/// </summary>
[ApiController]
[Route("api/video-processing")]
public class VideoProcessingController : ControllerBase
{
    private readonly IVideoProcessingService _svc;

    public VideoProcessingController(IVideoProcessingService svc) => _svc = svc;

    /// <summary>
    /// List discovered files with their processing status, severity, score
    /// and token usage. Supports pagination + status / severity filters.
    /// </summary>
    /// <param name="status">PENDING / PROCESSING / COMPLETED / FAILED — optional.</param>
    /// <param name="severity">NORMAL / WARNING / CRITICAL — optional, filters on the analysis result.</param>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? status,
        [FromQuery] string? severity,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken ct = default)
        => Ok(await _svc.ListAsync(status, severity, page, pageSize, ct));

    /// <summary>Full detail (recording + analysis + violations) for one queue row.</summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id, CancellationToken ct)
    {
        var row = await _svc.DetailAsync(id, ct);
        return row is null ? NotFound() : Ok(row);
    }
}
