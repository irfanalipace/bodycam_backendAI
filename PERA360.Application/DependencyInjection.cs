using Microsoft.Extensions.DependencyInjection;
using PERA360.Application.Analysis.Commands.AnalyseVideo;
using PERA360.Application.BackgroundJobs.VideoFolderProcessing;
using PERA360.Application.CriticalIncidents;
using PERA360.Application.Officers;
using PERA360.Application.Recordings;

namespace PERA360.Application;

/// <summary>
/// Registers all Application-layer use cases and services. The WebApi project
/// only needs to call <c>services.AddApplication()</c> to wire them up.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // Use cases
        services.AddScoped<AnalyseVideoHandler>();

        // Application services
        services.AddScoped<IRecordingService, RecordingService>();
        services.AddScoped<IOfficerService, OfficerService>();
        services.AddScoped<ICriticalIncidentService, CriticalIncidentService>();

        // Background-job pipeline used by the folder-watcher hosted service.
        // The hosted service itself lives in the Api project (it needs the
        // BackgroundService base class from the Web SDK).
        services.AddScoped<IVideoFolderProcessor, VideoFolderProcessor>();

        // Read-side queries for the React "Video Processing" tab.
        services.AddScoped<IVideoProcessingService, VideoProcessingService>();

        return services;
    }
}
