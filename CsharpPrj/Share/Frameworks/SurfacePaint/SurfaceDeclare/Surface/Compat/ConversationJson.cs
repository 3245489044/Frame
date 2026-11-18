#nullable enable

// 兼容层：本工程内唯一的 JSON 原语入口（SurfaceCompose / SurfaceDeclare 共用）。
// 解析只经 Plate.JsonMethod（JsonTolerantReader）；序列化按调用方给定的选项。
using System.Text.Json;
using Plate.JsonMethod.Utilities;

namespace Share.Conversation;

internal static class ConversationJson
{
    /// <summary>解析根元素（非法即抛 <see cref="JsonException"/>，由消费方决定失败姿态）。</summary>
    /// <param name="json">JSON 文本。</param>
    public static JsonElement Root(string json) => JsonTolerantReader.ParseRoot(json, static root => root);

    /// <summary>按给定选项序列化（调用方传 <c>JsonSerializerFactory.BclDefault</c>）。</summary>
    /// <param name="value">待序列化值。</param>
    /// <param name="options">JSON 选项。</param>
    public static string Serialize<T>(T value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(value, options);
}
