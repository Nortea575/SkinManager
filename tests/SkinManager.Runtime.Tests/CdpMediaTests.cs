using System.Security.Cryptography;
using SkinManager.Runtime;

internal static class CdpMediaTests
{
    public static async Task RunAsync()
    {
        const int block = 48 * 1024;
        var (initial, firstScript) = MakeRequest(3);
        var (updated, nextScript) = MakeRequest(1, 2, block - 1, block, block + 1, 2 * block + 2);
        await using (var server = new FakeCdpServer
        {
            InitialTargets = [new { targetId = "one", type = "page", url = "app://codex/home" }]
        })
        {
            await using var session = await CdpRuntimeSession.ConnectAndApplyAsync(server.Endpoint,
                initial, new FakeIdentityVerifier(), CancellationToken.None);
            await VerifyScriptsAsync(server, "session-one", firstScript);

            var before = server.LastSequence;
            await session.UpdateAsync(updated, CancellationToken.None);
            await VerifyScriptsAsync(server, "session-one", nextScript, before);
            await server.SendEventAsync("Target.targetCreated", new
            {
                targetInfo = new { targetId = "two", type = "page", url = "app://codex/conversation" }
            });
            await VerifyScriptsAsync(server, "session-two", nextScript);
            await session.RemoveSkinAsync(CancellationToken.None);
            if (session.HasSkin || session.AppliedTargetCount != 0)
                throw new InvalidOperationException("Removing a skin must not require media placeholders.");
        }

        await using var fake = new FakeCdpServer();
        await using var client = await CdpBrowserClient.ConnectAsync(fake.Endpoint, new FakeIdentityVerifier(), CancellationToken.None);
        foreach (var expression in new[] { "missing();", initial.RuntimeScript + initial.RuntimeScript })
        {
            try
            {
                await client.SendAsync("Runtime.evaluate", new { expression }, media: initial.Media);
                throw new InvalidOperationException("Every media slot must occur exactly once.");
            }
            catch (InvalidDataException) { }
        }
        if (fake.LastSequence != 0 || !client.IsConnected)
            throw new InvalidOperationException("Invalid media templates must fail before sending the first frame.");

        await Task.WhenAll(client.SendAsync("Runtime.evaluate", new { expression = updated.RuntimeScript }, media: updated.Media),
            client.SendAsync("Test.fast"));
        var command = await fake.WaitForCommandAsync(c => c.Method == "Runtime.evaluate");
        if (command.Parameters.GetProperty("expression").GetString() != nextScript || fake.LastSequence != 2)
            throw new InvalidOperationException("Parallel commands must remain separate, complete WebSocket messages.");
        Console.WriteLine("PASS: CDP streams media for current and new pages and preserves unrelated data URIs.");
    }

    private static (RuntimeApplyRequest Request, string Expanded) MakeRequest(params int[] sizes)
    {
        var random = new Random(123);
        var assets = sizes.Select((size, i) =>
        {
            var bytes = new byte[size];
            random.NextBytes(bytes);
            var mime = i % 2 == 0 ? "video/mp4" : "audio/mp4";
            var key = (i % 2 == 0 ? "sha256-" : "audio-") + Convert.ToHexStringLower(SHA256.HashData(bytes));
            return (key, mime, bytes);
        }).ToArray();

        string Script(bool template) =>
            $"const font='data:font/woff2;base64,AA+/';const other=\"data:x;base64,{assets[0].key}\";\n" +
            $"const similar='data:x;base64,{assets[0].key}+ab';\n" +
            "const images={" + string.Join(",", assets.Select(a =>
                $"\"{a.key}\":\"data:{a.mime};base64,{(template ? "{" + a.key + "}" : Convert.ToBase64String(a.bytes))}\"")) + "};";
        return (new RuntimeApplyRequest
        {
            SkinId = "media",
            RuntimeScript = Script(true),
            Media = assets.Reverse().ToDictionary(a => a.key, a => a.bytes),
            RemoveScript = "remove();"
        }, Script(false));
    }

    private static async Task VerifyScriptsAsync(FakeCdpServer server, string sessionId, string expected, int after = 0)
    {
        var add = await server.WaitForCommandAsync(c => c.SessionId == sessionId &&
            c.Method == "Page.addScriptToEvaluateOnNewDocument", after);
        var run = await server.WaitForCommandAsync(c => c.SessionId == sessionId && c.Method == "Runtime.evaluate", add.Sequence);
        var source = add.Parameters.GetProperty("source").GetString()!;
        if (!source.Contains(expected, StringComparison.Ordinal) || run.Parameters.GetProperty("expression").GetString() != source)
            throw new InvalidOperationException("Current and future documents must receive identical, fully expanded media.");
    }
}
