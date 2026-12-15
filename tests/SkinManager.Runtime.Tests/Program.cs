using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using SkinManager.Core;
using SkinManager.Runtime;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var localizationRoot = Path.Combine(Path.GetTempPath(), "SkinManager-RuntimeTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(localizationRoot);
        AppLocalization.Initialize(Path.Combine(localizationRoot, "language.json"));
        AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
        try
        {
            if (args.Contains("--live-discovery", StringComparer.Ordinal))
                return await RunLiveDiscoveryAsync();

            await MagpieCompatibilityServiceTests.RunAsync();
            CodexConfigReadabilityServiceTests.Run();
            LegacyLocaleSnapshotTests.Run();
            await LegacyLocaleRestoreScriptTests.RunAsync();
            await TestLocaleCompatibilityLifecycleAsync();
            await TestDebugClientLaunchAsync();
            await TestAgentRestartAfterExitRaceAsync();
            await TestAgentMediaTransferAsync();
            await TestCodexInstanceEnumerationAndActionsAsync();
            await TestActiveConnectionHealthAsync();
            await TestExpectedInstanceAndPipeIdentityAsync();
            await TestIgnoredLargeEventsAndPayloadAllocationsAsync();
            await TestCorrelatedCommandsAndEventsAsync();
            await TestTargetLifecycleAndApplyRemoveAsync();
            await CdpMediaTests.RunAsync();
            await TestVideoVolumeAsync();
            await TestUnsupportedTargetsAndProtocolErrorsAsync();
            await TestRemovalFailuresAndTargetRacesAsync();
            await TestCachedStatusAndAgentDisconnectAsync();
            await TestDisconnectAndEndpointRejectionAsync();
            Console.WriteLine("SkinManager.Runtime.Tests: 全部断言通过。");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            if (Directory.Exists(localizationRoot))
                Directory.Delete(localizationRoot, recursive: true);
        }
    }

    private static async Task<int> RunLiveDiscoveryAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("--live-discovery 仅支持 Windows。");
            return 2;
        }

        var instances = await new WindowsCodexInstanceService().GetInstancesAsync();
        var debugInstances = instances.Where(instance => instance.Kind == CodexInstanceKind.Debug).ToArray();
        if (debugInstances.Length == 0)
        {
            Console.WriteLine("未发现带远程调试参数的 Codex 实例。");
            return 0;
        }

        foreach (var instance in debugInstances)
        {
            Console.WriteLine($"PID={instance.Identity.ProcessId}; StartedAtUtc={instance.Identity.StartedAtUtc:O}");
            Console.WriteLine($"Path={instance.Identity.ExecutablePath}");
            Console.WriteLine($"Port={instance.DebugPort?.ToString() ?? "无效"}; CanConnect={instance.CanConnect}; Endpoint={instance.DebugEndpoint ?? "无"}");
            if (!string.IsNullOrWhiteSpace(instance.ConnectionMessage))
                Console.WriteLine($"Message={instance.ConnectionMessage}");
        }

        return debugInstances.Any(instance => instance.CanConnect) ? 0 : 1;
    }

    private static async Task TestLocaleCompatibilityLifecycleAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "SkinManager-LocaleLifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var noSnapshotStore = new LocaleOverrideSnapshotStore(Path.Combine(root, "no-snapshot", "locale-state.json"));
            var untouchedNative = new FakeLocaleSettings();
            await using (var fake = new FakeCdpServer
            {
                InitialTargets = [new { targetId = "codex-main", type = "page", url = "app://codex/home" }],
                EvaluateResponse = untouchedNative.Evaluate
            })
            await using (var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier(), noSnapshotStore))
            {
                var oldEnableRequest = new RuntimeCompatibilityRequest
                {
                    Endpoint = fake.Endpoint.ToString(),
                    ExpectedInstance = FakeConnectedIdentity,
                    Options = new RuntimeCompatibilityOptions(ForceSimplifiedChinese: true)
                };
                var ignored = await coordinator.ConfigureCompatibilityAsync(oldEnableRequest, CancellationToken.None);
                Assert(ignored.State == RuntimeCompatibilityState.Disabled && !coordinator.HasActiveSession && fake.Commands.Length == 0,
                    "legacy ForceSimplifiedChinese=true cannot start or retain a compatibility-only session");

                var legacyOptionApply = Request("legacy-option", "apply();", "restore();", fake.Endpoint.ToString()) with
                {
                    Compatibility = new RuntimeCompatibilityOptions(ForceSimplifiedChinese: true)
                };
                var applied = await coordinator.HandleAsync(new AgentCommand
                {
                    RequestId = Guid.NewGuid(),
                    Operation = AgentOperation.Apply,
                    ApplyRequest = legacyOptionApply
                }, CancellationToken.None);
                Assert(applied.State == RuntimeStatusState.Connected && applied.CompatibilityResult is null &&
                    untouchedNative.Locale == "fr-FR" && noSnapshotStore.Load() is null &&
                    !fake.Commands.Any(command => command.Method == "Runtime.evaluate" && HasExpression(command, "SM:locale-write")),
                    "skin Apply ignores the legacy force option and leaves Codex locale untouched");

                var removed = await coordinator.HandleAsync(new AgentCommand { RequestId = Guid.NewGuid(), Operation = AgentOperation.Remove }, CancellationToken.None);
                Assert(removed.State == RuntimeStatusState.Stopped && !coordinator.HasActiveSession && untouchedNative.Locale == "fr-FR",
                    "skin removal restores the page and ends the session after the legacy option was ignored");
            }

            var corruptSnapshotPath = Path.Combine(root, "corrupt", "locale-state.json");
            Directory.CreateDirectory(Path.GetDirectoryName(corruptSnapshotPath)!);
            await File.WriteAllTextAsync(corruptSnapshotPath, "not-json");
            var corruptSnapshotStore = new LocaleOverrideSnapshotStore(corruptSnapshotPath);
            var corruptNative = new FakeLocaleSettings();
            await using (var fake = new FakeCdpServer
            {
                InitialTargets = [new { targetId = "codex-main", type = "page", url = "app://codex/home" }],
                EvaluateResponse = corruptNative.Evaluate
            })
            await using (var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier(), corruptSnapshotStore))
            {
                var ignored = await coordinator.HandleAsync(new AgentCommand
                {
                    RequestId = Guid.NewGuid(),
                    Operation = AgentOperation.Apply,
                    ApplyRequest = Request("bad-snapshot", "apply();", "restore();", fake.Endpoint.ToString())
                }, CancellationToken.None);
                Assert(ignored.State == RuntimeStatusState.Connected && ignored.CompatibilityResult is null &&
                    corruptNative.Locale == "fr-FR" && fake.Commands.Any(command => command.Method == "Page.addScriptToEvaluateOnNewDocument" &&
                        command.Parameters.GetProperty("source").GetString()!.Contains("apply();", StringComparison.Ordinal)) &&
                    !fake.Commands.Any(command => command.Method == "Runtime.evaluate" && HasExpression(command, "SM:locale-restore")),
                    "a malformed legacy locale snapshot does not block skin Apply or trigger locale changes");
                var removed = await coordinator.HandleAsync(new AgentCommand { RequestId = Guid.NewGuid(), Operation = AgentOperation.Remove }, CancellationToken.None);
                Assert(removed.State == RuntimeStatusState.Stopped && !coordinator.HasActiveSession,
                    "skin Remove still restores the page and stops after ignoring a malformed legacy snapshot");
            }

            foreach (var (folder, currentLocale, shouldWrite) in new[]
            {
                ("restore-unchanged", "zh-CN", true),
                ("restore-user-change", "de-DE", false)
            })
            {
                var snapshotStore = new LocaleOverrideSnapshotStore(Path.Combine(root, folder, "locale-state.json"));
                snapshotStore.CaptureIfMissing("fr-FR");
                var native = new FakeLocaleSettings { Locale = currentLocale };
                await using var fake = new FakeCdpServer
                {
                    InitialTargets = [new { targetId = "codex-main", type = "page", url = "app://codex/home" }],
                    EvaluateResponse = native.Evaluate
                };
                await using var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier(), snapshotStore);
                var result = await coordinator.ConfigureCompatibilityAsync(new RuntimeCompatibilityRequest
                {
                    Endpoint = fake.Endpoint.ToString(),
                    ExpectedInstance = FakeConnectedIdentity,
                    Options = new RuntimeCompatibilityOptions(ForceSimplifiedChinese: true)
                }, CancellationToken.None);
                Assert(result.State == RuntimeCompatibilityState.Disabled && !coordinator.HasActiveSession && snapshotStore.Load() is null &&
                    native.Locale == (shouldWrite ? "fr-FR" : "de-DE") && native.WriteCount == (shouldWrite ? 1 : 0),
                    shouldWrite
                        ? "legacy locale snapshot restores its original value when Codex still has the manager-written zh-CN value"
                        : "legacy locale snapshot preserves a value changed by the user after the manager wrote zh-CN");
                Assert(fake.Commands.Any(command => command.Method == "Runtime.evaluate" && HasExpression(command, "SM:locale-restore")) &&
                    !fake.Commands.Any(command => command.Method == "Runtime.evaluate" && HasExpression(command, "SM:locale-write")),
                    "legacy cleanup uses only the conditional restore script and never writes zh-CN");
            }

            var pendingStore = new LocaleOverrideSnapshotStore(Path.Combine(root, "no-page", "locale-state.json"));
            pendingStore.CaptureIfMissing("fr-FR");
            await using (var fake = new FakeCdpServer())
            await using (var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier(), pendingStore))
            {
                var pending = await coordinator.ConfigureCompatibilityAsync(new RuntimeCompatibilityRequest
                {
                    Endpoint = fake.Endpoint.ToString(),
                    ExpectedInstance = FakeConnectedIdentity,
                    Options = new RuntimeCompatibilityOptions(ForceSimplifiedChinese: true)
                }, CancellationToken.None);
                Assert(pending.State == RuntimeCompatibilityState.Pending && !coordinator.HasActiveSession && pendingStore.Load()?.OriginalValue == "fr-FR",
                    "an unavailable page leaves the legacy restore snapshot for a later explicit connection without retaining a background session");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task TestDebugClientLaunchAsync()
    {
        const string expectedAppUserModelId = "OpenAI.Codex_2p2nqsd0c76g0!App";
        const string expectedAddress = "--remote-debugging-address=127.0.0.1";

        var defaultPlatform = new FakeRuntimeLaunchPlatform();
        var defaultController = CreateRuntimeController(defaultPlatform);
        var defaultStatus = await defaultController.LaunchDebugClientAsync();
        var defaultActivation = defaultPlatform.ActivationRequests.Single();
        Assert(defaultStatus.State == RuntimeStatusState.Connecting && defaultStatus.Endpoint == "http://127.0.0.1:9335",
            "debug activation with default options reports the default loopback endpoint");
        Assert(defaultStatus.Message!.Contains("自动检测", StringComparison.Ordinal) &&
            !defaultStatus.Message.Contains("再点击连接", StringComparison.Ordinal),
            "debug activation reports automatic detection instead of asking the user to connect again");
        Assert(defaultActivation.AppUserModelId == expectedAppUserModelId &&
            defaultActivation.Arguments == $"{expectedAddress} --remote-debugging-port=9335" &&
            !defaultActivation.Arguments.Contains("--user-data-dir", StringComparison.Ordinal) &&
            !defaultActivation.Arguments.Contains("debug-profile", StringComparison.Ordinal),
            "default debug activation preserves the native Store identity and passes only loopback debugging arguments");

        var customPlatform = new FakeRuntimeLaunchPlatform();
        var customStatus = await CreateRuntimeController(customPlatform).LaunchDebugClientAsync(new DebugClientLaunchOptions(19442));
        var customActivation = customPlatform.ActivationRequests.Single();
        Assert(customStatus.State == RuntimeStatusState.Connecting && customStatus.Endpoint == "http://127.0.0.1:19442" &&
            customActivation.Arguments == $"{expectedAddress} --remote-debugging-port=19442",
            "a selected valid debug port is passed through the Store activation arguments and endpoint");

        var runningPlatform = new FakeRuntimeLaunchPlatform { CodexProcessRunning = true };
        var runningStatus = await CreateRuntimeController(runningPlatform).LaunchDebugClientAsync();
        Assert(runningStatus.State == RuntimeStatusState.Error && runningPlatform.ActivationRequests.Count == 0,
            "an existing Codex process blocks activation without attempting to launch another instance");

        foreach (var invalidPort in new[] { 0, 65536 })
        {
            var invalidPlatform = new FakeRuntimeLaunchPlatform();
            var invalidStatus = await CreateRuntimeController(invalidPlatform).LaunchDebugClientAsync(new DebugClientLaunchOptions(invalidPort));
            Assert(invalidStatus.State == RuntimeStatusState.Error && invalidPlatform.ActivationRequests.Count == 0,
                $"invalid debug port {invalidPort} fails before Store activation");
        }

        var unsupportedPlatform = new FakeRuntimeLaunchPlatform { IsWindows = false };
        var unsupportedStatus = await CreateRuntimeController(unsupportedPlatform).LaunchDebugClientAsync();
        Assert(unsupportedStatus.State == RuntimeStatusState.Error && unsupportedPlatform.ActivationRequests.Count == 0,
            "non-Windows launch requests fail before Store activation");

        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            var cancelledPlatform = new FakeRuntimeLaunchPlatform();
            var cancellation = await CaptureAsync(() => CreateRuntimeController(cancelledPlatform)
                .LaunchDebugClientAsync(cancellationToken: cancelled.Token));
            Assert(cancellation is OperationCanceledException && cancelledPlatform.ActivationRequests.Count == 0,
                "a launch cancelled before activation does not activate Codex or report success");
        }

        using (var cancelled = new CancellationTokenSource())
        {
            var activationStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var activationFinished = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var inFlightPlatform = new FakeRuntimeLaunchPlatform
            {
                ActivationHandler = async _ =>
                {
                    activationStarted.TrySetResult(true);
                    return await activationFinished.Task;
                }
            };
            var publishedStates = new List<RuntimeStatusState>();
            var controller = CreateRuntimeController(inFlightPlatform);
            controller.StatusChanged += (_, status) => publishedStates.Add(status.State);
            var launch = controller.LaunchDebugClientAsync(cancellationToken: cancelled.Token);
            await activationStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancelled.Cancel();
            activationFinished.TrySetResult(4321);
            var cancellation = await CaptureAsync(async () => await launch);
            Assert(cancellation is OperationCanceledException && !publishedStates.Contains(RuntimeStatusState.Connecting),
                "cancellation during activation is not converted into a successful connecting status");
        }

        var failurePlatform = new FakeRuntimeLaunchPlatform
        {
            ActivationFailure = new InvalidOperationException("fake Store activation failure")
        };
        var failureStatus = await CreateRuntimeController(failurePlatform).LaunchDebugClientAsync();
        Assert(failureStatus.State == RuntimeStatusState.Error && failurePlatform.ActivationRequests.Count == 1,
            "a failed Store activation reports an error instead of a successful connecting status");
    }

    private static RuntimeController CreateRuntimeController(IRuntimeLaunchPlatform launchPlatform) =>
        new(Path.Combine(Path.GetTempPath(), "SkinManager.Agent.launch-tests.exe"),
            "SkinManager.Runtime.Tests.Launch." + Guid.NewGuid().ToString("N"), launchPlatform);

    private static async Task TestAgentRestartAfterExitRaceAsync()
    {
        var executablePath = Path.Combine(Path.GetTempPath(), "SkinManager.Agent.recovery-tests." + Guid.NewGuid().ToString("N") + ".exe");
        await File.WriteAllTextAsync(executablePath, "test placeholder");
        try
        {
            var pipeName = "SkinManager.Runtime.Tests.AgentRecovery." + Guid.NewGuid().ToString("N");
            var runningChecks = 0;
            var startCalls = 0;
            Task<AgentCommand>? servedCommand = null;
            var responseStatus = new RuntimeStatus(RuntimeStatusState.Connected, "recovered-skin", "http://127.0.0.1:19450/", "connected", true);
            var controller = new RuntimeController(
                executablePath,
                pipeName,
                agentRunningProbe: () => Interlocked.Increment(ref runningChecks) == 1,
                startAgentOverride: () =>
                {
                    Interlocked.Increment(ref startCalls);
                    servedCommand = ServeAgentOnceAsync(pipeName, responseStatus);
                },
                agentPipeConnectTimeout: TimeSpan.FromMilliseconds(250));

            var status = await controller.ApplyAsync(Request("recovered-skin", "apply();", "restore();"));
            var command = await servedCommand!.WaitAsync(TimeSpan.FromSeconds(3));
            Assert(status.State == RuntimeStatusState.Connected && status.SkinId == "recovered-skin" && startCalls == 1,
                "Apply retries Agent startup once after the previously running Agent exits");
            Assert(command.Operation == AgentOperation.Apply && command.ApplyRequest?.SkinId == "recovered-skin",
                "the recovered pipe receives one Apply request without automatic command replay");

            var failedPipe = "SkinManager.Runtime.Tests.AgentRecoveryFailure." + Guid.NewGuid().ToString("N");
            var failedChecks = 0;
            var failedStarts = 0;
            var failedController = new RuntimeController(
                executablePath,
                failedPipe,
                agentRunningProbe: () => Interlocked.Increment(ref failedChecks) == 1,
                startAgentOverride: () => Interlocked.Increment(ref failedStarts),
                agentPipeConnectTimeout: TimeSpan.FromMilliseconds(100));
            var failedStatus = await failedController.ApplyAsync(Request("failed-start", "apply();", "restore();"));
            Assert(failedStatus.State == RuntimeStatusState.Error && failedStatus.Message!.Contains("未发送本次皮肤请求", StringComparison.Ordinal) &&
                !failedStatus.Message.Contains("没有运行中的皮肤连接", StringComparison.Ordinal) && failedStarts == 1,
                "an unavailable Agent pipe after the bounded retry returns a clear startup error");
        }
        finally
        {
            File.Delete(executablePath);
        }
    }

    private static async Task<AgentCommand> ServeAgentOnceAsync(string pipeName, RuntimeStatus status)
    {
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await server.WaitForConnectionAsync(timeout.Token);
        using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var command = await AgentPipeProtocol.ReadCommandAsync(server, writer, timeout.Token)
            ?? throw new InvalidOperationException("Fake Agent could not parse the Apply command.");
        var response = JsonSerializer.Serialize(AgentResponse.From(command.RequestId, status), AgentPipeProtocol.JsonOptions);
        await writer.WriteLineAsync(response.AsMemory(), timeout.Token);
        return command;
    }

    private static async Task TestAgentMediaTransferAsync()
    {
        var videoKey = "sha256-" + new string('a', 64);
        var audioKey = "audio-" + new string('b', 64);
        var video = new byte[1024 * 1024 + 7];
        new Random(917).NextBytes(video);
        byte[] audio = [13, 10, 0, 255, 128, 33];
        var request = Request("media", "apply();", "remove();") with
        {
            Media = new Dictionary<string, byte[]> { [videoKey] = video, [audioKey] = audio }
        };
        var executable = Path.Combine(Path.GetTempPath(), "SkinManager.Agent.media-tests.exe");
        var pipeName = "SkinManager.Runtime.Tests.Media." + Guid.NewGuid().ToString("N");
        var served = ServeAgentOnceAsync(pipeName, new RuntimeStatus(RuntimeStatusState.Connected, request.SkinId,
            request.Endpoint, "connected", true));
        var result = await new RuntimeController(executable, pipeName).ApplyAsync(request);
        var command = await served;
        Assert(result.State == RuntimeStatusState.Connected && command.Operation == AgentOperation.Apply &&
            command.ApplyRequest?.Media is { Count: 2 } media &&
            media[videoKey].AsSpan().SequenceEqual(video) && media[audioKey].AsSpan().SequenceEqual(audio),
            "the named pipe restores an Apply with separate byte-exact video and audio, including binary line breaks");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var pending = new RuntimeController(executable, pipeName).ApplyAsync(request, timeout.Token);
        await server.WaitForConnectionAsync(timeout.Token);
        using var reader = new StreamReader(server, Encoding.UTF8, false, leaveOpen: true);
        var line = await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
        var header = JsonSerializer.Deserialize<AgentCommand>(line, AgentPipeProtocol.JsonOptions)!;
        Assert(line.Length < 1024 && header.Operation == AgentOperation.ApplyWithMedia &&
            header.MediaParts is [var first, var second] && first == new AgentMediaPart(videoKey, video.Length) &&
            second == new AgentMediaPart(audioKey, audio.Length),
            "the media header uses its own operation and contains only keys and sizes alongside the short script");
        await server.WriteAsync(Encoding.UTF8.GetBytes(AgentPipeProtocol.MediaReady(Guid.NewGuid()) + "\n"), timeout.Token);
        Assert((await pending).State == RuntimeStatusState.Error &&
            await reader.ReadAsync(new char[1], timeout.Token) == 0,
            "a mismatched ready acknowledgement sends no media");

        server.Disconnect();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var waiting = new RuntimeController(executable, pipeName).ApplyAsync(request, cancel.Token);
        await server.WaitForConnectionAsync(timeout.Token);
        await reader.ReadLineAsync(timeout.Token);
        cancel.Cancel();
        Assert(await CaptureAsync(() => waiting) is OperationCanceledException,
            "an Apply waiting for the media acknowledgement honors cancellation");

        const int max = (int)SkinPackageReader.MaxSingleFileBytes;
        AgentMediaPart[][] invalid =
        [
            [],
            [new(videoKey, 0)],
            [new(videoKey, -1)],
            [new(videoKey, max + 1)],
            [new(videoKey, max), new(audioKey, max), new("audio-" + new string('c', 64), 1)],
            [new(videoKey, 1), new(videoKey, 1)],
            [new("sha256-" + new string('z', 64), 1)],
            Enumerable.Range(0, SkinPackageReader.MaxFiles + 1).Select(i => new AgentMediaPart($"sha256-{i:x64}", 1)).ToArray()
        ];
        foreach (var parts in invalid)
        {
            var malformed = new AgentCommand
            {
                Operation = AgentOperation.ApplyWithMedia, RequestId = Guid.NewGuid(), ApplyRequest = request, MediaParts = parts
            };
            using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(malformed, AgentPipeProtocol.JsonOptions));
            using var reply = new MemoryStream();
            using var replies = new StreamWriter(reply, new UTF8Encoding(false)) { AutoFlush = true };
            Assert(await AgentPipeProtocol.ReadCommandAsync(input, replies, timeout.Token) is null && reply.Length == 0,
                $"invalid media metadata is rejected before acknowledgement ({parts.Length} parts, first length {parts.FirstOrDefault().Length})");
        }

        using var truncated = new MemoryStream(Encoding.UTF8.GetBytes(line + "\n"));
        using var sink = new StreamWriter(Stream.Null, new UTF8Encoding(false)) { AutoFlush = true };
        var failure = await CaptureAsync(() => AgentPipeProtocol.ReadCommandAsync(truncated, sink, timeout.Token));
        Assert(failure is EndOfStreamException, "an interrupted media upload cannot apply a partial request");
    }

    private static async Task TestCodexInstanceEnumerationAndActionsAsync()
    {
        var path = FakeCodexExecutablePath;
        var platform = new FakeCodexInstancePlatform();
        var normal = Candidate(4101, path, $"\"{path}\" --user-data-dir=\"C:\\Users\\A\\Codex Profile\"");
        var debugWaiting = Candidate(4102, path, $"\"{path}\" --remote-debugging-port=19442 --user-data-dir=\"D:\\Profiles\\Debug Waiting\"");
        var debugReady = Candidate(4103, path, $"\"{path}\" --remote-debugging-port 19443 --user-data-dir \"D:\\Profiles\\Debug Ready\"");
        var renderer = Candidate(4104, path, $"\"{path}\" --type=renderer --remote-debugging-port=19444") with { ParentProcessId = 4102 };
        var wrongProduct = Candidate(4105, path, $"\"{path}\" --user-data-dir=\"C:\\Other Profile\"") with { ProductName = "ChatGPT" };
        var wrongPath = Candidate(4106, @"C:\Program Files\ChatGPT\ChatGPT.exe", $"\"C:\\Program Files\\ChatGPT\\ChatGPT.exe\" --user-data-dir=\"C:\\Other Profile\"");
        var managerBranch = Candidate(5550, path, $"\"{path}\" --type=utility");
        var appServerPath = @"C:\Users\X\AppData\Local\OpenAI\Codex\bin\fake-build\codex.exe";
        var debugChild = Candidate(4106, appServerPath, $"\"{appServerPath}\" run --server");
        var debugOtherChild = Candidate(4105, path, $"\"{path}\" --type=utility");
        Assert(WindowsCodexInstancePlatform.MatchesExpectedProcessIdentity(
                debugChild.Identity, debugChild.Identity.ProcessId, debugChild.Identity.StartedAtUtc.UtcDateTime, appServerPath) &&
            !WindowsCodexInstancePlatform.MatchesExpectedProcessIdentity(
                debugChild.Identity, debugChild.Identity.ProcessId, debugChild.Identity.StartedAtUtc.AddSeconds(1).UtcDateTime, appServerPath),
            "the generic descendant identity check accepts codex.exe app-server by exact PID/start/path without requiring ChatGPT.exe product metadata");
        platform.Candidates.AddRange([normal, debugWaiting, debugReady, renderer, wrongProduct, wrongPath]);
        foreach (var candidate in platform.Candidates)
            platform.CurrentIdentities[candidate.Identity.ProcessId] = candidate.Identity;
        platform.CurrentIdentities[4105] = debugOtherChild.Identity;
        platform.CurrentIdentities[4106] = debugChild.Identity;
        platform.CurrentIdentities[5550] = managerBranch.Identity;
        platform.Relations.AddRange([
            new(4101, 100, "ChatGPT.exe"),
            new(4102, 100, "ChatGPT.exe"),
            new(4103, 100, "ChatGPT.exe"),
            new(4104, 4102, "ChatGPT.exe"),
            new(4105, 4103, "codex.exe"),
            new(4106, 4104, "codex.exe"),
            new(5550, Environment.ProcessId, "codex.exe")
        ]);
        platform.Windows[4101] = [new CodexWindowInfo(14101, "Codex normal")];
        platform.Windows[4102] = [new CodexWindowInfo(14102, "Codex debug waiting"), new CodexWindowInfo(14103, "Other owned window")];
        platform.Windows[4103] = [new CodexWindowInfo(14104, "Codex debug ready")];
        platform.Windows[4104] = [new CodexWindowInfo(14105, "Renderer")];
        platform.ListenerEndpoints[19442] = [new CodexListenerEndpoint(4999, IPAddress.Loopback)];
        platform.ListenerEndpoints[19443] = [new CodexListenerEndpoint(4103, IPAddress.IPv6Loopback)];

        var service = new WindowsCodexInstanceService(platform, isSupportedEndpoint: (endpoint, _) =>
            Task.FromResult(endpoint.Port == 19443 && endpoint.DnsSafeHost == "::1"));
        var instances = await service.GetInstancesAsync();
        Assert(instances.Count == 3, "instance enumeration keeps only verified Codex main processes and excludes child renderers and wrong identities");
        var normalInstance = instances.Single(instance => instance.Identity.ProcessId == 4101);
        var waitingInstance = instances.Single(instance => instance.Identity.ProcessId == 4102);
        var readyInstance = instances.Single(instance => instance.Identity.ProcessId == 4103);
        Assert(normalInstance.Kind == CodexInstanceKind.Normal && !normalInstance.CanConnect && normalInstance.DebugPort is null,
            "ordinary instances are identified separately from debug instances");
        Assert(normalInstance.WindowTitle == "Codex normal" && normalInstance.WindowHandle == 14101 && normalInstance.UserDataDirectory == @"C:\Users\A\Codex Profile",
            "quoted command-line paths with spaces and owning visible window identity are preserved");
        Assert(waitingInstance.Kind == CodexInstanceKind.Debug && !waitingInstance.CanConnect && waitingInstance.DebugPort == 19442 &&
            waitingInstance.DebugConnectionState == CodexDebugConnectionState.Rejected &&
            waitingInstance.UserDataDirectory == @"D:\Profiles\Debug Waiting",
            "a requested debug mode remains labeled Debug while its listener is not owned and ready");
        Assert(readyInstance.Kind == CodexInstanceKind.Debug && readyInstance.CanConnect && readyInstance.DebugPort == 19443 &&
            readyInstance.DebugConnectionState == CodexDebugConnectionState.Ready &&
            readyInstance.DebugEndpoint == "http://[::1]:19443/" && readyInstance.UserDataDirectory == @"D:\Profiles\Debug Ready",
            "debug connectivity uses the loopback address owned by the selected process and verified as a CDP endpoint");

        var noListenerCandidate = Candidate(4123, path, $"\"{path}\" --remote-debugging-port=19448");
        platform.Candidates.Add(noListenerCandidate);
        platform.CurrentIdentities[4123] = noListenerCandidate.Identity;
        platform.Relations.Add(new(4123, 100, "ChatGPT.exe"));
        var noListener = (await service.GetInstancesAsync()).Single(instance => instance.Identity.ProcessId == 4123);
        Assert(noListener.DebugConnectionState == CodexDebugConnectionState.WaitingForListener &&
            noListener.ConnectionMessage!.Contains("尚未开始监听", StringComparison.Ordinal),
            "a debug instance with no listener is marked temporarily waiting rather than rejected");

        platform.ListenerEndpoints[19444] = [new CodexListenerEndpoint(4103, IPAddress.Loopback)];
        platform.Candidates.Add(Candidate(4117, path, $"\"{path}\" --remote-debugging-port=19444"));
        var identity4107 = platform.Candidates[^1].Identity;
        platform.CurrentIdentities[4117] = identity4107;
        platform.Relations.Add(new(4117, 100, "ChatGPT.exe"));
        platform.Windows[4117] = [new CodexWindowInfo(14117, "Debug wrong PID")];
        var wrongOwner = (await service.GetInstancesAsync()).Single(instance => instance.Identity.ProcessId == 4117);
        Assert(!wrongOwner.CanConnect && wrongOwner.DebugEndpoint is null &&
            wrongOwner.DebugConnectionState == CodexDebugConnectionState.Rejected &&
            wrongOwner.ConnectionMessage!.Contains("其他进程监听", StringComparison.Ordinal),
            "a debug port owned by another PID is exposed as not connectable with a direct explanation");

        platform.ListenerEndpoints[19445] = [new CodexListenerEndpoint(4118, IPAddress.Loopback)];
        platform.Candidates.Add(Candidate(4118, path, $"\"{path}\" --remote-debugging-port=19445"));
        var identity4108 = platform.Candidates[^1].Identity;
        platform.CurrentIdentities[4118] = identity4108;
        platform.Relations.Add(new(4118, 100, "ChatGPT.exe"));
        platform.Windows[4118] = [new CodexWindowInfo(14118, "Debug invalid CDP")];
        var invalidCdp = new WindowsCodexInstanceService(platform, isSupportedEndpoint: (_, _) => Task.FromResult(false));
        var invalidEndpoint = (await invalidCdp.GetInstancesAsync()).Single(instance => instance.Identity.ProcessId == 4118);
        Assert(!invalidEndpoint.CanConnect && invalidEndpoint.DebugEndpoint is null &&
            invalidEndpoint.DebugConnectionState == CodexDebugConnectionState.WaitingForCdp &&
            invalidEndpoint.ConnectionMessage!.Contains("等待 CDP 服务就绪", StringComparison.Ordinal),
            "a same-process listener without a ready CDP response is marked as temporarily waiting");

        await using (var cdpServer = new FakeCdpServer())
        {
            var cdpPlatform = new FakeCodexInstancePlatform();
            var cdpCandidate = Candidate(4121, path, $"\"{path}\" --remote-debugging-port={cdpServer.Port}");
            cdpPlatform.Candidates.Add(cdpCandidate);
            cdpPlatform.CurrentIdentities[4121] = cdpCandidate.Identity;
            cdpPlatform.Relations.Add(new(4121, 100, "ChatGPT.exe"));
            cdpPlatform.ListenerEndpoints[cdpServer.Port] = [new CodexListenerEndpoint(4121, IPAddress.Loopback)];
            var discovered = (await new WindowsCodexInstanceService(cdpPlatform).GetInstancesAsync()).Single();
            Assert(discovered.CanConnect && discovered.DebugEndpoint == cdpServer.Endpoint.ToString() && discovered.ConnectionMessage is null,
                "instance discovery exposes only the loopback endpoint that answers a valid CDP version request");
        }

        await using (var nonCdpServer = new FakeCdpServer { VersionStatusCode = HttpStatusCode.ServiceUnavailable })
        {
            var nonCdpPlatform = new FakeCodexInstancePlatform();
            var nonCdpCandidate = Candidate(4122, path, $"\"{path}\" --remote-debugging-port={nonCdpServer.Port}");
            nonCdpPlatform.Candidates.Add(nonCdpCandidate);
            nonCdpPlatform.CurrentIdentities[4122] = nonCdpCandidate.Identity;
            nonCdpPlatform.Relations.Add(new(4122, 100, "ChatGPT.exe"));
            nonCdpPlatform.ListenerEndpoints[nonCdpServer.Port] = [new CodexListenerEndpoint(4122, IPAddress.Loopback)];
            var notUsable = (await new WindowsCodexInstanceService(nonCdpPlatform).GetInstancesAsync()).Single();
            Assert(!notUsable.CanConnect && notUsable.DebugEndpoint is null &&
                notUsable.DebugConnectionState == CodexDebugConnectionState.WaitingForCdp &&
                notUsable.ConnectionMessage!.Contains("等待 CDP 服务就绪", StringComparison.Ordinal),
                "a process-owned HTTP listener with a non-CDP response is distinguished from a usable debug endpoint");
        }

        platform.ListenerEndpoints[19446] = [
            new CodexListenerEndpoint(4119, IPAddress.Any),
            new CodexListenerEndpoint(4119, IPAddress.Loopback)
        ];
        var wildcardAndSpecific = Candidate(4119, path, $"\"{path}\" --remote-debugging-port=19446");
        platform.Candidates.Add(wildcardAndSpecific);
        platform.CurrentIdentities[4119] = wildcardAndSpecific.Identity;
        platform.Relations.Add(new(4119, 100, "ChatGPT.exe"));
        platform.ListenerEndpoints[19447] = [
            new CodexListenerEndpoint(4120, IPAddress.Any),
            new CodexListenerEndpoint(4999, IPAddress.Loopback)
        ];
        var splitOwners = Candidate(4120, path, $"\"{path}\" --remote-debugging-port=19447");
        platform.Candidates.Add(splitOwners);
        platform.CurrentIdentities[4120] = splitOwners.Identity;
        platform.Relations.Add(new(4120, 100, "ChatGPT.exe"));
        var wildcardService = new WindowsCodexInstanceService(platform, isSupportedEndpoint: (_, _) => Task.FromResult(true));
        var wildcardInstance = (await wildcardService.GetInstancesAsync()).Single(instance => instance.Identity.ProcessId == 4119);
        var splitOwnerInstance = (await wildcardService.GetInstancesAsync()).Single(instance => instance.Identity.ProcessId == 4120);
        Assert(wildcardInstance.CanConnect && wildcardInstance.DebugEndpoint == "http://127.0.0.1:19446/",
            "an any-address listener and a specific loopback listener owned by the same process are one endpoint identity");
        Assert(!splitOwnerInstance.CanConnect && splitOwnerInstance.ConnectionMessage!.Contains("由多个进程监听", StringComparison.Ordinal),
            "an any-address listener cannot hide a conflicting owner on the specific loopback address");

        var located = await service.LocateAsync(waitingInstance);
        Assert(located == CodexLocateResult.Located && platform.LocatedWindows.SequenceEqual([14102L]) &&
            platform.LocatedIdentities.SequenceEqual([waitingInstance.Identity]),
            "locate restores and foregrounds the selected instance's current owned top-level window");

        var normalService = new WindowsCodexInstanceService(platform, TimeSpan.Zero);
        platform.NativeQuitResponses[4101] = new(CodexNativeQuitRequestState.Requested, "fake native quit");
        platform.QuitExitProcessIds[4101] = [4101];
        var gracefulClose = await normalService.CloseAsync(normalInstance);
        Assert(gracefulClose.Outcome == CodexCloseResult.Closed && platform.NativeQuitRequests.Last().ProcessId == 4101 && platform.TerminatedPids.Count == 0,
            "a verified fake native Quit that exits the selected process reports Closed without force termination");

        platform.NativeQuitResponses[4102] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        var close = await normalService.CloseAsync(waitingInstance);
        Assert(close.Outcome == CodexCloseResult.NativeQuitUnavailable && close.Instance.PendingExitSnapshot?.CanAttemptForce == true &&
            platform.NativeQuitRequests.Last().ProcessId == 4102 && platform.TerminatedPids.Count == 0,
            "missing native Quit remains explicit, preserves the verified process snapshot, and never treats hidden/no-window as closed");
        var forced = await normalService.CloseAsync(close.Instance, force: true);
        Assert(forced.Outcome == CodexCloseResult.Closed && platform.TerminatedPids.SequenceEqual([4102, 4104, 4106]) &&
            !platform.TerminatedPids.Contains(4103) && !platform.TerminatedPids.Contains(4105) && !platform.TerminatedPids.Contains(5550),
            "confirmed force terminates selected root then its verified subtree, excluding another Codex instance and manager branch");

        var noWindowCandidate = Candidate(4107, path, $"\"{path}\" --user-data-dir=\"C:\\No Window\"");
        platform.Candidates.Add(noWindowCandidate);
        platform.CurrentIdentities[4107] = noWindowCandidate.Identity;
        platform.Relations.Add(new(4107, 100, "ChatGPT.exe"));
        var noWindowInstance = (await service.GetInstancesAsync()).Single(instance => instance.Identity.ProcessId == 4107);
        Assert(await service.LocateAsync(noWindowInstance) == CodexLocateResult.NoWindow,
            "an instance without a visible window reports NoWindow for locate");
        platform.NativeQuitResponses[4107] = new(CodexNativeQuitRequestState.Unavailable, "no menu");
        var noWindowClose = await normalService.CloseAsync(noWindowInstance);
        Assert(noWindowClose.Outcome == CodexCloseResult.NativeQuitUnavailable && noWindowClose.Instance.PendingExitSnapshot is not null,
            "a hidden/no-window instance still gets a verified native Quit attempt and remains eligible for separate force confirmation");

        var priorLocatedCount = platform.LocatedWindows.Count;
        platform.CurrentIdentities[4102] = waitingInstance.Identity with { StartedAtUtc = waitingInstance.Identity.StartedAtUtc.AddSeconds(1) };
        var reusedPidError = await CaptureAsync(() => service.LocateAsync(waitingInstance));
        Assert(reusedPidError is InvalidOperationException && reusedPidError.Message.Contains("刷新", StringComparison.Ordinal) &&
            platform.LocatedWindows.Count == priorLocatedCount,
            "PID reuse is rejected before a stale selected window can be located");

        platform.CurrentIdentities[4102] = waitingInstance.Identity with { ExecutablePath = @"C:\Program Files\ChatGPT.exe" };
        var changedPathError = await CaptureAsync(() => service.LocateAsync(waitingInstance));
        Assert(changedPathError is InvalidOperationException && platform.LocatedWindows.Count == priorLocatedCount,
            "an executable path change is rejected even when the selected PID and start time match");

        platform.CurrentIdentities.Remove(4102);
        platform.AccessDeniedIdentities.Add(4103);
        var deniedError = await CaptureAsync(async () => await service.LocateAsync(readyInstance));
        Assert(deniedError is InvalidOperationException && deniedError.Message.Contains("刷新", StringComparison.Ordinal) &&
            !platform.LocatedIdentities.Contains(readyInstance.Identity),
            "an identity that cannot be re-read because of access denial is rejected with a refreshable error");

        await TestForceExitSnapshotEdgeCasesAsync(path);
    }

    private static async Task TestForceExitSnapshotEdgeCasesAsync(string path)
    {
        var lateRoot = Candidate(4201, path, $"\"{path}\" --user-data-dir=late");
        var latePlatform = new FakeCodexInstancePlatform();
        latePlatform.AddRoot(lateRoot, parentProcessId: 90);
        latePlatform.NativeQuitResponses[4201] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        var lateService = new WindowsCodexInstanceService(latePlatform, TimeSpan.Zero);
        var lateInstance = (await lateService.GetInstancesAsync()).Single();
        var unavailable = await lateService.CloseAsync(lateInstance);
        var lateChild = Candidate(4202, path, $"\"{path}\" --type=utility");
        latePlatform.AddChild(lateChild.Identity, parentProcessId: 4201);
        var lateForced = await lateService.CloseAsync(unavailable.Instance, force: true);
        Assert(lateForced.Outcome == CodexCloseResult.Closed && latePlatform.TerminatedPids.SequenceEqual([4201, 4202]),
            "force refreshes a still-running selected root and captures children created after the first snapshot");

        var orphanRoot = Candidate(4301, path, $"\"{path}\" --user-data-dir=orphan");
        var orphanChild = Candidate(4302, path, $"\"{path}\" --type=utility");
        var orphanPlatform = new FakeCodexInstancePlatform();
        orphanPlatform.AddRoot(orphanRoot, 90);
        orphanPlatform.AddChild(orphanChild.Identity, orphanRoot.Identity.ProcessId);
        orphanPlatform.NativeQuitResponses[4301] = new(CodexNativeQuitRequestState.Requested, "quit root only");
        orphanPlatform.QuitExitProcessIds[4301] = [4301];
        var orphanService = new WindowsCodexInstanceService(orphanPlatform, TimeSpan.Zero);
        var orphanInstance = (await orphanService.GetInstancesAsync()).Single();
        var rootExited = await orphanService.CloseAsync(orphanInstance);
        var refreshed = await orphanService.GetInstancesAsync();
        var residual = refreshed.Single(instance => instance.Identity.ProcessId == 4301);
        Assert(rootExited.Outcome == CodexCloseResult.StillRunning && rootExited.Instance.IsExitResidual &&
            residual.IsExitResidual && residual.PendingExitSnapshot?.Processes.Any(entry => entry.Identity.ProcessId == 4302) == true,
            "a main process exit with a live helper is not Closed, and refresh retains a residual row for follow-up");
        var residualForce = await orphanService.CloseAsync(residual, force: true);
        Assert(residualForce.Outcome == CodexCloseResult.Closed && orphanPlatform.TerminatedPids.SequenceEqual([4302]),
            "a residual row can continue force cleanup after its original main PID exited");

        var asyncRoot = Candidate(4401, path, $"\"{path}\" --user-data-dir=async");
        var asyncChild = Candidate(4402, path, $"\"{path}\" --type=utility");
        var asyncPlatform = new FakeCodexInstancePlatform();
        asyncPlatform.AddRoot(asyncRoot, 90);
        asyncPlatform.AddChild(asyncChild.Identity, asyncRoot.Identity.ProcessId);
        asyncPlatform.NativeQuitResponses[4401] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        asyncPlatform.TerminationObservationDelay[4401] = 3;
        var spawnedChild = Candidate(4403, path, $"\"{path}\" --type=utility");
        asyncPlatform.OnTerminate[4401] = () => asyncPlatform.AddChild(spawnedChild.Identity, 4401);
        var asyncService = new WindowsCodexInstanceService(asyncPlatform, TimeSpan.FromSeconds(2));
        var asyncInstance = (await asyncService.GetInstancesAsync()).Single();
        var asyncPending = await asyncService.CloseAsync(asyncInstance);
        var asyncForce = await asyncService.CloseAsync(asyncPending.Instance, force: true);
        Assert(asyncForce.Outcome == CodexCloseResult.Closed && asyncPlatform.TerminatedPids.SequenceEqual([4401, 4402, 4403]),
            "force waits for asynchronous parent exit, tracks a child born during termination, and then processes descendants");

        var reusedParent = Candidate(4501, path, $"\"{path}\" --user-data-dir=reused-parent");
        var olderChild = Candidate(4502, path, $"\"{path}\" --type=utility") with
        {
            Identity = Candidate(4502, path, $"\"{path}\"").Identity with { StartedAtUtc = reusedParent.Identity.StartedAtUtc.AddSeconds(-1) }
        };
        var oldChildDescendant = Candidate(4503, path, $"\"{path}\" --type=utility");
        var reusedParentPlatform = new FakeCodexInstancePlatform();
        reusedParentPlatform.AddRoot(reusedParent, 90);
        reusedParentPlatform.AddChild(olderChild.Identity, reusedParent.Identity.ProcessId);
        reusedParentPlatform.AddChild(oldChildDescendant.Identity, olderChild.Identity.ProcessId);
        reusedParentPlatform.NativeQuitResponses[4501] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        var reusedParentService = new WindowsCodexInstanceService(reusedParentPlatform, TimeSpan.Zero);
        var reusedParentInstance = (await reusedParentService.GetInstancesAsync()).Single();
        var unsafeSnapshot = await reusedParentService.CloseAsync(reusedParentInstance);
        var unsafeForce = await reusedParentService.CloseAsync(unsafeSnapshot.Instance, force: true);
        Assert(unsafeForce.Outcome == CodexCloseResult.Closed && reusedParentPlatform.TerminatedPids.SequenceEqual([4501]) &&
            reusedParentPlatform.CurrentIdentities.ContainsKey(4502) && reusedParentPlatform.CurrentIdentities.ContainsKey(4503),
            "a process branch predating the current parent PID is excluded as foreign, so it is not killed or kept as a residual");

        var foreignReuseRoot = Candidate(4511, path, $"\"{path}\" --user-data-dir=foreign-reuse");
        var foreignReuseChild = Candidate(4512, path, $"\"{path}\" --type=utility") with
        {
            Identity = Candidate(4512, path, $"\"{path}\"").Identity with { StartedAtUtc = foreignReuseRoot.Identity.StartedAtUtc.AddSeconds(-1) }
        };
        var foreignReusePlatform = new FakeCodexInstancePlatform();
        foreignReusePlatform.AddRoot(foreignReuseRoot, 90);
        foreignReusePlatform.AddChild(foreignReuseChild.Identity, foreignReuseRoot.Identity.ProcessId);
        foreignReusePlatform.NativeQuitResponses[4511] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        var foreignReuseService = new WindowsCodexInstanceService(foreignReusePlatform, TimeSpan.Zero);
        var foreignReuseInstance = (await foreignReuseService.GetInstancesAsync()).Single();
        var foreignPending = await foreignReuseService.CloseAsync(foreignReuseInstance);
        foreignReusePlatform.CurrentIdentities[4512] = foreignReuseChild.Identity with
        {
            StartedAtUtc = foreignReuseRoot.Identity.StartedAtUtc.AddSeconds(1)
        };
        var foreignReuseForce = await foreignReuseService.CloseAsync(foreignPending.Instance, force: true);
        Assert(foreignReuseForce.Outcome == CodexCloseResult.Closed && foreignReusePlatform.TerminatedPids.SequenceEqual([4511, 4512]),
            "a foreign-exclusion PID that is reused by a newly verified owned child is reevaluated instead of remaining blocked by PID alone");

        var racingRoot = Candidate(4801, path, $"\"{path}\" --user-data-dir=racing-root");
        var racingChild = Candidate(4802, path, $"\"{path}\" --type=utility");
        var racingPlatform = new FakeCodexInstancePlatform();
        racingPlatform.AddRoot(racingRoot, 90);
        racingPlatform.AddChild(racingChild.Identity, racingRoot.Identity.ProcessId);
        racingPlatform.NativeQuitResponses[4801] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        var racingService = new WindowsCodexInstanceService(racingPlatform, TimeSpan.Zero);
        var racingInstance = (await racingService.GetInstancesAsync()).Single();
        var racingPending = await racingService.CloseAsync(racingInstance);
        racingPlatform.OnNextEnumerateRelations = () => racingPlatform.CurrentIdentities.Remove(4801);
        var racingForce = await racingService.CloseAsync(racingPending.Instance, force: true);
        Assert(racingForce.Outcome == CodexCloseResult.Closed && racingPlatform.TerminatedPids.SequenceEqual([4802]),
            "if the main PID exits between force validation and resnapshot, the last verified snapshot still cleans up its live child");

        var requestRoot = Candidate(4901, path, $"\"{path}\" --user-data-dir=request-race");
        var requestChild = Candidate(4902, path, $"\"{path}\" --type=utility");
        var requestPlatform = new FakeCodexInstancePlatform();
        requestPlatform.AddRoot(requestRoot, 90);
        requestPlatform.AddChild(requestChild.Identity, requestRoot.Identity.ProcessId);
        requestPlatform.OnNativeQuit[4901] = () =>
        {
            requestPlatform.CurrentIdentities.Remove(4901);
            throw new InvalidOperationException("fake main process exited while sending native Quit");
        };
        var requestService = new WindowsCodexInstanceService(requestPlatform, TimeSpan.Zero);
        var requestInstance = (await requestService.GetInstancesAsync()).Single();
        var requestError = await CaptureAsync(() => requestService.CloseAsync(requestInstance));
        var requestResiduals = await requestService.GetInstancesAsync();
        var requestResidual = requestResiduals.Single(instance => instance.Identity.ProcessId == 4901);
        var requestForce = await requestService.CloseAsync(requestResidual, force: true);
        Assert(requestError is InvalidOperationException && requestResidual.IsExitResidual &&
            requestResidual.PendingExitSnapshot?.Processes.Any(entry => entry.Identity.ProcessId == 4902) == true &&
            requestForce.Outcome == CodexCloseResult.Closed && requestPlatform.TerminatedPids.SequenceEqual([4902]),
            "a native Quit send failure after the root exits preserves the pre-recorded helper for refresh and separate force cleanup");

        var deniedRoot = Candidate(4601, path, $"\"{path}\" --user-data-dir=denied");
        var deniedChild = Candidate(4602, path, $"\"{path}\" --type=utility");
        var deniedPlatform = new FakeCodexInstancePlatform();
        deniedPlatform.AddRoot(deniedRoot, 90);
        deniedPlatform.AddChild(deniedChild.Identity, deniedRoot.Identity.ProcessId);
        deniedPlatform.NativeQuitResponses[4601] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        var deniedService = new WindowsCodexInstanceService(deniedPlatform, TimeSpan.Zero);
        var deniedInstance = (await deniedService.GetInstancesAsync()).Single();
        var deniedPending = await deniedService.CloseAsync(deniedInstance);
        deniedPlatform.AccessDeniedIdentities.Add(4602);
        var deniedForce = await deniedService.CloseAsync(deniedPending.Instance, force: true);
        Assert(deniedForce.Outcome == CodexCloseResult.Incomplete && !deniedPlatform.TerminatedPids.Contains(4602),
            "an inaccessible recorded helper remains incomplete and is not treated as exited or terminated");

        var reusedRoot = Candidate(4701, path, $"\"{path}\" --user-data-dir=reused-root");
        var reusedPlatform = new FakeCodexInstancePlatform();
        reusedPlatform.AddRoot(reusedRoot, 90);
        reusedPlatform.NativeQuitResponses[4701] = new(CodexNativeQuitRequestState.Unavailable, "fake unavailable");
        var reusedService = new WindowsCodexInstanceService(reusedPlatform, TimeSpan.Zero);
        var reusedInstance = (await reusedService.GetInstancesAsync()).Single();
        var reusedPending = await reusedService.CloseAsync(reusedInstance);
        reusedPlatform.CurrentIdentities[4701] = reusedRoot.Identity with { StartedAtUtc = reusedRoot.Identity.StartedAtUtc.AddSeconds(1) };
        var terminatedBeforeReuse = reusedPlatform.TerminatedPids.Count;
        var reusedForce = await reusedService.CloseAsync(reusedPending.Instance, force: true);
        Assert(reusedForce.Outcome == CodexCloseResult.IdentityChanged && reusedPlatform.TerminatedPids.Count == terminatedBeforeReuse,
            "a PID reused before force is rejected without targeting its replacement");
    }

    private static async Task TestExpectedInstanceAndPipeIdentityAsync()
    {
        var expected = FakeConnectedIdentity;
        var other = expected with { ProcessId = expected.ProcessId + 1 };
        await using (var fake = new FakeCdpServer())
        {
            var error = await CaptureAsync(() => CdpRuntimeSession.ConnectAndApplyAsync(
                fake.Endpoint,
                Request("wrong-instance", "apply();", "restore();", fake.Endpoint.ToString()) with { ExpectedInstance = other },
                new FakeIdentityVerifier(),
                CancellationToken.None));
            Assert(error is InvalidOperationException && error.Message.Contains("另一个 Codex 实例", StringComparison.Ordinal) && fake.Commands.Length == 0,
                "an endpoint owned by a different PID is rejected before opening CDP or injecting a script");
        }

        await using (var fake = new FakeCdpServer())
        await using (var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier()))
        {
            var apply = await coordinator.HandleAsync(new AgentCommand
            {
                RequestId = Guid.NewGuid(),
                Operation = AgentOperation.Apply,
                ApplyRequest = Request("expected-instance", "apply();", "restore();", fake.Endpoint.ToString()) with { ExpectedInstance = expected }
            }, CancellationToken.None);
            Assert(apply.State == RuntimeStatusState.Connected && apply.ConnectedInstance == expected,
                "connected runtime status reports the process identity verified from the actual endpoint listener");

            var commandCount = fake.Commands.Length;
            var mismatch = await coordinator.HandleAsync(new AgentCommand
            {
                RequestId = Guid.NewGuid(),
                Operation = AgentOperation.Apply,
                ApplyRequest = Request("wrong-reuse", "wrong();", "restore();", fake.Endpoint.ToString()) with { ExpectedInstance = other }
            }, CancellationToken.None);
            Assert(mismatch.State == RuntimeStatusState.Error && fake.Commands.Length == commandCount && mismatch.ConnectedInstance == expected,
                "reusing a session rejects a mismatched expected instance without updating or injecting scripts");
        }

        var requestId = Guid.NewGuid();
        var status = new RuntimeStatus(RuntimeStatusState.Connected, "pipe", "http://127.0.0.1:19443", "connected", true, 2, expected);
        var wire = AgentResponse.From(requestId, status);
        var serialized = JsonSerializer.Serialize(wire, AgentPipeProtocol.JsonOptions);
        var decoded = JsonSerializer.Deserialize<AgentResponse>(serialized, AgentPipeProtocol.JsonOptions)!;
        var roundTrip = decoded.ToStatus();
        Assert(decoded.RequestId == requestId && roundTrip.ConnectedInstance == expected && roundTrip.AppliedTargetCount == 2,
            "the Agent pipe response carries ConnectedInstance identity through JSON serialization");
    }

    private static async Task TestActiveConnectionHealthAsync()
    {
        const int port = 19447;
        var candidate = Candidate(7947, FakeCodexExecutablePath, $"\"{FakeCodexExecutablePath}\" --remote-debugging-port={port}");
        var platform = new FakeCodexInstancePlatform();
        platform.AddRoot(candidate, 90);
        platform.ListenerEndpoints[port] = [new CodexListenerEndpoint(candidate.Identity.ProcessId, IPAddress.Loopback)];
        var service = new WindowsCodexInstanceService(platform);

        var verified = await service.VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}/");
        Assert(verified.State == ActiveConnectionHealthState.Verified && !verified.ShouldDisconnect,
            "active health核验直接确认完整进程身份与精确 listener owner，不要求HTTP探测");

        platform.ListenerEndpoints[port] = [];
        var listenerMissing = await service.VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(listenerMissing.State == ActiveConnectionHealthState.Unverifiable && !listenerMissing.ShouldDisconnect,
            "活动 WebSocket 仍可能有效时，暂时缺失的 listener 不会被误判为断开");

        platform.ListenerEndpoints[port] = [new CodexListenerEndpoint(candidate.Identity.ProcessId + 1, IPAddress.Loopback)];
        var ownerChanged = await service.VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(ownerChanged.State == ActiveConnectionHealthState.EndpointOwnershipChanged && ownerChanged.ShouldDisconnect,
            "精确活动地址改由另一个 PID 监听时拒绝继续保留连接");

        platform.ListenerEndpoints[port] = [new CodexListenerEndpoint(candidate.Identity.ProcessId, IPAddress.IPv6Loopback)];
        var otherAddress = await service.VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(otherAddress.State == ActiveConnectionHealthState.Unverifiable && !otherAddress.ShouldDisconnect,
            "同端口的另一个 loopback 地址不被误当成活动 endpoint 的监听归属");

        platform.ListenerEndpoints[port] = [new CodexListenerEndpoint(candidate.Identity.ProcessId, IPAddress.Loopback)];
        platform.CurrentIdentities[candidate.Identity.ProcessId] = candidate.Identity with
        {
            StartedAtUtc = candidate.Identity.StartedAtUtc.AddSeconds(1)
        };
        var pidReused = await service.VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(pidReused.State == ActiveConnectionHealthState.IdentityChanged && pidReused.ShouldDisconnect,
            "PID复用后由启动时间变化拒绝保留活动连接");

        platform.CurrentIdentities.Remove(candidate.Identity.ProcessId);
        var exited = await service.VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(exited.State == ActiveConnectionHealthState.ProcessExited && exited.ShouldDisconnect,
            "进程退出时明确拒绝保留活动连接");

        var temporarilyUnreachable = new CodexInstance(candidate.Identity, "Codex", 0, port, null)
        {
            Kind = CodexInstanceKind.Debug,
            CanConnect = false,
            DebugConnectionState = CodexDebugConnectionState.WaitingForCdp,
            DebugEndpoint = null
        };
        ICodexInstanceService snapshotService = new HealthSnapshotInstanceService([temporarilyUnreachable]);
        var snapshotHealth = await snapshotService
            .VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(snapshotHealth.State == ActiveConnectionHealthState.Unverifiable && !snapshotHealth.ShouldDisconnect,
            "默认接口遇到HTTP/CDP探测暂时失败时不要求已建立连接断开");

        var replacedIdentity = candidate.Identity with { StartedAtUtc = candidate.Identity.StartedAtUtc.AddSeconds(1) };
        var replacement = temporarilyUnreachable with { Identity = replacedIdentity };
        snapshotService = new HealthSnapshotInstanceService([replacement]);
        var replacedHealth = await snapshotService
            .VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(replacedHealth.State == ActiveConnectionHealthState.IdentityChanged && replacedHealth.ShouldDisconnect,
            "默认接口仍能从实例快照识别同 PID 的启动时间变化");

        snapshotService = new HealthSnapshotInstanceService([]);
        var missingHealth = await snapshotService
            .VerifyActiveConnectionAsync(candidate.Identity, $"http://127.0.0.1:{port}");
        Assert(missingHealth.State == ActiveConnectionHealthState.ProcessExited && missingHealth.ShouldDisconnect,
            "默认接口仍能从实例快照识别进程退出");
    }

    private static CodexProcessCandidate Candidate(int processId, string executablePath, string commandLine) => new(
        new CodexProcessIdentity(processId, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000 + processId), Path.GetFullPath(executablePath)),
        "Codex",
        commandLine,
        null);

    internal static string FakeCodexExecutablePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "WindowsApps",
        "OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0",
        "app",
        "ChatGPT.exe");

    private static CodexProcessIdentity FakeConnectedIdentity => new(
        4242,
        FakeIdentityVerifier.StartedAtUtc,
        Path.GetFullPath(FakeCodexExecutablePath));

    private static async Task TestIgnoredLargeEventsAndPayloadAllocationsAsync()
    {
        TestCdpMessageBufferAllocations();

        await using var fake = new FakeCdpServer();
        await using var client = await CdpBrowserClient.ConnectAsync(fake.Endpoint, new FakeIdentityVerifier(), CancellationToken.None);
        var largeConsoleText = new string('x', 512 * 1024);
        var ignoredParameters = new { args = new[] { new { type = "string", value = largeConsoleText } } };
        for (var index = 0; index < 6; index++)
            await fake.SendEventAsync("Runtime.consoleAPICalled", ignoredParameters);

        await fake.SendEventAsync("Target.targetCreated", new
        {
            targetInfo = new { targetId = "retained-page", type = "page", url = "app://codex/home" }
        });

        var retained = await client.Events.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert(retained.Method == "Target.targetCreated" &&
            retained.Parameters.GetProperty("targetInfo").GetProperty("targetId").GetString() == "retained-page",
            "a required target event is retained after a sequence of large unconsumed console events");
        Assert(!client.Events.TryRead(out _),
            "unconsumed Runtime.consoleAPICalled payloads are filtered before event cloning or channel enqueue");
    }

    private static void TestCdpMessageBufferAllocations()
    {
        using var payload = new MemoryStream();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            writer.WriteString("large", new string('x', 1024 * 1024));
            writer.WriteEndObject();
        }

        _ = payload.ToArray();
        _ = CdpBrowserClient.GetWrittenMemory(payload);
        var copyAllocation = MeasureToArrayAllocation(payload);
        var viewAllocation = MeasureBufferViewAllocation(payload);

        Assert(copyAllocation >= payload.Length,
            "the allocation baseline confirms MemoryStream.ToArray copies the complete CDP payload");
        Assert(viewAllocation < copyAllocation,
            "the production buffer slice allocates less than the former ToArray payload copy");
        Console.WriteLine($"CDP payload allocation comparison: ToArray={copyAllocation:N0} bytes, buffer view={viewAllocation:N0} bytes.");
    }

    private static long MeasureToArrayAllocation(MemoryStream payload)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var copy = payload.ToArray();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(copy);
        return allocated;
    }

    private static long MeasureBufferViewAllocation(MemoryStream payload)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var view = CdpBrowserClient.GetWrittenMemory(payload);
        var length = view.Length;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (length != payload.Length)
            throw new InvalidOperationException("The buffer view did not include exactly the written payload bytes.");
        return allocated;
    }

    private static async Task TestCorrelatedCommandsAndEventsAsync()
    {
        await using var fake = new FakeCdpServer();
        await using var client = await CdpBrowserClient.ConnectAsync(fake.Endpoint, new FakeIdentityVerifier(), CancellationToken.None);

        var slow = client.SendAsync("Test.slow");
        await fake.WaitForCommandAsync(command => command.Method == "Test.slow");
        var fast = client.SendAsync("Test.fast");
        await fake.WaitForCommandAsync(command => command.Method == "Test.fast");
        var results = await Task.WhenAll(slow, fast);
        Assert(results[0].GetProperty("value").GetString() == "slow", "out-of-order CDP responses resolve to the matching command ID");
        Assert(results[1].GetProperty("value").GetString() == "fast", "parallel CDP command response keeps its own correlation ID");

        await fake.SendEventAsync("Target.targetCreated", new
        {
            targetInfo = new { targetId = "event-page", type = "page", url = "app://codex/home" }
        });
        var cdpEvent = await client.Events.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert(cdpEvent.Method == "Target.targetCreated" && cdpEvent.Parameters.GetProperty("targetInfo").GetProperty("targetId").GetString() == "event-page",
            "CDP target events are delivered with their parameters");
    }

    private static async Task TestTargetLifecycleAndApplyRemoveAsync()
    {
        await using var fake = new FakeCdpServer
        {
            InitialTargets =
            [
                new { targetId = "page-one", type = "page", url = "app://-/index.html?initialRoute=home" }
            ]
        };
        await using var session = await CdpRuntimeSession.ConnectAndApplyAsync(fake.Endpoint,
            Request("skin-one", "apply-one();", "remove-one();"), new FakeIdentityVerifier(), CancellationToken.None);

        var initialAdd = await fake.WaitForCommandAsync(command => command.Method == "Page.addScriptToEvaluateOnNewDocument");
        Assert(initialAdd.SessionId == "session-page-one", "initial Codex page gets an attached CDP session");
        var earlySource = initialAdd.Parameters.GetProperty("source").GetString()!;
        Assert(earlySource.Contains("apply-one();", StringComparison.Ordinal), "first early script contains the active opaque runtime payload");
        Assert(!earlySource.Contains("new Function", StringComparison.Ordinal) && !earlySource.Contains("eval(", StringComparison.Ordinal) &&
            earlySource.Contains("location.protocol==='app:'", StringComparison.Ordinal) && earlySource.Contains("data-app-shell-frame", StringComparison.Ordinal) &&
            earlySource.Contains("data-app-shell-main-surface", StringComparison.Ordinal),
            "early guard uses trusted lexical code, strict app URL and Codex DOM markers without eval");
        Assert(earlySource.IndexOf("apply-one();", StringComparison.Ordinal) < earlySource.IndexOf("window[key]=true", StringComparison.Ordinal),
            "the guard token is set only after the compiled script runs successfully");
        Assert(await fake.HasCommandAsync(command => command.Method == "Runtime.evaluate" && HasExpression(command, "apply-one();")),
            "first payload is evaluated on the current Codex document");
        Assert(session.AppliedTargetCount == 1, "a successful current-page evaluation counts as applied");

        await session.UpdateAsync(Request("skin-two", "apply-two();", "remove-two();"), CancellationToken.None);
        Assert(await fake.HasCommandAsync(command => command.Method == "Page.removeScriptToEvaluateOnNewDocument" &&
            command.Parameters.GetProperty("identifier").GetString() == "script-1"), "update removes the previous early script before replacing it");
        Assert(!fake.Commands.Any(command => command.Method == "Runtime.evaluate" && HasExpression(command, "remove-one();")),
            "update retains the existing runtime package and does not run the full remove script");
        var updatedAdd = await fake.WaitForCommandAsync(command => command.Method == "Page.addScriptToEvaluateOnNewDocument" &&
            command.Parameters.GetProperty("source").GetString()!.Contains("apply-two();", StringComparison.Ordinal));
        Assert(updatedAdd.SessionId == "session-page-one", "updated runtime script is registered on the existing page");
        Assert(session.AppliedTargetCount == 1, "a successful in-place update remains applied");

        var afterUpdate = fake.LastSequence;
        await fake.SendEventAsync("Target.targetCreated", new { targetInfo = new { targetId = "page-two", type = "page", url = "app://codex/conversation" } });
        var secondPageAdd = await fake.WaitForCommandAsync(command => command.Sequence > afterUpdate && command.Method == "Page.addScriptToEvaluateOnNewDocument");
        Assert(secondPageAdd.SessionId == "session-page-two" && secondPageAdd.Parameters.GetProperty("source").GetString()!.Contains("apply-two();", StringComparison.Ordinal),
            "targetCreated applies the current skin to a new Codex page");
        await fake.WaitForCommandAsync(command => command.Sequence > secondPageAdd.Sequence && command.Method == "Runtime.evaluate" &&
            command.SessionId == "session-page-two" && HasExpression(command, "apply-two();"));

        var beforeInfo = fake.LastSequence;
        await fake.SendEventAsync("Target.targetInfoChanged", new { targetInfo = new { targetId = "page-two", type = "page", url = "app://codex/conversation", title = "updated" } });
        await fake.SendEventAsync("Page.loadEventFired", new { timestamp = 1.0 }, "session-page-two");
        var loadProbe = await fake.WaitForCommandAsync(command => command.Sequence > beforeInfo && command.Method == "Runtime.evaluate" && command.SessionId == "session-page-two");
        Assert(!HasExpression(loadProbe, "apply-two();"), "load events use a small guard-state probe instead of resending the large skin payload");
        Assert(!fake.Commands.Any(command => command.Sequence > beforeInfo && command.Method == "Page.addScriptToEvaluateOnNewDocument" &&
            command.Parameters.GetProperty("source").GetString()!.Contains("apply-two();", StringComparison.Ordinal)),
            "a page load does not register another full early payload");

        var beforeMainContext = fake.LastSequence;
        await fake.SendEventAsync("Runtime.executionContextCreated", new
        {
            context = new { id = 7, origin = "app://codex/conversation", name = "", auxData = new { isDefault = true } }
        }, "session-page-two");
        var mainContextProbe = await fake.WaitForCommandAsync(command => command.Sequence > beforeMainContext && command.Method == "Runtime.evaluate" && command.SessionId == "session-page-two");
        Assert(!HasExpression(mainContextProbe, "apply-two();"), "main/default execution-context changes use only a small state probe");

        var beforeThirdTarget = fake.LastSequence;
        await fake.SendEventAsync("Target.targetCreated", new { targetInfo = new { targetId = "page-three", type = "page", url = "app://codex/home" } });
        var thirdPageAdd = await fake.WaitForCommandAsync(command => command.Sequence > beforeThirdTarget && command.Method == "Page.addScriptToEvaluateOnNewDocument");
        Assert(thirdPageAdd.SessionId == "session-page-three", "a second targetCreated event attaches another Codex page");

        var beforeNavigate = fake.LastSequence;
        await fake.SendEventAsync("Target.targetInfoChanged", new { targetInfo = new { targetId = "page-three", type = "page", url = "https://example.com/" } });
        var leavingHook = await fake.WaitForCommandAsync(command => command.Sequence > beforeNavigate && command.Method == "Page.removeScriptToEvaluateOnNewDocument" && command.SessionId == "session-page-three");
        Assert(leavingHook.SessionId == "session-page-three", "leaving the app URL removes the early hook before detaching");
        Assert(!fake.Commands.Any(command => command.Sequence > beforeNavigate && command.Method == "Runtime.evaluate" && command.SessionId == "session-page-three" && HasExpression(command, "remove-two();")),
            "the opaque remove script is not evaluated on a regular web page");

        var beforeDestroy = fake.LastSequence;
        await fake.SendEventAsync("Target.targetDestroyed", new { targetId = "page-one" });
        await fake.SendEventAsync("Page.loadEventFired", new { timestamp = 2.0 }, "session-page-two");
        await fake.WaitForCommandAsync(command => command.Sequence > beforeDestroy && command.Method == "Runtime.evaluate" && command.SessionId == "session-page-two");
        var beforeFinalRemove = fake.LastSequence;
        await session.RemoveAndStopAsync(CancellationToken.None);
        Assert(await fake.HasCommandAsync(command => command.Method == "Runtime.evaluate" && HasExpression(command, "remove-two();")),
            "remove executes the latest opaque restore script on remaining Codex pages");
        var removalExpression = fake.Commands.First(command => command.Method == "Runtime.evaluate" && HasExpression(command, "remove-two();"))
            .Parameters.GetProperty("expression").GetString()!;
        var observerDisconnect = removalExpression.IndexOf("observer.disconnect()", StringComparison.Ordinal);
        var removePayload = removalExpression.IndexOf("remove-two();", StringComparison.Ordinal);
        var tokenDelete = removePayload < 0 ? -1 : removalExpression.IndexOf("delete window[key]", removePayload, StringComparison.Ordinal);
        Assert(removalExpression.Contains("const wasApplied=window[key]===true", StringComparison.Ordinal) &&
            removalExpression.Contains("if(hasMarkers||wasApplied)", StringComparison.Ordinal) &&
            observerDisconnect >= 0 && observerDisconnect < removePayload && removePayload < tokenDelete,
            "remove disconnects its guard and runs the opaque restore when previously applied even if DOM markers are temporarily absent");
        Assert(await fake.HasCommandAsync(command => command.Method == "Target.setDiscoverTargets" &&
            command.Parameters.TryGetProperty("discover", out var discover) && discover.ValueKind == JsonValueKind.False),
            "remove disables target discovery before disconnecting");
        Assert(!fake.Commands.Any(command => command.Sequence > beforeFinalRemove && command.Method == "Page.removeScriptToEvaluateOnNewDocument" && command.SessionId == "session-page-one" &&
            command.Parameters.GetProperty("identifier").GetString() == "script-2"), "destroyed targets are discarded from the lifecycle map");

        await using (var noMarkers = new FakeCdpServer
        {
            InitialTargets = [new { targetId = "waiting-page", type = "page", url = "app://codex/home" }],
            EvaluateValue = false
        })
        await using (var waitingSession = await CdpRuntimeSession.ConnectAndApplyAsync(noMarkers.Endpoint,
            Request("waiting", "waited-script();", "remove-waited();"), new FakeIdentityVerifier(), CancellationToken.None))
        {
            Assert(waitingSession.AppliedTargetCount == 0, "an app URL without Codex DOM markers is not reported as applied");
            var binding = noMarkers.Commands.First(command => command.Method == "Runtime.addBinding").Parameters.GetProperty("name").GetString()!;
            var firstEarlyScript = noMarkers.Commands.First(command => command.Method == "Page.addScriptToEvaluateOnNewDocument");
            var firstToken = GetAppliedToken(firstEarlyScript);
            await waitingSession.UpdateAsync(Request("waiting-two", "waited-two();", "remove-waited-two();"), CancellationToken.None);
            var updatedEarlyScript = await noMarkers.WaitForCommandAsync(command => command.Method == "Page.addScriptToEvaluateOnNewDocument" &&
                command.Parameters.GetProperty("source").GetString()!.Contains("waited-two();", StringComparison.Ordinal));
            var updatedToken = GetAppliedToken(updatedEarlyScript);
            Assert(firstToken != updatedToken, "each updated skin gets a new guard token for delayed apply notifications");

            var beforeStaleBinding = noMarkers.LastSequence;
            await noMarkers.SendEventAsync("Runtime.bindingCalled", new { name = binding, payload = firstToken, executionContextId = 7 }, "session-waiting-page");
            await noMarkers.SendEventAsync("Page.loadEventFired", new { timestamp = 6.0 }, "session-waiting-page");
            await noMarkers.WaitForCommandAsync(command => command.Sequence > beforeStaleBinding && command.Method == "Runtime.evaluate" &&
                command.SessionId == "session-waiting-page");
            Assert(waitingSession.AppliedTargetCount == 0, "a delayed binding from the previous skin cannot mark the update as applied");

            var applied = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            waitingSession.AppliedTargetCountChanged += count => { if (count > 0) applied.TrySetResult(count); };
            await noMarkers.SendEventAsync("Runtime.bindingCalled", new { name = binding, payload = updatedToken, executionContextId = 7 }, "session-waiting-page");
            Assert(await applied.Task.WaitAsync(TimeSpan.FromSeconds(3)) == 1 && waitingSession.AppliedTargetCount == 1,
                "the injected guard reports a later successful apply through a CDP binding event");
            await waitingSession.RemoveAndStopAsync(CancellationToken.None);
        }
    }

    private static async Task TestUnsupportedTargetsAndProtocolErrorsAsync()
    {
        await using (var fake = new FakeCdpServer
        {
            InitialTargets = [new { targetId = "ordinary-page", type = "page", url = "https://example.com/" }]
        })
        {
            await using var session = await CdpRuntimeSession.ConnectAndApplyAsync(fake.Endpoint,
                Request("skin", "must-not-run();", "remove();"), new FakeIdentityVerifier(), CancellationToken.None);
            Assert(!fake.Commands.Any(command => command.Method == "Target.attachToTarget" || command.Method == "Page.addScriptToEvaluateOnNewDocument" || command.Method == "Runtime.evaluate"),
                "ordinary web targets are not attached to or evaluated");
            await session.RemoveAndStopAsync(CancellationToken.None);
        }

        await using (var fake = new FakeCdpServer { ErrorMethod = "Target.getTargets" })
        {
            var error = await CaptureAsync(() => CdpRuntimeSession.ConnectAndApplyAsync(fake.Endpoint,
                Request("skin", "apply();", "remove();"), new FakeIdentityVerifier(), CancellationToken.None));
            Assert(error is CdpProtocolException protocolError && protocolError.Code == -32000,
                "CDP error responses become command exceptions and fail connection setup");
        }

        await using (var fake = new FakeCdpServer
        {
            InitialTargets = [new { targetId = "page-error", type = "page", url = "app://codex/home" }],
            ExceptionOnNextEvaluate = true
        })
        {
            var error = await CaptureAsync(() => CdpRuntimeSession.ConnectAndApplyAsync(fake.Endpoint,
                Request("skin", "apply();", "remove();"), new FakeIdentityVerifier(), CancellationToken.None));
            Assert(error is InvalidOperationException && error.Message.Contains("fake JavaScript exception", StringComparison.Ordinal),
                "Runtime.evaluate exceptionDetails are surfaced as runtime failures");
        }
    }

    private static async Task TestRemovalFailuresAndTargetRacesAsync()
    {
        await using (var fake = new FakeCdpServer
        {
            InitialTargets =
            [
                new { targetId = "remove-one", type = "page", url = "app://codex/home" },
                new { targetId = "remove-two", type = "page", url = "app://-/index.html" }
            ]
        })
        {
            var session = await CdpRuntimeSession.ConnectAndApplyAsync(fake.Endpoint,
                Request("skin", "apply();", "restore();"), new FakeIdentityVerifier(), CancellationToken.None);
            fake.ErrorMessage = "synthetic early-script removal failure";
            fake.ErrorCommand = command => command.Method == "Page.removeScriptToEvaluateOnNewDocument" && command.SessionId == "session-remove-one";

            var error = await CaptureAsync(() => session.RemoveAndStopAsync(CancellationToken.None));
            Assert(error is AggregateException, "remove reports per-target cleanup failures after attempting all targets");
            Assert(fake.Commands.Any(command => command.Method == "Runtime.evaluate" && command.SessionId == "session-remove-two" && HasExpression(command, "restore();")),
                "one page cleanup failure does not prevent restore on the other Codex page");
            Assert(fake.Commands.Any(command => command.Method == "Target.setDiscoverTargets" &&
                command.Parameters.TryGetProperty("discover", out var discover) && discover.ValueKind == JsonValueKind.False),
                "remove disables target discovery even when one page cleanup fails");

            var firstAttemptsBeforeDispose = fake.Commands.Count(command => command.Method == "Page.removeScriptToEvaluateOnNewDocument" && command.SessionId == "session-remove-one");
            await session.DisposeAsync();
            var firstAttemptsAfterDispose = fake.Commands.Count(command => command.Method == "Page.removeScriptToEvaluateOnNewDocument" && command.SessionId == "session-remove-one");
            Assert(firstAttemptsAfterDispose == firstAttemptsBeforeDispose + 1,
                "Dispose retries an early script ID whose first removal failed");
        }

        await using (var fake = new FakeCdpServer
        {
            InitialTargets = [new { targetId = "race-one", type = "page", url = "app://codex/home" }]
        })
        await using (var session = await CdpRuntimeSession.ConnectAndApplyAsync(fake.Endpoint,
            Request("skin", "apply();", "restore();"), new FakeIdentityVerifier(), CancellationToken.None))
        {
            var shouldFail = 1;
            fake.ErrorMessage = "No target with given id";
            fake.ErrorCommand = command => command.Method == "Runtime.evaluate" && command.SessionId == "session-race-one" && Interlocked.Exchange(ref shouldFail, 0) == 1;
            var beforeRace = fake.LastSequence;
            await fake.SendEventAsync("Page.loadEventFired", new { timestamp = 4.0 }, "session-race-one");
            var racedCommand = await fake.WaitForCommandAsync(command => command.Sequence > beforeRace && command.Method == "Runtime.evaluate" && command.SessionId == "session-race-one");
            Assert(racedCommand.Method == "Runtime.evaluate", "target event issued a guard-only probe before the synthetic destroyed-target error");

            var beforeNextTarget = fake.LastSequence;
            await fake.SendEventAsync("Target.targetCreated", new { targetInfo = new { targetId = "race-two", type = "page", url = "app://-/index.html" } });
            var nextPageAdd = await fake.WaitForCommandAsync(command => command.Sequence > beforeNextTarget && command.Method == "Page.addScriptToEvaluateOnNewDocument");
            Assert(nextPageAdd.SessionId == "session-race-two" && session.IsConnected,
                "a destroyed target's protocol error is ignored while the browser WebSocket and other targets remain active");
            await session.RemoveAndStopAsync(CancellationToken.None);
        }
    }

    private static async Task TestVideoVolumeAsync()
    {
        await using var fake = new FakeCdpServer
        {
            InitialTargets =
            [
                new { targetId = "audio-one", type = "page", url = "app://codex/home" },
                new { targetId = "audio-two", type = "page", url = "app://-/index.html" },
                new { targetId = "unrelated", type = "page", url = "https://example.org" }
            ]
        };
        await using var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier());
        var applied = await coordinator.HandleAsync(new AgentCommand
        {
            Operation = AgentOperation.Apply,
            ApplyRequest = Request("audio", "apply();", "remove();", fake.Endpoint.ToString()) with { VideoVolume = 24 }
        }, CancellationToken.None);
        Assert(applied.AppliedTargetCount == 2, "audio test attaches to both application windows");

        var binding = fake.Commands.First(c => c.Method == "Runtime.addBinding").Parameters.GetProperty("name").GetString();
        var token = GetAppliedToken(fake.Commands.First(c => c.SessionId == "session-audio-one" &&
            c.Method == "Page.addScriptToEvaluateOnNewDocument"));
        async Task CheckReloadAsync(int volume)
        {
            var before = fake.LastSequence;
            await fake.SendEventAsync("Runtime.bindingCalled", new { name = binding, payload = token, executionContextId = 7 }, "session-audio-one");
            await fake.WaitForCommandAsync(c => c.Sequence > before && c.Method == "Runtime.evaluate" &&
                c.SessionId == "session-audio-one" && HasExpression(c, $"setVideoVolume?.({volume})"));
        }

        await CheckReloadAsync(24);
        Task<RuntimeStatus> Change(int value) => coordinator.HandleAsync(new AgentCommand
        {
            Operation = AgentOperation.SetVideoVolume, VideoVolume = value
        }, CancellationToken.None);
        foreach (var volume in new[] { 0, 63 })
        {
            var sequence = fake.LastSequence;
            var status = await Change(volume);
            var updates = fake.Commands.Where(c => c.Sequence > sequence).ToList();
            Assert(status.State == RuntimeStatusState.Connected && status.SkinId == "audio" &&
                updates.Count == 2 && updates.Select(c => c.SessionId).ToHashSet().SetEquals(["session-audio-one", "session-audio-two"]) &&
                updates.All(c => c.Method == "Runtime.evaluate" && HasExpression(c, $"setVideoVolume?.({volume})") &&
                    HasExpression(c, "__skinManagerApplied_") && !HasExpression(c, "apply();")),
                "live volume updates target only active skin windows without replacing the skin or reloading the video");
        }
        await CheckReloadAsync(63);
        var beforeInvalid = fake.LastSequence;
        Assert((await Change(110)).State == RuntimeStatusState.Error && fake.LastSequence == beforeInvalid,
            "out-of-range volume cannot reach a skin window");
        await coordinator.HandleAsync(new AgentCommand { Operation = AgentOperation.Stop }, CancellationToken.None);
    }

    private static async Task TestCachedStatusAndAgentDisconnectAsync()
    {
        await using (var fake = new FakeCdpServer())
        await using (var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier()))
        {
            var apply = await coordinator.HandleAsync(new AgentCommand
            {
                RequestId = Guid.NewGuid(),
                Operation = AgentOperation.Apply,
                ApplyRequest = Request("waiting", "apply();", "restore();", fake.Endpoint.ToString())
            }, CancellationToken.None);
            Assert(apply.State == RuntimeStatusState.Connected && apply.AppliedTargetCount == 0 && !apply.Message!.Contains("已应用", StringComparison.Ordinal) &&
                apply.ConnectedInstance == FakeConnectedIdentity,
                "a manual endpoint returns its actual connected identity and is not reported as applied without Codex targets");

            var sequence = fake.LastSequence;
            var cached = await coordinator.HandleAsync(new AgentCommand { RequestId = Guid.NewGuid(), Operation = AgentOperation.GetStatus }, CancellationToken.None);
            Assert(cached.AppliedTargetCount == 0 && fake.LastSequence == sequence,
                "GetStatus returns the cached NamedPipe status without issuing a CDP probe or reinjection");

            var beforeTarget = fake.LastSequence;
            await fake.SendEventAsync("Target.targetCreated", new { targetInfo = new { targetId = "late-page", type = "page", url = "app://codex/home" } });
            await fake.SendEventAsync("Page.loadEventFired", new { timestamp = 5.0 }, "session-late-page");
            await fake.WaitForCommandAsync(command => command.Sequence > beforeTarget && command.Method == "Runtime.evaluate" &&
                command.SessionId == "session-late-page" && HasExpression(command, "apply();"));
            var statusBarrier = await fake.WaitForCommandAsync(command => command.Sequence > beforeTarget && command.Method == "Runtime.evaluate" &&
                command.SessionId == "session-late-page" && !HasExpression(command, "apply();"));
            Assert(statusBarrier.SessionId == "session-late-page", "the existing page event loop completed the apply before status refresh");
            var afterApply = fake.LastSequence;
            var updated = await coordinator.HandleAsync(new AgentCommand { RequestId = Guid.NewGuid(), Operation = AgentOperation.GetStatus }, CancellationToken.None);
            Assert(updated.AppliedTargetCount == 1 && updated.Message!.Contains("已应用", StringComparison.Ordinal) && fake.LastSequence == afterApply,
                "AppliedTargetCount updates from the existing target event while GetStatus remains cache-only");

            var stopped = await coordinator.HandleAsync(new AgentCommand { RequestId = Guid.NewGuid(), Operation = AgentOperation.Stop }, CancellationToken.None);
            Assert(stopped.State == RuntimeStatusState.Stopped && stopped.IsDebugPortOpen is null,
                "Stop reports only manager disconnection and leaves target port status unknown");
        }

        await using (var fake = new FakeCdpServer
        {
            InitialTargets = [new { targetId = "disconnect-page", type = "page", url = "app://codex/home" }]
        })
        await using (var coordinator = new RuntimeCoordinator(new FakeIdentityVerifier()))
        {
            var connected = await coordinator.HandleAsync(new AgentCommand
            {
                RequestId = Guid.NewGuid(),
                Operation = AgentOperation.Apply,
                ApplyRequest = Request("disconnect", "apply();", "restore();", fake.Endpoint.ToString())
            }, CancellationToken.None);
            Assert(connected.State == RuntimeStatusState.Connected, "fake browser starts an active pinned CDP session");
            await fake.CloseWebSocketAsync();
            await coordinator.SessionTerminated.WaitAsync(TimeSpan.FromSeconds(3));
            Assert(!coordinator.HasActiveSession, "browser WebSocket loss ends the Agent session without reconnecting");
            var stoppedAfterDisconnect = await coordinator.HandleAsync(new AgentCommand { RequestId = Guid.NewGuid(), Operation = AgentOperation.GetStatus }, CancellationToken.None);
            Assert(stoppedAfterDisconnect.State == RuntimeStatusState.Stopped && stoppedAfterDisconnect.SkinId is null &&
                stoppedAfterDisconnect.Endpoint is null && stoppedAfterDisconnect.ConnectedInstance is null,
                "browser exit clears the old skin, endpoint, and process identity from cached status");

            await using var replacementFake = new FakeCdpServer();
            var reconnected = await coordinator.HandleAsync(new AgentCommand
            {
                RequestId = Guid.NewGuid(),
                Operation = AgentOperation.Apply,
                ApplyRequest = Request("reconnect", "reconnected();", "restore();", replacementFake.Endpoint.ToString())
            }, CancellationToken.None);
            Assert(reconnected.State == RuntimeStatusState.Connected && reconnected.Endpoint == replacementFake.Endpoint.ToString() &&
                reconnected.ConnectedInstance == FakeConnectedIdentity,
                "a later Apply discards the dead session and can establish a fresh verified connection");
        }

        var missingAgent = Path.Combine(Path.GetTempPath(), "SkinManager.Agent.missing." + Guid.NewGuid().ToString("N") + ".exe");
        var controller = new RuntimeController(missingAgent, "SkinManager.Runtime.Tests." + Guid.NewGuid().ToString("N"));
        var initialStatus = await controller.GetStatusAsync();
        Assert(initialStatus.State == RuntimeStatusState.Stopped && !File.Exists(missingAgent),
            "initial status lookup does not launch the Agent or touch a debug endpoint");
    }

    private static async Task TestDisconnectAndEndpointRejectionAsync()
    {
        await using (var fake = new FakeCdpServer())
        {
            var endpointVerifier = new FakeIdentityVerifier();
            await using var client = await CdpBrowserClient.ConnectAsync(fake.Endpoint, endpointVerifier, CancellationToken.None);
            Assert(endpointVerifier.VerifiedEndpoints.SequenceEqual([fake.Endpoint, fake.Endpoint]),
                "the selected loopback endpoint is identity-checked both before and after opening its browser WebSocket");
            Assert(await CdpBrowserClient.IsSupportedEndpointAsync(fake.Endpoint, CancellationToken.None),
                "the fast discovery probe recognizes a valid browser CDP endpoint");

            await fake.CloseWebSocketAsync();
            var error = await CaptureAsync(async () => await client.Events.Completion.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert(error is IOException, "browser WebSocket disconnect completes the event stream with an error");
            Assert(!client.IsConnected, "browser WebSocket disconnect marks the pinned connection unavailable");
        }

        var nonLoopbackRejected = await CaptureAsync(() => CdpBrowserClient.ConnectAsync(new Uri("http://example.com:9335"),
            new FakeIdentityVerifier(), CancellationToken.None));
        Assert(nonLoopbackRejected is ArgumentException, "non-loopback endpoints are rejected before any network request");

        await using var badResponse = new FakeCdpServer { VersionStatusCode = HttpStatusCode.ServiceUnavailable };
        Assert(!await CdpBrowserClient.IsSupportedEndpointAsync(badResponse.Endpoint, CancellationToken.None),
            "the discovery probe rejects an HTTP service without a successful CDP version response");
        var responseError = await CaptureAsync(() => CdpBrowserClient.ConnectAsync(badResponse.Endpoint, new FakeIdentityVerifier(), CancellationToken.None));
        Assert(responseError is InvalidOperationException && responseError.Message.Contains("HTTP 503", StringComparison.Ordinal),
            "non-success /json/version responses fail closed");

        await using var malformedResponse = new FakeCdpServer { VersionJsonOverride = "[]" };
        Assert(!await CdpBrowserClient.IsSupportedEndpointAsync(malformedResponse.Endpoint, CancellationToken.None),
            "the discovery probe rejects non-object JSON without failing instance enumeration");

        await using var badBrowserSocket = new FakeCdpServer { BrowserWebSocketPath = "/devtools/page/not-a-browser" };
        Assert(!await CdpBrowserClient.IsSupportedEndpointAsync(badBrowserSocket.Endpoint, CancellationToken.None),
            "a page WebSocket endpoint is not accepted as the browser CDP endpoint");
        var identityVerifier = new FakeIdentityVerifier();
        var browserSocketError = await CaptureAsync(() => CdpBrowserClient.ConnectAsync(badBrowserSocket.Endpoint, identityVerifier, CancellationToken.None));
        Assert(browserSocketError is InvalidOperationException && identityVerifier.Calls == 1,
            "a page WebSocket cannot impersonate the required browser WebSocket identity after its local owner is checked");

        await using var reusedEndpoint = new FakeCdpServer();
        var changingIdentityVerifier = new FakeIdentityVerifier
        {
            IdentityForCall = call => new BrowserProcessIdentity(
                call == 1 ? FakeConnectedIdentity.ProcessId : FakeConnectedIdentity.ProcessId + 1,
                FakeCodexExecutablePath,
                FakeConnectedIdentity.StartedAtUtc)
        };
        var reusedError = await CaptureAsync(() => CdpBrowserClient.ConnectAsync(reusedEndpoint.Endpoint, changingIdentityVerifier, CancellationToken.None));
        Assert(reusedError is InvalidOperationException && reusedError.Message.Contains("发生变化", StringComparison.Ordinal) &&
            changingIdentityVerifier.VerifiedEndpoints.SequenceEqual([reusedEndpoint.Endpoint, reusedEndpoint.Endpoint]),
            "a listener that changes process identity during WebSocket connection is rejected at the same selected address");
    }

    private static RuntimeApplyRequest Request(string skinId, string runtimeScript, string removeScript, string? endpoint = null) => new()
    {
        SkinId = skinId,
        RuntimeScript = runtimeScript,
        RemoveScript = removeScript,
        Endpoint = endpoint ?? "http://127.0.0.1:9335"
    };

    private static bool HasExpression(FakeCommand command, string value) =>
        command.Parameters.TryGetProperty("expression", out var expression) && expression.GetString()!.Contains(value, StringComparison.Ordinal);

    private static string GetAppliedToken(FakeCommand earlyScript)
    {
        var source = earlyScript.Parameters.GetProperty("source").GetString()!;
        const string marker = "notify(\"";
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException("The generated early script has no applied-token notification.");
        start += marker.Length;
        var end = source.IndexOf("\")", start, StringComparison.Ordinal);
        if (end < 0)
            throw new InvalidOperationException("The generated early script has a malformed applied-token notification.");
        return source[start..end];
    }

    private static async Task<Exception> CaptureAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { return ex; }
        throw new InvalidOperationException("Expected an exception, but operation succeeded.");
    }

    private static void Assert(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException("FAIL: " + description);
        Console.WriteLine("PASS: " + description);
    }
}

