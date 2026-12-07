using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SkinManager.Core;
using SkinManager.Desktop;
using SkinManager.Runtime;

namespace SkinManager.Preview.Tests;

internal static class DesktopShellChecks
{
    private const int WmClose = 0x0010;
    private const int WmSysCommand = 0x0112;
    private const int ScClose = 0xF060;

    internal static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "SkinManagerDesktopShell", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var preferencesPath = Path.Combine(root, "app-preferences.json");
        var closeAnswer = MessageBoxResult.Cancel;
        var closePrompts = 0;
        var window = CreateMainWindow(root, _ =>
        {
            closePrompts++;
            return closeAnswer;
        });
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.SetResult();
        var originalMode = AppThemeService.Mode;
        try
        {
            File.WriteAllText(preferencesPath, """{"Mode":"Day"}""");
            AppThemeService.Initialize(preferencesPath);
            Check(!AppThemeService.CloseToTray && AppThemeService.Mode == AppThemeMode.Day,
                "Existing display preference loads with close to tray disabled by default");

            var settings = new SettingsWindow();
            try
            {
                var option = (CheckBox)settings.FindName("CloseToTrayCheckBox");
                Check(option.IsChecked == false, "General settings shows the disabled tray preference");
                option.IsChecked = true;
                option.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AppThemeService.SetMode(AppThemeMode.Night);
                AppThemeService.Initialize(preferencesPath);
                Check(AppThemeService.CloseToTray && AppThemeService.Mode == AppThemeMode.Night,
                    "Tray and display preferences survive updates and reload together");
            }
            finally
            {
                settings.Close();
            }

            window.Show();
            await VerifyAnnouncementAsync(window);
            var monitor = typeof(MainWindow).GetField("_runtimeStatusRefreshTimer", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(window) as DispatcherTimer ?? throw new InvalidOperationException("Runtime status monitor unavailable.");
            await WaitUntilAsync(() => monitor.IsEnabled);

            var handle = new WindowInteropHelper(window).Handle;
            var workArea = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            var normalPosition = new Point(window.Left, window.Top);
            SendMessage(handle, WmSysCommand, ScClose, 0);
            Check(!window.IsVisible && !closed.Task.IsCompleted &&
                  !Application.Current.Windows.OfType<TrayPopupWindow>().Any(),
                "Title-bar close hides the manager with no popup until the tray icon is used");
            Check(!monitor.IsEnabled, "Hiding the manager to the tray stops the runtime status monitor");
            window.ShowTrayPopup(workArea);
            var popup = Application.Current.Windows.OfType<TrayPopupWindow>().Single();
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(popup), 0, Key.Escape)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            popup.RaiseEvent(escape);
            Check(!popup.IsVisible && !window.IsVisible, "Escape dismisses the tray popup and keeps the manager hidden");

            window.ShowTrayPopup(workArea);
            popup = Application.Current.Windows.OfType<TrayPopupWindow>().Single();
            ((Button)popup.FindName("RestoreButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(window.IsVisible && window.WindowState == WindowState.Normal &&
                  new Point(window.Left, window.Top) == normalPosition,
                "Tray restore brings back the same window at its previous position");
            Check(monitor.IsEnabled, "Restoring the manager from the tray resumes the runtime status monitor");

            window.WindowState = WindowState.Maximized;
            SendMessage(handle, WmSysCommand, ScClose, 0);
            window.ShowTrayPopup(workArea);
            popup = Application.Current.Windows.OfType<TrayPopupWindow>().Single();
            ((Button)popup.FindName("RestoreButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(window.IsVisible && window.WindowState == WindowState.Maximized,
                "Tray restore preserves a maximized main window");

            ((MenuItem)window.FindName("NewSkinButton")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var editor = (SkinEditorView)window.FindName("SkinEditor");
            ((TextBox)editor.FindName("NameInput")).Text = "Tray draft";
            SendMessage(handle, WmSysCommand, ScClose, 0);
            Check(!window.IsVisible && editor.IsDirty && closePrompts == 0,
                "Closing to the tray preserves a dirty draft without a prompt");

            SendMessage(handle, WmClose, 0, 0);
            await WaitUntilAsync(() => closePrompts == 1);
            Check(window.IsVisible && editor.IsDirty && !closed.Task.IsCompleted,
                "Canceling true exit from the tray restores the dirty draft window");

            SendMessage(handle, WmSysCommand, ScClose, 0);
            closeAnswer = MessageBoxResult.No;
            SendMessage(handle, WmClose, 0, 0);
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(closed.Task.IsCompletedSuccessfully && closePrompts == 2,
                "External/installer close exits the manager from the tray after the draft decision");

            VerifyPopupAppearance(workArea);

            AppThemeService.SetCloseToTray(false);
            var normalWindow = CreateMainWindow(root);
            var normalClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            normalWindow.Closed += (_, _) => normalClosed.SetResult();
            normalWindow.Show();
            SendMessage(new WindowInteropHelper(normalWindow).Handle, WmSysCommand, ScClose, 0);
            await normalClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(normalClosed.Task.IsCompletedSuccessfully, "Title-bar close exits with the tray preference disabled");
        }
        finally
        {
            if (!closed.Task.IsCompleted)
            {
                window.Close();
            }
            AppThemeService.SetCloseToTray(false);
            AppThemeService.SetMode(originalMode);
        }

        await VerifyV2AppearanceAsync(Path.Combine(root, "skin-v2"));
    }

    private static async Task VerifyV2AppearanceAsync(string root)
    {
        var ayanami = ReadV2Fixture("Ayanami");
        var saya = ReadV2Fixture("Saya");
        var singleAyanami = ReadV2Fixture("Ayanami", singleLight: true);
        var store = new SkinStore(Path.Combine(root, "skins"));
        store.Initialize();
        foreach (var package in new[] { ayanami, saya, singleAyanami })
        {
            store.Save(package, replaceExisting: false);
        }

        var preferencesPath = Path.Combine(root, "preferences");
        var preferences = StartupPreferencesService.CreatePreview(preferencesPath);
        preferences.RecordLastSelectedSkin(ayanami.Id);
        var basePackage = App.ReadEmbeddedBasePackage();
        var previewDirectory = Path.Combine(root, "preview");

        const string connectedEndpoint = "http://[::1]:9335/";
        var identity = new CodexProcessIdentity(46_018, DateTimeOffset.UnixEpoch.AddDays(20_000),
            Path.Combine(root, "Fixture.Codex.exe"));
        var fixture = new AppearanceFixtureInstance(new CodexInstance(identity, "Fixture Codex", 0, 9335, null)
        {
            DebugEndpoint = connectedEndpoint
        });
        var requests = new List<RuntimeApplyRequest>();
        RuntimeStatus? activeStatus = null;

        MainWindow CreateWindow(IStartupPreferencesService startupPreferences, bool restoreRuntime = false)
        {
            var manager = new MainWindow(store, basePackage, previewDirectory, readRuntimeStatusOnLoad: restoreRuntime,
                codexInstanceService: fixture,
                runtimeStatusReader: restoreRuntime ? _ => Task.FromResult(activeStatus!) : null,
                startupPreferencesService: startupPreferences);
            ((Button)manager.FindName("PreviewPowerButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            manager.SetRuntimeApplyWorkflowForTesting(new RuntimeApplyWorkflow(
                (_, _) => throw new InvalidOperationException("An appearance change attempted to launch Codex."),
                (request, _) =>
                {
                    requests.Add(request);
                    activeStatus = new RuntimeStatus(RuntimeStatusState.Connected, request.SkinId,
                        request.Endpoint, "Fixture applied.", true, 1, request.ExpectedInstance,
                        userTransparency: request.UserTransparency);
                    return Task.FromResult(activeStatus);
                },
                fixture));
            return manager;
        }

        var window = CreateWindow(preferences);
        window.Show();
        try
        {
            var list = (ListBox)window.FindName("SkinList");
            var appearance = (ComboBox)window.FindName("SkinAppearanceBox");
            var apply = (Button)window.FindName("ApplyRuntimeButton");
            var port = (TextBox)window.FindName("RuntimePortInput");
            var transparency = (TextBox)window.FindName("PreviewTransparencyInput");
            var followTransparency = (CheckBox)window.FindName("PreviewTransparencyFollowCheckBox");

            await WaitUntilAsync(() => list.SelectedItem is { } selected && ReadCardId(selected) == ayanami.Id && appearance.IsEnabled);
            Check(appearance.Visibility == Visibility.Visible && appearance.SelectedIndex == 0,
                "A dual skin starts with the application appearance following the client");
            appearance.SelectedIndex = 1;
            list.SelectedItem = list.Items.Cast<object>().Single(item => ReadCardId(item) == saya.Id);
            await WaitUntilAsync(() => appearance.SelectedIndex == 0);
            appearance.SelectedIndex = 2;
            list.SelectedItem = list.Items.Cast<object>().Single(item => ReadCardId(item) == ayanami.Id);
            await WaitUntilAsync(() => appearance.SelectedIndex == 1);
            Check(preferences.ReadSkinAppearance(ayanami.Id) == SkinAppearance.Light &&
                  preferences.ReadSkinAppearance(saya.Id) == SkinAppearance.Dark && requests.Count == 0 &&
                  fixture.Snapshots == 0,
                "Dual appearance choices remain separate and changing an unapplied skin sends no apply");

            followTransparency.IsChecked = false;
            CommitTransparency(transparency, window, "37");
            apply.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitUntilAsync(() => requests.Count == 1 && appearance.IsEnabled);
            Check(requests[0].SkinId == ayanami.Id && requests[0].Endpoint == connectedEndpoint &&
                  requests[0].ExpectedInstance == identity && requests[0].UserTransparency == 37 &&
                  requests[0].RuntimeScript == SkinRuntimeCompiler.BuildRuntimeScript(ayanami, 37, SkinAppearance.Light),
                "First Apply uses the chosen light variant, manual transparency, and verified debug instance");

            var snapshotsAfterFirstApply = fixture.Snapshots;
            port.Text = "invalid";
            CommitTransparency(transparency, window, "76");
            appearance.SelectedIndex = 2;
            await WaitUntilAsync(() => requests.Count == 2 && appearance.IsEnabled);
            Check(requests[1].Endpoint == connectedEndpoint && requests[1].ExpectedInstance == identity &&
                  fixture.Snapshots == snapshotsAfterFirstApply && requests[1].UserTransparency == 37 &&
                  requests[1].RuntimeScript == SkinRuntimeCompiler.BuildRuntimeScript(ayanami, 37, SkinAppearance.Dark),
                "Manual appearance reuses the exact connected endpoint and applied transparency");

            list.SelectedItem = list.Items.Cast<object>().Single(item => ReadCardId(item) == saya.Id);
            await WaitUntilAsync(() => appearance.SelectedIndex == 2);
            appearance.SelectedIndex = 1;
            list.SelectedItem = list.Items.Cast<object>().Single(item => ReadCardId(item) == ayanami.Id);
            await WaitUntilAsync(() => appearance.SelectedIndex == 2);
            Check(requests.Count == 2, "Changing another skin's appearance does not update the applied skin");
        }
        finally
        {
            window.Close();
            await WaitUntilAsync(() => !window.IsVisible);
        }

        var restarted = CreateWindow(StartupPreferencesService.CreatePreview(preferencesPath), restoreRuntime: true);
        restarted.Show();
        try
        {
            var restartedList = (ListBox)restarted.FindName("SkinList");
            var appearance = (ComboBox)restarted.FindName("SkinAppearanceBox");
            var status = (TextBlock)restarted.FindName("RuntimeStatusMessage");
            await WaitUntilAsync(() => restartedList.SelectedItem is { } selected && ReadCardId(selected) == ayanami.Id &&
                                       appearance.SelectedIndex == 2 && status.Text == "Fixture applied.");
            restartedList.SelectedItem = restartedList.Items.Cast<object>().Single(item => ReadCardId(item) == saya.Id);
            await WaitUntilAsync(() => appearance.SelectedIndex == 1);
            Check(requests.Count == 2, "A fresh manager restores each saved skin appearance without applying either");

            restartedList.SelectedItem = restartedList.Items.Cast<object>().Single(item => ReadCardId(item) == ayanami.Id);
            appearance.SelectedIndex = 1;
            await WaitUntilAsync(() => requests.Count == 3 && appearance.IsEnabled);
            Check(requests[2].Endpoint == connectedEndpoint && requests[2].ExpectedInstance == identity &&
                  requests[2].UserTransparency == 37 &&
                  requests[2].RuntimeScript == SkinRuntimeCompiler.BuildRuntimeScript(ayanami, 37, SkinAppearance.Light),
                "A fresh manager retains transparency reported by the active Agent status");

            var previewAppearance = (ComboBox)restarted.FindName("PreviewAppearanceBox");
            previewAppearance.SelectedIndex = 2;
            restartedList.SelectedItem = restartedList.Items.Cast<object>().Single(item => ReadCardId(item) == singleAyanami.Id);
            await WaitUntilAsync(() => appearance.Visibility == Visibility.Collapsed);
            Check(!appearance.IsEnabled && !((ComboBoxItem)previewAppearance.Items[2]).IsEnabled &&
                  ((ComboBoxItem)previewAppearance.Items[1]).IsEnabled && previewAppearance.SelectedIndex == 0 &&
                  requests.Count == 3,
                "Single-light skin hides the application picker and resets an unsupported dark preview");

            var apply = (Button)restarted.FindName("ApplyRuntimeButton");
            apply.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitUntilAsync(() => requests.Count == 4 && apply.IsEnabled);
            Check(requests[3].SkinId == singleAyanami.Id &&
                  requests[3].RuntimeScript == SkinRuntimeCompiler.BuildRuntimeScript(singleAyanami, null, SkinAppearance.Light),
                "Applying a single-light skin falls back to its only available variant");
        }
        finally
        {
            restarted.Close();
        }
    }

    private static string ReadCardId(object card) =>
        ((SkinCatalogEntry)card.GetType().GetProperty("Entry")!.GetValue(card)!).Id;

    private static SkinPackage ReadV2Fixture(string name, bool singleLight = false)
    {
        using var resource = typeof(DesktopShellChecks).Assembly
            .GetManifestResourceStream($"SkinManager.Preview.Tests.Resources.{name}.zip")!;
        using var archive = new MemoryStream();
        resource.CopyTo(archive);
        var package = SkinPackageReader.ReadZipBytes(archive.ToArray());
        var manifest = JsonNode.Parse(package.Files["skin.json"])!.AsObject();
        var variants = manifest["variants"]!.AsObject();
        manifest["formatVersion"] = 2;
        if (singleLight)
        {
            manifest["id"] = $"{package.Id}-light-only";
            manifest["name"] = $"{package.Name} (light only)";
            manifest["appearance"] = "dark";
            variants.Remove("dark");
        }
        else
        {
            variants["dark"] ??= new JsonObject();
        }

        return SkinPackageReader.ReadFiles(new Dictionary<string, byte[]>(package.Files, StringComparer.OrdinalIgnoreCase)
        {
            ["skin.json"] = JsonSerializer.SerializeToUtf8Bytes(manifest)
        });
    }

    private static void CommitTransparency(TextBox input, Window window, string value)
    {
        input.Text = value;
        input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, input, window)
        {
            RoutedEvent = Keyboard.LostKeyboardFocusEvent
        });
    }

