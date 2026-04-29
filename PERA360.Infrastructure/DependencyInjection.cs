using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PERA360.Application.Common.Interfaces;
using PERA360.Infrastructure.Persistence;
using PERA360.Infrastructure.Services;

namespace PERA360.Infrastructure;

/// <summary>
/// Wires up DbContext, EF Core and the Gemini HTTP client.
/// The WebApi project only needs to call <c>services.AddInfrastructure(configuration)</c>.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        // ── EF Core + MSSQL ─────────────────────────────────────────────
        var connStr = config.GetConnectionString("MsSql")
            ?? throw new InvalidOperationException("ConnectionStrings:MsSql is not set");

        services.AddDbContext<BodycamDbContext>(opt =>
            opt.UseSqlServer(connStr,
                sql => sql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorNumbersToAdd: null)));

        // Application code depends on IBodycamDbContext, not the concrete class.
        services.AddScoped<IBodycamDbContext>(sp => sp.GetRequiredService<BodycamDbContext>());

        // ── Gemini client (default model: 2.5 Flash-Lite, audio-only inline) ──
        services.Configure<GeminiOptions>(config.GetSection(GeminiOptions.SectionName));
        services.AddHttpClient<IGeminiAnalysisService, GeminiAnalysisService>();

        // ── ffmpeg-backed audio extractor — videos are stripped to a small
        //    16 kHz mono MP3 before they ever leave this server. The Python
        //    pipeline (and Gemini behind it) only sees the audio track.
        services.Configure<FfmpegOptions>(config.GetSection(FfmpegOptions.SectionName));
        services.AddSingleton<IAudioExtractor, FfmpegAudioExtractor>();

        // ── Python ML pipeline proxy — forwards extracted audio to Flask
        //    /api/analyze/upload and returns the rich JSON response.
        services.Configure<PythonOptions>(config.GetSection(PythonOptions.SectionName));
        services.AddHttpClient<IPythonAnalysisProxyService, PythonAnalysisProxyService>();

        return services;
    }
}
