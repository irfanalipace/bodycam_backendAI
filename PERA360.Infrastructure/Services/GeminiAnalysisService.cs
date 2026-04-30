using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PERA360.Application.Common.Interfaces;
using PERA360.Application.Common.Models;

namespace PERA360.Infrastructure.Services;

/// <summary>
/// Calls the configured Gemini model (default: gemini-2.5-flash-lite, the
/// latest free-tier multimodal model — see GeminiOptions.Model) at
/// https://generativelanguage.googleapis.com with an inline audio file
/// + a strict response schema, then parses the structured JSON back into
/// the Application-layer DTO.
///
/// In the production flow the AnalyseVideoHandler always extracts audio
/// with ffmpeg before calling this service, so Gemini only ever sees
/// audio — never the source video. The video MIME types in
/// <see cref="GuessMimeType"/> are kept as a safety net for any
/// direct callers, but the prompt assumes audio-only.
///
/// Stays HTTP-level so we don't have to take on the Google.Cloud.AI SDK.
/// </summary>
public class GeminiAnalysisService : IGeminiAnalysisService
{
    /// <summary>
    /// Inline data is capped by Gemini at ~20 MB request size. We refuse anything
    /// over this conservative limit and tell the caller to use a smaller clip.
    /// (Future: switch to the Files API for larger uploads.)
    /// </summary>
    private const long MaxInlineBytes = 20L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly GeminiOptions _opts;
    private readonly ILogger<GeminiAnalysisService> _log;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public GeminiAnalysisService(HttpClient http, IOptions<GeminiOptions> opts, ILogger<GeminiAnalysisService> log)
    {
        _http = http;
        _opts = opts.Value;
        _log = log;
        _http.Timeout = TimeSpan.FromSeconds(_opts.TimeoutSeconds);
    }

