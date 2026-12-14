using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class VideoRuntimeChecks
{
    public static async Task RunAsync(string testRoot)
    {
        var browser = new WebView2();
        var window = new Window
        {
            Width = 720, Height = 480, Content = browser,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0,
            ShowActivated = false, ShowInTaskbar = false, Title = "Video background check"
        };
        window.Show();
        using var renderer = new ThemePreviewRenderer(browser, Path.Combine(testRoot, "video"), App.ReadEmbeddedBasePackage());
        try
        {
            await renderer.InitializeAsync();
            var core = browser.CoreWebView2;
            core.IsMuted = true; // Even a successful unmute test must not play on system speakers.
            var mp4 = CreatePackage("mp4");
            var webm = CreatePackage("webm");
            var gif = GifBackgroundChecks.CreatePackage(
                File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "images", "transparent-animation.gif")), "#334455");

            // Run the actual compiled script in the initial, isolated WebView document.
            await core.ExecuteScriptAsync("""
                document.head.innerHTML = '<meta http-equiv="Content-Security-Policy" content="media-src blob:">';
                document.body.innerHTML = '<div data-app-shell-frame><main data-app-shell-main-surface></main></div>';
                """);
            foreach (var package in new[] { mp4, webm })
            {
                await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(package));
                await WaitForPlaybackAsync(core.ExecuteScriptAsync);
                Require(await core.ExecuteScriptAsync("""
                    (() => {
                      const video = document.querySelector("video.skin-manager-image");
                      const previous = window.lastVideo;
                      window.lastVideo = video;
                      window.lastUrl = video.src;
                      return video.src.startsWith("blob:") && window.__SKIN_MANAGER_RUNTIME__.blobUrls.size === 1 &&
                        (!previous || !previous.isConnected && previous.paused && !previous.hasAttribute("src"));
                    })()
                    """) == "true", "Runtime releases the previous stream and keeps one Blob URL.");
                Require(await core.ExecuteScriptAsync("""
                    (() => {
                      const runtime = window.__SKIN_MANAGER_RUNTIME__;
                      const video = window.lastVideo;
                      runtime.setVideoVolume(37);
                      const audible = document.hasFocus() && navigator.userActivation.hasBeenActive;
                      const level = video.volume === .37 && video.muted === !audible;
                      runtime.setVideoVolume(0);
                      return level && video.muted && !video.paused && video.volume === 0 &&
                        video === document.querySelector('video.skin-manager-image') && video.src === window.lastUrl;
                    })()
                    """) == "true", "Skin volume changes retain the decoder and respect focus, activation and mute.");
                await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(package, userTransparency: 30));
                Require(await core.ExecuteScriptAsync("""
                    window.lastVideo === document.querySelector("video.skin-manager-image") && window.lastUrl === window.lastVideo.src
                    """) == "true", "Runtime style updates retain the playing video.");
            }
            await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(gif));
            Require(await core.ExecuteScriptAsync("""
                !window.lastVideo.isConnected && window.lastVideo.paused && !window.lastVideo.hasAttribute("src") &&
                  document.querySelector(".skin-manager-image").style.backgroundImage.includes("blob:")
                """) == "true", "Switching to GIF stops the video and restores the image layer.");
            if (WallpaperMediaService.CanTranscode)
            {
                var folder = Directory.CreateDirectory(Path.Combine(testRoot, "independent-song")).FullName;
                File.WriteAllBytes(Path.Combine(folder, "loop.mp4"), mp4.ImageBytes!);
                var manifest = Path.Combine(folder, "project.json");
                File.WriteAllText(manifest, """{"type":"video","file":"loop.mp4","title":"Loop","contentrating":"Everyone"}""");
                var project = WallpaperScanner.LoadProject(manifest);
                var clip = new WallpaperVideoOptions(.1, .4, IncludeAudio: true, SeparateAudio: true);
                var converted = await WallpaperMediaService.ConvertAsync(project, WallpaperConverter.Inspect(project).Single(),
                    null, clip, null, default);
                var withSong = converted.Draft.BuildPackage();
                await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(withSong));
                await WaitForPlaybackAsync(core.ExecuteScriptAsync);
                Require(await core.ExecuteScriptAsync("""
                    (() => {
                      const runtime = window.__SKIN_MANAGER_RUNTIME__;
                      const song = window.lastSong = document.querySelector("audio.skin-manager-soundtrack");
                      runtime.setVideoVolume(37);
                      const audible = document.hasFocus() && navigator.userActivation.hasBeenActive;
                      const ok = song.loop && song.volume === .37 && song.muted === !audible &&
                        document.querySelector("video.skin-manager-image").muted && runtime.blobUrls.size === 2;
                      runtime.setVideoVolume(0);
                      return ok && song.paused && song.muted;
                    })()
                    """) == "true", "Independent music uses the tray volume and leaves the visual stream muted.");
                await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(withSong, userTransparency: 40));
                Require(await core.ExecuteScriptAsync("window.lastSong === document.querySelector('audio.skin-manager-soundtrack')") == "true",
                    "A style change preserves the independent audio player.");
            }
            await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(mp4));
            await WaitForPlaybackAsync(core.ExecuteScriptAsync);
            if (WallpaperMediaService.CanTranscode)
                Require(await core.ExecuteScriptAsync("""
                    !window.lastSong.isConnected && !window.lastSong.hasAttribute("src") && window.lastSong.paused &&
                      window.__SKIN_MANAGER_RUNTIME__.blobUrls.size === 1
                    """) == "true", "Switching back to an ordinary video releases the separate song.");
            browser.Visibility = Visibility.Hidden;
            const string hiddenAndPaused = "document.hidden && document.querySelector('video.skin-manager-image').paused";
            for (var attempt = 0; attempt < 40 && await core.ExecuteScriptAsync(hiddenAndPaused) != "true"; attempt++)
            {
                await Task.Delay(50);
            }
            Require(await core.ExecuteScriptAsync(hiddenAndPaused) == "true", "Hidden WebViews pause the video.");
            browser.Visibility = Visibility.Visible;
            await WaitForPlaybackAsync(core.ExecuteScriptAsync);
            await core.ExecuteScriptAsync("window.beforeRemove = window.__SKIN_MANAGER_RUNTIME__; window.lastVideo = document.querySelector('video.skin-manager-image');");
            await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRemoveScript());
            Require(await core.ExecuteScriptAsync("""
                !document.querySelector(".skin-manager-runtime-background") && window.beforeRemove.blobUrls.size === 0 &&
                  window.lastVideo.paused && !window.lastVideo.hasAttribute("src")
                """) == "true", "Removing a skin releases the decoder and Blob URLs.");

            var responses = new HashSet<string>();
            core.WebResourceResponseReceived += (_, args) =>
            {
                var path = new Uri(args.Request.Uri).AbsolutePath;
                if (!path.Contains("/skin/") || !SkinPackageReader.IsSupportedVideoPath(path)) return;
                var response = args.Response;
                if (response.StatusCode == 206 && response.Headers.GetHeader("Accept-Ranges") == "bytes" &&
                    response.Headers.GetHeader("Content-Range").StartsWith("bytes 0-", StringComparison.Ordinal))
                {
                    responses.Add(response.Headers.GetHeader("Content-Type"));
                }
            };
            var options = new PreviewOptions(Appearance: "light");
            foreach (var package in new[] { mp4, webm })
            {
                Require(await renderer.DisplayPackageAsync(package, options), "Open local video skin.");
                await WaitForPlaybackAsync(renderer.ExecuteScriptAsync);
                Require(responses.Contains(SkinPackageReader.GetBackgroundMediaType(package.ImagePath!)),
                    "The offline video route serves byte ranges with its actual MIME type.");
                Require(await renderer.ExecuteScriptAsync("""
                    (() => {
                      const video = window.lastVideo = document.querySelector("video.skin-manager-image");
                      window.looped = false;
                      video.addEventListener("seeked", () => window.looped = true, { once: true });
                      return video.style.objectFit === "cover" && video.style.objectPosition === "25% 50%" &&
                        video.style.opacity === "0.7" && video.nextElementSibling.style.opacity === "0.3";
                    })()
                    """) == "true", "Preview honors fit, focus, opacity and overlay order.");
                var draft = SkinDraft.FromPackage(package);
                draft.Manifest["background"]!["fit"] = "contain";
                Require(await renderer.UpdatePackageStylesAsync(draft.BuildPackage(), options), "Change fit without navigating.");
                Require(await renderer.ExecuteScriptAsync("""
                    window.lastVideo === document.querySelector("video.skin-manager-image") && window.lastVideo.style.objectFit === "contain"
                    """) == "true", "Preview style updates retain the video element.");
                await renderer.SetBackgroundPositionModeAsync(true);
                var dragged = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnFocus(object? sender, PreviewBackgroundFocusEventArgs args)
                {
                    if (args.Phase == "end") dragged.TrySetResult(args.FocusY);
                }
                renderer.BackgroundFocusChanged += OnFocus;
                await renderer.ExecuteScriptAsync("""
                    for (const [type, y] of [["pointerdown", 400], ["pointermove", 420], ["pointerup", 420]]) {
                      document.getElementById("skin-manager-background-position-layer").dispatchEvent(new PointerEvent(type, {
                        bubbles: true, isPrimary: true, button: 0, pointerId: 1, clientX: 640, clientY: y
                      }));
                    }
                    """);
                Require(await dragged.Task.WaitAsync(TimeSpan.FromSeconds(3)) == 0.75 &&
                        await renderer.ExecuteScriptAsync("window.lastVideo.style.objectPosition") == "\"25% 75%\"",
                    "Dragging by 20px within 80px of free space moves video focus by 25%.");
                renderer.BackgroundFocusChanged -= OnFocus;
                await renderer.SetBackgroundPositionModeAsync(false);
                Require(await renderer.DisplayOriginalImageAsync(package.ImagePath!), "Open original video.");
                await WaitForPlaybackAsync(renderer.ExecuteScriptAsync);
                Require(await renderer.ExecuteScriptAsync("""
                    window.lastVideo === document.getElementById("skin-manager-original-image") &&
                      !window.lastVideo.style.opacity && !document.querySelector(".skin-manager-overlay")
                    """) == "true", "Original view removes the skin overlay and reuses the playing video.");
                Require((await GifBackgroundChecks.CaptureAnimationAsync(renderer)).FrameChanged, "Two decoded video frames differ.");
                for (var attempt = 0; attempt < 40 && await renderer.ExecuteScriptAsync("window.looped") != "true"; attempt++)
                {
                    await Task.Delay(50);
                }
                Require(await renderer.ExecuteScriptAsync("window.looped && !window.lastVideo.paused") == "true",
                    "The video wraps around and continues playing.");
                Console.WriteLine($"Verified live script, local preview, drag and original playback for {package.ImagePath}.");
            }

            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            renderer.VideoPlaybackFailed += (_, _) => failed.TrySetResult();
            core.WebResourceRequested += (_, args) =>
            {
                if (args.Request.Uri.EndsWith(".mp4", StringComparison.Ordinal))
                {
                    args.Response = core.Environment.CreateWebResourceResponse(Stream.Null, 404, "Not Found", "");
                }
            };
            Require(await renderer.DisplayPackageAsync(mp4, options), "Display a skin with an unavailable video stream.");
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(renderer.HasVideoPlaybackError && await renderer.ExecuteScriptAsync("""
                document.querySelector("video.skin-manager-image").style.visibility === "hidden"
                """) == "true", "The host receives video failures and renders the background color.");
            Require(await renderer.DisplayPackageAsync(gif, options) && !renderer.HasVideoPlaybackError,
                "Changing media clears the playback error.");
        }
        finally
        {
            window.Close();
        }
    }

    private static SkinPackage CreatePackage(string extension)
    {
        var file = $"loop.{extension}";
        var path = $"assets/视频 {file}";
        return SkinPackageReader.ReadFiles(new Dictionary<string, byte[]>
        {
            ["skin.json"] = JsonSerializer.SerializeToUtf8Bytes(new
            {
                formatVersion = 1, id = "video-check", name = "Video check", version = "1", appearance = "light",
                background = new
                {
                    image = path, fit = "cover", focusX = 0.25, focusY = 0.5, opacity = 0.7,
                    color = "#123456", overlayColor = "#112233", overlayOpacity = 0.3
                }
            }),
            [path] = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", file))
        });
    }

    private static async Task WaitForPlaybackAsync(Func<string, Task<string>> execute)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await execute("""
                (() => {
                  const video = document.querySelector("video.skin-manager-image");
                  return !!video && video.readyState >= 2 && !video.paused && video.currentTime > 0 &&
                    video.muted && video.autoplay && video.loop && !video.controls && video.playsInline &&
                    video.videoWidth === 160 && video.videoHeight === 90 && getComputedStyle(video).pointerEvents === "none";
                })()
                """) == "true") return;
            await Task.Delay(50);
        }

        var diagnostic = await execute("""
            (() => {
              const video = document.querySelector("video.skin-manager-image");
              return { hidden: document.hidden, src: video?.src, ready: video?.readyState, paused: video?.paused,
                error: video?.error?.message, width: video?.videoWidth, height: video?.videoHeight, position: video?.currentTime };
            })()
            """);
        throw new TimeoutException($"Video did not start playing. {diagnostic}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Video check failed. {message}");
    }
}
