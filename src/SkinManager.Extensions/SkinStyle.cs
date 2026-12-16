using System.Text.Json;
using System.Text.Json.Serialization;
using SkinManager.Core;

namespace SkinManager.Extensions;

public static class SkinStyle
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    // The preview host owns image and audio resources. No local paths cross into the preview.
    public static string SerializePreviewStyle(ResolvedSkin skin) =>
        JsonSerializer.Serialize(SceneStyle(skin, null, null), Json);

    internal static object SceneStyle(ResolvedSkin skin, string? image, string? audio) => new
    {
        tokens = Values(skin.Tokens),
        components = skin.Components.ToDictionary(pair => pair.Key, pair => new
        {
            properties = Values(pair.Value.Properties),
            states = pair.Value.States.ToDictionary(s => s.Key, s => Values(s.Value))
        }),
        panelOpacity = skin.PanelOpacityOverride,
        background = skin.Background is not { } bg ? null : new
        {
            bg.Color, bg.Fit, bg.FocusX, bg.FocusY, bg.Opacity, bg.OverlayColor, bg.OverlayOpacity, image, audio
        }
    };

    private static Dictionary<string, object> Values(IReadOnlyDictionary<string, SkinValue> values) =>
        values.ToDictionary(pair => pair.Key, pair =>
            (object?)pair.Value.Number ?? (object?)pair.Value.Shadow ?? pair.Value.Text!);
}
