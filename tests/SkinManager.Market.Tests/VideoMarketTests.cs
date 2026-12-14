using System.Text.Json.Nodes;
using SkinManager.Core;

namespace SkinManager.Market.Tests;

internal static partial class Program
{
    private static byte[] VideoFixture(string name) =>
        ReadEmbeddedPackage("SkinManager.Market.Tests.Resources.loop." + name);

    private static async Task VideoPackageMarketFlowAsync()
    {
        var cover = VideoFixture("cover.jpg");
        var audio = VideoFixture("audio.m4a");
        Check(SkinMarketClient.MinimumManagerVersionForPackage("1.0.0", ["assets/still.gif", "assets/clip.MP4"], 2) == "2.4.0" &&
              SkinMarketClient.MinimumManagerVersionForPackage("1.0.0", ["assets/clip.WEBM.AUDIO.M4A", "assets/clip.WEBM"]) == "3.1.0",
            "只读取包内路径时兼容大写扩展名，并优先使用较高的媒体最低版本");
        foreach (var (name, embedded, withCover) in new[]
                 {
                     ("silent.mp4", false, true), ("webm", false, false),
                     ("mp4", true, false), ("sound.webm", true, true)
                 })
        {
            var video = VideoFixture(name);
            var path = "loop." + name;
            var draft = SkinDraft.CreateNew("video-market", "Video");
            draft.SetBackgroundImage(video, path);
            if (withCover) draft.SetVideoCover(cover);
            var package = draft.BuildPackage();
            Check(SkinPackageReader.HasEmbeddedAudio(path, video) == embedded &&
                  package.Files.ContainsKey(package.ImagePath + SkinDraft.VideoCoverSuffix) == withCover,
                $"{name} 区分容器内音轨和可选视频封面");
            await VerifyMediaPackageAsync(package, embedded ? "3.0.0" : "2.4.0");
        }

        var mixed = SkinCreation.Create("mixed-market", "Mixed");
        mixed.Manifest["appearance"] = "system";
        mixed.SetBackgroundImage(VideoFixture("mp4"), "night.mp4");
        mixed.Manifest["variants"]!["dark"] = new JsonObject
        {
            ["background"] = mixed.Manifest["background"]!.DeepClone()
        };
        mixed.SetBackgroundImage(ReadEmbeddedGif(), "home.gif");
        var dual = mixed.BuildPackage();
        Check(dual.IsDualAppearance && dual.ImagePath!.EndsWith(".gif") && dual.BackgroundPaths.Count == 2,
            "浅色首页 GIF 之外的深色内嵌音轨同样参与投稿检查");
        await VerifyMediaPackageAsync(dual, "3.0.0");

        var conversation = SkinDraft.FromPackage(dual);
        conversation.SetBackgroundImage(VideoFixture("webm"), "chat.webm", audio);
        conversation.SetVideoCover(cover);
        conversation.Manifest["scenes"] = new JsonObject
        {
            ["conversation"] = new JsonObject { ["background"] = conversation.Manifest["background"]!.DeepClone() }
        };
        conversation.Manifest["background"] = mixed.Manifest["background"]!.DeepClone();
        var music = conversation.BuildPackage();
        Check(music.BackgroundPaths.Count == 3 && music.Files.Values.Any(bytes => bytes.AsSpan().SequenceEqual(audio)),
            "仅对话场景使用的独立 AAC 音轨和视频均随包保留");
        await VerifyMediaPackageAsync(music, "3.1.0");
        await CommunitySessionAndActionsAsync(music, CreatePackageZip(music.Files), "4.2.1", "4.2.1");
    }

