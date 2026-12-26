internal static class NativeFooterBackdropTests
{
    public static void VerifyCss(string css)
    {
        Require(css.Contains("data-skin-background-active", StringComparison.Ordinal) &&
                css.Contains("data-app-shell-surface-backing", StringComparison.Ordinal) &&
                css.Contains("data-thread-scroll-footer", StringComparison.Ordinal) &&
                css.Contains("data-thread-composer-backdrop", StringComparison.Ordinal),
            "Background styles include the workspace and composer surface hooks.");
        Require(!css.Contains("_18hic_2", StringComparison.Ordinal) &&
                !css.Contains("backing-hWq1kQ", StringComparison.Ordinal) &&
                !css.Contains("footer-A8ZvKV", StringComparison.Ordinal),
            "CSS module build identifiers must not be required for background compatibility.");
    }

    public static void VerifyRuntimeUpgrade(string runtimeScript)
    {
        Require(runtimeScript.Contains("existing.appearanceVersion === 4", StringComparison.Ordinal) &&
                runtimeScript.Contains("appearanceVersion: 4", StringComparison.Ordinal),
            "The shared fill engine and footer behavior use runtime capability version 4.");

        var previousRuntimeRemoval = runtimeScript.IndexOf("existing.remove?.();", StringComparison.Ordinal);
        var nextRuntimeStart = runtimeScript.IndexOf("manager.start();", StringComparison.Ordinal);
        Require(previousRuntimeRemoval >= 0 && nextRuntimeStart > previousRuntimeRemoval,
            "The old runtime is removed before the upgraded runtime starts.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
