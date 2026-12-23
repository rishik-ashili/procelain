using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Porcelain.Core;

namespace Porcelain.Engine;

/// <summary>Any server that speaks the OpenAI chat format, such as Ollama, LM Studio, llama.cpp or an online service.</summary>
public sealed class ServerModel(HttpClient http, string url, string model, string? key) : IModel
{
    public string Name => model;
    public bool SeesPictures => true;
    public bool Local => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.IsLoopback;

    public async Task<string> AskAsync(ModelRequest request, CancellationToken stop)
    {
        if (!Uri.TryCreate(url.TrimEnd('/') + "/chat/completions", UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
            throw new VoiceIssue("The server address in Settings isn’t a web address.");
        if (address.Scheme == "http" && !address.IsLoopback && !string.IsNullOrEmpty(key))
            throw new VoiceIssue("I won’t send your key over an unencrypted connection. Use an https address.");
        JsonNode content = request.Png is null ? request.Prompt : new JsonArray(
            new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64," + Convert.ToBase64String(request.Png) } },
            new JsonObject { ["type"] = "text", ["text"] = request.Prompt });
        var body = new JsonObject
        {
            ["model"] = model, ["stream"] = false,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = request.System }, new JsonObject { ["role"] = "user", ["content"] = content }),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "reply", ["strict"] = true, ["schema"] = request.Schema.DeepClone() },
            },
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, address) { Content = JsonContent.Create(body) };
        if (!string.IsNullOrEmpty(key)) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(120));
        try
        {
            using var response = await http.SendAsync(message, limit.Token);
            if (!response.IsSuccessStatusCode)
                throw new VoiceIssue(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The model server refused the key in Settings.",
                    HttpStatusCode.NotFound => $"The server doesn’t have a model called “{model}”.",
                    HttpStatusCode.TooManyRequests => "The model server is busy. Try again in a moment.",
                    _ => $"The model server answered with error {(int)response.StatusCode}.",
                });
            var json = await response.Content.ReadFromJsonAsync<JsonNode>(limit.Token);
            return Unfenced((string?)json?["choices"]?[0]?["message"]?["content"] ?? "");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new VoiceIssue("The model server took too long to answer."); }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException)
        {
            throw new VoiceIssue(Local ? "I can’t reach the model server on this PC. Is it running?" : "I can’t reach the model server.");
        }
    }

    // Servers without schema support may wrap the JSON in a code block.
    internal static string Unfenced(string text) => text.Find(@"^\s*```(?:json)?\s*(\{[\s\S]*\})\s*```\s*$") is { } m ? m.Groups[1].Value : text;
}

/// <summary>Claude through Anthropic's API. Without a key it uses the sign-in or key already set up on this PC.</summary>
public sealed class ClaudeModel : IModel, IDisposable
{
    private readonly AnthropicClient client;
    private readonly string model;

    public ClaudeModel(string model, string? key)
    {
        this.model = model;
        client = string.IsNullOrEmpty(key) ? new AnthropicClient { Timeout = TimeSpan.FromSeconds(120) } : new AnthropicClient { ApiKey = key, Timeout = TimeSpan.FromSeconds(120) };
    }

    public string Name => model;
    public bool Local => false;
    public bool SeesPictures => true;

    public async Task<string> AskAsync(ModelRequest request, CancellationToken stop)
    {
        var content = new List<BetaContentBlockParam>();
        if (request.Png is { } png)
            content.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(png), MediaType = MediaType.ImagePng } });
        content.Add(new BetaTextBlockParam { Text = request.Prompt });
        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = 16000,
            System = request.System,
            Messages = [new BetaUserMessageParam { Content = content }],
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.Low,
                Format = new BetaJsonOutputFormat { Schema = request.Schema.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)) },
            },
            // When this model declines, the service may answer with the model it recommends for that case.
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
        };
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var reply = await client.Beta.Messages.Create(parameters, stop);
                string? reason = reply.StopReason?.Raw();
                if (reason == "schema_enforcement_failed" && attempt == 0) continue;
                if (reason == "refusal") throw new VoiceIssue("Claude declined that request.");
                if (reason != "end_turn") throw new VoiceIssue("Claude’s answer was cut off. Try a smaller request.");
                return reply.Content.Select(b => b.Value).OfType<BetaTextBlock>().LastOrDefault()?.Text ?? "";
            }
            catch (AnthropicUnauthorizedException) { throw new VoiceIssue("Claude didn’t accept the sign-in. Check the key in Settings."); }
            catch (AnthropicRateLimitException) { throw new VoiceIssue("Claude’s usage limit was reached. Try again in a moment."); }
            catch (AnthropicApiException e) { throw new VoiceIssue($"Claude couldn’t answer (error {(int)e.StatusCode})."); }
            catch (AnthropicException) { throw new VoiceIssue("I can’t reach Claude. Check the internet connection."); }
        }
    }

    public void Dispose() => client.Dispose();
}
