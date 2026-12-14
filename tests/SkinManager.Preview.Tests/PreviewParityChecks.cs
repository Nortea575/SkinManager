using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class PreviewParityChecks
{
    internal static async Task RunAsync(string testRoot, IEnumerable<SkinPackage> packages)
    {
        var browser = new WebView2();
        var window = new Window
        {
            Content = browser, Width = 1024, Height = 680, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -2000
        };
        using var renderer = new ThemePreviewRenderer(browser, Path.Combine(testRoot, "parity"), App.ReadEmbeddedBasePackage());
        window.Show();
        var total = 0;
        try
        {
            foreach (var skin in packages)
            foreach (var mode in new[] { SkinAppearance.Light, SkinAppearance.Dark }.Where(skin.SupportsAppearance))
            {
                var appearance = mode == SkinAppearance.Light ? "light" : "dark";
                var script = SkinRuntimeCompiler.BuildRuntimeScript(skin, appearanceOverride: mode);
                foreach (var scene in new[] { "home", "conversation" })
                foreach (var sidebar in new[] { true, false })
                {
                    var label = $"{skin.Id} {appearance}:{scene} sidebar={sidebar}";
                    if (!await renderer.DisplayPackageAsync(skin, new PreviewOptions(scene, appearance, sidebar)))
                        throw new InvalidOperationException($"Preview cancelled for {label}");
                    var ready = await renderer.ExecuteScriptAsync(CapturePreview);
                    if (ready != "true") throw new InvalidOperationException($"Invalid sample {label}: {ready}");
                    await renderer.ExecuteScriptAsync(script);
                    var result = await renderer.ExecuteScriptAsync("window.checkParity()");
                    var differences = JsonSerializer.Deserialize<string[]>(result);
                    if (differences is not { Length: 0 })
                        throw new InvalidOperationException($"Preview and runtime differ for {label}: {result}");
                    Console.WriteLine($"PASS {++total} {label}");
                }
            }
            Console.WriteLine($"通过：{total} 组预览与运行时对照。");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    private const string CapturePreview = """
        (() => {
          const preview = window.__SKIN_MANAGER_NATIVE_FILL__;
          const task = document.documentElement.dataset.fixturePage === "task";
          const expectedScene = document.documentElement.dataset.theme + (task ? ":conversation" : ":home");
          const required = ["window", "content", "header", "composer", "composer.editor", "composer.toolbar",
            ...(task ? ["conversation", "message.user", "message.assistant", "codeBlock"] : ["home", "home.hero"])];
          if (document.documentElement.dataset.fixtureSidebar === "open") required.push("sidebar", "projectList");
          const owners = [...document.querySelectorAll("[data-skin-part]")];
          const isVisible = node => node.getClientRects().length && getComputedStyle(node).visibility === "visible";
          const visible = owners.filter(isVisible);
          const missing = required.filter(part => !visible.some(node => node.dataset.skinPart === part));
          if (missing.length) return missing;
          const measure = node => {
            const style = getComputedStyle(node);
            const {x, y, width, height} = node.getBoundingClientRect();
            return {color:style.color, fill:style.backgroundColor, radius:style.borderRadius,
              blur:style.backdropFilter, border:style.border, shadow:style.boxShadow, x, y, width, height};
          };
          const samples = visible.map(owner => {
            const part = owner.dataset.skinPart;
            const surface = preview.surfaceFor(owner, part);
            return {owner, part, surface, values:measure(surface)};
          });
          window.checkParity = () => {
            const runtime = window.__SKIN_MANAGER_RUNTIME__;
            const errors = [];
            if (runtime.activeKey !== expectedScene) errors.push("scene " + runtime.activeKey + " expected " + expectedScene);
            for (const owner of document.querySelectorAll("[data-skin-part]")) {
              if (isVisible(owner) && !visible.includes(owner)) errors.push("unexpected " + owner.dataset.skinPart);
            }
            for (const {owner, part, surface, values} of samples) {
              if (owner.dataset.skinPart !== part) {
                errors.push(part + " bound as " + owner.dataset.skinPart);
                continue;
              }
              if (runtime.surfaceFor(owner,part) !== surface) errors.push(part + " surface");
              const actual = measure(surface);
              for (const [key, expected] of Object.entries(values)) {
                const differs = typeof expected === "number"
                  ? Math.abs(actual[key] - expected) > 0.5 : actual[key] !== expected;
                if (differs) errors.push(part + "." + key + " " + actual[key] + " expected " + expected);
              }
            }
            runtime.remove();
            if (document.querySelector("[data-skin-part], .skin-manager-runtime-background, #skin-manager-runtime-style"))
              errors.push("residual skin after removal");
            return errors;
          };
          preview.fills.reset();
          preview.background.remove();
          document.getElementById("skin-manager-native-style").remove();
          for (const owner of owners) owner.removeAttribute("data-skin-part");
          return true;
        })()
        """;
}
