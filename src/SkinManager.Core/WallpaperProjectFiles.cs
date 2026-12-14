namespace SkinManager.Core;

// Common boundaries for native Scene packages, complete Web copies and dependency hashes.
internal static class WallpaperProjectFiles
{
    internal static IEnumerable<(string Name, FileSystemInfo Item)> Enumerate(string root, CancellationToken token)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var directory))
        {
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(AppLocalization.Get("项目包含文件链接或目录链接，无法安全合成。"));
                var name = Path.GetRelativePath(root, item.FullName).Replace('\\', '/');
                if (!WallpaperPackageReader.IsRelative(name))
                    throw new InvalidDataException(AppLocalization.Get("项目文件的相对路径无效。"));
                if (item is DirectoryInfo child) pending.Push(child);
                yield return (name, item);
            }
        }
    }

    internal static string CreateStagingDirectory(string root, string outputDirectory, out string target)
    {
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var parent = Directory.GetParent(target);
        var relative = Path.GetRelativePath(root, target);
        if (parent is null || !WallpaperScanner.IsLocalPath(target) || Path.Exists(target) ||
            (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new IOException(AppLocalization.Get("请指定原项目以外的新建渲染目录。"));
        for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
            if (ancestor.Exists && (ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(AppLocalization.Get("请指定原项目以外的新建渲染目录。"));
        return parent.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
    }

    internal static void Copy(FileStream input, FileStream output, byte[] buffer, CancellationToken token)
    {
        int count;
        while ((count = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            output.Write(buffer, 0, count);
        }
    }
}
