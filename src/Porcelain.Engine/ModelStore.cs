using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Porcelain.Core;

namespace Porcelain.Engine;

public sealed record ModelFile(string Name, string Url, long Size, string Sha256);
public sealed record ModelPack(string Id, string Title, string About, string Credit, params ModelFile[] Files)
{
    public long Size => Files.Sum(f => f.Size);
}

/// <summary>Every model the app can download. Each file is pinned to one revision and one SHA-256 hash.</summary>
public static class Catalog
{
    private static string Hf(string repo, string revision, string file) => $"https://huggingface.co/{repo}/resolve/{revision}/{file}";

    private static readonly ModelFile Vad = new("silero_vad.onnx",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx", 643854, "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6");

    private const string V3 = "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8", V3Rev = "47ae16ffe8296c615b38407145d645adf5f9e8c0";
    private const string V2 = "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8", V2Rev = "84b478d541cdbf0c296a7ab5f1e20a6f8f998114";
    private const string Qwen4 = "Qwen/Qwen3-VL-4B-Instruct-GGUF", Qwen4Rev = "1cd86afb9a95c410a6038ab3b40d8b578c892266";
    private const string Qwen2 = "Qwen/Qwen3-VL-2B-Instruct-GGUF", Qwen2Rev = "52d6c8ffea26cc873ac5ad116f8631268d7eb503";
    private const string Deixis = "eschatialabs/Deixis-0.8B-GGUF", DeixisRev = "2c9f0741a5cc6bccd43f8b0600f1bfb6c1f94aa2";

    public static readonly ModelPack[] Speech =
    [
        new("parakeet-v3", "25 European languages", "NVIDIA Parakeet TDT 0.6B v3. Works out the language by itself.", "NVIDIA, CC BY 4.0",
            new("encoder.int8.onnx", Hf(V3, V3Rev, "encoder.int8.onnx"), 653312901, "269c3819b33395c9a85b68afa6378d76cb52ccb2f38cb9e657285c23e0a1ebe8"),
            new("decoder.int8.onnx", Hf(V3, V3Rev, "decoder.int8.onnx"), 11845274, "0222a86147299d4dee90edf95b6d13827edb42ad8b7c9cf0b2582f030937c0b5"),
            new("joiner.int8.onnx", Hf(V3, V3Rev, "joiner.int8.onnx"), 6355277, "cbd02f3696e9944970111fb439d9c3fd365a80374565f13f2b9c7007d253fc98"),
            new("tokens.txt", Hf(V3, V3Rev, "tokens.txt"), 93939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"), Vad),
        new("parakeet-v2", "English only", "NVIDIA Parakeet TDT 0.6B v2. A little more accurate in English.", "NVIDIA, CC BY 4.0",
            new("encoder.int8.onnx", Hf(V2, V2Rev, "encoder.int8.onnx"), 652282309, "92a10bd9c23936ea0566c29f963bc57c2a5df4261b6a8921c39abea66557ca8b"),
            new("decoder.int8.onnx", Hf(V2, V2Rev, "decoder.int8.onnx"), 7257753, "4d097bae3bac5c96018d5293ba39f1b657296102b142affda40378f38b020f41"),
            new("joiner.int8.onnx", Hf(V2, V2Rev, "joiner.int8.onnx"), 1739080, "77a29f3e5ac7d37074e0af465391b80f314015d5b97f0f90c6c7767f1d56f428"),
            new("tokens.txt", Hf(V2, V2Rev, "tokens.txt"), 9384, "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"), Vad),
    ];

    /// <summary>Models that understand requests in your own words. They read the window's controls, and its picture when needed.</summary>
    public static readonly ModelPack[] Assistants =
    [
        new("qwen3-vl-4b", "Standard", "Qwen3-VL 4B. Needs 8 GB of memory. Best with a graphics card.", "Alibaba Cloud, Apache 2.0",
            new("model.gguf", Hf(Qwen4, Qwen4Rev, "Qwen3VL-4B-Instruct-Q4_K_M.gguf"), 2497281664, "66358cb18bb6b3b1b6675aa412c7a88ef01d228f481184d13668e5201c730a0a"),
            new("mmproj.gguf", Hf(Qwen4, Qwen4Rev, "mmproj-Qwen3VL-4B-Instruct-Q8_0.gguf"), 453974304, "30ba2c7dd3127a4561b6cba9d13d0f711c91bdb38742e2f56d73c8cb596bd06d")),
        new("qwen3-vl-2b", "Small", "Qwen3-VL 2B. Faster on a laptop, and makes more mistakes.", "Alibaba Cloud, Apache 2.0",
            new("model.gguf", Hf(Qwen2, Qwen2Rev, "Qwen3VL-2B-Instruct-Q4_K_M.gguf"), 1107409952, "089d75c52f4b7ffc56ba998ffc50aae89fcafc755f9e7208aacca281dca6c2ae"),
            new("mmproj.gguf", Hf(Qwen2, Qwen2Rev, "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf"), 445053216, "f9a68fabba69c3b81e153367b2c7521030b0fa8bb0de400c9599c8e6725f9c82")),
    ];

    /// <summary>Finds things on the picture when a window tells Windows nothing about its controls.</summary>
    public static readonly ModelPack Pointer = new("deixis-0.8b", "Pointing model", "Deixis 0.8B. Finds unlabelled buttons in a picture of the window.", "Eschatia Labs, Apache 2.0",
        new("model.gguf", Hf(Deixis, DeixisRev, "Deixis-0.8B-Q8_0.gguf"), 811842304, "d86fc64c3b10e1d6f37450d03bc15b1ce9b10be73963effec3f691415fbaae92"),
        new("mmproj.gguf", Hf(Deixis, DeixisRev, "mmproj-Deixis-0.8B-F16.gguf"), 204987744, "9c95c816c443a52ad14aa3891b9783e3c96c69c585e1dbb3a8ece5aba03de614"));

    public static IEnumerable<ModelPack> All => [.. Speech, .. Assistants, Pointer];
}

/// <summary>Downloads models, checks every byte, and continues where it stopped after a lost connection.</summary>
public sealed class ModelStore(string root, HttpClient http)
{
    public string Folder(ModelPack pack) => Path.Combine(root, pack.Id);
    public string File(ModelPack pack, string name) => Path.Combine(Folder(pack), name);

    /// <summary>A finished file carries its final name only after its hash was checked, so its size is enough here.</summary>
    public bool Ready(ModelPack pack) => pack.Files.All(f => new FileInfo(File(pack, f.Name)) is { Exists: true } i && i.Length == f.Size);

    public void Delete(ModelPack pack) { if (Directory.Exists(Folder(pack))) Directory.Delete(Folder(pack), recursive: true); }

    public async Task DownloadAsync(ModelPack pack, IProgress<double>? progress, CancellationToken stop)
    {
        Directory.CreateDirectory(Folder(pack));
        long Have(ModelFile f) => new FileInfo(File(pack, f.Name)) is { Exists: true } i && i.Length == f.Size ? f.Size
            : new FileInfo(File(pack, f.Name) + ".part") is { Exists: true } p ? Math.Min(p.Length, f.Size) : 0;
        long needed = pack.Files.Sum(f => f.Size - Have(f));
        if (needed > 0 && Path.GetPathRoot(Path.GetFullPath(root)) is { Length: > 0 } drive && new DriveInfo(drive).AvailableFreeSpace < needed + 500_000_000)
            throw new VoiceIssue($"There isn’t enough free space on {drive}. This model needs {needed / 1e9:0.0} GB.");

        long finished = 0;
        foreach (var file in pack.Files)
        {
            string path = File(pack, file.Name);
            if (new FileInfo(path) is not { Exists: true } info || info.Length != file.Size)
            {
                for (int attempt = 1; ; attempt++)
                {
                    try { await FetchAsync(file, path + ".part", n => progress?.Report((finished + n) / (double)pack.Size), stop); break; }
                    catch (Exception e) when (e is HttpRequestException or IOException && attempt < 5 && !stop.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(attempt * 2), stop);
                    }
                    catch (Exception e) when (e is HttpRequestException or IOException)
                    {
                        throw new VoiceIssue("The download stopped. Check the internet connection and try again. It will continue from here.");
                    }
                }
                string hash;
                await using (var stream = System.IO.File.OpenRead(path + ".part"))
                    hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, stop));
                if (hash != file.Sha256)
                {
                    System.IO.File.Delete(path + ".part");
                    throw new VoiceIssue($"{file.Name} arrived damaged, so I deleted it. Please try again.");
                }
                System.IO.File.Move(path + ".part", path, overwrite: true);
            }
            finished += file.Size;
            progress?.Report(finished / (double)pack.Size);
        }
    }

    private async Task FetchAsync(ModelFile file, string part, Action<long> report, CancellationToken stop)
    {
        long have = new FileInfo(part) is { Exists: true } existing ? existing.Length : 0;
        if (have > file.Size) { System.IO.File.Delete(part); have = 0; }
        if (have == file.Size) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        response.EnsureSuccessStatusCode();
        // A server that ignores the range sends the whole file again.
        if (have > 0 && (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != have)) have = 0;
        await using var source = await response.Content.ReadAsStreamAsync(stop);
        await using var target = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20, useAsync: true);
        var buffer = new byte[1 << 20];
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            int n;
            try { n = await source.ReadAsync(buffer, idle.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("The server stopped sending."); }
            if (n == 0) break;
            have += n;
            if (have > file.Size) throw new IOException("The file is larger than expected.");
            await target.WriteAsync(buffer.AsMemory(0, n), stop);
            report(have);
        }
        if (have < file.Size) throw new IOException("The connection closed early.");
    }
}
