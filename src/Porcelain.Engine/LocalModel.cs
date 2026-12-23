using System.Text;
using System.Text.Json;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Porcelain.Core;

namespace Porcelain.Engine;

/// <summary>
/// A language model that runs inside the app with llama.cpp. Its reply is held to a grammar, so it can only be
/// the JSON that was asked for. The tokens a request shares with the one before are kept, because the
/// instructions are long and never change.
/// </summary>
public sealed class LocalModel(string modelPath, string? projectorPath, bool useGraphicsCard, string name = "Built-in assistant") : IModel, IAsyncDisposable
{
    private const int ContextSize = 8192;
    private readonly SemaphoreSlim gate = new(1, 1);
    private LLamaWeights? weights;
    private LLamaContext? context;
    private MtmdWeights? projector;
    private readonly List<LLamaToken> held = [];

    public string Name => name;
    public bool Local => true;
    public bool SeesPictures => projectorPath is not null;
    public bool Loaded => weights is not null;

    private static bool configured;
    /// <summary>Must run before the first model loads, because the native library is chosen once.</summary>
    public static void Configure(bool useGraphicsCard)
    {
        if (configured) return;
        configured = true;
        NativeLibraryConfig.All.WithVulkan(useGraphicsCard).WithAutoFallback(true).WithLogCallback((level, text) =>
        {
            if (level == LLamaLogLevel.Error) System.Diagnostics.Trace.WriteLine("llama: " + text.TrimEnd());
        });
    }

    public async Task WarmUpAsync(CancellationToken stop)
    {
        await gate.WaitAsync(stop);
        try
        {
            await LoadAsync(stop);
            // Reads the instructions now, so the first request does not wait for them.
            var tokens = Tokens(Planner.Instructions, "");
            int shared = tokens.Count - 12;
            await Task.Run(() => Feed(tokens.Take(Math.Max(1, shared)).ToList(), stop), stop);
        }
        finally { gate.Release(); }
    }

    private async Task LoadAsync(CancellationToken stop)
    {
        if (context is not null) return;
        Configure(useGraphicsCard);
        var parameters = new ModelParams(modelPath)
        {
            ContextSize = ContextSize, BatchSize = 512, GpuLayerCount = useGraphicsCard ? -1 : 0,
            Threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8), BatchThreads = Math.Clamp(Environment.ProcessorCount - 1, 2, 16),
        };
        try
        {
            weights = await LLamaWeights.LoadFromFileAsync(parameters, stop);
            context = weights.CreateContext(parameters);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            weights?.Dispose();
            weights = null;
            throw new VoiceIssue("The assistant model couldn’t start. The PC may not have enough free memory for it.");
        }
    }

    private List<LLamaToken> Tokens(string system, string user)
    {
        var template = new LLamaTemplate(weights!) { AddAssistant = true };
        template.Add("system", system);
        template.Add("user", user);
        return [.. context!.Tokenize(Encoding.UTF8.GetString(template.Apply()), addBos: false, special: true)];
    }

    public async Task<string> AskAsync(ModelRequest request, CancellationToken stop)
    {
        await gate.WaitAsync(stop);
        try
        {
            await LoadAsync(stop);
            return await Task.Run(() => request.Png is null ? Answer(request, stop) : AnswerWithPicture(request, stop), stop);
        }
        finally { gate.Release(); }
    }

    private string Answer(ModelRequest request, CancellationToken stop)
    {
        var tokens = Tokens(request.System, request.Prompt);
        if (tokens.Count > ContextSize - 700) throw new VoiceIssue("There is too much on screen for this model. Try a smaller window.");
        Feed(tokens, stop);
        return Generate(tokens.Count, request, stop);
    }

    /// <summary>Reads the part of the prompt that is not already in memory. The last token is always read again.</summary>
    private void Feed(List<LLamaToken> tokens, CancellationToken stop)
    {
        int shared = 0, limit = Math.Min(held.Count, tokens.Count - 1);
        while (shared < limit && held[shared] == tokens[shared]) shared++;
        context!.NativeHandle.MemorySequenceRemove(LLamaSeqId.Zero, shared, -1);
        held.RemoveRange(shared, held.Count - shared);
        for (int at = shared; at < tokens.Count;)
        {
            stop.ThrowIfCancellationRequested();
            var batch = new LLamaBatch();
            int count = Math.Min(256, tokens.Count - at);
            for (int i = 0; i < count; i++) batch.Add(tokens[at + i], at + i, LLamaSeqId.Zero, at + i == tokens.Count - 1);
            if (context.Decode(batch) != DecodeResult.Ok) { Forget(); throw new VoiceIssue("The assistant model ran out of memory."); }
            held.AddRange(tokens.GetRange(at, count));
            at += count;
        }
    }

    private void Forget() { held.Clear(); context?.NativeHandle.MemoryClear(); }

    private string Generate(int position, ModelRequest request, CancellationToken stop)
    {
        using var sampler = new GreedySamplingPipeline { Grammar = new LLama.Sampling.Grammar(JsonGrammar.From(request.Schema), "root") };
        var decoder = new StreamingTokenDecoder(context!);
        var text = new StringBuilder();
        int limit = Math.Min(request.MaxTokens, ContextSize - position - 1);
        for (int n = 0; n < limit; n++)
        {
            stop.ThrowIfCancellationRequested();
            var token = sampler.Sample(context!.NativeHandle, -1);
            if (token.IsEndOfGeneration(weights!.Vocab)) return text.ToString();
            decoder.Add(token);
            text.Append(decoder.Read());
            var batch = new LLamaBatch();
            batch.Add(token, position + n, LLamaSeqId.Zero, true);
            if (context.Decode(batch) != DecodeResult.Ok) { Forget(); throw new VoiceIssue("The assistant model ran out of memory."); }
            held.Add(token);
        }
        throw new VoiceIssue("The assistant’s answer ran too long, so I stopped it. Try a smaller request.");
    }

    private string AnswerWithPicture(ModelRequest request, CancellationToken stop)
    {
        if (projectorPath is null) throw new VoiceIssue("This model can’t see pictures.");
        var options = MtmdContextParams.Default();
        options.UseGpu = useGraphicsCard;
        options.PrintTimings = false;
        projector ??= MtmdWeights.LoadFromFile(projectorPath, weights!, options);
        // A picture has no reusable tokens, so what was held is dropped.
        Forget();
        var template = new LLamaTemplate(weights!) { AddAssistant = true };
        if (request.System.Length > 0) template.Add("system", request.System);
        template.Add("user", (options.MediaMarker ?? "<__media__>") + "\n" + request.Prompt);
        using var picture = projector.LoadMedia(request.Png);
        projector.Tokenize(Encoding.UTF8.GetString(template.Apply()), false, true, out var chunks);
        using (chunks)
        {
            if (chunks is null) throw new VoiceIssue("The assistant model couldn’t read the picture.");
            int past = 0;
            stop.ThrowIfCancellationRequested();
            if (projector.EvaluateChunks(chunks, context!.NativeHandle, ref past, 0, (int)context.BatchSize, true) != 0)
                throw new VoiceIssue("The assistant model couldn’t read the picture.");
            string answer = Generate(past, request, stop);
            Forget();
            return answer;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try
        {
            projector?.Dispose(); context?.Dispose(); weights?.Dispose();
            projector = null; context = null; weights = null;
            held.Clear();
        }
        finally { gate.Release(); }
    }
}

