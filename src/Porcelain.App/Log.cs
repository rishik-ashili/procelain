using System.IO;

namespace Porcelain.App;

/// <summary>A short record of starts and problems for bug reports. What people say, type or see is never written to it.</summary>
internal static class Log
{
    public static string File { get; } = Path.Combine(Path.GetDirectoryName(Folders.Models)!, "log.txt");
    private static readonly Lock gate = new();

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            if (new FileInfo(File) is { Exists: true, Length: > 500_000 }) System.IO.File.Move(File, File + ".old", overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Write($"Porcelain {typeof(Log).Assembly.GetName().Version} on {Environment.OSVersion.Version}, {Environment.ProcessorCount} processors");
    }

    public static void Write(string line)
    {
        lock (gate) try { System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The kind of problem and where it happened. Its message is left out, because it can quote what was on screen.</summary>
    public static void Problem(Exception e) => Write($"{e.GetType().Name} 0x{e.HResult:X8}\n{e.StackTrace}");
}
