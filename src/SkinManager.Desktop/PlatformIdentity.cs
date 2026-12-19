using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkinManager.Extensions;

namespace SkinManager.Desktop;

internal static class PlatformIdentity
{
    private const string ClaudeFamily = "Claude_pzs8sxrjxfjjc";
    private const string CodexFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    private sealed record Package(string Directory, string Version);
    private static readonly Dictionary<string, ImageSource?> Icons = new();
    private static Package? _claude;
    private static long _expires;

    internal static string DisplayName(string id, string fallback) => id == "claude" ? "Claude Desktop" : fallback;

    internal static void Refresh()
    {
        lock (Icons)
        {
            Icons.Clear();
            _claude = null;
            _expires = Environment.TickCount64 + 60_000;
        }
    }

    internal static ImageSource? Icon(string id)
    {
        if (id is not ("codex" or "claude" or "harness")) return null;
        lock (Icons)
        {
            if (Environment.TickCount64 >= _expires) Refresh();
            if (Icons.TryGetValue(id, out var icon)) return icon;
            try
            {
                icon = id switch
                {
                    "claude" => PackageIcon(_claude ??= FindPackage(ClaudeFamily)),
                    "codex" => PackageIcon(FindPackage(CodexFamily)),
                    _ => HarnessIcon()
                };
                icon?.Freeze();
            }
            catch (Exception)
            {
                // A missing, locked or damaged icon must never prevent selecting a target.
                icon = null;
            }
            return Icons[id] = icon;
        }
    }

    internal static (string? Version, bool Running) DetectClaude()
    {
        Package? installed;
        try
        {
            lock (Icons)
            {
                if (Environment.TickCount64 >= _expires) Refresh();
                installed = _claude ??= FindPackage(ClaudeFamily);
            }
            if (installed is not null)
                return (installed.Version, ClaudeRunning(Path.Combine(installed.Directory, "app")));
        }
        catch (Exception) { }
        return (null, false);
    }

    private static bool ClaudeRunning(string directory)
    {
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        foreach (var name in new[] { "claude", "claude-desktop" })
        {
            var candidates = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in candidates)
                {
                    try
                    {
                        if (process.SessionId == session && !process.HasExited &&
                            string.Equals(Path.GetDirectoryName(process.MainModule?.FileName), directory,
                                StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
                }
            }
            finally { foreach (var process in candidates) process.Dispose(); }
        }
        return false;
    }

    private static ImageSource? HarnessIcon()
    {
        // Reuse the client detector, which checks the executable's product and publisher.
        var path = new HarnessInstallation().Inspect().ExecutablePath;
        if (path is null) return null;
        using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 96);
        return icon is null ? null : Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    }

    private static ImageSource? PackageIcon(Package? package)
    {
        if (package is null) return null;
        foreach (var name in new[] { "Square44x44Logo.scale-200.png", "Square44x44Logo.png" })
        {
            var path = Path.Combine(package.Directory, "Assets", name);
            if (!File.Exists(path)) continue;
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = stream;
            image.EndInit();
            return image;
        }
        return null;
    }

    // Resolve the registered package for this user without launching an app or scanning WindowsApps.
    private static Package? FindPackage(string family)
    {
        const int insufficientBuffer = 122;
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(family, ref count, null, ref length, 0) != insufficientBuffer ||
            count is 0 or > 256 || length is 0 or > 65536) return null;
        var names = new nint[count];
        var buffer = Marshal.AllocHGlobal((int)length * sizeof(char));
        try
        {
            if (GetPackagesByPackageFamily(family, ref count, names, ref length, buffer) != 0) return null;
            Package? found = null;
            Version? newest = null;
            foreach (var pointer in names)
            {
                var name = Marshal.PtrToStringUni(pointer);
                if (name is null || name.Split('_') is not [_, var version, _, "", _] ||
                    !Version.TryParse(version, out var candidate) || candidate <= newest) continue;
                uint size = 0;
                if (GetPackagePathByFullName(name, ref size, null) != insufficientBuffer || size > 32768) continue;
                var path = new StringBuilder((int)size);
                if (GetPackagePathByFullName(name, ref size, path) != 0) continue;
                newest = candidate;
                found = new(path.ToString(), version);
            }
            return found;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, [Out] nint[]? names,
        ref uint length, nint buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string fullName, ref uint length, StringBuilder? path);
}
