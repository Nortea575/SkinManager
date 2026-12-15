using System.Text.RegularExpressions;
using SkinManager.Core;

namespace SkinManager.Extensions;

internal sealed class HarnessCliException : InvalidOperationException
{
    internal bool IsBusy { get; }
    internal bool IsOfflineCacheMiss { get; }

    private HarnessCliException(string message, string code) : base(message)
    {
        IsBusy = code == "EBUSY";
        IsOfflineCacheMiss = code is "ERR_PNPM_NO_OFFLINE_META" or "ERR_PNPM_NO_OFFLINE_TARBALL";
    }

    internal static HarnessCliException Create(int exitCode, string stdout, string stderr)
    {
        // Capture package names only in explicit diagnostic fields. Never infer them from a path or URL.
        const string segment = @"(?!npm_|gh[pousr]_|github_pat_|sk-)[a-z0-9][a-z0-9._-]{0,63}";
        const string package = "((?:@" + segment + "/)?" + segment + ")";
        // pnpm writes its error to stdout. The CLI wrapper on stderr often contains only the command and paths.
        var output = stdout + "\n" + stderr;
        var pnpm = Regex.Match(output,
            @"(?m)^[ \t]*\[(ERR_PNPM_[A-Z0-9_]{1,48})\](?: Failed to resolve " + package + @" in package mirror\b)?");
        var bundle = Regex.Match(output,
            @"(?m)^[ \t]*(?:Error: )?(?:dsh: )?cannot resolve profile bundle\b(?: """ + package + @"""(?:\s|$))?");
        var code = pnpm.Groups[1].Value;
        if (!pnpm.Success && !bundle.Success)
        {
            code = Regex.Match(output,
                @"(?m)^[ \t]*(?:Error: (?:dsh: [^\r\n]*: Error: )?|\[(?:ERROR|E[A-Z]+)\] |pnpm: )(E[A-Z0-9_]{2,35}):").Groups[1].Value;
        }

        var plugin = code switch
        {
            "ERR_PNPM_NO_OFFLINE_META" => pnpm.Groups[2].Value,
            "" when bundle.Success => bundle.Groups[1].Value,
            _ => ""
        };
        var hint = code switch
        {
            "EBUSY" => AppLocalization.Get("文件正被占用。请关闭正在使用插件文件的程序后重试。"),
            "ERR_PNPM_NO_OFFLINE_META" or "ERR_PNPM_NO_OFFLINE_TARBALL" =>
                AppLocalization.Get("离线缓存缺少依赖数据。请在重试时允许 Harness 下载缺失的依赖。"),
            "EPERM" or "EACCES" => AppLocalization.Get("系统拒绝了文件操作。请检查插件目录的读写权限和文件占用情况。"),
            "ENOENT" or "ENOTDIR" => AppLocalization.Get("找不到所需文件或目录。请检查 Harness 桌面配置和本地插件路径。"),
            "ENOSPC" => AppLocalization.Get("磁盘空间不足。请释放空间后重试。"),
            "ERR_PNPM_UNEXPECTED_STORE" => AppLocalization.Get("pnpm 存储位置与现有插件不一致。请检查 Harness 的插件存储设置。"),
            "ERR_PNPM_BAD_PACKAGE_JSON" => AppLocalization.Get("插件清单格式有误。请检查 Harness 中的插件及其 package.json。"),
            "ERR_PNPM_UNSUPPORTED_ENGINE" or "ERR_PNPM_UNSUPPORTED_PLATFORM" =>
                AppLocalization.Get("依赖包与当前环境不兼容。请检查 Harness 版本和插件的系统要求。"),
            "ENOTFOUND" or "ETIMEDOUT" or "ECONNRESET" or "ECONNREFUSED" =>
                AppLocalization.Get("无法连接软件源。请检查网络和软件源设置后重试。"),
            "" when bundle.Success => AppLocalization.Get("Harness 无法找到已配置的插件。请检查插件是否已安装，或本地链接是否有效。"),
            _ when output.Contains("pnpm.log", StringComparison.Ordinal) =>
                AppLocalization.Get("请在 Harness 的插件管理日志中查看最近一次操作的 pnpm.log。"),
            _ => AppLocalization.Get("请在 Harness 插件管理器中检查已安装的插件和桌面配置。")
        };

        var message = AppLocalization.Format("Harness 插件命令失败（退出码 {0}）。{1}", exitCode, hint);
        if (code.Length > 0) message += $" [{code}]";
        if (plugin.Length > 0) message += $" {plugin}";
        return new HarnessCliException(message, code);
    }
}
