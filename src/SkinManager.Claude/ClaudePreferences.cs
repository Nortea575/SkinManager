using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkinManager.Core;

namespace SkinManager.Claude;

internal static class ClaudePreferences
{
    internal const string LoaderName = "SM-Load";
    internal const string PadName = "SM-Test-Pad";
    private const string PadScript = "// Non-executable test tab.";

    internal static string InsertLoader(string preferencesJson, string loader, out bool changed) =>
        Update(preferencesJson, loader, false, out changed);

    internal static string PrepareBackground(string preferencesJson, string loader, out bool changed) =>
        Update(preferencesJson, loader, true, out changed);

    private static string Update(string preferencesJson, string loader, bool background, out bool changed)
    {
        changed = false;
        if (string.IsNullOrWhiteSpace(loader)) throw new InvalidDataException("SM-Load is empty.");
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(preferencesJson); }
        catch (JsonException error) { throw new InvalidDataException("Claude Preferences is not valid JSON.", error); }
        if (parsed is not JsonObject root) throw new InvalidDataException("Claude Preferences is not a JSON object.");

        var electron = Child(root, "electron");
        var devtools = Child(electron, "devtools");
        var preferences = Child(devtools, "preferences");

        JsonArray snippets;
        if (!preferences.TryGetPropertyValue("script-snippets", out var stored))
        {
            snippets = new JsonArray();
        }
        else
        {
            if (!TryString(stored, out var text)) throw new InvalidDataException("Claude Preferences has an invalid script-snippets setting.");
            try
            {
                snippets = JsonNode.Parse(text) as JsonArray
                    ?? throw new InvalidDataException("Claude Preferences has an invalid script-snippets setting.");
            }
            catch (JsonException error) { throw new InvalidDataException("Claude Preferences has an invalid script-snippets setting.", error); }
        }

        var slot = Find(snippets, LoaderName);
        var pad = background ? Find(snippets, PadName) : null;
        if (pad is not null && (!TryString(pad["content"], out var body) || body.Trim() != PadScript))
            throw NameConflict(PadName);

        var writeLoader = slot is null;
        if (slot is not null)
        {
            if (!TryString(slot["content"], out var current)) throw NameConflict(LoaderName);
            var normalized = current.ReplaceLineEndings("\n").Trim();
            writeLoader = normalized != loader.ReplaceLineEndings("\n").Trim();
            if (writeLoader && !KnownLoader(normalized)) throw NameConflict(LoaderName);
        }

        if (writeLoader)
        {
            if (slot is null) snippets.Add(new JsonObject { ["name"] = LoaderName, ["content"] = loader });
            else slot["content"] = loader;
        }
        if (background && pad is null)
            snippets.Add(new JsonObject { ["name"] = PadName, ["content"] = PadScript });
        var snippetsChanged = writeLoader || (background && pad is null);
        if (snippetsChanged) preferences["script-snippets"] = snippets.ToJsonString();

        // The editor history belongs to DevTools. Only select the two navigation panels on opt-in.
        var panelChanged = false;
        if (background)
        {
            panelChanged = SelectPanel(preferences, "panel-selected-tab", "sources");
            panelChanged |= SelectPanel(preferences, "navigator-view-selected-tab", "navigator-snippets");
        }
        changed = snippetsChanged || panelChanged;
        return changed ? root.ToJsonString() : preferencesJson;
    }

    private static bool SelectPanel(JsonObject preferences, string key, string value)
    {
        if (preferences.TryGetPropertyValue(key, out var stored))
        {
            if (!TryString(stored, out var setting))
                throw new InvalidDataException($"Claude Preferences has an invalid {key} setting.");
            try
            {
                if (JsonSerializer.Deserialize<string>(setting) == value) return false;
            }
            catch (JsonException error)
            {
                throw new InvalidDataException($"Claude Preferences has an invalid {key} setting.", error);
            }
        }
        preferences[key] = JsonSerializer.Serialize(value);
        return true;
    }

    private static JsonObject? Find(JsonArray snippets, string expected)
    {
        JsonObject? slot = null;
        foreach (var item in snippets)
        {
            if (item is not JsonObject candidate || !TryString(candidate["name"], out var name) ||
                !string.Equals(name.Trim(), expected, StringComparison.OrdinalIgnoreCase)) continue;
            if (slot is not null || name != expected) throw NameConflict(expected);
            slot = candidate;
        }
        return slot;
    }

    private static bool KnownLoader(string normalized)
    {
        // Hash only the normalized source of previously shipped, unmodified loaders.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        return hash is "06D661A2A1698FA834BD778845D2EC6D91E172B74E5E541514BB911E4EF1EDCD"
                or "19BC4C5D5D4554C2C66B49624EB60BE4CD75C92C98A7621069A3686D37B9C260"
                or "E41CDF74E5A2CCFA6881AD48A1C1FC2A448D48FA3009E594555DAD1EA14D5C49"
                or "DB8DD727B44CE6BFA6B8758AF23FBD0509DF9ADD4D03849333C4276ABD1F4C70"
                or "C665F6A74B445D70242641985C9F0013CC064B63A72211E8E70C1A69350E7AEE"
                or "E2D7ABB92FB0D62CD596625F3107F906D2992BA6187B8D6E7D5FC25CDD7128DF"
                or "97B4DA33CDA50FBEA674EEAAD37013ECCAB5CDD892D34D48C85DD473BE5F47A8"
                or "D64870D76032F96256F2E3174300269D5837044146B3D77E469AD4C162F22223";
    }

    internal static bool IsDeveloperModeEnabled(string settingsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(settingsJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("allowDevTools", out var allowed) && allowed.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static InvalidDataException NameConflict(string name) => new(AppLocalization.IsEnglish
        ? $"An unknown or duplicate {name} snippet exists. Rename it in Claude DevTools, then quit Claude and try again."
        : $"Claude 中存在来源不明或重名的 {name} 片段。请在开发者工具中将其改名，完全退出 Claude 后重试。");

    private static JsonObject Child(JsonObject parent, string name)
    {
        if (!parent.ContainsKey(name))
        {
            var created = new JsonObject();
            parent[name] = created;
            return created;
        }
        return parent[name] as JsonObject ?? throw new InvalidDataException($"Claude Preferences has an invalid {name} setting.");
    }

    private static bool TryString(JsonNode? node, out string value)
    {
        if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            value = text;
            return true;
        }
        value = "";
        return false;
    }
}
