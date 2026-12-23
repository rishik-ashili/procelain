using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Porcelain.Core;
using Porcelain.Engine;

namespace Porcelain.Tests;

public class GeminiTests
{
    private const string Key = "test-key";

    /// <summary>Stands in for Google. It gives the prepared answers in order and keeps what was sent.</summary>
    private sealed class Google(params (int Code, string Body)[] answers) : HttpMessageHandler
    {
        public List<(Uri Address, string? Key, JsonNode Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            var (code, body) = answers[Math.Min(Sent.Count, answers.Length - 1)];
            Sent.Add((request.RequestUri!, request.Headers.TryGetValues("x-goog-api-key", out var k) ? k.Single() : null, JsonNode.Parse(await request.Content!.ReadAsStringAsync(stop))!));
            return new((HttpStatusCode)code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static GeminiModel Model(HttpMessageHandler google, string name = "gemini-3.7-flash") => new(new HttpClient(google), name, Key) { Pause = TimeSpan.Zero };
    private static ModelRequest Request(byte[]? png = null) => new("Rules", "Open Notepad", Planner.Schema(), png);
    private static (int, string) Reply(string text, string reason = "STOP") => (200, new JsonObject
    {
        ["candidates"] = new JsonArray(new JsonObject
        {
            ["finishReason"] = reason,
            ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = "Let me think.", ["thought"] = true }, new JsonObject { ["text"] = text }) },
        }),
    }.ToJsonString());
    private static (int, string) Problem(int code, string status, string message, string? reason = null) => (code, new JsonObject
    {
        ["error"] = new JsonObject { ["code"] = code, ["status"] = status, ["message"] = message, ["details"] = reason is null ? new JsonArray() : new JsonArray(new JsonObject { ["reason"] = reason }) },
    }.ToJsonString());

    [Fact]
    public async Task ItAsksInGooglesFormatAndKeepsTheKeyOutOfTheAddress()
    {
        var google = new Google(Reply("""{"steps":[],"finished":true}"""));
        Assert.Equal("""{"steps":[],"finished":true}""", await Model(google).AskAsync(Request([1, 2, 3]), default));

        var (address, key, body) = Assert.Single(google.Sent);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.7-flash:generateContent", address.AbsoluteUri);
        Assert.Equal(Key, key);
        Assert.Equal("Rules", (string?)body["systemInstruction"]!["parts"]![0]!["text"]);
        Assert.Equal("AQID", (string?)body["contents"]![0]!["parts"]![0]!["inlineData"]!["data"]);
        Assert.Equal("Open Notepad", (string?)body["contents"]![0]!["parts"]![1]!["text"]);
        Assert.False((bool)body["store"]!);
        Assert.True(JsonNode.DeepEquals(Planner.Schema(), body["generationConfig"]!["responseFormat"]!["text"]!["schema"]));
    }

    [Fact]
    public void TheSchemaUsesOnlyWhatGeminiSupports()
    {
        // From Google's list for JSON Schema in the Gemini API.
        string[] known = ["type", "format", "title", "description", "enum", "items", "prefixItems", "minItems", "maxItems", "minimum", "maximum", "anyOf", "properties", "additionalProperties", "required"];
        void Check(JsonObject schema)
        {
            foreach (var (name, value) in schema)
            {
                Assert.Contains(name, known);
                if (name == "properties") foreach (var (_, p) in value!.AsObject()) Check(p!.AsObject());
                else if (value is JsonObject inner) Check(inner);
                else if (name == "anyOf") foreach (var option in value!.AsArray()) Check(option!.AsObject());
            }
        }
        Check(Planner.Schema());
    }

    [Fact]
    public async Task ItsPlanBecomesSteps()
    {
        var google = new Google(Reply("""{"steps":[{"op":"open","target":"Notepad"}],"finished":true}"""));
        var plan = await Planner.NextAsync(Model(google), new PlanContext { Request = "open Notepad" }, default);
        Assert.Contains("Notepad", Assert.IsType<Step.Act>(Assert.Single(plan.Steps).Step).Action.Summary);
    }

