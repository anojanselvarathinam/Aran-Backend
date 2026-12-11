using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aran.Api.Modules.Assistant;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aran.UnitTests;

public sealed class GeminiAssistantServiceTests
{
    // Test-only placeholder, not a real key.
    private const string FakeKey = "test-gemini-key";

    private static GeminiAssistantService Service(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string? apiKey = FakeKey,
        string? model = null)
    {
        var settings = new Dictionary<string, string?>();
        if (apiKey is not null) settings["GEMINI_API_KEY"] = apiKey;
        if (model is not null) settings["GEMINI_MODEL"] = model;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new GeminiAssistantService(new HttpClient(new Stub(send)), configuration,
            NullLogger<GeminiAssistantService>.Instance);
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private static HttpResponseMessage GeminiText(string text, string finishReason = "STOP") =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(new JsonObject
            {
                ["candidates"] = new JsonArray(new JsonObject
                {
                    ["finishReason"] = finishReason,
                    ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) }
                })
            }.ToJsonString(), Encoding.UTF8, "application/json")
        };

    private static Task<HttpResponseMessage> NoCall(HttpRequestMessage _, CancellationToken __) =>
        throw new InvalidOperationException("Gemini must not be called");

    [Fact]
    public async Task NearFix_ForwardsToGeminiWithKeyHeaderAndReturnsResult()
    {
        var service = Service(async (request, token) =>
        {
            Assert.Equal(
                "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent",
                request.RequestUri!.AbsoluteUri);
            Assert.Equal(FakeKey, request.Headers.GetValues("x-goog-api-key").Single());
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            Assert.Contains("NearFix", body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>());
            Assert.Contains("My tap is leaking", body["contents"]![0]!["parts"]![0]!["text"]!.GetValue<string>());
            return GeminiText("""{"intent":"service_problem","service_id":"plumber","reply":"Which town?"}""");
        });

        var reply = await service.NearFixChatAsync(
            Json("""{"message":"My tap is leaking","current_stage":"service","language":"en"}"""),
            CancellationToken.None);

        Assert.Equal(200, reply.StatusCode);
        Assert.Equal("service_problem", reply.Body!["intent"]!.GetValue<string>());
        Assert.Equal("plumber", reply.Body!["service_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task NearFix_WithoutApiKey_Returns503SoAppUsesOfflineEngine()
    {
        var reply = await Service(NoCall, apiKey: null)
            .NearFixChatAsync(Json("""{"message":"hi"}"""), CancellationToken.None);
        Assert.Equal(503, reply.StatusCode);
    }

    [Theory]
    [InlineData("""{"message":""}""")]
    [InlineData("""{"text":"hi"}""")]
    [InlineData("""[1]""")]
    public async Task NearFix_InvalidPayload_Returns400(string json)
    {
        var reply = await Service(NoCall).NearFixChatAsync(Json(json), CancellationToken.None);
        Assert.Equal(400, reply.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "[\"no intent\"]")]
    public async Task NearFix_GeminiFailure_Returns502(HttpStatusCode status, string? text)
    {
        var service = Service((_, _) => Task.FromResult(
            text is null ? new HttpResponseMessage(status) : GeminiText(text)));
        var reply = await service.NearFixChatAsync(Json("""{"message":"hi"}"""), CancellationToken.None);
        Assert.Equal(502, reply.StatusCode);
    }

    [Fact]
    public async Task NearFix_InvalidModelSetting_TreatedAsUnconfigured()
    {
        var reply = await Service(NoCall, model: "../evil")
            .NearFixChatAsync(Json("""{"message":"hi"}"""), CancellationToken.None);
        Assert.Equal(503, reply.StatusCode);
    }

    [Fact]
    public async Task RescueLink_ReturnsOnlyApprovedIntent()
    {
        var service = Service(async (request, token) =>
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            Assert.Equal("string", body["generationConfig"]!["responseJsonSchema"]!["type"]!.GetValue<string>());
            return GeminiText("\"requestHelp\"");
        });

        var reply = await service.RescueLinkClassifyAsync(
            Json("""{"question":"how do i ask for assistance in rescuelink lk?","language":"en"}"""),
            CancellationToken.None);

        Assert.Equal(200, reply.StatusCode);
        Assert.Equal("""{"intent":"requestHelp"}""", reply.Body!.ToJsonString());
    }

    [Theory]
    [InlineData("""{"question":"what is rescuelink lk?","language":"fr"}""")]
    [InlineData("""{"question":"my house is flooding","language":"en"}""")]
    [InlineData("""{"question":"what is rescuelink lk?\n","language":"en"}""")]
    [InlineData("""{"question":"what is rescuelink lk?","language":"en","extra":1}""")]
    public async Task RescueLink_RejectsUnapprovedInputWithoutCallingGemini(string json)
    {
        var reply = await Service(NoCall).RescueLinkClassifyAsync(Json(json), CancellationToken.None);
        Assert.Equal(400, reply.StatusCode);
        Assert.Equal("""{"intent":null}""", reply.Body!.ToJsonString());
    }

    [Theory]
    [InlineData("\"somethingElse\"", "STOP")]
    [InlineData("\"overview\"", "MAX_TOKENS")]
    public async Task RescueLink_RejectsUnexpectedGeminiOutput(string text, string finishReason)
    {
        var service = Service((_, _) => Task.FromResult(GeminiText(text, finishReason)));
        var reply = await service.RescueLinkClassifyAsync(
            Json("""{"question":"what is rescuelink lk?","language":"ta"}"""), CancellationToken.None);
        Assert.Equal(502, reply.StatusCode);
    }

    [Fact]
    public async Task RescueLink_Timeout_Returns504()
    {
        var service = Service(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var reply = await service.RescueLinkClassifyAsync(
            Json("""{"question":"what is rescuelink lk?","language":"en"}"""), CancellationToken.None);
        Assert.Equal(504, reply.StatusCode);
    }

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }
}