    public async Task<GeminiAnalysisResult?> AnalyseMediaAsync(
        string mediaFilePath, string originalFilename, string officerId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_opts.ApiKey) || _opts.ApiKey.StartsWith("REPLACE"))
        {
            _log.LogError("Gemini:ApiKey is not configured — cannot analyse media");
            return null;
        }

        if (!File.Exists(mediaFilePath))
        {
            _log.LogWarning("Gemini analyse: media path {Path} does not exist", mediaFilePath);
            return null;
        }

        var size = new FileInfo(mediaFilePath).Length;
        if (size > MaxInlineBytes)
        {
            _log.LogWarning(
                "File {File} is {Size} MB — exceeds Gemini's 20 MB inline-upload limit. " +
                "Use a shorter clip or switch to the Files API.",
                originalFilename, size / (1024 * 1024));
            return null;
        }

        var mimeType = GuessMimeType(originalFilename);
        var isVideo = mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);

        var bytes = await File.ReadAllBytesAsync(mediaFilePath, ct);
        var base64 = Convert.ToBase64String(bytes);

        var requestBody = BuildRequestBody(officerId, base64, mimeType, isVideo);
        var url = $"{_opts.BaseUrl.TrimEnd('/')}/models/{_opts.Model}:generateContent?key={_opts.ApiKey}";

        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(requestBody, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(url, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("Gemini returned {Status}: {Body}", resp.StatusCode,
                    body[..Math.Min(800, body.Length)]);
                return null;
            }

            return ParseGeminiResponse(body);
        }
        catch (TaskCanceledException tex) when (!ct.IsCancellationRequested)
        {
            _log.LogError(tex, "Gemini call timed out after {Sec}s", _http.Timeout.TotalSeconds);
            return null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Gemini call failed");
            return null;
        }
    }

    /// <summary>
    /// Maps a filename extension to the MIME type Gemini expects in inlineData.
    /// Defaults to video/mp4 for unknown extensions because the new endpoint
    /// is video-first.
    /// </summary>
    private static string GuessMimeType(string filename) =>
        Path.GetExtension(filename).ToLowerInvariant() switch
        {
            ".mp4"  => "video/mp4",
            ".mov"  => "video/quicktime",
            ".webm" => "video/webm",
            ".mkv"  => "video/x-matroska",
            ".avi"  => "video/x-msvideo",
            ".3gp"  => "video/3gpp",
            ".flv"  => "video/x-flv",
            ".wmv"  => "video/x-ms-wmv",
            ".m4v"  => "video/x-m4v",
            ".wav"  => "audio/wav",
            ".mp3"  => "audio/mpeg",
            ".m4a"  => "audio/mp4",
            ".ogg"  => "audio/ogg",
            ".flac" => "audio/flac",
            _       => "video/mp4",
        };

    /// <summary>
    /// Builds a generateContent request: a single user turn with inline media + prompt.
    /// </summary>
    private static object BuildRequestBody(string officerId, string base64Data, string mimeType, bool isVideo) => new
    {
        contents = new object[]
        {
            new
            {
                role = "user",
                parts = new object[]
                {
                    new
                    {
                        inlineData = new
                        {
                            mimeType = mimeType,
                            data = base64Data,
                        }
                    },
                    new
                    {
                        text = BuildPrompt(officerId, isVideo)
                    }
                }
            }
        },
        generationConfig = new
        {
            temperature = 0.2,
            responseMimeType = "application/json",
            responseSchema = ResponseSchema(),
        }
    };

    private static string BuildPrompt(string officerId, bool isVideo)
    {
        var mediaDesc = isVideo
            ? "video clip (with audio) of a bodycam recording"
            : "audio clip of a bodycam recording";
        var visualHint = isVideo
            ? "Use both the visuals (body language, gestures, environment, presence of hand-offs / cash / paperwork) AND the audio when judging severity and violations."
            : "Base your judgement on the audio only.";

        return $$"""
            You are an audit AI for the Punjab Enforcement & Regulatory Authority (PERA).
            The media you have just received is a {{mediaDesc}} of Enforcement Officer {{officerId}}
            interacting with a citizen, mostly in Urdu/Punjabi with code-switched English.
            {{visualHint}}

            Watch/listen to the entire clip and produce a strict JSON object that conforms
            to the provided schema:

            - transcript_urdu: full transcript in Urdu script.
            - transcript_english: an accurate English translation.
            - tone_label: one of NORMAL, HARSH, ANGRY, BRIBE_TONE.
            - tone_percents: integer percentages of speaking time spent in each tone (sum ~100).
            - severity: NORMAL, WARNING, or CRITICAL — your overall judgement.
            - total_score: 0-100 risk score (higher = more concerning).
            - tone_score, kw_score: contributing sub-scores out of total_score.
            - critical_count, high_count, medium_count: count of violations of each severity.
            - emotions: integer percentages 0-100 for each category, plus dominant label and a 1-2 sentence narrative.
            - ai_assessment: 2-4 sentence professional summary of the interaction.
            - recommended_action: e.g. "No action", "Counsel officer", "Escalate to disciplinary panel".
            - violations: array of objects, one per concerning behaviour you detect.
                * type: stable code (RISHWAT, GALI, PROLONGED_SHOUTING, THREAT, INSULT, ABUSE_OF_AUTHORITY, OTHER).
                * severity: CRITICAL, HIGH, MEDIUM, or LOW.
                * label: short human-readable label.
                * description: 1-2 sentences quoting or paraphrasing the offending segment.
                * score: 0-100 contribution to the overall risk.
                * keywords_found: list of trigger words you actually heard.

            If nothing concerning happened, return severity NORMAL, total_score near 0, and an empty violations array.
            Do not include any prose outside the JSON object.
            """;
    }

    /// <summary>
    /// JSON Schema (Gemini's subset of OpenAPI 3.0) used to constrain the response.
    /// </summary>
    private static object ResponseSchema() => new
    {
        type = "OBJECT",
        properties = new Dictionary<string, object>
        {
            ["transcriptUrdu"]    = new { type = "STRING" },
            ["transcriptEnglish"] = new { type = "STRING" },
            ["toneLabel"]         = new { type = "STRING" },
            ["tonePercents"] = new
            {
                type = "OBJECT",
                properties = new Dictionary<string, object>
                {
                    ["normal"]    = new { type = "INTEGER" },
                    ["harsh"]     = new { type = "INTEGER" },
                    ["angry"]     = new { type = "INTEGER" },
                    ["bribeTone"] = new { type = "INTEGER" },
                },
            },
            ["severity"]      = new { type = "STRING" },
            ["totalScore"]    = new { type = "INTEGER" },
            ["toneScore"]     = new { type = "INTEGER" },
            ["kwScore"]       = new { type = "INTEGER" },
            ["criticalCount"] = new { type = "INTEGER" },
            ["highCount"]     = new { type = "INTEGER" },
            ["mediumCount"]   = new { type = "INTEGER" },
            ["emotions"] = new
            {
                type = "OBJECT",
                properties = new Dictionary<string, object>
                {
                    ["dominant"]     = new { type = "STRING" },
                    ["anger"]        = new { type = "INTEGER" },
                    ["frustration"]  = new { type = "INTEGER" },
                    ["contempt"]     = new { type = "INTEGER" },
                    ["intimidation"] = new { type = "INTEGER" },
                    ["fear"]         = new { type = "INTEGER" },
                    ["calm"]         = new { type = "INTEGER" },
                    ["neutral"]      = new { type = "INTEGER" },
                    ["agitation"]    = new { type = "INTEGER" },
                    ["narrative"]    = new { type = "STRING" },
                },
            },
            ["aiAssessment"]      = new { type = "STRING" },
            ["recommendedAction"] = new { type = "STRING" },
            ["violations"] = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    properties = new Dictionary<string, object>
                    {
                        ["type"]          = new { type = "STRING" },
                        ["severity"]      = new { type = "STRING" },
                        ["label"]         = new { type = "STRING" },
                        ["description"]   = new { type = "STRING" },
                        ["score"]         = new { type = "INTEGER" },
                        ["keywordsFound"] = new
                        {
                            type = "ARRAY",
                            items = new { type = "STRING" },
                        },
                    },
                },
            },
        },
        required = new[] { "severity", "totalScore", "toneLabel", "violations" },
    };

    private GeminiAnalysisResult? ParseGeminiResponse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0)
        {
            _log.LogWarning("Gemini response had no candidates: {Body}", body[..Math.Min(400, body.Length)]);
            return null;
        }

        var first = cands[0];
        if (!first.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.GetArrayLength() == 0)
        {
            _log.LogWarning("Gemini response missing content.parts");
            return null;
        }

        var sb = new StringBuilder();
        foreach (var p in parts.EnumerateArray())
            if (p.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                sb.Append(t.GetString());

        var jsonText = sb.ToString().Trim();
        if (string.IsNullOrEmpty(jsonText))
        {
            _log.LogWarning("Gemini returned empty text part");
            return null;
        }

        // Token usage — every successful generateContent response carries a
        // usageMetadata block. We persist these counts for cost / quota tracking.
        int promptTokens = 0, candidateTokens = 0, totalTokens = 0;
        if (doc.RootElement.TryGetProperty("usageMetadata", out var usage) &&
            usage.ValueKind == JsonValueKind.Object)
        {
            promptTokens    = ReadInt(usage, "promptTokenCount");
            candidateTokens = ReadInt(usage, "candidatesTokenCount");
            totalTokens     = ReadInt(usage, "totalTokenCount");

            _log.LogInformation(
                "Gemini usage: prompt={Prompt} candidates={Cand} total={Total} (model={Model})",
                promptTokens, candidateTokens, totalTokens, _opts.Model);
        }

        try
        {
            var dto = JsonSerializer.Deserialize<GeminiAnalysisDto>(jsonText, JsonOpts) ?? new GeminiAnalysisDto();
            return new GeminiAnalysisResult
            {
                Analysis             = dto,
                RawJson              = jsonText,
                ModelName            = _opts.Model,
                PromptTokenCount     = promptTokens,
                CandidatesTokenCount = candidateTokens,
                TotalTokenCount      = totalTokens,
            };
        }
        catch (JsonException jex)
        {
            _log.LogError(jex, "Failed to parse Gemini JSON: {Json}", jsonText[..Math.Min(400, jsonText.Length)]);
            return null;
        }
    }

    private static int ReadInt(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object) return 0;
        if (!obj.TryGetProperty(prop, out var v)) return 0;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
    }
}
