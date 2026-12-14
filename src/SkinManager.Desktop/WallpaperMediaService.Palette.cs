using System.IO;
using System.Text.Json.Nodes;
using SkiaSharp;

namespace SkinManager.Desktop;

internal static partial class WallpaperMediaService
{
    private static async Task DressWallpaperAsync(SkinDraft draft, byte[] bytes, string? scheme, CancellationToken token)
    {
        var manifest = draft.Manifest;
        var path = manifest["background"]!["image"]!.GetValue<string>();
        var video = SkinPackageReader.IsSupportedVideoPath(path);
        byte[]? image = video ? null : bytes;
        if (video && CanTranscode)
        {
            // Work from the final media so a trimmed clip never gets the original video's opening frame.
            var job = Directory.CreateTempSubdirectory("SkinManager-Cover-");
            try
            {
                var input = Path.Combine(job.FullName, "source" + Path.GetExtension(path));
                var output = Path.Combine(job.FullName, "cover.jpg");
                await File.WriteAllBytesAsync(input, bytes, token).ConfigureAwait(false);
                await RunAsync("ffmpeg.exe", [
                    "-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file",
                    "-format_whitelist", Formats, "-i", input, "-map", "0:v:0", "-an", "-sn", "-dn",
                    "-map_metadata", "-1", "-vf",
                    "scale='min(iw,640)':'min(ih,640)':force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1,thumbnail=24",
                    "-frames:v", "1", "-q:v", "3", "-n", output
                ], null, token).ConfigureAwait(false);
                image = await File.ReadAllBytesAsync(output, token).ConfigureAwait(false);
                draft.SetVideoCover(image);
            }
            finally { job.Delete(true); }
        }

        token.ThrowIfCancellationRequested();
        var preferred = scheme is null ? (SKColor?)null : SKColor.Parse(scheme);
        var foundation = preferred ?? SKColor.Parse("#6587A5");
        var (baseColor, accent) = image is null ? (foundation, foundation) : SampleColors(image);
        var primary = manifest["appearance"]!.GetValue<string>() == "dark" ? SkinAppearance.Dark : SkinAppearance.Light;
        var alternate = primary == SkinAppearance.Dark ? SkinAppearance.Light : SkinAppearance.Dark;
        SkinCreation.AddAppearance(draft, alternate);
        var patch = manifest["variants"]![alternate == SkinAppearance.Dark ? "dark" : "light"]!;
        ApplyPalette(manifest, primary, baseColor, accent, preferred);
        ApplyPalette(patch, alternate, baseColor, accent, preferred);
        _ = draft.BuildPackage();
    }

    private static (SKColor Base, SKColor Accent) SampleColors(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes, writable: false))
            ?? throw new InvalidDataException(AppLocalization.Get("无法解码背景图片。"));
        var size = codec.GetScaledDimensions(Math.Min(1f, 128f / Math.Max(codec.Info.Width, codec.Info.Height)));
        using var bitmap = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height))
            ?? throw new InvalidDataException(AppLocalization.Get("无法解码背景图片。"));
        var bins = new (int Weight, int R, int G, int B)[512];
        for (var y = 0; y < bitmap.Height; y += Math.Max(1, bitmap.Height / 80))
        for (var x = 0; x < bitmap.Width; x += Math.Max(1, bitmap.Width / 80))
        {
            var p = bitmap.GetPixel(x, y);
            ref var bin = ref bins[(p.Red >> 5) << 6 | (p.Green >> 5) << 3 | (p.Blue >> 5)];
            bin.Weight += p.Alpha;
            bin.R += p.Red * p.Alpha;
            bin.G += p.Green * p.Alpha;
            bin.B += p.Blue * p.Alpha;
        }

        var dominant = SKColors.Gray;
        var accent = SKColors.Gray;
        var maxWeight = 0;
        double maxScore = 0;
        foreach (var (weight, r, g, b) in bins)
        {
            if (weight == 0) continue;
            var color = new SKColor((byte)(r / weight), (byte)(g / weight), (byte)(b / weight));
            if (weight > maxWeight) (maxWeight, dominant) = (weight, color);
            var chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            var score = Math.Sqrt(weight) * (8 + chroma / weight);
            if (score > maxScore) (maxScore, accent) = (score, color);
        }
        return (dominant, accent);
    }

    private static void ApplyPalette(JsonNode node, SkinAppearance appearance, SKColor dominant, SKColor accent, SKColor? preferred)
    {
        var dark = appearance == SkinAppearance.Dark;
        var paper = dark ? SKColors.Black : SKColors.White;
        var ink = dark ? SKColors.White : SKColors.Black;
        var tint = Mix(Mix(dominant, accent, .32), SKColors.Gray, .2);
        var window = Mix(paper, tint, dark ? .16 : .09);
        var bubble = Mix(paper, tint, dark ? .24 : .16);
        var text = Mix(ink, tint, .13);
        // Some projects set schemeColor to the backdrop itself, e.g. black on black.
        if (preferred is { } theme && ColorPickerMath.Contrast(Rgb(theme), Rgb(window)) < 2)
            preferred = null;
        var link = Readable(preferred ?? accent, bubble, ink, 4.5);
        var tokens = node["tokens"]!;
        tokens["color.surface.window"] = Hex(window);
        tokens["color.surface.sidebar"] = Hex(Mix(paper, tint, .12));
        tokens["color.surface.input"] = Hex(Mix(paper, tint, dark ? .21 : .14));
        tokens["color.surface.elevated"] = Hex(Mix(paper, tint, dark ? .23 : .035));
        tokens["color.surface.userMessage"] = Hex(bubble);
        tokens["color.surface.assistantMessage"] = Hex(Mix(paper, tint, dark ? .15 : .05));
        tokens["color.surface.code"] = Hex(Mix(paper, tint, dark ? .09 : .13));
        tokens["color.text.primary"] = Hex(text);
        tokens["color.text.secondary"] = Hex(Readable(Mix(text, window, .33), bubble, ink, 4.5));
        tokens["color.text.disabled"] = Hex(Readable(Mix(text, window, .5), bubble, ink, 3));
        tokens["color.text.link"] = Hex(link);
        tokens["color.accent"] = Hex(preferred ?? link);
        tokens["color.border.default"] = Hex(Mix(window, text, .23));
        tokens["color.border.focus"] = Hex(link);
        tokens["color.border.error"] = dark ? "#FF9595" : "#AA2334";
        var brightness = (.2126 * dominant.Red + .7152 * dominant.Green + .0722 * dominant.Blue) / 255;
        node["background"]!["overlayOpacity"] = Math.Round(.16 + .46 * (dark ? brightness : 1 - brightness), 2);
    }

    private static string Hex(SKColor color) => $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
    private static CssRgba Rgb(SKColor color) => new(color.Red, color.Green, color.Blue, color.Alpha);

    private static SKColor Mix(SKColor a, SKColor b, double fraction) => new(
        (byte)Math.Round(a.Red + (b.Red - a.Red) * fraction),
        (byte)Math.Round(a.Green + (b.Green - a.Green) * fraction),
        (byte)Math.Round(a.Blue + (b.Blue - a.Blue) * fraction));

    private static SKColor Readable(SKColor color, SKColor surface, SKColor ink, double minimum)
    {
        for (var step = 0; step < 40; step++)
        {
            var trial = Mix(color, ink, step / 40d);
            if (ColorPickerMath.Contrast(Rgb(trial), Rgb(surface)) >= minimum) return trial;
        }
        return ink;
    }
}
