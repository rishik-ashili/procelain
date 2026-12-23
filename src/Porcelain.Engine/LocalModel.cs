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
public sealed class LocalModel(string modelPath, string? projectorPath, bool useGraphicsCard, string name = "Built-in assistant", CardMark? mark = null) : IModel, IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private LLamaWeights? weights;
    private LLamaContext? context;
    private MtmdWeights? projector;
    private readonly List<LLamaToken> held = [];
    private Fit fit;
    private bool pictureWorked;

    public string Name => name;
    public bool Local => true;
    public bool SeesPictures => projectorPath is not null;
    public bool Loaded => weights is not null;

    /// <summary>True when at least part of the model runs on the graphics card.</summary>
    public bool OnCard => Loaded && fit.OnCard && NativeApi.llama_supports_gpu_offload();
    /// <summary>True when the graphics card was tried and had no room.</summary>
    public bool CardWasFull { get; private set; }
    /// <summary>Called each time the model has been loaded.</summary>
    public Action? Started { get; set; }

    /// <summary>Receives what went wrong or how a model was started, for the log. It never contains anything the person said.</summary>
    public static Action<string>? Note { get; set; }

    private static bool configured;
    private static readonly Queue<string> errors = new();

    /// <summary>Must run before the first model loads, because the native library is chosen once.</summary>
    public static void Configure(bool useGraphicsCard)
    {
        if (configured) return;
        configured = true;
        if (NativeRuntime.Load(AppContext.BaseDirectory) is { Count: > 0 } missing) Note?.Invoke("Visual C++ runtime not loaded: " + string.Join(", ", missing));
        NativeLibraryConfig.All.WithVulkan(useGraphicsCard).WithAutoFallback(true).WithLogCallback((level, text) =>
        {
            if (level != LLamaLogLevel.Error && !(level == LLamaLogLevel.Warning && text.Contains("alloc", StringComparison.OrdinalIgnoreCase))) return;
            lock (errors) { errors.Enqueue(text.Trim()); while (errors.Count > 4) errors.Dequeue(); }
        });
    }

    public async Task WarmUpAsync(CancellationToken stop)
    {
        await gate.WaitAsync(stop);
        try
        {
            await LoadAsync(stop);
            using var trying = OnCard ? mark?.Set() : null;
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
        CardWasFull = false;
        lock (errors) errors.Clear();
        var opened = await Fit.FirstAsync(useGraphicsCard, f => OpenAsync(f, stop), (f, e) =>
        {
            Close();
            string why;
            lock (errors) { why = string.Join(" / ", errors).Replace(Path.GetDirectoryName(modelPath) ?? "\0", "…"); errors.Clear(); }
            Note?.Invoke($"{name} didn’t start with {f.Layers} layers on the graphics card and {f.Context} tokens: {e.GetType().Name}, {why}");
            if (EngineMissing(e))
                throw new ModelIssue("Windows couldn’t load the assistant’s engine. Install Microsoft’s Visual C++ runtime from https://aka.ms/vs/17/release/vc_redist.x64.exe, then start Porcelain again.");
            if (f.OnCard) CardWasFull = true;
        });
        fit = opened ?? throw new ModelIssue(NoRoom(new FileInfo(modelPath).Length + 1_700_000_000));
        Note?.Invoke($"{name} started with {fit.Layers} layers on the graphics card and {fit.Context} tokens. Graphics card in use: {OnCard}");
        Started?.Invoke();
    }

    /// <summary>
    /// True when the engine itself can't run. LLamaSharp finds that out while NativeApi starts, so it always arrives as
    /// a TypeInitializationException. Its RuntimeError alone means that a card or the PC is out of memory, which is worth another try.
    /// </summary>
    public static bool EngineMissing(Exception e) =>
        e is TypeInitializationException or DllNotFoundException or BadImageFormatException;

    private async Task OpenAsync(Fit f, CancellationToken stop)
    {
        using var trying = f.OnCard ? mark?.Set() : null;
        var parameters = new ModelParams(modelPath)
        {
            ContextSize = (uint)f.Context, BatchSize = 512, GpuLayerCount = f.Layers,
            Threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8), BatchThreads = Math.Clamp(Environment.ProcessorCount - 1, 2, 16),
        };
        weights = await LLamaWeights.LoadFromFileAsync(parameters, stop);
        context = weights.CreateContext(parameters);
        // Some cards accept the model and then have no room left to think, so try one word.
        var batch = new LLamaBatch();
        batch.Add(context.Tokenize("Hello", addBos: false)[0], 0, LLamaSeqId.Zero, true);
        if (await Task.Run(() => context.Decode(batch), stop) != DecodeResult.Ok) throw new InsufficientMemoryException();
        Forget();
    }

    private void Close()
    {
        projector?.Dispose(); context?.Dispose(); weights?.Dispose();
        projector = null; context = null; weights = null;
        held.Clear();
    }

    private static string NoRoom(long needed)
    {
        GC.Collect(0);
        var memory = GC.GetGCMemoryInfo();
        long free = Math.Max(0, memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes);
        return free < needed
            ? $"There isn’t enough free memory for the assistant model. It needs about {needed / 1e9:0.0} GB, and {free / 1e9:0.0} GB is free. Close some apps and try again."
            : "The assistant model couldn’t start. Try again, or delete it in Settings and download it again. The log says why.";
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
        if (tokens.Count > fit.Context - 700) throw new VoiceIssue("There is too much on screen for this model. Try a smaller window.");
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
        int limit = Math.Min(request.MaxTokens, fit.Context - position - 1);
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
        options.UseGpu = OnCard;
        options.PrintTimings = false;
        using var trying = OnCard && !pictureWorked ? mark?.Set() : null;
        try { projector ??= MtmdWeights.LoadFromFile(projectorPath, weights!, options); }
        catch (Exception e) when (options.UseGpu && e is not OperationCanceledException)
        {
            Note?.Invoke($"{name}: the part that sees pictures had no room on the graphics card: {e.GetType().Name}");
            options.UseGpu = false;
            projector = MtmdWeights.LoadFromFile(projectorPath, weights!, options);
        }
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
            pictureWorked = true;
            string answer = Generate(past, request, stop);
            Forget();
            return answer;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try { Close(); }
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
