using System.Text.Json;
using System.Text.Json.Nodes;
using Porcelain.Core;

namespace Porcelain.Engine;

/// <summary>
/// Finds a described target in a picture. It is right only some of the time and can invent a place for something
/// that is not there, so a result is a suggestion the person must approve.
/// </summary>
public sealed class Pointer(IModel model)
{
    private const string Prompt = """
        Localize an element on the GUI image according to the provided target and output a click position.
         * You must output a valid JSON following the format: {'anyOf': [{'properties': {'x': {'type': 'integer'}, 'y': {'type': 'integer'}}, 'required': ['x', 'y'], 'type': 'object'}, {'properties': {'not_found': {'const': True, 'type': 'boolean'}}, 'required': ['not_found'], 'type': 'object'}]}
         * If the target is not visible on the screen, output {"not_found": true} instead.
         Your target is:

        """;

    private static readonly JsonObject Schema = JsonNode.Parse("""
        {"anyOf":[{"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"}}},{"type":"object","properties":{"not_found":{"type":"boolean"}}}]}
        """)!.AsObject();

    /// <summary>The place as fractions of the picture's width and height.</summary>
    public async Task<(double X, double Y)?> FindAsync(string target, byte[] png, CancellationToken stop)
    {
        string reply = await model.AskAsync(new("", Prompt.Replace("\r", "").TrimEnd('\n') + "\n" + target.Replace('\n', ' ').Abbreviated(200), Schema, png, 40), stop);
        using var json = JsonDocument.Parse(reply);
        return json.RootElement.TryGetProperty("x", out var x) && json.RootElement.TryGetProperty("y", out var y)
            && x.GetInt32() is >= 0 and <= 1000 and var px && y.GetInt32() is >= 0 and <= 1000 and var py ? (px / 1000.0, py / 1000.0) : null;
    }
}