/// <summary>Turns the small part of JSON Schema used here into a llama.cpp grammar, with a fixed key order and no spaces.</summary>
public static class JsonGrammar
{
    public static string From(System.Text.Json.Nodes.JsonObject schema)
    {
        var rules = new StringBuilder();
        int next = 0;
        string root = Rule(schema);
        return $"root ::= {root}\n{rules}" + """
            str ::= "\"" ch* "\""
            ch ::= [^"\\\x00-\x1F] | "\\" ["\\/bfnrt]
            int ::= "0" | [1-9] [0-9]? [0-9]? [0-9]?
            bool ::= "true" | "false"

            """.Replace("\r", "");

        string Rule(System.Text.Json.Nodes.JsonObject s)
        {
            if (s["anyOf"] is System.Text.Json.Nodes.JsonArray shapes)
                return "(" + string.Join(" | ", shapes.Select(o => Name(Rule(o!.AsObject())))) + ")";
            if (s["enum"] is System.Text.Json.Nodes.JsonArray options)
                return "(" + string.Join(" | ", options.Select(o => Quote(JsonSerializer.Serialize((string)o!)))) + ")";
            switch ((string)s["type"]!)
            {
                case "string": return "str";
                case "integer": return "int";
                case "boolean": return "bool";
                case "array":
                    string item = Name(Rule(s["items"]!.AsObject()));
                    string list = $"{item} (\",\" {item})*";
                    return s["minItems"] is null ? $"\"[\" ({list})? \"]\"" : $"\"[\" {list} \"]\"";
                default:
                    var parts = s["properties"]!.AsObject().Select((p, i) => Quote((i > 0 ? "," : "") + JsonSerializer.Serialize(p.Key) + ":") + " " + Rule(p.Value!.AsObject()));
                    return "\"{\" " + string.Join(" ", parts) + " \"}\"";
            }
        }
        string Name(string body) { string name = "r" + next++; rules.Append(name).Append(" ::= ").Append(body).Append('\n'); return name; }
        static string Quote(string literal) => "\"" + literal.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
