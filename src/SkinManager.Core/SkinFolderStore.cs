using System.Text.Json;

namespace SkinManager.Core;

public sealed record SkinLibraryFolder(Guid Id, string Name);

public sealed class SkinFolderStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private State _state;

    public SkinFolderStore(string path)
    {
        _path = Path.GetFullPath(path);
        _state = File.Exists(_path)
            ? JsonSerializer.Deserialize<State>(File.ReadAllText(_path), JsonOptions)
              ?? throw new InvalidDataException(AppLocalization.Get("无法读取皮肤文件夹。"))
            : new State([], new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase));
        if (_state.Folders is null || _state.Assignments is null ||
            _state.Folders.Any(folder => folder is null || folder.Id == Guid.Empty || string.IsNullOrWhiteSpace(folder.Name)) ||
            _state.Folders.Select(folder => folder.Id).Distinct().Count() != _state.Folders.Count ||
            _state.Folders.Select(folder => folder.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _state.Folders.Count ||
            _state.Assignments.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != _state.Assignments.Count)
        {
            throw new InvalidDataException(AppLocalization.Get("无法读取皮肤文件夹。"));
        }

        var folderIds = _state.Folders.Select(folder => folder.Id).ToHashSet();
        if (_state.Assignments.Values.Any(id => !folderIds.Contains(id)))
        {
            throw new InvalidDataException(AppLocalization.Get("无法读取皮肤文件夹。"));
        }

        _state = _state with { Assignments = new Dictionary<string, Guid>(_state.Assignments, StringComparer.OrdinalIgnoreCase) };
    }

    public IReadOnlyList<SkinLibraryFolder> Folders => _state.Folders.AsReadOnly();

    public Guid? FolderFor(string skinId) =>
        _state.Assignments.TryGetValue(skinId, out var id) ? id : null;

    public SkinLibraryFolder Create(string name)
    {
        var folder = new SkinLibraryFolder(Guid.NewGuid(), ValidateName(name, currentId: null));
        Save(_state with { Folders = [.. _state.Folders, folder] });
        return folder;
    }

    public void Rename(Guid id, string name)
    {
        var folder = _state.Folders.Single(candidate => candidate.Id == id);
        var renamed = folder with { Name = ValidateName(name, id) };
        Save(_state with { Folders = _state.Folders.Select(candidate => candidate.Id == id ? renamed : candidate).ToList() });
    }

    public void Delete(Guid id)
    {
        var folders = _state.Folders.Where(folder => folder.Id != id).ToList();
        var assignments = _state.Assignments.Where(pair => pair.Value != id)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        Save(new State(folders, assignments));
    }

    public void MoveSkin(string skinId, Guid? folderId) => MoveSkins([skinId], folderId);

    public void MoveSkins(IEnumerable<string> skinIds, Guid? folderId)
    {
        if (folderId is { } target && !_state.Folders.Any(folder => folder.Id == target))
        {
            throw new ArgumentException(AppLocalization.Get("目标文件夹不存在。"), nameof(folderId));
        }

        Dictionary<string, Guid>? assignments = null;
        foreach (var skinId in skinIds)
        {
            if (FolderFor(skinId) == folderId) continue;
            assignments ??= new(_state.Assignments, StringComparer.OrdinalIgnoreCase);
            if (folderId is { } id) assignments[skinId] = id;
            else assignments.Remove(skinId);
        }

        if (assignments is not null) Save(_state with { Assignments = assignments });
    }

    private string ValidateName(string name, Guid? currentId)
    {
        var normalized = name.Trim();
        if (normalized.Length is 0 or > 80 || normalized.Any(char.IsControl))
        {
            throw new ArgumentException(AppLocalization.Get("请输入 1 到 80 个字符的文件夹名称。"));
        }

        var systemNames = new[] { "全部皮肤", "未分类", "All skins", "Uncategorized" };
        if (systemNames.Contains(normalized, StringComparer.OrdinalIgnoreCase) ||
            _state.Folders.Any(folder => folder.Id != currentId && folder.Name.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(AppLocalization.Get("已有同名的文件夹。"));
        }

        return normalized;
    }

    private void Save(State state)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _path, overwrite: true);
            _state = state;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private sealed record State(List<SkinLibraryFolder> Folders, Dictionary<string, Guid> Assignments);
}