internal sealed class HealthSnapshotInstanceService(IReadOnlyList<CodexInstance> instances) : ICodexInstanceService
{
    public Task<IReadOnlyList<CodexInstance>> GetInstancesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(instances);
    }

    public Task<CodexLocateResult> LocateAsync(CodexInstance instance, CancellationToken cancellationToken = default) =>
        Task.FromException<CodexLocateResult>(new InvalidOperationException("Unexpected locate call."));

    public Task<CodexCloseOperationResult> CloseAsync(
        CodexInstance instance,
        bool force = false,
        CancellationToken cancellationToken = default) =>
        Task.FromException<CodexCloseOperationResult>(new InvalidOperationException("Unexpected close call."));
}

internal sealed record FakeStoreActivationRequest(string AppUserModelId, string Arguments);

internal sealed class FakeRuntimeLaunchPlatform : IRuntimeLaunchPlatform
{
    public bool IsWindows { get; set; } = true;
    public bool CodexProcessRunning { get; set; }
    public Exception? ActivationFailure { get; set; }
    public Func<CancellationToken, Task<uint>>? ActivationHandler { get; set; }
    public List<FakeStoreActivationRequest> ActivationRequests { get; } = [];

    public bool IsCodexProcessRunning() => CodexProcessRunning;

    public Task<uint> ActivateStoreAppAsync(string appUserModelId, string arguments, CancellationToken cancellationToken)
    {
        ActivationRequests.Add(new(appUserModelId, arguments));
        if (ActivationFailure is { } failure)
            return Task.FromException<uint>(failure);
        return ActivationHandler?.Invoke(cancellationToken) ?? Task.FromResult(4321u);
    }
}