    [Fact]
    public void ItIsToldWhenItMayNotSeeTheWindow()
    {
        Assert.Contains("can be turned on in Porcelain’s Settings", Planner.Prompt(new() { Request = "read this page", Shared = false }));
        Assert.DoesNotContain("Settings", Planner.Prompt(new() { Request = "read this page" }));
    }

    [Theory]
    [InlineData("Gemini 3.7 Flash", "gemini-3.7-flash")]
    [InlineData(" models/gemini-3.8-flash ", "gemini-3.8-flash")]
    public void TheModelsNameCanBeWrittenAsPeopleSayIt(string typed, string name) => Assert.Equal(name, GeminiModel.Tidy(typed));

    [Theory]
    [InlineData(400, "INVALID_ARGUMENT", "API_KEY_INVALID", "accept the API key")]
    [InlineData(403, "PERMISSION_DENIED", null, "let this API key")]
    [InlineData(404, "NOT_FOUND", null, "gemini-3.7-flash")]
    [InlineData(429, "RESOURCE_EXHAUSTED", null, "limit")]
    [InlineData(400, "FAILED_PRECONDITION", null, "User location is not supported")]
    public async Task AProblemIsExplainedAfterOneRequest(int code, string status, string? reason, string says)
    {
        var google = new Google(Problem(code, status, "User location is not supported for the API use.", reason));
        var e = await Assert.ThrowsAsync<VoiceIssue>(() => Model(google).AskAsync(Request(), default));
        Assert.Contains(says, e.Message);
        Assert.Single(google.Sent);
    }

    [Fact]
    public async Task ABusyServiceGetsOneMoreTry()
    {
        var google = new Google(Problem(503, "UNAVAILABLE", "Overloaded"), Reply("{}"));
        Assert.Equal("{}", await Model(google).AskAsync(Request(), default));
        Assert.Equal(2, google.Sent.Count);

        google = new Google(Problem(503, "UNAVAILABLE", "Overloaded"));
        Assert.Contains("busy", (await Assert.ThrowsAsync<VoiceIssue>(() => Model(google).AskAsync(Request(), default))).Message);
        Assert.Equal(2, google.Sent.Count);
    }

    [Fact]
    public async Task AModelWithoutTheNewOptionsIsAskedInWords()
    {
        var google = new Google(Problem(400, "INVALID_ARGUMENT", "Thinking level is not supported for this model."), Reply("```json\n{\"finished\":true}\n```"));
        Assert.Equal("""{"finished":true}""", await Model(google).AskAsync(Request(), default));
        var body = google.Sent[1].Body;
        Assert.Null(body["generationConfig"]!["thinkingConfig"]);
        Assert.Null(body["generationConfig"]!["responseFormat"]);
        Assert.Contains("JSON Schema", (string?)body["systemInstruction"]!["parts"]![0]!["text"]);
    }

    [Theory]
    [InlineData("MAX_TOKENS", "cut off")]
    [InlineData("SAFETY", "declined")]
    [InlineData("OTHER", "Try again")]
    public async Task AnUnfinishedAnswerIsNeverUsed(string reason, string says) =>
        Assert.Contains(says, (await Assert.ThrowsAsync<VoiceIssue>(() => Model(new Google(Reply("""{"steps":[""", reason))).AskAsync(Request(), default))).Message);

    [Fact]
    public async Task ABlockedRequestOrAStrangeAnswerIsExplained()
    {
        Assert.Contains("declined", (await Assert.ThrowsAsync<VoiceIssue>(() => Model(new Google((200, """{"promptFeedback":{"blockReason":"SAFETY"}}"""))).AskAsync(Request(), default))).Message);
        Assert.Contains("couldn’t read", (await Assert.ThrowsAsync<VoiceIssue>(() => Model(new Google((200, "<html>"))).AskAsync(Request(), default))).Message);
        Assert.Contains("answer", (await Assert.ThrowsAsync<VoiceIssue>(() => Model(new Google((200, "{}"))).AskAsync(Request(), default))).Message);
    }

    [Fact]
    public async Task AnAssistantThatIsNotSetUpSaysWhatIsMissing() =>
        Assert.Equal("Enter the key.", (await Assert.ThrowsAsync<ModelIssue>(() => new UnreadyModel("Enter the key.").AskAsync(Request(), default))).Message);
}
