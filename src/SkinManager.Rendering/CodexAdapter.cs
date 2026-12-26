using System.Text.Json;
using SkinManager.Codex;
using SkinManager.Core;

namespace SkinManager.Rendering;

public static class CodexAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string AppFrameSelector => CodexHostContract.AppFrameSelector;
    public static string MainSurfaceSelector => CodexHostContract.MainSurfaceSelector;

    private const string HomeRootSelector = "[role=\"main\"]";
    private const string HomeSentinelSelector = "[data-testid=\"home-icon\"]";
    private const string ComposerRoot = "[data-codex-composer-root]:is([data-composer-placement=\"home\"],[data-composer-placement=\"thread\"])";
    private const string ComposerSurface = "[data-composer-surface-variant]";
    private const string ComposerBody = "[data-composer-body]";
    private const string ComposerSelector = ":is([class*=\"_ComposerLayoutRoot_\"]," + ComposerRoot + " " + ComposerSurface + ":has(" + ComposerBody + "))";
    private const string ComposerFooter = ComposerSelector + " [data-composer-footer-responsive]";
    private const string ComposerSendButton = ".size-token-button-composer.bg-composer-primary";
    private const string UserMessage = "article[data-message-author-role=\"user\"], [data-local-conversation-user-anchor] [data-user-message-bubble]";
    private const string AssistantMarkdown = ":not([data-turn-activity-window] *)[data-markdown-text-style=\"assistant-message\"]";
    private const string AssistantMessage = "article[data-message-author-role=\"assistant\"], :is([data-local-conversation-final-assistant],[data-final-response]) " + AssistantMarkdown;
    internal const string SkinLinkSelector = "[data-skin-part] a, [data-skin-part] [role=\"link\"]";
    internal const string SelectedElementSelector = "[data-selected], [aria-selected=\"true\"], [aria-current=\"page\"]";

    internal static string SkinPartSelector(string componentId) => $"[data-skin-part=\"{componentId}\"]";

    internal const double MinimumCaptionContrast = 4.5;
    internal const double MaximumCaptionShadeAdjustment = 0.70;
    internal const string NoSkinColorFallbackForLightSymbols = "#1F1F1F";
    internal const string NoSkinColorFallbackForDarkSymbols = "#FFFFFF";
    internal static readonly CssRgba NativeDarkGlyphColor = new(31, 31, 31, byte.MaxValue);
    internal static readonly CssRgba NativeLightGlyphColor = new(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
    internal static readonly CssRgba DarkCaptionAdjustmentTarget = new(0, 0, 0, byte.MaxValue);
    internal static readonly CssRgba LightCaptionAdjustmentTarget = new(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);

    internal static readonly string[] CaptionTokenOrder =
    [
        "color.surface.window", "color.accent", "color.surface.sidebar", "color.surface.input",
        "color.surface.elevated", "color.surface.userMessage", "color.surface.assistantMessage",
        "color.surface.code", "color.border.default", "color.text.primary", "color.text.secondary"
    ];

    internal static readonly IReadOnlyDictionary<string, string> PartSelectors =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["window"] = AppFrameSelector,
            ["content"] = MainSurfaceSelector,
            ["sidebar"] = "aside.app-shell-left-panel",
            ["header"] = "header[data-app-shell-titlebar], header[data-app-shell-header-edge-scroll]",
            ["home"] = HomeRootSelector + ":has(" + HomeSentinelSelector + ")",
            ["home.hero"] = "[data-home-ambient-suggestions=\"true\"]",
            ["projectList"] = "[data-app-action-sidebar-project-row], [class~=\"group/project-selector\"]",
            ["conversation"] = ".thread-scroll-container",
            ["message.user"] = UserMessage,
            ["message.assistant"] = AssistantMessage,
            ["codeBlock"] = ":is(" + UserMessage + ", " + AssistantMessage + ") pre",
            ["composer"] = ComposerSelector,
            ["composer.editor"] = ComposerSelector + " .ProseMirror[contenteditable=\"true\"]",
            ["composer.toolbar"] = ComposerFooter,
            ["button.primary"] = "button[data-variant=\"solid\"], " + ComposerFooter + " button" + ComposerSendButton + ":not([data-composer-voice-start])",
            ["button.secondary"] = ":is(button[data-color=\"secondary\"], " + ComposerFooter + " button:is([data-composer-navigation-target],[data-dictation-button])):not([data-variant=\"solid\"]," + ComposerSendButton + ")",
            ["dialog"] = "[role=\"dialog\"]"
        };

    private static readonly IReadOnlyDictionary<string, string> StateSelectorExpressions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["selected"] = "[data-selected], [aria-selected=\"true\"], [aria-current=\"page\"]",
            ["hover"] = ":hover",
            ["focused"] = ":focus, :focus-visible, :focus-within",
            ["pressed"] = ":active",
            ["disabled"] = ":disabled, [aria-disabled=\"true\"]"
        };

    internal static readonly IReadOnlyDictionary<string, string> StateSelectors = SkinDefinitionCatalog.States
        .OrderBy(item => item.CssOrder)
        .ToDictionary(item => item.Id, item => StateSelectorExpressions[item.Id], StringComparer.Ordinal);

    internal static readonly IReadOnlyList<string> StatePriority = SkinDefinitionCatalog.States
        .OrderBy(item => item.RuntimePriority)
        .Select(item => item.Id)
        .ToArray();

    internal static readonly string[] PanelComponentIds =
    [
        "window", "content", "sidebar", "header", "message.user", "message.assistant", "codeBlock", "composer", "dialog"
    ];

    internal static readonly HashSet<string> NativeMaterialPanelIds = new(StringComparer.Ordinal)
    {
        "window", "content"
    };

    internal sealed record NestedSurface(string When, string Target);

    internal static readonly IReadOnlyDictionary<string, NestedSurface> NestedSurfaces =
        new Dictionary<string, NestedSurface>(StringComparer.Ordinal)
        {
            ["composer"] = new(":is([data-codex-composer-root][data-composer-placement=\"home\"] *, [data-composer-utility-bar-variant=\"home\"]:not(" + ComposerRoot + " *))", ComposerBody),
            ["message.user"] = new(":is(article)", "> div:first-of-type"),
            ["message.assistant"] = new(":is(article)", "> div:first-of-type")
        };

    internal static readonly IReadOnlyDictionary<string, string> PanelBackgroundVariables =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["window"] = "--app-color-background-shell",
            ["content"] = "--color-background-primary",
            ["sidebar"] = "--app-color-background-elevated-primary",
            ["header"] = "--app-color-background-shell",
            ["home"] = "--color-background-primary",
            ["home.hero"] = "--app-color-background-surface-under",
            ["projectList"] = "--app-color-background-elevated-primary",
            ["conversation"] = "--color-background-primary",
            ["message.user"] = "--user-message-background-color",
            ["message.assistant"] = "--color-background-primary",
            ["codeBlock"] = "--codeblock-background-color",
            ["composer"] = "--color-background-composer-surface",
            ["composer.editor"] = "--color-background-composer-surface",
            ["composer.toolbar"] = "--color-background-composer-surface",
            ["dialog"] = "--app-color-background-elevated-secondary"
        };

    internal static readonly IReadOnlyDictionary<string, string> PanelSurfaceTokens =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["window"] = "color.surface.window",
            ["content"] = "color.surface.window",
            ["sidebar"] = "color.surface.sidebar",
            ["header"] = "color.surface.window",
            ["message.user"] = "color.surface.userMessage",
            ["message.assistant"] = "color.surface.assistantMessage",
            ["codeBlock"] = "color.surface.code",
            ["composer"] = "color.surface.input",
            ["dialog"] = "color.surface.elevated"
        };

    internal static readonly IReadOnlyDictionary<string, string[]> NativeColorVariables =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["color.text.primary"] = ["--app-color-text-foreground", "--color-text-primary", "--color-text", "--text-primary"],
            ["color.text.secondary"] = ["--app-color-text-foreground-secondary", "--app-color-text-secondary", "--app-color-text-button-secondary", "--color-text-secondary", "--text-secondary"],
            ["color.text.disabled"] = ["--app-color-text-foreground-tertiary", "--app-color-text-button-tertiary", "--color-text-disabled", "--text-tertiary"],
            ["color.border.default"] = ["--app-color-border", "--color-border", "--border-default"],
            ["color.border.focus"] = ["--app-color-border-focus", "--color-ring", "--color-border-primary-outline", "--color-ring-primary-ghost"],
            ["color.border.error"] = ["--app-color-border-error"],
            ["color.accent"] = ["--app-color-accent-blue", "--app-color-text-accent", "--app-color-icon-accent", "--codex-theme-accent-color", "--codex-theme-accent-text", "--codex-theme-accent-icon"]
        };

    internal const string ChatAssistantMarkdownSelector = ":root[data-theme] :where(:not([data-turn-transcript] *), [data-skin-part=\"message.assistant\"], [data-skin-part=\"message.assistant\"] *)" + AssistantMarkdown;

    internal static readonly string[] ChatAssistantTextScopeSelectors =
    [
        ChatAssistantMarkdownSelector + " :is([data-d-text-flow], [class*=\"_TextBase_\"]):not(:where(a, a *, [role=\"link\"], [role=\"link\"] *, [data-d-component=\"link\"], [data-d-component=\"link\"] *, [class*=\"_ExternalMarkdownLink_\"], [class*=\"_ExternalMarkdownLink_\"] *, code, code *, pre, pre *))"
    ];

    internal static readonly string[] ChatAssistantPrimaryTextVariables =
    [
        "--app-color-text-foreground", "--color-text-primary", "--color-text", "--text-primary",
        "--color-text-prose", "--color-text-emphasis"
    ];

    internal static readonly string[] ChatAssistantSecondaryTextVariables =
    [
        "--app-color-text-foreground-secondary", "--app-color-text-secondary", "--app-color-text-button-secondary",
        "--color-text-secondary", "--text-secondary"
    ];

    internal static readonly string[] ChatAssistantDisabledTextVariables =
    [
        "--app-color-text-foreground-tertiary", "--app-color-text-button-tertiary",
        "--color-text-disabled", "--color-text-tertiary", "--text-tertiary"
    ];

    internal const string ChatAssistantDilVariableScopeSelector =
        ChatAssistantMarkdownSelector + " :is([data-dil-response], [class*=\"_DilResponseRoot_\"])";

    internal static readonly string[] ChatAssistantDilVariableScopeSelectors = [ChatAssistantDilVariableScopeSelector];

    internal static readonly string[] NativeVariableScopeSelectors = [":root[data-theme]", ChatAssistantDilVariableScopeSelector];

    internal static readonly IReadOnlyDictionary<string, string[]> NativeSurfaceVariables =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["color.surface.window"] = ["--app-color-background-shell", "--app-color-background-surface", "--color-background-primary", "--color-surface", "--color-surface-tertiary", "--bg-primary"],
            ["color.surface.sidebar"] = ["--app-color-background-surface-under", "--app-color-background-elevated-primary", "--color-surface-secondary", "--bg-secondary"],
            ["color.surface.elevated"] = ["--app-color-background-elevated-secondary", "--app-color-background-elevated-secondary-opaque", "--app-color-background-elevated-primary-opaque", "--color-surface-elevated", "--color-surface-elevated-secondary", "--bg-elevated-primary", "--bg-elevated-secondary"],
            ["color.surface.input"] = ["--app-color-background-control", "--color-background-activity-input", "--color-background-composer-surface"],
            ["color.surface.userMessage"] = ["--color-background-user-message", "--user-message-background-color"],
            ["color.surface.assistantMessage"] = ["--color-background-secondary"],
            ["color.surface.code"] = ["--codeblock-background-color"]
        };

    internal static readonly IReadOnlyDictionary<string, string[]> NativeScalarVariables =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["font.family"] = ["--font-sans"],
            ["font.size.body"] = ["--text-base"],
            ["font.size.caption"] = ["--text-xs"],
            ["font.weight"] = ["--font-weight-normal"],
            ["font.lineHeight"] = ["--text-base--line-height"],
            ["radius.control"] = ["--button-radius", "--radius-button-action"],
            ["radius.panel"] = ["--app-shell-window-radius"],
            ["border.width"] = ["--border-width-hairline"],
            ["space.control"] = ["--spacing-button-toolbar-inline", "--spacing-token-button-composer"]
        };

    internal static readonly IReadOnlyDictionary<string, string[]> NativePaletteVariables =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["surfaceUnder"] = ["--app-color-background-surface-under", "--app-color-background-elevated-primary", "--app-color-background-elevated-primary-opaque", "--color-surface-secondary", "--bg-secondary"],
            ["surfaceCard"] = ["--app-color-background-card", "--app-color-background-elevated-secondary", "--app-color-background-elevated-secondary-opaque", "--color-surface-elevated", "--color-surface-elevated-secondary", "--color-background-secondary", "--bg-elevated-secondary"],
            ["surfaceElevated"] = ["--app-color-background-elevated-tertiary-opaque", "--color-background-tertiary", "--bg-tertiary", "--codeblock-background-color"],
            ["surfaceControl"] = ["--app-color-background-control", "--color-background-activity-input", "--color-background-composer-surface"],
            ["accent"] = ["--color-background-primary-solid", "--button-background-color", "--app-color-background-button-primary", "--color-ring-primary-solid"],
            ["accentForeground"] = ["--color-text-primary-solid", "--app-color-text-button-primary", "--app-color-text-on-accent"],
            ["accentHover"] = ["--color-background-primary-solid-hover", "--app-color-background-button-primary-hover", "--button-background-color-hover"],
            ["accentPressed"] = ["--color-background-primary-solid-active", "--app-color-background-button-primary-active", "--button-background-color-active"],
            ["accentInactive"] = ["--app-color-background-button-primary-inactive"],
            ["accentSubtle"] = ["--app-color-background-accent", "--codex-theme-accent-background-subtle"],
            ["accentHoverSurface"] = ["--app-color-background-accent-hover", "--codex-theme-accent-background-hover"],
            ["accentPressedSurface"] = ["--app-color-background-accent-active", "--codex-theme-accent-background-pressed"],
            ["userMessage"] = ["--color-background-user-message", "--user-message-background-color"],
            ["ghostHover"] = ["--color-background-primary-ghost-hover"],
            ["ghostPressed"] = ["--color-background-primary-ghost-active"],
            ["ghostText"] = ["--color-text-primary-ghost", "--color-text-primary-ghost-hover"]
        };

    internal static readonly IReadOnlyDictionary<string, int> NativePaletteMixPercentages =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["surfaceUnder"] = 96,
            ["surfaceCard"] = 92,
            ["surfaceElevated"] = 86,
            ["surfaceControl"] = 90,
            ["accentHover"] = 88,
            ["accentPressed"] = 78,
            ["accentSubtle"] = 12,
            ["accentHoverSurface"] = 20,
            ["accentPressedSurface"] = 28,
            ["accentInactiveSurface"] = 10,
            ["textSecondary"] = 72,
            ["textDisabled"] = 48,
            ["defaultBorder"] = 18
        };

    internal static readonly string[] NativeBackgroundFallbackVariables =
    [
        "--app-color-background-shell", "--app-color-background-surface-under"
    ];

    internal const string SurfaceColorFallback = "var(--app-color-background-shell, var(--color-surface, transparent))";
    internal const string SurfaceInkFallback = "var(--app-color-text-foreground, #000000)";
    internal const string AccentInkFallback = "var(--app-color-text-on-accent, currentColor)";

    internal static readonly string[] RuntimeObservedAttributes =
    [
        "data-theme", "class", "data-app-shell-left-panel-appearance", "data-app-shell-sidebar-open",
        "data-app-shell-active-page", "data-app-shell-titlebar", "data-app-shell-header-edge-scroll",
        "data-app-action-sidebar-project-row", "data-home-ambient-suggestions", "data-codex-composer-root",
        "data-composer-placement", "data-composer-body", "data-composer-surface-variant", "data-composer-utility-bar-variant",
        "data-composer-footer-responsive", "data-composer-navigation-target", "data-dictation-button", "data-composer-voice-start",
        "data-message-author-role", "data-local-conversation-user-anchor", "data-user-message-bubble",
        "data-local-conversation-final-assistant", "data-final-response", "data-turn-activity-window", "data-markdown-text-style",
        "data-color", "data-variant", "data-testid", "data-selected", "aria-selected", "aria-current",
        "aria-disabled", "aria-hidden", "disabled", "role", "hidden", "style", "contenteditable"
    ];

    internal static readonly IReadOnlyDictionary<string, string> NativeThemeCaptionBackgroundProperty =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dark"] = "forLightSymbols",
            ["light"] = "forDarkSymbols"
        };

    internal static string RuntimeContractJson => JsonSerializer.Serialize(new
    {
        partSelectors = PartSelectors,
        stateSelectors = StateSelectors,
        statePriority = StatePriority,
        homeRootSelector = HomeRootSelector,
        homeSentinelSelector = HomeSentinelSelector,
        composerSurface = ComposerSurface,
        composerBody = ComposerBody,
        nestedSurfaces = NestedSurfaces,
        selectedElementSelector = SelectedElementSelector,
        nativeThemeCaptionBackgroundProperty = NativeThemeCaptionBackgroundProperty,
        nativeBackgroundFallbackVariables = NativeBackgroundFallbackVariables,
        runtimeObservedAttributes = RuntimeObservedAttributes
    }, JsonOptions);

    private const string ActiveBackground = ":root[data-skin-background-active=\"true\"]";
    // Page wrappers can be display:contents. Stop at independent content and panel boundaries.
    private const string WorkspaceBacking = $"""
        {ActiveBackground} [data-app-shell-workspace="true"] [data-app-shell-surface-backing="true"]:not(
          [data-app-shell-workspace="true"] :is(main, [role="main"], [data-app-shell-main-surface], aside,
            dialog, [role="dialog"], [role="tabpanel"], [data-app-shell-tab-panel-controller], [data-app-shell-surface-backing]) *
        )
        """;
    private const string ThreadScroll = ":is(.thread-scroll-container,[data-app-action-timeline-scroll])";
    private const string ThreadFooterBackdrop = ActiveBackground + " " + ThreadScroll +
        """ :has(> [data-thread-scroll-footer="true"] [data-thread-composer-backdrop="true"] [data-composer-body])""";

    internal static IReadOnlyList<string> BuildBackgroundSurfaceRules(string footerTintPercentage) =>
    [
        $":where({ActiveBackground}) :where({AppFrameSelector},[data-app-shell-page-surface=\"true\"],[data-app-shell-workspace-row=\"true\"],[data-app-shell-main-surface],aside.app-shell-left-panel,[data-sidebar-navigation-root],{ThreadScroll},[data-fixture-page-panel]) {{background-color:transparent !important;background-image:none !important;}}",
        $$"""
        {{WorkspaceBacking}}, {{WorkspaceBacking}}::before {background-color:transparent !important;background-image:none !important;}
        {{WorkspaceBacking}}::after {background-color:transparent !important;}
        {{ActiveBackground}} :where(aside[data-app-shell-focus-area="right-panel"] [data-app-shell-tabs="true"] > div:has(> [data-app-shell-tab-panel-controller="right"])) {background-color:transparent !important;}
        """,
        // Only the backing moves back to the workspace edge. The transcript and composer keep their native offset.
        $$"""
        {{ActiveBackground}} [data-thread-scroll-footer="true"] > [class*="_background_"][class*="_surface_"],
        {{ActiveBackground}} {{ThreadScroll}} [class*="_background_"][class*="_fade_"],
        {{ThreadFooterBackdrop}}::before, {{ThreadFooterBackdrop}}::after {
          inset-inline:0 !important;
          translate:calc(0px - var(--thread-content-x, 0px)) 0 !important;
        }
        """,
        // Resolve the inherited surface on the parent before overriding it on the two native paint layers.
        $$"""
        {{ThreadFooterBackdrop}} {
          --skin-manager-footer-surface:color-mix(in srgb, var(--color-surface, Canvas) {{footerTintPercentage}}, transparent);
        }
        {{ThreadFooterBackdrop}}::before, {{ThreadFooterBackdrop}}::after {
          --color-surface:var(--skin-manager-footer-surface) !important;
          backdrop-filter:blur(8px) !important;
        }
        {{ThreadFooterBackdrop}}:not(:has([data-thread-footer-opaque]))::before {
          mask-image:linear-gradient(to bottom, transparent, black calc(100% - var(--composer-radius, 0px))) !important;
        }
        """
    ];
}
