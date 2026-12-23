using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Porcelain.Core;

namespace Porcelain.Engine;

/// <summary>Gemini through Google's API, with a key from Google AI Studio.</summary>
public sealed class GeminiModel(HttpClient http, string model, string key) : IModel
{
    private const string Service = "https://generativelanguage.googleapis.com/v1beta/models/";
    private readonly string model = Tidy(model);

    /// <summary>How long to wait before a second try when the service is busy.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(1.5);
    public string Name => model;
    public bool Local => false;
    public bool SeesPictures => true;

    /// <summary>"Gemini 3.7 Flash" and "models/gemini-3.7-flash" both mean gemini-3.7-flash.</summary>
    public static string Tidy(string name) => name.Trim().ToLowerInvariant().Sub(@"^models/", "").Sub(@"\s+", "-");

    public async Task<string> AskAsync(ModelRequest request, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        bool plain = false, waited = false;
        try
        {
            while (true)
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, Service + Uri.EscapeDataString(model) + ":generateContent") { Content = JsonContent.Create(Body(request, plain)) };
                message.Headers.Add("x-goog-api-key", key);
                using var response = await http.SendAsync(message, limit.Token);
                if (response.IsSuccessStatusCode) return Answer(await response.Content.ReadFromJsonAsync<JsonNode>(limit.Token));

                var (status, reason, said) = await ProblemAsync(response, limit.Token);
                LocalModel.Note?.Invoke($"Gemini ({model}) answered {(int)response.StatusCode} {status} {reason}: {said.Replace(key, "…").Abbreviated(300)}");
                if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError && !waited)
                {
                    waited = true;
                    await Task.Delay(Pause, limit.Token);
                    continue;
                }
                bool badKey = reason.StartsWith("API_KEY", StringComparison.Ordinal);
                // Some models don't know every option. The format can be asked for in words instead.
                if (response.StatusCode == HttpStatusCode.BadRequest && status == "INVALID_ARGUMENT" && !badKey && !plain) { plain = true; continue; }
                throw new VoiceIssue(response.StatusCode switch
                {
                    _ when badKey => "Gemini didn’t accept the API key. Check it in Settings, under Assistant.",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Google didn’t let this API key use Gemini. Check the key in Google AI Studio.",
                    HttpStatusCode.NotFound => $"Google doesn’t have a model called “{model}”. Check its name in Settings, under Assistant.",
                    HttpStatusCode.TooManyRequests => "This Gemini key has reached its limit for now. Wait a minute and try again. Free keys have a low limit.",
                    HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError => "Gemini is busy. Try again in a moment.",
                    _ => "Gemini couldn’t answer: " + (said.Length > 0 ? said.Abbreviated(160) : $"error {(int)response.StatusCode}."),
                });
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new VoiceIssue("Gemini took too long to answer."); }
        catch (HttpRequestException) { throw new VoiceIssue("I can’t reach Gemini. Check the internet connection."); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new VoiceIssue("Gemini sent an answer I couldn’t read. Try again."); }
    }

    private static JsonObject Body(ModelRequest request, bool plain)
    {
        var parts = new JsonArray();
        if (request.Png is { } png) parts.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = "image/png", ["data"] = Convert.ToBase64String(png) } });
        parts.Add(new JsonObject { ["text"] = request.Prompt });
        string system = plain ? $"{request.System}\n\nReply with one JSON object that follows this JSON Schema:\n{request.Schema.ToJsonString()}" : request.System;
        // The limit covers thinking as well as the answer.
        var options = new JsonObject { ["maxOutputTokens"] = 8192 };
        if (plain) options["responseMimeType"] = "application/json";
        else
        {
            options["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = "LOW" };
            options["responseFormat"] = new JsonObject { ["text"] = new JsonObject { ["mimeType"] = "APPLICATION_JSON", ["schema"] = request.Schema.DeepClone() } };
        }
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = options,
        };
        // Asks Google not to keep the request in the project's log.
        if (!plain) body["store"] = false;
        return body;
    }

    private static string Answer(JsonNode? json)
    {
        if (json?["promptFeedback"]?["blockReason"] is not null) throw new VoiceIssue("Gemini declined that request.");
        var candidate = json?["candidates"]?[0];
        string text = string.Concat((candidate?["content"]?["parts"]?.AsArray() ?? []).Where(p => (bool?)p?["thought"] != true).Select(p => (string?)p?["text"]));
        return (string?)candidate?["finishReason"] switch
        {
            "STOP" or null when text.Length > 0 => ServerModel.Unfenced(text),
            "MAX_TOKENS" => throw new VoiceIssue("Gemini’s answer was cut off. Try a smaller request."),
            "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION" => throw new VoiceIssue("Gemini declined that request."),
            _ => throw new VoiceIssue("Gemini didn’t give an answer. Try again."),
        };
    }

    private static async Task<(string Status, string Reason, string Said)> ProblemAsync(HttpResponseMessage response, CancellationToken stop)
    {
        try
        {
            var error = (await response.Content.ReadFromJsonAsync<JsonNode>(stop))?["error"];
            string reason = (error?["details"]?.AsArray() ?? []).Select(d => (string?)d?["reason"]).FirstOrDefault(r => r is not null) ?? "";
            return ((string?)error?["status"] ?? "", reason, (string?)error?["message"] ?? "");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return ("", "", ""); }
    }
}

/// <summary>Stands in for an assistant that was chosen but still needs something, so that a request says what is missing.</summary>
public sealed class UnreadyModel(string missing) : IModel
{
    public string Name => "not ready";
    public bool Local => true;
    public bool SeesPictures => false;
    public Task<string> AskAsync(ModelRequest request, CancellationToken stop) => throw new ModelIssue(missing);
}