    private static async Task VerifyMediaPackageAsync(SkinPackage package, string minimum)
    {
        Check(SkinMarketClient.HasSubmissionBackground(package) &&
              SkinMarketClient.MinimumManagerVersionForPackage("1.0.0", package) == minimum &&
              SkinMarketClient.MinimumManagerVersionForPackage("4.2.1", package) == "4.2.1",
            $"{package.Id} 允许投稿，最低版本 {minimum}，保留更高要求");
        var zip = CreatePackageZip(package.Files);
        await CommunitySessionAndActionsAsync(package, zip, "1.0.0", minimum);
        var item = CreateItem(package, zip) with { MinimumManagerVersion = minimum };
        var downloads = 0;
        using var client = await CreateSignedInDownloadClientAsync(_ =>
        {
            downloads++;
            return ZipResponse(zip);
        });
        var older = minimum switch
        {
            "2.4.0" => new Version(2, 3, 9),
            "3.0.0" => new Version(2, 9, 9),
            _ => new Version(3, 0, 9)
        };
        await ThrowsAsync<InvalidDataException>(() => client.DownloadPackageAsync(item, older), $"阻止低于 {minimum} 的下载");
        var downloaded = await client.DownloadPackageAsync(item, Version.Parse(minimum));
        Check(downloads == 1 && downloaded.Files.Count == package.Files.Count &&
              package.Files.All(pair => downloaded.Files[pair.Key].AsSpan().SequenceEqual(pair.Value)),
            $"{minimum} 从原始 ZIP 下载并完整保留清单、视频、封面及音轨");
    }

    private static async Task RejectInvalidMediaSubmissionsAsync()
    {
        using var client = await CreateSignedInDownloadClientAsync(_ =>
            throw new InvalidOperationException("无效投稿不应读取表单或上传。"));
        var folder = Directory.CreateTempSubdirectory("skinmanager-invalid-media-");
        try
        {
            var path = Path.Combine(folder.FullName, "package.zip");
            var submission = new SkinMarketSubmissionDraft(path, "", "", "", "1.0.0", []);
            async Task RejectAsync(IReadOnlyDictionary<string, byte[]> files, string reason)
            {
                await File.WriteAllBytesAsync(path, CreatePackageZip(files));
                await ThrowsAsync<InvalidDataException>(() => client.SubmitSkinAsync(submission), reason);
            }

            var draft = SkinCreation.Create("invalid-market", "Invalid");
            var color = draft.BuildPackage();
            Check(!SkinMarketClient.HasSubmissionBackground(color), "纯色皮肤不开放投稿");
            await RejectAsync(color.Files, "原生投稿拒绝纯色 ZIP");
            draft.SetBackgroundImage(ReadEmbeddedGif(), "valid.gif");
            var gif = draft.BuildPackage();
            Check(SkinMarketClient.HasSubmissionBackground(gif), "GIF 可单独投稿");
            var extra = new Dictionary<string, byte[]>(gif.Files) { ["assets/extra.mp4"] = VideoFixture("mp4") };
            Check(!SkinMarketClient.HasSubmissionBackground(SkinPackageReader.ReadFiles(extra)), "有图片也不能附带未引用的视频");
            await RejectAsync(extra, "拒绝未引用的视频");
            extra["assets/extra.mp4.audio.m4a"] = VideoFixture("audio.m4a");
            await RejectAsync(extra, "拒绝与音轨成对但未用于任何场景的视频");
            extra.Remove("assets/extra.mp4");
            await RejectAsync(extra, "拒绝缺少对应视频的孤立音轨");

            draft.SetBackgroundImage(VideoFixture("silent.mp4"), "clip.mp4");
            var video = draft.BuildPackage();
            var files = new Dictionary<string, byte[]>(video.Files);
            var audioPath = video.ImagePath + SkinDraft.VideoAudioSuffix;
            files[audioPath] = [];
            await RejectAsync(files, "拒绝空独立音轨");
            files[audioPath] = VideoFixture("mp4");
            await RejectAsync(files, "拒绝以视频冒充单条 AAC 音轨");
            files.Remove(audioPath);
            files.Remove(video.ImagePath!);
            await RejectAsync(files, "拒绝清单引用但 ZIP 缺失的视频");
            Check(SkinPackageReader.MaxFiles == 256 && SkinPackageReader.MaxSingleFileBytes == 32L * 1024 * 1024 &&
                  SkinPackageReader.MaxExpandedBytes == 64L * 1024 * 1024 &&
                  SkinMarketClient.MaxDownloadBytes == SkinPackageReader.MaxArchiveBytes &&
                  SkinPackageReader.MaxArchiveBytes == SkinPackageReader.MaxExpandedBytes, "视频投稿沿用市场包体限制");
            using (var stream = File.Create(path)) stream.SetLength(SkinMarketClient.MaxDownloadBytes + 1);
            await ThrowsAsync<InvalidDataException>(() => client.SubmitSkinAsync(submission), "拒绝超过 64 MB 的投稿");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