    private static void VerifyPopupAppearance(System.Drawing.Rectangle workArea)
    {
        var appearance = SkinAppearance.System;
        var canSwitch = true;
        var popup = new TrayPopupWindow(
            () => (appearance, canSwitch),
            selected =>
            {
                appearance = selected;
                return Task.CompletedTask;
            },
            () => throw new InvalidOperationException("Appearance switch restored the manager."));
        popup.ShowAt(workArea);
        try
        {
            var button = (Button)popup.FindName("AppearanceButton");
            var label = (TextBlock)popup.FindName("AppearanceText");
            Check(button.IsEnabled && label.Text == AppLocalization.Get("浅色 / 深色"),
                "Tray popup presents a neutral toggle when the dual skin follows the host");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(appearance == SkinAppearance.Light && label.Text == AppLocalization.Get("浅色"),
                "Tray toggle selects and displays light appearance");
            canSwitch = false;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(appearance == SkinAppearance.Dark && label.Text == AppLocalization.Get("深色") && !button.IsEnabled,
                "Tray toggle selects dark appearance and reflects when further switches are unavailable");
        }
        finally
        {
            popup.Dismiss();
        }
    }

    private static MainWindow CreateMainWindow(string root, Func<string, MessageBoxResult>? closePrompt = null)
    {
        var store = new SkinStore(Path.Combine(root, "skins"));
        store.Initialize();
        var window = new MainWindow(store, App.ReadEmbeddedBasePackage(),
            Path.Combine(root, "preview"), readRuntimeStatusOnLoad: true, editorClosePrompt: closePrompt,
            runtimeStatusReader: _ => Task.FromResult(new RuntimeStatus(RuntimeStatusState.Stopped,
                null, null, "Offline desktop shell fixture.", null)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 40,
            Top = 50
        };
        ((Button)window.FindName("PreviewPowerButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return window;
    }

    private static async Task VerifyAnnouncementAsync(MainWindow owner)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new AnnouncementFixtureHandler { Respond = response.Task.WaitAsync };
        using var httpClient = new HttpClient(handler);
        var client = new AnnouncementClient(httpClient);

        Check(!owner.OwnedWindows.OfType<AnnouncementWindow>().Any(),
            "Starting the main window opens no announcement window");
        var window = owner.OpenAnnouncementWindow(client);
        await WaitUntilAsync(() => handler.Requests == 1);
        Check(window.StatusText.Text == AppLocalization.Get("正在读取公告…") &&
              ReferenceEquals(owner.OpenAnnouncementWindow(client), window) && handler.Requests == 1,
            "Opening a native announcement shows loading and focusing it again issues no request");
        response.SetResult(JsonResponse(
            """{"announcement":{"title":"公告标题","body":"第一行\n<b>纯文本</b>","publishedAt":"2026-11-30T08:00:00Z"}}"""));
        await WaitUntilAsync(() => window.AnnouncementContent.IsVisible);
        Check(window.AnnouncementTitle.Text == "公告标题" &&
              window.AnnouncementBody.Text == "第一行\n<b>纯文本</b>" &&
              window.AnnouncementDate.Text == DateTimeOffset.Parse("2026-11-30T08:00:00Z")
                  .ToLocalTime().ToString("D", AppLocalization.Culture),
            "Announcement renders the title, local date, and plain text");
        window.Close();

        handler.Respond = _ => Task.FromResult(JsonResponse("""{"announcement":null}"""));
        window = owner.OpenAnnouncementWindow(client);
        await WaitUntilAsync(() => window.StatusText.Text == AppLocalization.Get("暂无公告。"));
        Check(handler.Requests == 2, "Opening after a close issues one fresh GET and can show an empty result");
        window.Close();

        handler.Respond = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        window = owner.OpenAnnouncementWindow(client);
        await WaitUntilAsync(() => window.StatusText.Text == AppLocalization.Get("无法读取公告。"));
        Check(handler.Requests == 3, "A failed request shows an error with no retry");
        window.Close();

        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.Respond = async token =>
        {
            using var registration = token.Register(() => canceled.SetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return JsonResponse("""{"announcement":null}""");
        };
        window = owner.OpenAnnouncementWindow(client);
        await WaitUntilAsync(() => handler.Requests == 4);
        window.Close();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(handler.Requests == 4, "Closing an in-progress announcement cancels its single GET");
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(25, timeout.Token);
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed)
        {
            throw new InvalidOperationException(message);
        }
        Console.WriteLine($"PASS {message}");
    }

    private sealed class AnnouncementFixtureHandler : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        internal required Func<CancellationToken, Task<HttpResponseMessage>> Respond { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get || request.Content is not null || request.Headers.Authorization is not null ||
                request.RequestUri?.AbsoluteUri != "https://ancimen.top/api/v1/announcement" ||
                request.Headers.AcceptLanguage.SingleOrDefault()?.Value != "zh-CN")
            {
                throw new InvalidOperationException("Unexpected announcement HTTP request.");
            }

            Requests++;
            return Respond(cancellationToken);
        }
    }

    private sealed class AppearanceFixtureInstance(CodexInstance instance) : ICodexInstanceService
    {
        public int Snapshots { get; private set; }

        public Task<IReadOnlyList<CodexInstance>> GetInstancesAsync(CancellationToken cancellationToken = default)
        {
            Snapshots++;
            return Task.FromResult<IReadOnlyList<CodexInstance>>([instance]);
        }

        public Task<CodexLocateResult> LocateAsync(CodexInstance target, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The appearance fixture must stay within runtime apply.");

        public Task<CodexCloseOperationResult> CloseAsync(
            CodexInstance target, bool force = false, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The appearance fixture must not terminate an instance.");
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
}
