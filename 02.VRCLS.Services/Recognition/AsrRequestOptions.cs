using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VRCLS.Services.Recognition;

public static class AsrRequestOptions
{
    public static JsonObject Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        try
        {
            if (JsonNode.Parse(text) is JsonObject obj)
            {
                if (obj.ContainsKey("diarization_enabled") &&
                    obj["diarization_enabled"]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException("diarization_enabled 只能填 true 或 false。");
                return obj;
            }
        }
        catch (JsonException) { }
        catch (ArgumentException) { }
        throw new InvalidOperationException("识别 Extra Body 必须是有效的 JSON 对象。");
    }

    internal static void Merge(JsonObject target, JsonObject options)
    {
        foreach (var (name, value) in options)
        {
            if (value is JsonObject nested && target[name] is JsonObject existing)
                Merge(existing, nested);
            else
                target[name] = value?.DeepClone();
        }
    }
}
