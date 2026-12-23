using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using Porcelain.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Porcelain.App;

/// <summary>Takes a picture of a window and reads the words in it on this PC. Pictures are never saved.</summary>
internal static class Picture
{
    /// <summary>A PNG of part of the screen, made smaller when needed. Scale is how many screen pixels one picture pixel covers.</summary>
    public static (byte[] Png, double Scale) Take(Box area, int longest)
    {
        int width = (int)Math.Clamp(area.Width, 1, 16000), height = (int)Math.Clamp(area.Height, 1, 16000);
        using var full = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full)) g.CopyFromScreen((int)area.X, (int)area.Y, 0, 0, full.Size, CopyPixelOperation.SourceCopy);
        double scale = Math.Max(1, Math.Max(width, height) / (double)longest);
        using var bytes = new MemoryStream();
        if (scale == 1) full.Save(bytes, ImageFormat.Png);
        else
        {
            using var small = new Bitmap(Math.Max(1, (int)(width / scale)), Math.Max(1, (int)(height / scale)), PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(full, 0, 0, small.Width, small.Height); }
            small.Save(bytes, ImageFormat.Png);
        }
        return (bytes.ToArray(), scale);
    }

    /// <summary>The words Windows can read in an area of the screen, line by line.</summary>
    public static async Task<IReadOnlyList<IReadOnlyList<(string Word, Box Bounds)>>> WordsAsync(Box area, CancellationToken stop)
    {
        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? OcrEngine.TryCreateFromLanguage(new("en-US"));
            if (engine is null) return [];
            var (png, scale) = Take(area, (int)Math.Min(OcrEngine.MaxImageDimension, 4000));
            using var stream = new MemoryStream(png).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(stop);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(stop);
            var result = await engine.RecognizeAsync(bitmap).AsTask(stop);
            return result.Lines.Select(l => (IReadOnlyList<(string, Box)>)l.Words.Select(w => (w.Text.DisplaySafe(), new Box(
                area.X + w.BoundingRect.X * scale, area.Y + w.BoundingRect.Y * scale, w.BoundingRect.Width * scale, w.BoundingRect.Height * scale))).ToList()).ToList();
        }
        // A PC without an OCR language pack simply has no words to offer.
        catch (Exception e) when (e is not OperationCanceledException) { return []; }
    }

    /// <summary>Places where the spoken words appear in the picture, as targets that can be clicked.</summary>
    public static List<ControlInfo> Find(IReadOnlyList<IReadOnlyList<(string Word, Box Bounds)>> lines, string label)
    {
        var found = new List<ControlInfo>();
        string[] wanted = label.Tokens();
        if (wanted.Length == 0) return found;
        foreach (var line in lines)
            for (int start = 0; start + wanted.Length <= line.Count; start++)
            {
                var part = line.Skip(start).Take(wanted.Length).ToList();
                if (string.Join(' ', part.Select(p => p.Word)).WordsOnly() != string.Join(' ', wanted)) continue;
                double x = part.Min(p => p.Bounds.X), y = part.Min(p => p.Bounds.Y);
                found.Add(new(found.Count + 1, string.Join(' ', part.Select(p => p.Word)), "text", new(x, y, part.Max(p => p.Bounds.Right) - x, part.Max(p => p.Bounds.Bottom) - y)));
            }
        return found;
    }
}
