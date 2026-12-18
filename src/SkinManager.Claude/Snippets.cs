using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkinManager.Core;
using SkinManager.Extensions;

namespace SkinManager.Claude;

internal sealed record Delivery(string Name, string Appearance, string Script, string Notes,
    byte[]? MediaFile = null, string MediaName = "");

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

    internal static Delivery FromWebFile(SkinPackage package, SkinAppearance appearance, double? transparency,
        string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".htm") || !Path.IsPathFullyQualified(path)
            || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':')
            || new DriveInfo(path).DriveType == DriveType.Network || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException(AppLocalization.IsEnglish ? "Select a local HTML file." : "请选择本地 HTML 文件，不能是链接。");
        using var file = File.OpenRead(path);
        if (file.Length is 0 or > WebWallpaper.MaxBytes)
            throw new InvalidDataException(AppLocalization.IsEnglish ? "Use a non-empty HTML file up to 512 KiB." : "HTML 文件不能为空或超过 512 KiB。");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        var html = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        return Create(package, appearance, transparency, token, web: WebWallpaper.Parse(html));
    }

    internal static Delivery Create(SkinPackage package, SkinAppearance appearance, double? transparency,
        CancellationToken token, double volume = 0, string? web = null)
    {
        var en = AppLocalization.IsEnglish;
        var mode = package.ResolveAppearance(appearance);
        var images = new List<string>();
        var paths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var mediaChars = 0;
        bool hasVideo = false;

        int Media(string path, string mime)
        {
            if (paths.TryGetValue(path, out int existing)) return existing;
            var bytes = package.Files[path];
            var url = mime switch
            {
                "image/png" or "image/jpeg" => Encode(bytes, token),
                "video/mp4" or "video/webm" or "audio/mp4" => "data:" + mime + ";base64," + Convert.ToBase64String(bytes),
                _ => throw new NotSupportedException(en
                    ? "Use PNG, JPEG, MP4 or WebM. Convert animated GIF to a video first."
                    : "支持 PNG、JPEG、MP4 和 WebM。GIF 请先转为视频。")
            };
            mediaChars += url.Length;
            var index = images.Count;
            paths.Add(path, index);
            images.Add(url);
            return index;
        }

        JsonNode Scene(SkinAppearance variant, SkinScene scene)
        {
            token.ThrowIfCancellationRequested();
            var skin = SkinResolver.Resolve(package, variant, scene, (100 - transparency) / 100);
            var style = JsonNode.Parse(SkinStyle.SerializePreviewStyle(skin))!;
            if (web != null)
            {
                style["background"] ??= new JsonObject();
                return style;
            }
            if (skin.Background?.ImagePath is not { } path) return style;
            var background = style["background"]!;
            background["image"] = Media(path, SkinPackageReader.GetBackgroundMediaType(path));
            if (SkinPackageReader.IsSupportedVideoPath(path))
            {
                hasVideo = true;
                var track = path + SkinDraft.VideoAudioSuffix;
                if (volume > 0 && package.Files.ContainsKey(track)) background["audio"] = Media(track, "audio/mp4");
            }
            return style;
        }

        object Scenes(SkinAppearance variant) => new { home = Scene(variant, SkinScene.Home), chat = Scene(variant, SkinScene.Conversation) };
        var light = Scenes(mode == SkinAppearance.Dark ? SkinAppearance.Dark : SkinAppearance.Light);
        var dark = mode == SkinAppearance.System ? Scenes(SkinAppearance.Dark) : light;
        token.ThrowIfCancellationRequested();
        var config = JsonSerializer.Serialize(new { light, dark, appearance = mode.ToString().ToLowerInvariant(), web,
            volume = hasVideo ? Math.Clamp(volume, 0, 1) : 0 });
        byte[]? sidecar = null;
        string mediaName = "";
        string media;
        // Keep the executable template small. Only a SHA-256 bound array of media URLs may be loaded externally.
        if (hasVideo && mediaChars + config.Length + Template.Length > 2 * 1024 * 1024)
        {
            sidecar = JsonSerializer.SerializeToUtf8Bytes(images);
            var digest = Convert.ToHexStringLower(SHA256.HashData(sidecar));
            mediaName = $"SM-{digest[..12]}.json";
            media = $"await ({Asset("pick.js")})(\"{digest}\", {sidecar.Length})";
        }
        else
        {
            if (mediaChars > MaxScriptBytes) throw TooLarge(en);
            media = JsonSerializer.Serialize(images);
        }
        var script = Template.Replace("__SM_DATA__", $"{{...{config},images:{media}}}");
        if (Encoding.UTF8.GetByteCount(script) > MaxScriptBytes) throw TooLarge(en);
        var label = mode switch
        {
            SkinAppearance.Light => en ? "Light" : "浅色",
            SkinAppearance.Dark => en ? "Dark" : "深色",
            _ => en ? "Auto" : "自动"
        };
        var notes = web != null
            ? en ? "Local HTML/CSS in an isolated frame. No scripts or external resources." : "本地 HTML/CSS 在隔离框架内展示，不运行脚本、不加载外部资源。"
            : hasVideo
                ? en ? $"Looping video · volume {volume:P0} at export. Playback may be muted. Media retains embedded audio and metadata."
                     : $"循环视频 · 导出音量 {volume:P0}。客户端可能限制有声播放；原视频内嵌音轨和元数据仍随资源保留。"
                : en ? "Static chat wallpaper and mapped components." : "聊天页静态壁纸及适配组件。";
        return new(package.Name + (web != null ? "-Web" : ""), label, script, notes, sidecar, mediaName);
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