internal sealed class FakeIdentityVerifier : ICodexEndpointIdentityVerifier
{
    public static DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
    public int Calls { get; private set; }
    public List<Uri> VerifiedEndpoints { get; } = [];
    public Func<int, BrowserProcessIdentity>? IdentityForCall { get; init; }

    public Task<BrowserProcessIdentity> VerifyListenerAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (endpoint.Port == 9335)
            throw new InvalidOperationException("The fake test server must not use the real default endpoint port.");
        Calls++;
        VerifiedEndpoints.Add(endpoint);
        return Task.FromResult(IdentityForCall?.Invoke(Calls) ?? new BrowserProcessIdentity(4242, Program.FakeCodexExecutablePath, StartedAtUtc));
    }
}

internal sealed class FakeCodexInstancePlatform : ICodexInstancePlatform
{
    private readonly Dictionary<int, int> _pendingTerminationObservations = [];
    public List<CodexProcessCandidate> Candidates { get; } = [];
    public Dictionary<int, CodexProcessIdentity> CurrentIdentities { get; } = [];
    public List<CodexProcessRelation> Relations { get; } = [];
    public Dictionary<int, List<CodexWindowInfo>> Windows { get; } = [];
    public Dictionary<int, List<CodexListenerEndpoint>> ListenerEndpoints { get; } = [];
    public List<long> LocatedWindows { get; } = [];
    public List<CodexProcessIdentity> LocatedIdentities { get; } = [];
    public List<CodexProcessIdentity> NativeQuitRequests { get; } = [];
    public Dictionary<int, CodexNativeQuitRequest> NativeQuitResponses { get; } = [];
    public Dictionary<int, List<int>> QuitExitProcessIds { get; } = [];
    public List<int> TerminatedPids { get; } = [];
    public bool ForegroundAllowed { get; set; } = true;
    public HashSet<int> AccessDeniedIdentities { get; } = [];
    public Dictionary<int, int> TerminationObservationDelay { get; } = [];
    public Dictionary<int, Action> OnTerminate { get; } = [];
    public Dictionary<int, Action> OnNativeQuit { get; } = [];
    public Action? OnNextEnumerateRelations { get; set; }

