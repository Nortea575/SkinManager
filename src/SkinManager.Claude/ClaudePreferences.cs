using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkinManager.Claude;

internal static class ClaudePreferences
{
    internal const string LoaderName = "SM-Load";

    internal static string InsertLoader(string preferencesJson, string loader, out bool changed)
    {
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(preferencesJson); }
        catch (JsonException error) { throw new InvalidDataException("Claude Preferences is not valid JSON.", error); }
        if (parsed is not JsonObject root) throw new InvalidDataException("Claude Preferences is not a JSON object.");

        var electron = Child(root, "electron");
        var devtools = Child(electron, "devtools");
        var preferences = Child(devtools, "preferences");

        JsonArray snippets;
        var stored = preferences["script-snippets"];
        if (stored is null)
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

        JsonObject? slot = null;
        foreach (var item in snippets)
        {
            if (item is JsonObject candidate && TryString(candidate["name"], out var name) && name == LoaderName)
            {
                slot = candidate;
                break;
            }
        }
        if (slot is not null && TryString(slot["content"], out var current) && current == loader)
        {
            changed = false;
            return preferencesJson;
        }
        if (slot is null)
        {
            slot = new JsonObject();
            snippets.Add(slot);
        }
        slot["name"] = LoaderName;
        slot["content"] = loader;
        preferences["script-snippets"] = snippets.ToJsonString();
        changed = true;
        return root.ToJsonString();
    }

    internal static bool IsDeveloperModeEnabled(string settingsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(settingsJson);
            return document.RootElement.TryGetProperty("allowDevTools", out var allowed) && allowed.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static JsonObject Child(JsonObject parent, string name)
    {
        if (parent[name] is null)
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
