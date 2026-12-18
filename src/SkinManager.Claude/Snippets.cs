using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkinManager.Core;
using SkinManager.Extensions;

namespace SkinManager.Claude;

internal sealed record Delivery(string Name, string Appearance, string Script, string Notes);

internal static class Snippets
{
    private static string Asset(string name)
    {
        using var stream = typeof(Snippets).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static readonly string Theme = Asset("theme.js");
    private static readonly string Template = Asset("apply.js").Replace("__SM_THEME__", Theme);
    internal static readonly string Preview = Asset("preview.js").Replace("__SM_THEME__", Theme);
    internal static readonly string Restore = Asset("restore.js");

    // A local export budget, not a claim about a particular DevTools storage quota.
    internal const int MaxScriptBytes = 4 * 1024 * 1024;
    private const int MaxEdge = 2560;

    internal static Delivery Create(SkinPackage package, SkinAppearance appearance, double? transparency,
        CancellationToken token)
    {
        var en = AppLocalization.IsEnglish;
        var mode = package.ResolveAppearance(appearance);
        var images = new List<string>();
        var paths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var imageBytes = 0;

        JsonNode Scene(SkinAppearance variant, SkinScene scene)
        {
            token.ThrowIfCancellationRequested();
            var skin = SkinResolver.Resolve(package, variant, scene, (100 - transparency) / 100);
            var style = JsonNode.Parse(SkinStyle.SerializePreviewStyle(skin))!;
            if (skin.Background?.ImagePath is not { } path) return style;
            if (!paths.TryGetValue(path, out int index))
            {
                if (SkinPackageReader.GetBackgroundMediaType(path) is not ("image/png" or "image/jpeg"))
                    throw new NotSupportedException(en
                        ? "Claude 1.0.0 exports static PNG/JPEG or solid colors only. Select a static skin instead of GIF, video or web content."
                        : "Claude 1.0.0 仅支持纯色、PNG 和 JPEG。GIF、视频或网页皮肤请先改用静态版本。");
                var image = Encode(package.Files[path], token);
                imageBytes += image.Length;
                if (imageBytes > MaxScriptBytes) throw TooLarge(en);
                index = images.Count;
                paths.Add(path, index);
                images.Add(image);
            }
            style["background"]!["image"] = index;
            return style;
        }

        object Scenes(SkinAppearance variant) => new { home = Scene(variant, SkinScene.Home), chat = Scene(variant, SkinScene.Conversation) };
        var light = Scenes(mode == SkinAppearance.Dark ? SkinAppearance.Dark : SkinAppearance.Light);
        var dark = mode == SkinAppearance.System ? Scenes(SkinAppearance.Dark) : light;
        var data = JsonSerializer.Serialize(new { light, dark, appearance = mode.ToString().ToLowerInvariant(), images });
        var script = Template.Replace("__SM_DATA__", data);
        if (Encoding.UTF8.GetByteCount(script) > MaxScriptBytes) throw TooLarge(en);
        var label = mode switch
        {
            SkinAppearance.Light => en ? "Light" : "浅色",
            SkinAppearance.Dark => en ? "Dark" : "深色",
            _ => en ? "Auto" : "自动"
        };
        return new(package.Name, label, script, en
            ? "Static chat backgrounds and mapped components only. No sound, video, Code or Cowork layouts."
            : "仅适配聊天页静态背景及部分组件，不支持音视频、Code 或 Cowork 专属布局。");
    }

    private static InvalidDataException TooLarge(bool en) => new(en
        ? "The snippet exceeds 4 MiB. Choose one appearance or reduce the background resolution."
        : "片段超过 4 MiB。请选择单一外观或减小背景图片分辨率后重新生成。");

    private static string Encode(byte[] source, CancellationToken token)
    {
        using var input = new MemoryStream(source, writable: false);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count != 1)
            throw new InvalidDataException(AppLocalization.IsEnglish ? "Expected a static PNG or JPEG." : "仅支持静态 PNG 或 JPEG。");
        BitmapSource frame = decoder.Frames[0];
        var size = Math.Max(frame.PixelWidth, frame.PixelHeight);
        if (size > MaxEdge)
        {
            var scale = (double)MaxEdge / size;
            frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        }
        // Rebuild from pixels, never pass package bytes, metadata or local paths to the page.
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        byte[] pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        token.ThrowIfCancellationRequested();
        bool alpha = false;
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 255) { alpha = true; break; }
        var clean = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        BitmapEncoder encoder = alpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(clean));
        using var output = new MemoryStream();
        encoder.Save(output);
        return (alpha ? "data:image/png;base64," : "data:image/jpeg;base64,") +
            Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
    }
}