    public IReadOnlyList<CodexProcessCandidate> EnumerateCandidates(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Candidates.Where(candidate => CurrentIdentities.TryGetValue(candidate.Identity.ProcessId, out var current) &&
            SameIdentity(current, candidate.Identity) && !AccessDeniedIdentities.Contains(candidate.Identity.ProcessId)).ToArray();
    }

    public CodexProcessIdentity? GetIdentity(int processId) => AccessDeniedIdentities.Contains(processId) ? null : CurrentIdentities.GetValueOrDefault(processId);

    public CodexProcessObservation ObserveProcess(int processId)
    {
        if (!CurrentIdentities.TryGetValue(processId, out var identity))
            return new(CodexProcessObservationState.Exited, null);
        if (AccessDeniedIdentities.Contains(processId))
            return new(CodexProcessObservationState.Unknown, null, $"fake access denied PID {processId}");
        if (_pendingTerminationObservations.TryGetValue(processId, out var remaining))
        {
            if (remaining <= 0)
            {
                CurrentIdentities.Remove(processId);
                _pendingTerminationObservations.Remove(processId);
                return new(CodexProcessObservationState.Exited, null);
            }
            _pendingTerminationObservations[processId] = remaining - 1;
        }
        return new(CodexProcessObservationState.Running, identity);
    }

