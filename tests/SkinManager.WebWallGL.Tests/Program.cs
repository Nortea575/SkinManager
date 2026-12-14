using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkinManager.Desktop;

if (args.Length != 2 || Directory.Exists(args[1]))
    throw new ArgumentException("Expected staged project.json and a new output directory");
if (!WallpaperWebRenderer.IsAvailable) throw new Exception(WallpaperWebRenderer.UnavailableReason);
var output = Directory.CreateDirectory(args[1]);
const int width = 960, height = 540, fps = 12;
foreach (var mode in new[] { "startup", "still", "clip", "cancel" })
{
    var seen = 0;
    byte[]? first = null;
    var changes = 0;
    var last = -1d;
    var duration = mode == "still" ? 0 : 2;
    using var cancellation = new CancellationTokenSource();
    if (mode == "startup") cancellation.CancelAfter(200);
    try
    {
        var version = await WallpaperWebRenderer.RenderAsync(args[0], width, height, 1100, .25, duration, fps,
            (time, bytes, token) =>
            {
                if (seen == 0 ? time != 0 : time <= last || time >= duration) throw new Exception("Unexpected timestamp");
                if (bytes.Length != width * height * 4) throw new Exception("Unexpected viewport");
                if (first == null)
                {
                    first = bytes.ToArray();
                    if (mode == "still")
                    {
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32,
                            null, first, width * 4)));
                        using var file = File.Create(Path.Combine(output.FullName, "still.png"));
                        png.Save(file);
                    }
                }
                else if (!bytes.Span.SequenceEqual(first)) changes++;
                seen++;
                last = time;
                if (mode == "cancel") cancellation.Cancel();
                return Task.CompletedTask;
            }, cancellation.Token, Console.WriteLine);
        if (mode is "cancel" or "startup" || (mode == "still" ? seen != 1 : seen < 2))
            throw new Exception("Unexpected frame count");
        Console.WriteLine($"{version} {mode} frames={seen} changed={changes} last={last:F4}");
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested && seen == (mode == "startup" ? 0 : 1))
    {
        Console.WriteLine($"{mode} cancellation passed");
    }
}
