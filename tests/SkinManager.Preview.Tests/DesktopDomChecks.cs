using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;

namespace SkinManager.Preview.Tests;

internal static class DesktopDomChecks
{
    internal static async Task RunAsync(string testRoot)
    {
        var skin = SkinPackageReader.ReadFiles(new Dictionary<string, byte[]>
        {
            ["skin.json"] = """
                {
                  "formatVersion":2, "id":"desktop-dom", "name":"Desktop DOM", "version":"1", "appearance":"system",
                  "variants":{"light":{},"dark":{"components":{
                    "composer":{"radius":7,"blur":14},
                    "message.user":{"radius":13,"blur":8},
                    "message.assistant":{"color":"#EEF1FF"}
                  }}}, "background":{"color":"#F0F0F0"},
                  "components":{
                    "composer":{"radius":18,"blur":26,"fillOpacity":0.6,"states":{"disabled":{"fillOpacity":0.25}}},
                    "message.user":{"background":"#004466","radius":18,"blur":20,"fillOpacity":0.4},
                    "message.assistant":{"background":"#224422","radius":17,"blur":15,"fillOpacity":0.5,"color":"#123456"},
                    "codeBlock":{"background":"#000011","radius":14},
                    "button.primary":{"radius":11,"states":{"disabled":{"radius":9}}}
                  },
                  "scenes":{
                    "home":{"components":{"composer":{"background":"#112233"}}},
                    "conversation":{"components":{"composer":{"background":"#556677"}}}
                  }
                }
                """u8.ToArray()
        });
        using var browser = new WebView2();
        var window = new Window
        {
            Width = 960, Height = 540, Content = browser, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -2000
        };
        window.Show();
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(testRoot, "desktop-dom"));
            await browser.EnsureCoreWebView2Async(environment);
            var source = SkinRuntimeCompiler.BuildRuntimeScript(skin);
            var expression = $$"""
                (async () => {
                  document.documentElement.dataset.theme = "light";
                  document.head.innerHTML = '<style>#composer {border-radius:22px;backdrop-filter:blur(12px)} #bubble {border-radius:22px}</style>';
                  document.body.innerHTML = {{JsonSerializer.Serialize(Fixture)}};
                  const apply = () => { {{source}} };
                  {{Checks}}
                })()
                """;
            var response = await browser.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true }))
                .WaitAsync(TimeSpan.FromSeconds(20));
            using var result = JsonDocument.Parse(response);
            if (result.RootElement.TryGetProperty("exceptionDetails", out var error))
                throw new InvalidOperationException($"Desktop DOM check failed: {error}");
            Console.WriteLine(result.RootElement.GetProperty("result").GetProperty("value").GetString());
        }
        finally
        {
            window.Close();
        }
    }

    private const string Fixture = """
        <div data-app-shell-frame>
          <header id="menu">Application menu</header>
          <aside class="app-shell-left-panel"><section data-app-action-sidebar-section>
            <div id="project" data-app-action-sidebar-project-row>Example</div>
            <div id="child" data-app-action-sidebar-thread-row>Conversation</div>
          </section></aside>
          <div data-app-shell-active-page="true" style="display:none"><div class="thread-scroll-container"></div></div>
          <section data-app-shell-active-page="true" style="display:contents" id="page">
            <header id="heading" data-app-shell-titlebar>Thread</header>
            <main data-app-shell-main-surface>
              <div class="thread-scroll-container" id="thread" data-turn-transcript>
                <div data-local-conversation-user-anchor><div>
                  <div id="bubble" data-user-message-bubble>Question</div><button id="copy">Copy</button>
                </div></div>
                <div data-turn-activity-window style="color:#4A4A4A">
                  <div id="progress" data-markdown-text-style="assistant-message">Progress <pre id="log">Output</pre></div>
                </div>
                <div id="stream"><div id="pending" data-markdown-text-style="assistant-message" style="color:#345678">Preparing</div></div>
                <div data-local-conversation-final-assistant id="turn"><div data-final-response>
                  <div data-markdown-text-style="assistant-message" id="answer">Final
                    <a href="#link"><span id="link" data-d-text-flow style="--color-text-prose:#1878D4;color:var(--color-text-prose)">Link</span></a>
                    <pre id="code"><code><span id="syntax" data-d-text-flow style="--color-text-prose:#CB5514;color:var(--color-text-prose)">Source</span></code></pre>
                  </div>
                  <button id="copy-answer">Copy</button>
                </div></div>
                <div data-thread-scroll-footer="true"><div id="backdrop" data-thread-composer-backdrop>
                  <div id="root" data-codex-composer-root data-composer-placement="thread">
                    <div id="composer" data-composer-surface-variant="default" data-composer-utility-bar-variant="home">
                      <div id="body" data-composer-body>
                        <div id="editor" class="ProseMirror" contenteditable="true">Message</div>
                        <div id="toolbar" data-composer-footer-responsive>
                          <button id="send" class="size-token-button-composer bg-composer-primary" disabled>Send</button>
                          <button id="stop" class="size-token-button-composer bg-neutral-solid">Stop</button>
                          <button id="voice" class="size-token-button-composer bg-composer-primary" data-composer-voice-start>Voice</button>
                          <button id="end" class="size-token-button-composer bg-codex-icon">End voice</button>
                          <button id="solid" data-color="secondary" data-variant="solid" data-composer-navigation-target>OK</button>
                          <button id="dictate" data-dictation-button>Dictate</button>
                          <button id="add" data-composer-navigation-target>Add</button>
                        </div>
                      </div>
                    </div>
                  </div>
                </div></div>
              </div>
            </main>
          </section>
          <section hidden><div class="thread-scroll-container"></div></section>
          <div hidden class="thread-scroll-container"></div>
        </div>
        <div role="dialog" id="dialog">Modal
          <div data-composer-footer-responsive><button id="other" class="size-token-button-composer bg-composer-primary">Edit</button></div>
        </div>
        """;

    private const string Checks = """
        const byId = id => document.getElementById(id);
        const css = id => getComputedStyle(byId(id));
        const equal = (actual, expected, message) => {
          if (actual !== expected) throw Error(message + ": expected " + expected + ", got " + actual);
        };
        const part = (id, expected) => equal(byId(id).dataset.skinPart, expected, id);
        const frame = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
        apply();
        const manager = window.__SKIN_MANAGER_RUNTIME__;
        equal(manager.activeKey, "light:conversation", "Only the second of four cached threads is visible");
        for (const [id, expected] of Object.entries({
          heading:"header", project:"projectList", bubble:"message.user", answer:"message.assistant", code:"codeBlock",
          composer:"composer", editor:"composer.editor", toolbar:"composer.toolbar", send:"button.primary",
          dictate:"button.secondary", add:"button.secondary", solid:"button.primary", dialog:"dialog"
        })) part(id, expected);
        for (const id of ["menu", "child", "copy", "copy-answer", "progress", "pending", "log", "voice", "end", "stop", "other", "backdrop"]) part(id);
        equal(css("composer").borderRadius, "18px", "Composer overrides native radius");
        equal(css("composer").backdropFilter, "blur(26px)", "Composer overrides native blur");
        equal(css("composer").backgroundColor, "rgba(85, 102, 119, 0.6)", "Thread surface");
        equal(css("bubble").borderRadius, "18px", "Bubble overrides native radius");
        equal(css("bubble").backdropFilter, "blur(20px)", "Bubble blur");
        equal(css("bubble").backgroundColor, "rgba(0, 68, 102, 0.4)", "Bubble fill");
        equal(css("answer").borderRadius, "17px", "Assistant surface");
        equal(css("code").borderRadius, "14px", "Code block");
        equal(css("send").borderRadius, "9px", "Disabled action");
        const checkText = ink => {
          equal(css("answer").color, ink, "Final reply color");
          equal(css("progress").color, "rgb(74, 74, 74)", "Activity color");
          equal(css("pending").color, "rgb(52, 86, 120)", "Unfinished reply");
          equal(css("link").color, "rgb(24, 120, 212)", "Link color");
          equal(css("syntax").color, "rgb(203, 85, 20)", "Code token");
        };
        checkText("rgb(18, 52, 86)");
        document.documentElement.dataset.theme = "dark";
        await frame();
        equal(manager.activeKey, "dark:conversation", "Dark appearance");
        equal(css("composer").borderRadius, "7px", "Second composer radius");
        equal(css("composer").backdropFilter, "blur(14px)", "Second composer blur");
        equal(css("bubble").borderRadius, "13px", "Second bubble radius");
        equal(css("bubble").backdropFilter, "blur(8px)", "Second bubble blur");
        checkText("rgb(238, 241, 255)");
        document.documentElement.dataset.theme = "light";

        byId("pending").firstChild.data += " a reply";
        byId("stream").setAttribute("data-final-response", "true");
        const bubble = byId("bubble");
        bubble.replaceWith(Object.assign(document.createElement("form"), {id:"edit"}));
        byId("turn").setAttribute("data-turn-activity-window", "");
        byId("send").disabled = false;
        await frame();
        part("edit"); part("answer"); part("code");
        part("pending", "message.assistant");
        equal(css("pending").color, "rgb(18, 52, 86)", "The completed response now takes the authored ink");
        equal(bubble.dataset.skinPart, undefined, "Detached message marker");
        equal(bubble.style.backgroundColor, "", "Detached message fill");
        equal(css("send").borderRadius, "11px", "Enabled action");
        byId("edit").replaceWith(bubble);
        byId("stream").removeAttribute("data-final-response");
        byId("turn").removeAttribute("data-turn-activity-window");
        byId("send").classList.replace("bg-composer-primary", "bg-neutral-solid");
        byId("solid").dataset.variant = "ghost";
        await frame();
        part("bubble", "message.user"); part("answer", "message.assistant"); part("code", "codeBlock"); part("send");
        part("pending"); checkText("rgb(18, 52, 86)");
        part("solid", "button.secondary");
        byId("send").classList.replace("bg-neutral-solid", "bg-composer-primary");
        byId("send").setAttribute("aria-disabled", "true");
        await frame();
        part("send", "button.primary");
        equal(css("send").borderRadius, "9px", "ARIA-disabled action");
        byId("send").setAttribute("data-composer-voice-start", "");

        byId("root").dataset.composerPlacement = "home";
        await frame();
        equal(manager.activeKey, "light:home", "Placement overrides retained transcript");
        part("send");
        equal(byId("composer").style.backgroundColor, "", "Thread fill released");
        equal(css("body").backgroundColor, "rgba(17, 34, 51, 0.6)", "Home fills only the body");
        byId("composer").setAttribute("aria-disabled", "true");
        await frame();
        equal(css("body").backgroundColor, "rgba(17, 34, 51, 0.25)", "Owner state updates the nested fill");
        byId("composer").removeAttribute("aria-disabled");
        const oldBody = byId("body");
        oldBody.replaceWith(oldBody.cloneNode(true));
        byId("body").removeAttribute("style");
        await frame();
        equal(oldBody.style.backgroundColor, "", "Detached home body released");
        equal(css("body").backgroundColor, "rgba(17, 34, 51, 0.6)", "New body reacquired");
        byId("root").remove();
        await frame();
        equal(manager.activeKey, "light:conversation", "All mounted threads are considered without an input");
        byId("page").dataset.appShellActivePage = "false";
        await frame();
        equal(manager.activeKey, "light:home", "Deactivated page no longer decides the scene");

        byId("page").innerHTML = '<article data-message-author-role="user" id="article"><h4>Role</h4><div id="legacy">Question</div><div id="actions">Copy</div></article>';
        byId("page").dataset.appShellActivePage = "true";
        await frame();
        part("article", "message.user");
        equal(manager.activeKey, "light:conversation", "Legacy message without a composer");
        equal(css("legacy").backgroundColor, "rgba(0, 68, 102, 0.4)", "Legacy message body");
        equal(css("actions").borderRadius, "0px", "Legacy sibling actions");
        byId("page").insertAdjacentHTML("beforeend",
          '<header id="oldTitle" data-app-shell-header-edge-scroll>Title</header>' +
          '<section id="projects" class="group/project-selector">Projects</section>' +
          '<div role="main" id="home"><span id="icon"></span><div data-home-ambient-suggestions="true" id="hero">Ideas</div></div>' +
          '<div class="_ComposerLayoutRoot_old" id="legacyComposer" data-composer-utility-bar-variant="home"><div id="legacyBody" data-composer-body>Input</div></div>');
        await frame();
        part("oldTitle", "header"); part("projects", "projectList"); part("home"); part("hero", "home.hero");
        equal(manager.activeKey, "light:home", "Legacy home composer");
        equal(css("legacyBody").backgroundColor, "rgba(17, 34, 51, 0.6)", "Legacy home surface");
        byId("legacyComposer").remove();
        byId("icon").dataset.testid = "home-icon";
        await frame();
        part("home", "home");
        equal(manager.activeKey, "light:home", "Home identified before the editor mounts");
        byId("icon").remove();
        await frame();
        part("home");
        equal(manager.activeKey, "light:conversation", "Removing the home marker releases its old role");
        apply();
        equal(window.__SKIN_MANAGER_RUNTIME__, manager, "Hot replacement reuses the manager");
        equal(document.querySelectorAll(".skin-manager-runtime-background").length, 1, "Single background");
        manager.remove();
        equal(document.querySelectorAll("[data-skin-part], [data-skin-manager-owned]").length, 0, "Native reset");
        equal(byId("legacy").style.backgroundColor, "", "Native inline style restored");
        return "Desktop DOM checks passed for cached pages, placement, editing, final responses, controls and legacy surfaces.";
        """;
}