    public IReadOnlyList<CodexProcessRelation> EnumerateProcessRelations(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var running = CurrentIdentities.Keys.ToHashSet();
        var relations = Relations.Where(relation => running.Contains(relation.ProcessId)).ToArray();
        var afterEnumeration = OnNextEnumerateRelations;
        OnNextEnumerateRelations = null;
        afterEnumeration?.Invoke();
        return relations;
    }

    public bool IsCodexIdentity(CodexProcessIdentity identity) => Candidates.Any(candidate =>
        candidate.Identity.ProcessId == identity.ProcessId &&
        candidate.ProductName.Equals("Codex", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(candidate.Identity.ExecutablePath, identity.ExecutablePath, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<CodexWindowInfo> GetVisibleTopLevelWindows(int processId) =>
        (Windows.GetValueOrDefault(processId) ?? []).Where(window => window.IsVisible).ToArray();

    public IReadOnlyList<CodexListenerEndpoint> GetLoopbackListenerEndpoints(int port) =>
        ListenerEndpoints.GetValueOrDefault(port) ?? [];

    public bool RestoreAndForeground(CodexProcessIdentity expectedIdentity, long windowHandle)
    {
        LocatedWindows.Add(windowHandle);
        LocatedIdentities.Add(expectedIdentity);
        return ForegroundAllowed;
    }

    public CodexNativeQuitRequest TrySendNativeQuit(CodexProcessIdentity expectedIdentity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NativeQuitRequests.Add(expectedIdentity);
        if (OnNativeQuit.TryGetValue(expectedIdentity.ProcessId, out var action))
            action();
        var response = NativeQuitResponses.GetValueOrDefault(expectedIdentity.ProcessId,
            new(CodexNativeQuitRequestState.Unavailable, "fake native Quit unavailable"));
        if (response.State == CodexNativeQuitRequestState.Requested && QuitExitProcessIds.TryGetValue(expectedIdentity.ProcessId, out var exits))
            foreach (var processId in exits)
                CurrentIdentities.Remove(processId);
        return response;
    }

    public void TerminateProcess(CodexProcessIdentity expectedIdentity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CurrentIdentities.TryGetValue(expectedIdentity.ProcessId, out var current) || !SameIdentity(current, expectedIdentity))
            throw new InvalidOperationException($"fake PID {expectedIdentity.ProcessId} identity changed");
        TerminatedPids.Add(expectedIdentity.ProcessId);
        if (OnTerminate.TryGetValue(expectedIdentity.ProcessId, out var action))
            action();
        if (TerminationObservationDelay.TryGetValue(expectedIdentity.ProcessId, out var delayedObservations))
            _pendingTerminationObservations[expectedIdentity.ProcessId] = delayedObservations;
        else
            CurrentIdentities.Remove(expectedIdentity.ProcessId);
    }

    public void AddRoot(CodexProcessCandidate candidate, int parentProcessId)
    {
        Candidates.Add(candidate with { ParentProcessId = parentProcessId });
        CurrentIdentities[candidate.Identity.ProcessId] = candidate.Identity;
        Relations.Add(new(candidate.Identity.ProcessId, parentProcessId, Path.GetFileName(candidate.Identity.ExecutablePath)));
    }

    public void AddChild(CodexProcessIdentity identity, int parentProcessId)
    {
        CurrentIdentities[identity.ProcessId] = identity;
        Relations.Add(new(identity.ProcessId, parentProcessId, Path.GetFileName(identity.ExecutablePath)));
    }

    private static bool SameIdentity(CodexProcessIdentity left, CodexProcessIdentity right) =>
        left.ProcessId == right.ProcessId && left.StartedAtUtc.UtcDateTime == right.StartedAtUtc.UtcDateTime &&
        string.Equals(Path.GetFullPath(left.ExecutablePath), Path.GetFullPath(right.ExecutablePath), StringComparison.OrdinalIgnoreCase);
}

internal sealed record FakeCommand(int Sequence, int Id, string Method, JsonElement Parameters, string? SessionId);

internal sealed class FakeLocaleSettings
{
    public string? Locale { get; set; } = "fr-FR";
    public bool BridgeReady { get; set; } = true;
    public int WriteCount { get; private set; }

    public object? Evaluate(FakeCommand command)
    {
        if (command.Method != "Runtime.evaluate" || !command.Parameters.TryGetProperty("expression", out var expressionElement))
            return null;
        var expression = expressionElement.GetString() ?? string.Empty;
        if (expression.Contains("SM:locale-hook", StringComparison.Ordinal))
        {
            var enabled = !expression.Contains("enabled=false", StringComparison.Ordinal);
            if (!enabled)
                return new { state = "disabled" };
            return BridgeReady
                ? new { state = "hooked", hookInstalled = true }
                : new { state = "pending" };
        }
        if (expression.Contains("SM:locale-read", StringComparison.Ordinal))
            return BridgeReady ? new { state = "ready", value = Locale } : new { state = "pending" };
        if (expression.Contains("SM:locale-write", StringComparison.Ordinal))
        {
            if (!BridgeReady)
                return new { state = "pending" };
            Locale = "zh-CN";
            WriteCount++;
            return new { state = "applied", value = Locale };
        }
        if (expression.Contains("SM:locale-restore", StringComparison.Ordinal))
        {
            if (!BridgeReady)
                return new { state = "pending" };
            if (Locale != "zh-CN")
                return new { state = "preserved", value = Locale };
            Locale = "fr-FR";
            WriteCount++;
            return new { state = "restored", value = Locale };
        }
        return null;
    }
}

internal sealed class FakeCdpServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<FakeCommand> _commands = Channel.CreateUnbounded<FakeCommand>();
    private readonly ConcurrentQueue<FakeCommand> _recorded = new();
    private readonly ConcurrentDictionary<string, JsonElement> _targetInfos = new(StringComparer.Ordinal);
    private readonly object _targetInitializationGate = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly Task _httpLoop;
    private Task? _socketLoop;
    private WebSocket? _socket;
    private int _sequence;
    private int _scriptId;
    private int? _deferredSlowId;
    private bool _targetInfosInitialized;

    public int Port { get; }
    public Uri Endpoint => new($"http://127.0.0.1:{Port}/");
    public object[] InitialTargets { get; init; } = [];
    public HttpStatusCode VersionStatusCode { get; init; } = HttpStatusCode.OK;
    public string? VersionJsonOverride { get; init; }
    public string BrowserWebSocketPath { get; init; } = "/devtools/browser/fake-session";
    public string? ErrorMethod { get; init; }
    public string ErrorMessage { get; set; } = "fake protocol error";
    public Func<FakeCommand, bool>? ErrorCommand { get; set; }
    public Func<FakeCommand, object?>? EvaluateResponse { get; set; }
    public bool EvaluateValue { get; set; } = true;
    public bool ExceptionOnNextEvaluate { get; set; }
    public int LastSequence => Volatile.Read(ref _sequence);
    public FakeCommand[] Commands => _recorded.ToArray();

    public FakeCdpServer()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        if (Port == 9335)
            throw new InvalidOperationException("Random test port unexpectedly matched the real default port.");
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _httpLoop = ServeHttpAsync();
    }

