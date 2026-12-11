using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Aran.Api.Modules.Assistant;

/// <summary>Status and JSON body returned by an assistant endpoint.</summary>
public sealed record AssistantReply(int StatusCode, JsonNode? Body);

/// <summary>
/// Server-side Gemini proxy for the NearFix and RescueLink chatbots.
/// The API key stays on the server (GEMINI_API_KEY); the Flutter app only sees
/// the classified result and falls back to its offline engine on any non-200.
/// </summary>
public sealed partial class GeminiAssistantService(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<GeminiAssistantService> logger)
{
    public const string DefaultModel = "gemini-2.5-flash";
    internal static readonly TimeSpan NearFixTimeout = TimeSpan.FromSeconds(7);
    internal static readonly TimeSpan RescueLinkTimeout = TimeSpan.FromMilliseconds(2200);

    private static readonly string[] RescueLinkIntents = ["overview", "requestHelp"];
    private static readonly HashSet<string> RescueLinkLanguages = ["en", "si", "ta"];

    // Keep aligned with the Flutter RescueLink classifier allowlist.
    [GeneratedRegex(
        @"^(?:(?:what is|what can i do with|how (?:do i use|does)) rescuelink(?: lk)?(?: work)?|how do i (?:ask for assistance|get started) (?:in|with) rescuelink(?: lk)?|rescuelink lk යනු කුමක්ද|rescuelink lk என்றால் என்ன)\??\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex RescueLinkQuestion();

    [GeneratedRegex(@"^[A-Za-z0-9]+(?:[._-][A-Za-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ModelName();

    private string ApiKey => (configuration["Gemini:ApiKey"]
        ?? configuration["GEMINI_API_KEY"]
        ?? configuration["GOOGLE_API_KEY"]
        ?? string.Empty).Trim();

    private string? Model
    {
        get
        {
            var raw = (configuration["Gemini:Model"] ?? configuration["GEMINI_MODEL"] ?? DefaultModel).Trim();
            return raw.Length is > 0 and <= 128 && ModelName().IsMatch(raw) ? raw : null;
        }
    }

    public bool IsConfigured => ApiKey.Length > 0 && Model is not null;

    public object Health() => new
    {
        provider = IsConfigured ? "gemini" : "unconfigured",
        model = Model ?? "invalid",
        hasApiKey = ApiKey.Length > 0
    };

    // ---------------------------------------------------------------- NearFix

    public async Task<AssistantReply> NearFixChatAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("message", out var message) ||
            message.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(message.GetString()))
        {
            return Error(StatusCodes.Status400BadRequest, "INVALID_REQUEST");
        }

        if (!IsConfigured)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "MISSING_PROVIDER_KEY");
        }

        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = NearFixPrompt.System }) },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = NearFixPrompt.BuildUserText(payload) })
            }),
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = 0.1,
                ["responseMimeType"] = "application/json"
            }
        };

        var (status, text) = await GenerateAsync(body, NearFixTimeout, requireStop: false, cancellationToken);
        if (text is null)
        {
            return Error(status, "AI_PROCESSING_ERROR");
        }

        try
        {
            if (JsonNode.Parse(text) is JsonObject result && result["intent"] is JsonValue)
            {
                logger.LogInformation("NearFix assistant: Gemini success (intent={Intent})", result["intent"]?.ToString());
                return new AssistantReply(StatusCodes.Status200OK, result);
            }
        }
        catch (JsonException)
        {
        }

        logger.LogWarning("NearFix assistant: Gemini response rejected");
        return Error(StatusCodes.Status502BadGateway, "AI_PROCESSING_ERROR");
    }

    // ------------------------------------------------------------- RescueLink

    public async Task<AssistantReply> RescueLinkClassifyAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            payload.EnumerateObject().Count() != 2 ||
            !payload.TryGetProperty("question", out var questionElement) ||
            !payload.TryGetProperty("language", out var languageElement) ||
            questionElement.ValueKind != JsonValueKind.String ||
            languageElement.ValueKind != JsonValueKind.String)
        {
            return Intent(StatusCodes.Status400BadRequest);
        }

        var question = questionElement.GetString()!;
        var language = languageElement.GetString()!;
        if (!RescueLinkQuestion().IsMatch(question) || !RescueLinkLanguages.Contains(language))
        {
            return Intent(StatusCodes.Status400BadRequest);
        }

        if (!IsConfigured)
        {
            return Intent(StatusCodes.Status503ServiceUnavailable);
        }

        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject
                {
                    ["text"] = "Classify the RescueLink LK FAQ question. Use requestHelp for how to request assistance through the app. Use overview for general questions about the app or getting started. Return only the intent ID as a JSON string."
                })
            },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject
                {
                    ["text"] = JsonSerializer.Serialize(new { question, language })
                })
            }),
            ["generationConfig"] = new JsonObject
            {
                ["responseMimeType"] = "application/json",
                ["responseJsonSchema"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray(RescueLinkIntents.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray())
                }
            }
        };

        var (status, text) = await GenerateAsync(body, RescueLinkTimeout, requireStop: true, cancellationToken);
        if (text is null)
        {
            return Intent(status);
        }

        try
        {
            if (JsonNode.Parse(text) is JsonValue value &&
                value.TryGetValue<string>(out var intent) &&
                RescueLinkIntents.Contains(intent))
            {
                logger.LogInformation("RescueLink assistant: Gemini success");
                return Intent(StatusCodes.Status200OK, intent);
            }
        }
        catch (JsonException)
        {
        }

        logger.LogWarning("RescueLink assistant: Gemini intent rejected");
        return Intent(StatusCodes.Status502BadGateway);
    }

    // ---------------------------------------------------------------- Gemini

    private async Task<(int Status, string? Text)> GenerateAsync(
        JsonObject body,
        TimeSpan timeout,
        bool requireStop,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://generativelanguage.googleapis.com/v1beta/models/{Model}:generateContent");
        request.Headers.Add("x-goog-api-key", ApiKey);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        try
        {
            using var response = await httpClient.SendAsync(request, timeoutSource.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                logger.LogWarning("Gemini HTTP {Status} (model={Model})", (int)response.StatusCode, Model);
                return (StatusCodes.Status502BadGateway, null);
            }

            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(timeoutSource.Token),
                cancellationToken: timeoutSource.Token);

            if (!document.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() < 1 ||
                (requireStop && candidates.GetArrayLength() != 1))
            {
                return (StatusCodes.Status502BadGateway, null);
            }

            var candidate = candidates[0];
            if (requireStop &&
                (!candidate.TryGetProperty("finishReason", out var finish) || finish.GetString() != "STOP"))
            {
                return (StatusCodes.Status502BadGateway, null);
            }

            if (!candidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array ||
                parts.GetArrayLength() < 1 ||
                (requireStop && parts.GetArrayLength() != 1) ||
                !parts[0].TryGetProperty("text", out var text) ||
                text.ValueKind != JsonValueKind.String)
            {
                return (StatusCodes.Status502BadGateway, null);
            }

            return (StatusCodes.Status200OK, text.GetString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Gemini request timed out");
            return (StatusCodes.Status504GatewayTimeout, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            logger.LogWarning("Gemini request failed ({Error})", ex.GetType().Name);
            return (StatusCodes.Status502BadGateway, null);
        }
    }

    private static AssistantReply Error(int status, string error) =>
        new(status, new JsonObject { ["error"] = error });

    private static AssistantReply Intent(int status, string? intent = null) =>
        new(status, new JsonObject { ["intent"] = intent });
}
