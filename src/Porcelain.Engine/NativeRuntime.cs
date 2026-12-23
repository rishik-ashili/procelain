using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Porcelain.Engine;

/// <summary>
/// The assistant's engine is written in C++ and needs Microsoft's Visual C++ runtime, which many PCs don't have.
/// Windows doesn't look beside the app for it when it loads the engine from a subfolder, so it is loaded here first,
/// by its full path. If the PC has a newer copy, that one is used.
/// </summary>
public static class NativeRuntime
{
    // In the order they need each other.
    private static readonly string[] Files = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "vcomp140.dll"];

    /// <summary>Returns the files that could not be loaded.</summary>
    public static IReadOnlyList<string> Load(string folder)
    {
        if (!OperatingSystem.IsWindows()) return [];
        return Files.Where(file =>
        {
            string own = Path.Combine(folder, file), system = Path.Combine(Environment.SystemDirectory, file);
            string[] order = Version(system) >= Version(own) ? [system, own] : [own, system];
            return !order.Any(path => File.Exists(path) && NativeLibrary.TryLoad(path, out _));
        }).ToList();
    }

    private static Version Version(string path)
    {
        if (!File.Exists(path)) return new(0, 0);
        var v = FileVersionInfo.GetVersionInfo(path);
        return new(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
    }
}

/// <summary>
/// A file that exists only while the graphics card is being tried. A crash in its driver closes the app without
/// an error, so the file is still there at the next start, and the card can be left alone.
/// </summary>
public sealed class CardMark(string path)
{
    private readonly Lock gate = new();
    private int users;

    public bool WasLeft { get; } = File.Exists(path);

    public IDisposable Set()
    {
        lock (gate) { if (users++ == 0) Quietly(() => File.WriteAllText(path, "")); }
        return new Use(this);
    }

    /// <summary>Call this when the app closes normally or the mark has been dealt with.</summary>
    public void Clear() { lock (gate) { users = 0; Quietly(() => File.Delete(path)); } }

    private void Release() { lock (gate) { if (users > 0 && --users == 0) Quietly(() => File.Delete(path)); } }

    private static void Quietly(Action work) { try { work(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    private sealed class Use(CardMark mark) : IDisposable
    {
        private bool done;
        public void Dispose() { if (!done) { done = true; mark.Release(); } }
    }
}

/// <summary>How many layers of a model go on the graphics card (-1 is all of them), and how much text it can hold.</summary>
public readonly record struct Fit(int Layers, int Context)
{
    public bool OnCard => Layers != 0;

    /// <summary>From fastest to smallest. A card without room for the whole model may still have room for half of it.</summary>
    public static IReadOnlyList<Fit> Choices(bool card) =>
        card ? [new(-1, 8192), new(18, 8192), new(0, 8192), new(0, 4096)] : [new(0, 8192), new(0, 4096)];

    /// <summary>Tries each choice until one works. Returns null when none did.</summary>
    public static async Task<Fit?> FirstAsync(bool card, Func<Fit, Task> open, Action<Fit, Exception> failed)
    {
        foreach (var fit in Choices(card))
        {
            try { await open(fit); return fit; }
            catch (Exception e) when (e is not (OperationCanceledException or Core.ModelIssue)) { failed(fit, e); }
        }
        return null;
    }
}
