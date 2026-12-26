using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using SkinManager.Core;
using SkinManager.Rendering;

namespace SkinManager.Preview.Tests;

internal static class FooterBackdropLayoutTests
{
    public static async Task VerifyAsync(CoreWebView2 core, SkinPackage ayanami, SkinPackage saya, SkinPackage native)
    {
        await VerifyFooterLayoutAsync(core, ayanami).ConfigureAwait(true);
        await VerifyWorkspaceSurfacesAsync(core, ayanami, saya, native).ConfigureAwait(true);
        await VerifyPageSurfacesAsync(core, ayanami, saya, native).ConfigureAwait(true);
    }

    private static async Task VerifyFooterLayoutAsync(CoreWebView2 core, SkinPackage package)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(package);

        var appearance = package.Appearance is SkinAppearance.Light or SkinAppearance.Dark
            ? package.Appearance
            : SkinAppearance.Dark;
        var resolved = SkinResolver.Resolve(package, appearance, SkinScene.Conversation);
        if (resolved.Background is null)
        {
            throw new InvalidOperationException("Footer backdrop layout verification requires a skin with a background so the native surface rules are emitted.");
        }

        var css = NativeSkinStyleBuilder.Build(resolved, imageUrl: null).Css;
        var theme = appearance == SkinAppearance.Light ? "light" : "dark";
        var fixture = FixtureHtml.Replace("__THEME__", theme, StringComparison.Ordinal);
        await NavigateToFixtureAsync(core, fixture).ConfigureAwait(true);
        var scrollPosition = await ReadStringAsync(core, "getComputedStyle(document.querySelector('.thread-scroll-container')).position").ConfigureAwait(true);
        if (!string.Equals(scrollPosition, "static", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The offline fixture must preserve the native static scrollbox (computed: {scrollPosition}).");
        }
        var initialGutter = await ReadStringAsync(core, "getComputedStyle(document.querySelector('.thread-scroll-container')).scrollbarGutter").ConfigureAwait(true);
        if (!string.Equals(initialGutter, "stable both-edges", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The offline native fixture did not retain scrollbar-gutter:stable both-edges (computed: {initialGutter}).");
        }
        var nativeFadeTranslate = await ReadStringAsync(core, "getComputedStyle(document.getElementById('footer-fade')).translate").ConfigureAwait(true);
        if (!string.Equals(nativeFadeTranslate, "none", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The native fade must inherit its shift from its ancestor (computed own translate: {nativeFadeTranslate}).");
        }

        foreach (var width in new[] { 1000, 620 })
        {
            if (width == 620)
            {
                await NavigateToFixtureAsync(core, fixture.Replace("_18hic_2", "_different_91", StringComparison.Ordinal)).ConfigureAwait(true);
            }
            await SetLayoutAsync(core, width, 0).ConfigureAwait(true);
            var nativeNormal = await ReadLayoutAsync(core).ConfigureAwait(true);
            AssertNear(nativeNormal.Footer.Left, nativeNormal.Work.Left, "The native footer is positioned against the outer work area, outside the scrollbox gutter.");
            AssertNear(nativeNormal.Footer.Right, nativeNormal.Work.Right, "The native footer keeps the full outer work-area width.");
            AssertNear(nativeNormal.Surface.Left, nativeNormal.Work.Left + 16, "Unfixed footer surface has the measured 16 CSS px left inset.");
            AssertNear(nativeNormal.Work.Right - nativeNormal.Surface.Right, 16, "Unfixed footer surface has the measured 16 CSS px right inset.");
            AssertNear(nativeNormal.Fade.Left, nativeNormal.ScrollContent.Left, "The native fade starts at the scroll content edge, inside the gutter.");
            AssertNear(nativeNormal.Fade.Right, nativeNormal.ScrollContent.Right, "The native fade ends at the scroll content edge, inside the gutter.");

            await SetLayoutAsync(core, width, -154).ConfigureAwait(true);
            var nativeShifted = await ReadLayoutAsync(core).ConfigureAwait(true);
            AssertNear(nativeShifted.Footer.Left - nativeNormal.Footer.Left, -154, "The native footer follows --thread-content-x.");
            AssertNear(nativeShifted.ScrollContent.Left - nativeNormal.ScrollContent.Left, -154, "The native scroll-content wrapper follows --thread-content-x.");
            AssertNear(nativeShifted.Composer.Left - nativeNormal.Composer.Left, -154, "The native input remains shifted with the footer.");
            AssertNear(nativeShifted.Message.Left - nativeNormal.Message.Left, -154, "The native transcript remains shifted.");
            AssertNear(nativeShifted.Fade.Left - nativeNormal.Fade.Left, -154, "The native fade follows its shifted ancestor before the skin rule is applied.");
            AssertNear(nativeShifted.Fade.Right - nativeNormal.Fade.Right, -154, "The native fade preserves its gutter-bound width while its ancestor moves.");
            AssertNear(nativeShifted.Fade.Width, nativeNormal.Fade.Width, "The native fade width stays limited to the scroll content box.");
            AssertNear(nativeShifted.Work.Right - nativeShifted.Surface.Right, 170, "The unmodified footer shows the observed 170 CSS px right gap after a -154 px shift.");
            AssertNear(Math.Max(nativeShifted.Work.Left, nativeShifted.Surface.Left), nativeShifted.Work.Left,
                "The workspace clip masks the surface's left overhang.");

            await SetSkinCssAsync(core, css).ConfigureAwait(true);
            await SetLayoutAsync(core, width, 0).ConfigureAwait(true);
            var skinnedNormal = await ReadLayoutAsync(core).ConfigureAwait(true);
            AssertNear(skinnedNormal.Surface.Left, skinnedNormal.Work.Left, "The skin rule fills the workspace edge at zero shift.");
            AssertNear(skinnedNormal.Surface.Right, skinnedNormal.Work.Right, "The skin rule fills the workspace right edge at zero shift.");
            AssertUnchanged(nativeNormal.Fade, skinnedNormal.Fade, "At zero shift the fade keeps its native scroll-content bounds.");
            AssertUnchanged(nativeNormal.Footer, skinnedNormal.Footer, "The native footer geometry is unchanged at zero shift.");
            AssertUnchanged(nativeNormal.Composer, skinnedNormal.Composer, "The native composer geometry is unchanged at zero shift.");
            AssertUnchanged(nativeNormal.Message, skinnedNormal.Message, "The native transcript geometry is unchanged at zero shift.");
            AssertUnchanged(nativeNormal.OtherSurface, skinnedNormal.OtherSurface, "A neighboring panel surface is unchanged at zero shift.");

            await SetLayoutAsync(core, width, -154).ConfigureAwait(true);
            var skinnedShifted = await ReadLayoutAsync(core).ConfigureAwait(true);
            AssertNear(skinnedShifted.Surface.Left, skinnedShifted.Work.Left, "At -154 px the footer surface remains flush with the workspace left edge.");
            AssertNear(skinnedShifted.Surface.Right, skinnedShifted.Work.Right, "At -154 px the footer surface remains flush with the workspace right edge.");
            AssertUnchanged(nativeNormal.Fade, skinnedShifted.Fade, "At -154 px the fade returns to its unshifted native scroll-content bounds.");
            AssertUnchanged(nativeShifted.Footer, skinnedShifted.Footer, "The native footer continues to follow its original content shift.");
            AssertUnchanged(nativeShifted.Composer, skinnedShifted.Composer, "The native input continues to follow its original content shift.");
            AssertUnchanged(nativeShifted.Message, skinnedShifted.Message, "The native transcript continues to follow its original content shift.");
            AssertUnchanged(nativeShifted.OtherSurface, skinnedShifted.OtherSurface, "The neighboring panel surface is not widened or translated.");

            await SetSkinCssAsync(core, string.Empty).ConfigureAwait(true);
        }

        Console.WriteLine("通过：footer surface 在 0、-154 CSS px 与宽/窄布局下贴合工作区；fade 保持滚动内容区基线，正文和输入框保留原生位移。");
    }

    private static async Task VerifyWorkspaceSurfacesAsync(CoreWebView2 core, SkinPackage ayanami, SkinPackage saya, SkinPackage native)
    {
        const string transparent = "rgba(0, 0, 0, 0)";
        const string activeAttribute = "data-skin-background-active";
        var original = await ReadSurfaceColorsAsync(core).ConfigureAwait(true);
        Require(original["workspace-backing"] == "rgb(245, 248, 255)" && original["right-backing"] == original["workspace-backing"],
            "Both host background layers start opaque in the native light fixture.");

        foreach (var (package, theme) in new[] { (ayanami, "light"), (saya, "dark") })
        {
            await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(package)).ConfigureAwait(true);
            var skinned = await ReadSurfaceColorsAsync(core).ConfigureAwait(true);
            Require(skinned["theme"] == theme && skinned["wallpaper"] == "true", $"{package.Name} installs the expected theme and wallpaper.");
            Require(skinned["workspace-backing"] == transparent && skinned["right-backing"] == transparent,
                $"{package.Name} exposes the wallpaper through both the conversation and right-side panel.");
            Require(skinned["right-header"] == original["right-header"] && skinned["right-header"] == transparent,
                "The right tab header retains its native transparent panel variable.");
            Require(skinned["right-card"] != transparent && skinned["composer-input"].StartsWith("rgba(", StringComparison.Ordinal)
                    && skinned["composer-input"] != transparent && skinned["dialog"] == original["dialog"],
                "The right panel card and dialog retain their fills, and the composer keeps its skin fill.");
            foreach (var decoy in new[] { "nested-backing", "other-tabs", "other-pane" })
            {
                Require(skinned[decoy] == original[decoy], $"The structural rule leaves {decoy} untouched.");
            }

            await core.ExecuteScriptAsync($"document.documentElement.removeAttribute('{activeAttribute}')").ConfigureAwait(true);
            var withoutMarker = await ReadSurfaceColorsAsync(core).ConfigureAwait(true);
            Require(withoutMarker["workspace-backing"] != transparent && withoutMarker["right-backing"] != transparent,
                "Both structural overrides require an active skin background even when the stylesheet remains installed.");
            await core.ExecuteScriptAsync($"document.documentElement.setAttribute('{activeAttribute}', 'true')").ConfigureAwait(true);
        }

        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(native)).ConfigureAwait(true);
        var restored = await ReadSurfaceColorsAsync(core).ConfigureAwait(true);
        Require(original.All(item => restored[item.Key] == item.Value),
            "Switching to Native clears the wallpaper/style and restores both original background colors and theme.");

        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(ayanami)).ConfigureAwait(true);
        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRemoveScript()).ConfigureAwait(true);
        var removed = await ReadSurfaceColorsAsync(core).ConfigureAwait(true);
        Require(original.All(item => removed[item.Key] == item.Value),
            "Removing the runtime also restores the unmodified host surfaces.");
        Console.WriteLine("通过：Ayanami 浅色与 Saya 深色露出工作区和右侧面板壁纸，卡片、对话框及输入区保留各自填充，原版与撤销恢复宿主背景。");
    }

    private static async Task<Dictionary<string, string>> ReadSurfaceColorsAsync(CoreWebView2 core)
    {
        var result = await core.ExecuteScriptAsync("""
            (() => {
              const colors = Object.fromEntries([
                'workspace-backing', 'right-backing', 'right-header', 'right-card', 'composer-input', 'dialog',
                'nested-backing', 'other-tabs', 'other-pane'
              ].map(id => [id, getComputedStyle(document.getElementById(id)).backgroundColor]));
              return {
                ...colors,
                theme: document.documentElement.dataset.theme,
                wallpaper: String(!!document.querySelector('.skin-manager-runtime-background .skin-manager-image')),
              };
            })()
            """).ConfigureAwait(true);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(result)
            ?? throw new InvalidDataException("The offline workspace fixture did not return surface colors.");
    }

    private static async Task VerifyPageSurfacesAsync(CoreWebView2 core, SkinPackage ayanami, SkinPackage saya, SkinPackage native)
    {
        await NavigateToFixtureAsync(core, PageFixtureHtml).ConfigureAwait(true);
        var nativeOutline = await ReadStringAsync(core, "getComputedStyle(document.getElementById('backing'), '::after').outline").ConfigureAwait(true);
        await CheckPageAsync(null).ConfigureAwait(true);
        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(ayanami)).ConfigureAwait(true);
        await CheckPageAsync(0.25).ConfigureAwait(true);
        var changed = await core.ExecuteScriptAsync("""
            (() => {
              const wrap = node => {
                const wrapper = document.createElement('div');
                wrapper.style.display = 'contents';
                node.before(wrapper);
                wrapper.append(node);
              };
              wrap(document.getElementById('page'));
              const backing = document.getElementById('backing');
              wrap(backing);
              backing.className = 'renamed-surface';
              const oldFooter = document.getElementById('footer');
              const scroll = oldFooter.parentElement;
              scroll.classList.remove('thread-scroll-container');
              scroll.setAttribute('data-app-action-timeline-scroll', 'true');
              const footer = document.createElement('section');
              footer.id = 'footer';
              footer.className = 'renamed-footer';
              oldFooter.replaceWith(footer);
              footer.append(...oldFooter.childNodes);
              wrap(footer);
              return true;
            })()
            """).ConfigureAwait(true);
        Require(changed == "true", "The updated workspace and footer fixture could not be installed.");
        await CheckPageAsync(0.25).ConfigureAwait(true);
        await core.ExecuteScriptAsync("document.getElementById('page').removeAttribute('data-app-shell-page-surface')").ConfigureAwait(true);
        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(saya)).ConfigureAwait(true);
        await CheckPageAsync(0.4).ConfigureAwait(true);
        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(saya, userTransparency: 37)).ConfigureAwait(true);
        await CheckPageAsync(0.63).ConfigureAwait(true);
        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(native)).ConfigureAwait(true);
        await CheckPageAsync(null).ConfigureAwait(true);
        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRuntimeScript(ayanami)).ConfigureAwait(true);
        await core.ExecuteScriptAsync(SkinRuntimeCompiler.BuildRemoveScript()).ConfigureAwait(true);
        await CheckPageAsync(null).ConfigureAwait(true);
        Console.WriteLine("新版工作区背景、输入框渐变、页面包装变化和撤销测试通过。");

        async Task CheckPageAsync(double? opacity)
        {
            var result = await ReadStringAsync(core, $$"""
                (() => {
                  const root = document.documentElement;
                  const byId = id => document.getElementById(id);
                  const css = (id, pseudo) => getComputedStyle(byId(id), pseudo);
                  const context = document.createElement('canvas').getContext('2d', {willReadFrequently:true});
                  const alpha = color => {
                    context.clearRect(0, 0, 1, 1);
                    context.fillStyle = color;
                    context.fillRect(0, 0, 1, 1);
                    return context.getImageData(0, 0, 1, 1).data[3] / 255;
                  };
                  const check = (condition, reason) => { if (!condition) throw Error(reason); };
                  const expected = {{JsonSerializer.Serialize(opacity)}};
                  const marker = root.dataset.skinBackgroundActive;
                  const verify = enabled => {
                    const moved = byId('backing').classList.contains('renamed-surface');
                    const border = css('backing', '::after');
                    check(alpha(css('backing').backgroundColor) === 0, 'The native backing element is transparent');
                    for (const pseudo of ['::before', '::after']) {
                      const backing = css('backing', pseudo);
                      const paints = pseudo === (moved ? '::after' : '::before');
                      check(alpha(backing.backgroundColor) === (!enabled && paints ? 1 : 0) && backing.backgroundImage === 'none',
                        'Workspace ' + pseudo + ' background ' + backing.background);
                    }
                    check(border.content !== 'none' && parseFloat(border.outlineWidth) > 0 && border.outlineStyle === 'solid' &&
                          alpha(border.outlineColor) > 0 && border.outline === {{JsonSerializer.Serialize(nativeOutline)}},
                      'Workspace ::after outline ' + border.outline);
                    check(alpha(css('nested', '::before').backgroundColor) === 1, 'A nested panel lost its own fill');
                    check(Math.abs(parseFloat(css('other', '::after').left) - 16) < .75 && alpha(css('other', '::after').backgroundColor) === 1,
                      'An unrelated footer was modified');
                    const area = byId('work');
                    for (const shift of [0, -154, 32]) {
                      area.style.setProperty('--thread-content-x', shift + 'px');
                      const center = el => { const r = el.getBoundingClientRect(); return r.left + r.width / 2; };
                      for (const id of ['message', 'composer']) {
                        check(Math.abs(center(byId(id)) - center(area) - shift) < .75, id + ' moved at ' + shift);
                      }
                      for (const pseudo of ['::before', '::after']) {
                        const style = css('footer', pseudo);
                        const translate = style.translate === 'none' ? 0 : parseFloat(style.translate);
                        const inset = enabled ? 0 : 16;
                        check(Math.abs(parseFloat(style.left) - inset) < .75 && Math.abs(parseFloat(style.right) - inset) < .75 &&
                              Math.abs(translate - (enabled ? -shift : 0)) < .75,
                          pseudo + ' edges ' + style.inset + ', translation ' + style.translate + ' at ' + shift);
                        check(style.content !== 'none', pseudo + ' backdrop missing');
                        if (pseudo === '::before') {
                          check(style.backgroundImage.includes('linear-gradient'), 'The composer fade was lost');
                        } else {
                          const actual = alpha(style.backgroundColor) * Number(style.opacity);
                          check(Math.abs(actual - (enabled ? expected : 1)) < .01, 'Footer opacity ' + actual);
                        }
                      }
                    }
                  };
                  try {
                    check((marker === 'true') === (expected !== null), 'Unexpected background activation');
                    verify(expected !== null);
                    if (expected !== null) {
                      delete root.dataset.skinBackgroundActive;
                      verify(false);
                    }
                    return '';
                  } catch (error) {
                    return error.message;
                  } finally {
                    if (marker !== undefined) root.dataset.skinBackgroundActive = marker;
                  }
                })()
                """).ConfigureAwait(true);
            Require(result.Length == 0, $"Page backdrop (opacity {opacity?.ToString() ?? "native"}) failed: {result}");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task NavigateToFixtureAsync(CoreWebView2 core, string html)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<CoreWebView2NavigationCompletedEventArgs> handler = null!;
        handler = (_, args) =>
        {
            core.NavigationCompleted -= handler;
            if (args.IsSuccess) completion.TrySetResult(true);
            else completion.TrySetException(new InvalidOperationException($"Offline footer fixture navigation failed: {args.WebErrorStatus}."));
        };

        core.NavigationCompleted += handler;
        try
        {
            core.NavigateToString(html);
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(true);
        }
        finally
        {
            core.NavigationCompleted -= handler;
        }
    }

    private static async Task<string> ReadStringAsync(CoreWebView2 core, string expression)
    {
        var result = await core.ExecuteScriptAsync($"(()=>({expression}))()").ConfigureAwait(true);
        return JsonSerializer.Deserialize<string>(result)
            ?? throw new InvalidDataException("The offline footer fixture did not return a string value.");
    }

    private static async Task SetLayoutAsync(CoreWebView2 core, int width, int contentShift)
    {
        var script = $"(() => {{ const app = document.getElementById('app-shell'); const layout = document.getElementById('thread-scroll-layout'); app.style.setProperty('--work-width', '{width}px'); layout.style.setProperty('--thread-content-x', '{contentShift}px'); return true; }})()";
        await core.ExecuteScriptAsync(script).ConfigureAwait(true);
    }

    private static async Task SetSkinCssAsync(CoreWebView2 core, string css)
    {
        var cssLiteral = JsonSerializer.Serialize(css);
        await core.ExecuteScriptAsync($$"""
            (() => {
              const style = document.getElementById('skin-manager-css');
              style.textContent = {{cssLiteral}};
              if (style.textContent) document.documentElement.dataset.skinBackgroundActive = 'true';
              else delete document.documentElement.dataset.skinBackgroundActive;
            })()
            """).ConfigureAwait(true);
    }

    private static async Task<LayoutSnapshot> ReadLayoutAsync(CoreWebView2 core)
    {
        var result = await core.ExecuteScriptAsync("""
            (() => {
              const box = (element) => {
                const rect = element.getBoundingClientRect();
                return { left: rect.left, right: rect.right, width: rect.width, top: rect.top, bottom: rect.bottom };
              };
              return {
                work: box(document.getElementById('chat-workspace')),
                footer: box(document.querySelector('[data-thread-scroll-footer="true"]')),
                surface: box(document.getElementById('footer-surface')),
                fade: box(document.getElementById('footer-fade')),
                scrollContent: box(document.querySelector('.scroll-content')),
                composer: box(document.getElementById('composer-input')),
                message: box(document.getElementById('transcript-message')),
                otherSurface: box(document.getElementById('other-surface'))
              };
            })()
            """).ConfigureAwait(true);

        using var document = JsonDocument.Parse(result);
        var root = document.RootElement;
        return new LayoutSnapshot(
            ReadBox(root.GetProperty("work")),
            ReadBox(root.GetProperty("footer")),
            ReadBox(root.GetProperty("surface")),
            ReadBox(root.GetProperty("fade")),
            ReadBox(root.GetProperty("scrollContent")),
            ReadBox(root.GetProperty("composer")),
            ReadBox(root.GetProperty("message")),
            ReadBox(root.GetProperty("otherSurface")));
    }

    private static Box ReadBox(JsonElement element) => new(
        element.GetProperty("left").GetDouble(),
        element.GetProperty("right").GetDouble(),
        element.GetProperty("width").GetDouble(),
        element.GetProperty("top").GetDouble(),
        element.GetProperty("bottom").GetDouble());

    private static void AssertUnchanged(Box expected, Box actual, string message)
    {
        AssertNear(actual.Left, expected.Left, message + " (left)");
        AssertNear(actual.Right, expected.Right, message + " (right)");
        AssertNear(actual.Width, expected.Width, message + " (width)");
        AssertNear(actual.Top, expected.Top, message + " (top)");
        AssertNear(actual.Bottom, expected.Bottom, message + " (bottom)");
    }

    private static void AssertNear(double actual, double expected, string message)
    {
        if (Math.Abs(actual - expected) > 0.75)
        {
            throw new InvalidOperationException($"{message} Expected {expected:0.##} CSS px, got {actual:0.##} CSS px.");
        }
    }

    private sealed record Box(double Left, double Right, double Width, double Top, double Bottom);

    private sealed record LayoutSnapshot(
        Box Work,
        Box Footer,
        Box Surface,
        Box Fade,
        Box ScrollContent,
        Box Composer,
        Box Message,
        Box OtherSurface);

    private const string PageFixtureHtml = """
        <!doctype html>
        <html data-theme="light">
        <style>
          :root { --color-surface: #f6f7f7; --composer-radius: 22px; }
          [data-app-shell-workspace] { position: relative; isolation: isolate; }
          [data-app-shell-active-page], [data-app-shell-page-surface], #page { display: contents; }
          :is(.backing-v1,.renamed-surface) { position: absolute; inset: 0; pointer-events: none; }
          :is(.backing-v1,.renamed-surface)::before { content: ""; position: absolute; inset: 0; z-index: -1; }
          .backing-v1::before, .renamed-surface::after { background: var(--color-surface); }
          :is(.backing-v1,.renamed-surface)::after { content: ""; position: absolute; inset: 0; z-index: 45; outline: 2px solid #eee; }
          #work { position: relative; width: 760px; height: 450px; overflow: hidden; }
          .thread-scroll-container, [data-app-action-timeline-scroll] { width: 100%; height: 100%; }
          #message, :is(.footer-v1,.renamed-footer) { translate: var(--thread-content-x, 0px) 0; }
          :is(.footer-v1,.renamed-footer) { position: absolute; bottom: 0; inset-inline: 0; height: 114px; }
          :is(.footer-v1,.renamed-footer)::before, :is(.footer-v1,.renamed-footer)::after {
            content: ""; position: absolute; inset-inline: 16px; pointer-events: none;
          }
          :is(.footer-v1,.renamed-footer)::before { top: 49px; bottom: 16px; background: linear-gradient(transparent, var(--color-surface) calc(100% - var(--composer-radius))); }
          :is(.footer-v1,.renamed-footer)::after { top: 98px; bottom: 0; background: var(--color-surface); }
          #composer { position: relative; margin: 0 auto; width: 540px; height: 98px; }
        </style>
        <div data-app-shell-frame="true">
          <div data-app-shell-workspace="true">
            <div data-app-shell-active-page="true">
              <div id="page" data-app-shell-page-surface="true">
                <div class="backing-v1" id="backing" data-app-shell-surface-backing="true"></div>
                <main id="work" data-app-shell-main-surface="default">
                  <div data-app-shell-page-surface="true">
                    <div class="backing-v1" id="nested" data-app-shell-surface-backing="true"></div>
                  </div>
                  <div class="thread-scroll-container">
                    <div id="message">Message</div>
                    <div class="footer-v1" id="other"><div data-thread-scroll-footer="true"></div></div>
                    <div class="footer-v1" id="footer">
                      <div data-thread-scroll-footer="true">
                        <div data-thread-composer-backdrop="true">
                          <div data-codex-composer-root data-composer-placement="thread">
                            <div id="composer" data-composer-surface-variant="default"><div data-composer-body></div></div>
                          </div>
                        </div>
                      </div>
                    </div>
                  </div>
                </main>
              </div>
            </div>
          </div>
        </div>
        </html>
        """;

    private const string FixtureHtml = """
        <!doctype html>
        <html data-theme="__THEME__">
          <head>
            <meta charset="utf-8">
            <style id="skin-manager-css"></style>
            <style>
              html, body { margin: 0; width: 1200px; height: 700px; overflow: hidden; background: #13202b; font: 14px/1.4 system-ui,sans-serif; }
              #app-shell { position: relative; width: 1200px; height: 700px; --work-width: 1000px; }
              #chat-workspace { position: relative; width: var(--work-width); height: 600px; overflow: hidden; background: #13202b; }
              #thread-scroll-layout { position: relative; width: 100%; height: 100%; --thread-content-x: 0px; }
              .thread-scroll-container { position: static; width: 100%; height: 100%; overflow-y: auto; scrollbar-gutter: stable both-edges; }
              .scroll-content { position: relative; width: 100%; min-height: 1100px; translate: var(--thread-content-x, 0px) 0; }
              .transcript { position: relative; min-height: 1100px; }
              #transcript-message { position: absolute; left: 160px; top: 80px; white-space: nowrap; color: #e5efe9; }
              [data-thread-scroll-footer="true"] { position: absolute; inset-inline: 0; bottom: 0; height: 114px; translate: var(--thread-content-x, 0px) 0; pointer-events: none; }
              [data-thread-scroll-footer="true"] > ._background_18hic_2._surface_18hic_2 { position: absolute; inset-inline: 16px; top: -32px; bottom: 0; background: #13202b; }
              #composer-input { position: absolute; left: 0; right: 0; bottom: 10px; width: 480px; height: 48px; margin: 0 auto; background: #182a35; border-radius: 24px; }
              .scroll-content > ._background_18hic_2._fade_18hic_2 { position: absolute; inset-inline: 0; bottom: 114px; height: 32px; background: linear-gradient(transparent, #13202b); }
              #other-panel { position: absolute; left: var(--work-width); top: 0; width: 200px; height: 600px; overflow: hidden; background: #24323a; }
              #other-panel > ._background_18hic_2._surface_18hic_2 { position: absolute; inset-inline: 16px; top: 0; bottom: 0; background: #13202b; }
              :root[data-theme="light"] { --color-surface: rgb(245, 248, 255); }
              :root[data-theme="dark"] { --color-surface: rgb(36, 46, 56); }
              .bg-surface { background-color: var(--color-surface); }
              .panel-fill { background-color: var(--app-shell-panel-background, var(--color-surface)); }
              #workspace-backing { position: absolute; inset: 0; }
              #right-header { --app-shell-panel-background: transparent; }
              #dialog, #nested-backing, #other-tabs, #other-pane { background-color: rgb(68, 81, 94); }
            </style>
          </head>
          <body>
            <div id="app-shell" data-app-shell-frame="true">
              <div data-app-shell-workspace="true">
                <div id="workspace-backing" data-app-shell-surface-backing="true" class="bg-surface"></div>
                <main id="chat-workspace" data-app-shell-main-surface="default">
                  <div id="thread-scroll-layout" class="group/thread-scroll-layout">
                    <div class="thread-scroll-container">
                      <div class="scroll-content">
                        <div class="transcript"><div id="transcript-message">The transcript follows the native content shift.</div></div>
                        <div id="footer-fade" class="_background_18hic_2 _fade_18hic_2"></div>
                      </div>
                    </div>
                    <footer data-thread-scroll-footer="true" class="_footer_1q9qf_2 _shiftWithTranscript_1q9qf_2">
                      <div id="footer-surface" class="_background_18hic_2 _surface_18hic_2"></div>
                      <div id="composer-input" class="_ComposerLayoutRoot_backdrop"></div>
                    </footer>
                  </div>
                  <div id="nested-backing" data-app-shell-surface-backing="true"></div>
                  <div id="dialog" role="dialog"></div>
                </main>
                <aside data-app-shell-focus-area="right-panel">
                  <div data-app-shell-tabs="true">
                    <header id="right-header" class="panel-fill"></header>
                    <div id="right-backing" class="panel-fill">
                      <div data-app-shell-tab-panel-controller="right">
                        <article id="right-card" class="panel-fill"></article>
                      </div>
                    </div>
                    <div id="other-tabs"><div data-app-shell-tab-panel-controller="other"></div></div>
                  </div>
                </aside>
                <aside data-app-shell-focus-area="left-panel">
                  <div data-app-shell-tabs="true">
                    <div id="other-pane"><div data-app-shell-tab-panel-controller="right"></div></div>
                  </div>
                </aside>
              </div>
              <aside id="other-panel"><div id="other-surface" class="_background_18hic_2 _surface_18hic_2"></div></aside>
            </div>
          </body>
        </html>
        """;
}