    public async Task<FakeCommand> WaitForCommandAsync(Func<FakeCommand, bool> predicate, int afterSequence = 0)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (true)
        {
            var existing = _recorded.FirstOrDefault(command => command.Sequence > afterSequence && predicate(command));
            if (existing is not null)
                return existing;
            var command = await _commands.Reader.ReadAsync(timeout.Token);
            if (command.Sequence > afterSequence && predicate(command))
                return command;
        }
    }

    public Task<bool> HasCommandAsync(Func<FakeCommand, bool> predicate) => Task.FromResult(_recorded.Any(predicate));

    public async Task SendEventAsync(string method, object parameters, string? sessionId = null)
    {
        UpdateTargetSnapshot(method, parameters);
        var payload = sessionId is null
            ? JsonSerializer.SerializeToUtf8Bytes(new { method, @params = parameters })
            : JsonSerializer.SerializeToUtf8Bytes(new { method, @params = parameters, sessionId });
        await SendSocketMessageAsync(payload, CancellationToken.None);
    }

    public async Task CloseWebSocketAsync()
    {
        if (_socket is { State: WebSocketState.Open } socket)
        {
            await _sendGate.WaitAsync();
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "fake close", CancellationToken.None); }
            finally { _sendGate.Release(); }
        }
    }

    private async Task ServeHttpAsync()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested && _listener.IsListening)
            {
                var context = await _listener.GetContextAsync();
                if (context.Request.Url?.AbsolutePath == "/json/version")
                {
                    context.Response.StatusCode = (int)VersionStatusCode;
                    if (VersionStatusCode == HttpStatusCode.OK)
                    {
                        var body = VersionJsonOverride is null
                            ? JsonSerializer.SerializeToUtf8Bytes(new
                            {
                                Browser = "Codex/fake",
                                webSocketDebuggerUrl = $"ws://127.0.0.1:{Port}{BrowserWebSocketPath}"
                            })
                            : Encoding.UTF8.GetBytes(VersionJsonOverride);
                        context.Response.ContentType = "application/json";
                        context.Response.ContentLength64 = body.Length;
                        await context.Response.OutputStream.WriteAsync(body, _lifetime.Token);
                    }
                    context.Response.Close();
                }
                else if (context.Request.IsWebSocketRequest && context.Request.Url?.AbsolutePath == BrowserWebSocketPath)
                {
                    var accepted = await context.AcceptWebSocketAsync(null);
                    _socket = accepted.WebSocket;
                    _socketLoop = ServeWebSocketAsync(_socket);
                }
                else
                {
                    context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                    context.Response.Close();
                }
            }
        }
        catch (Exception ex) when (_lifetime.IsCancellationRequested && ex is HttpListenerException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private async Task ServeWebSocketAsync(WebSocket socket)
    {
        var buffer = new byte[8192];
        try
        {
            while (!_lifetime.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), _lifetime.Token);
                    if (frame.MessageType == WebSocketMessageType.Close)
                        return;
                    message.Write(buffer, 0, frame.Count);
                } while (!frame.EndOfMessage);

                using var document = JsonDocument.Parse(message.ToArray());
                var root = document.RootElement;
                if (!root.TryGetProperty("id", out var idValue))
                    continue;
                var id = idValue.GetInt32();
                var method = root.GetProperty("method").GetString()!;
                var parameters = root.TryGetProperty("params", out var paramsValue) ? paramsValue.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
                var sessionId = root.TryGetProperty("sessionId", out var sessionValue) ? sessionValue.GetString() : null;
                var command = new FakeCommand(Interlocked.Increment(ref _sequence), id, method, parameters, sessionId);
                _recorded.Enqueue(command);
                await _commands.Writer.WriteAsync(command, _lifetime.Token);
                await RespondAsync(command, socket);
            }
        }
        catch (Exception ex) when (_lifetime.IsCancellationRequested && ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
        }
    }

    private async Task RespondAsync(FakeCommand command, WebSocket socket)
    {
        if (command.Method == "Test.slow")
        {
            _deferredSlowId = command.Id;
            return;
        }
        if (command.Method == "Test.fast")
        {
            await SendResponseAsync(new { id = command.Id, result = new { value = "fast" } }, socket);
            if (_deferredSlowId is { } slowId)
                await SendResponseAsync(new { id = slowId, result = new { value = "slow" } }, socket);
            return;
        }
        if (string.Equals(command.Method, ErrorMethod, StringComparison.Ordinal))
        {
            await SendResponseAsync(new { id = command.Id, error = new { code = -32000, message = ErrorMessage } }, socket);
            return;
        }
        if (ErrorCommand?.Invoke(command) == true)
        {
            await SendResponseAsync(new { id = command.Id, error = new { code = -32000, message = ErrorMessage } }, socket);
            return;
        }
        if (command.Method == "Target.getTargets")
        {
            await SendResponseAsync(new { id = command.Id, result = new { targetInfos = GetTargetSnapshot() } }, socket);
            return;
        }
        if (command.Method == "Target.attachToTarget")
        {
            var targetId = command.Parameters.GetProperty("targetId").GetString();
            await SendResponseAsync(new { id = command.Id, result = new { sessionId = "session-" + targetId } }, socket);
            return;
        }
        if (command.Method == "Page.addScriptToEvaluateOnNewDocument")
        {
            var scriptId = "script-" + Interlocked.Increment(ref _scriptId);
            await SendResponseAsync(new { id = command.Id, result = new { identifier = scriptId } }, socket);
            return;
        }
        if (command.Method == "Runtime.evaluate")
        {
            if (ExceptionOnNextEvaluate)
            {
                ExceptionOnNextEvaluate = false;
                await SendResponseAsync(new { id = command.Id, result = new { result = new { type = "undefined" }, exceptionDetails = new { text = "fake JavaScript exception" } } }, socket);
                return;
            }
            if (EvaluateResponse?.Invoke(command) is { } evaluatedValue)
            {
                await SendResponseAsync(new { id = command.Id, result = new { result = new { type = "object", value = evaluatedValue } } }, socket);
                return;
            }
            await SendResponseAsync(new { id = command.Id, result = new { result = new { type = "boolean", value = EvaluateValue } } }, socket);
            return;
        }
        await SendResponseAsync(new { id = command.Id, result = new { } }, socket);
    }

    private async Task SendResponseAsync<T>(T response, WebSocket socket) =>
        await SendSocketMessageAsync(JsonSerializer.SerializeToUtf8Bytes(response), CancellationToken.None, socket);

    private async Task SendSocketMessageAsync(byte[] payload, CancellationToken cancellationToken, WebSocket? socketOverride = null)
    {
        var socket = socketOverride ?? _socket ?? throw new InvalidOperationException("No fake CDP WebSocket is connected.");
        await _sendGate.WaitAsync(cancellationToken);
        try { await socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, cancellationToken); }
        finally { _sendGate.Release(); }
    }

    private void UpdateTargetSnapshot(string method, object parameters)
    {
        lock (_targetInitializationGate)
        {
            EnsureTargetSnapshotInitialized();
            var data = JsonSerializer.SerializeToElement(parameters);
            if (method is "Target.targetCreated" or "Target.targetInfoChanged" && data.TryGetProperty("targetInfo", out var targetInfo))
            {
                var targetId = targetInfo.GetProperty("targetId").GetString();
                if (targetId is not null)
                    _targetInfos[targetId] = targetInfo.Clone();
            }
            else if (method == "Target.targetDestroyed" && data.TryGetProperty("targetId", out var destroyedId))
            {
                var targetId = destroyedId.GetString();
                if (targetId is not null)
                    _targetInfos.TryRemove(targetId, out _);
            }
        }
    }

    private JsonElement[] GetTargetSnapshot()
    {
        lock (_targetInitializationGate)
        {
            EnsureTargetSnapshotInitialized();
            return _targetInfos.Values.ToArray();
        }
    }

    private void EnsureTargetSnapshotInitialized()
    {
        if (_targetInfosInitialized)
            return;
        foreach (var target in InitialTargets)
        {
            var info = JsonSerializer.SerializeToElement(target);
            if (info.TryGetProperty("targetId", out var idValue) && idValue.GetString() is { } id)
                _targetInfos[id] = info.Clone();
        }
        _targetInfosInitialized = true;
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        try { _listener.Stop(); }
        catch { }
        try { _socket?.Abort(); }
        catch { }
        try { await _httpLoop.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch { }
        if (_socketLoop is not null)
        {
            try { await _socketLoop.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch { }
        }
        _listener.Close();
        _sendGate.Dispose();
        _lifetime.Dispose();
    }
}
