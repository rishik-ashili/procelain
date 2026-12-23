using System.Text.Json;
using System.Text.Json.Serialization;

namespace Porcelain.Core;

public enum BrainKind { Off, BuiltIn, Server, Claude, Gemini }
public enum HoldKeys { ControlAlt, ControlWindows, RightControl }

/// <summary>Everything a person can change. Keys for online services are kept elsewhere, encrypted by Windows.</summary>
public sealed record Settings
{
    // Voice
    public HoldKeys HoldKeys { get; init; } = HoldKeys.ControlAlt;
    public string Microphone { get; init; } = "";
    public string SpeechModel { get; init; } = "parakeet-v3";
    public bool SpeakAnswers { get; init; } = true;
    public string Voice { get; init; } = "";
    public double VoiceRate { get; init; } = 1.1;
    public bool Sounds { get; init; } = true;

    // Dictation
    public string Vocabulary { get; init; } = Core.Vocabulary.Defaults;
    public bool Polish { get; init; } = true;
    public bool SpokenPunctuation { get; init; } = true;
    public bool TypeInTerminals { get; init; }

    // Control
    /// <summary>Points at things and answers, and never clicks or types.</summary>
    public bool GuideOnly { get; init; }
    /// <summary>When set, only this program (its .exe name without the extension) can be controlled.</summary>
    public string OnlyApp { get; init; } = "";
    public bool AskBeforeEveryAction { get; init; }
    public bool UsePointingModel { get; init; }
    public string SearchEngine { get; init; } = "Google";

    // Assistant
    public BrainKind Brain { get; init; } = BrainKind.Off;
    public string AssistantModel { get; init; } = "qwen3-vl-4b";
    public string ServerUrl { get; init; } = "http://127.0.0.1:11434/v1";
    public string ServerModel { get; init; } = "";
    public string ClaudeModel { get; init; } = "claude-opus-5-6";
    public string GeminiModel { get; init; } = "gemini-3.7-flash";
    /// <summary>Lets an online model see the names of controls and the text of the window in front.</summary>
    public bool ShareWindowOnline { get; init; }
    /// <summary>Lets an online model see a picture of the window when names and text are not enough.</summary>
    public bool SharePictureOnline { get; init; }
    public bool UseGraphicsCard { get; init; } = true;

    // App
    public bool StartAtLogin { get; init; }
    public bool ShowOrb { get; init; } = true;
    public bool SetupDone { get; init; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static Settings Load(string path)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
        catch (JsonException)
        {
            // Keep an unreadable file for the person to look at, and start from safe defaults.
            try { File.Copy(path, path + ".unreadable", overwrite: true); } catch (IOException) { }
            return new();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, path, overwrite: true);
    }

    public DictationFormat DictationFormat() =>
        new() { Vocabulary = new(Vocabulary), Polish = Polish, SpokenPunctuation = SpokenPunctuation };
}
