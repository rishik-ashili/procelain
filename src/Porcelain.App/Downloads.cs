using Porcelain.Core;
using Porcelain.Engine;

namespace Porcelain.App;

/// <summary>Model downloads. They go on when the settings window is closed.</summary>
internal sealed class Downloads(ModelStore store, Action<ModelPack> finished)
{
    private readonly Dictionary<string, (double Done, CancellationTokenSource Stop)> running = [];
    private readonly Dictionary<string, string> problems = [];

    public event Action? Changed;
    public double? Progress(ModelPack pack) => running.TryGetValue(pack.Id, out var r) ? r.Done : null;
    public string? Problem(ModelPack pack) => problems.GetValueOrDefault(pack.Id);

    public async void Start(ModelPack pack)
    {
        if (running.ContainsKey(pack.Id)) return;
        using var stop = new CancellationTokenSource();
        problems.Remove(pack.Id);
        running[pack.Id] = (0, stop);
        Changed?.Invoke();
        int shown = -1;
        var progress = new Progress<double>(done =>
        {
            if (!running.ContainsKey(pack.Id) || (int)(done * 200) == shown) return;
            shown = (int)(done * 200);
            running[pack.Id] = (done, stop);
            Changed?.Invoke();
        });
        bool ready = false;
        // Checking a file's hash takes seconds of processor time, so all of it stays off the interface thread.
        try { await Task.Run(() => store.DownloadAsync(pack, progress, stop.Token)); ready = true; }
        catch (OperationCanceledException) { }
        catch (Exception e) { problems[pack.Id] = e is VoiceIssue ? e.Message : "The download failed: " + e.Message.Abbreviated(200); }
        running.Remove(pack.Id);
        if (ready) finished(pack);
        Changed?.Invoke();
    }

    public void Cancel(ModelPack pack) { if (running.TryGetValue(pack.Id, out var r)) r.Stop.Cancel(); }
}
