using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Porcelain.App;

/// <summary>Keys for online services, encrypted by Windows so that only this account on this PC can read them.</summary>
internal static class Secrets
{
    private static string PathOf(string name) => Path.Combine(Folders.Settings, name + ".key");

    public static string? Read(string name)
    {
        try { return File.Exists(PathOf(name)) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathOf(name)), null, DataProtectionScope.CurrentUser)) : null; }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Write(string name, string value)
    {
        if (value.Trim().Length == 0) { File.Delete(PathOf(name)); return; }
        Directory.CreateDirectory(Folders.Settings);
        File.WriteAllBytes(PathOf(name), ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
    }
}

internal static class Folders
{
    public static string Settings { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Porcelain");
    public static string Models { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Porcelain", "Models");
}
