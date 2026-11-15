// SurfaceCompose 兼容层：键规范化只经 Plate.JsonMethod 的选项（与 Share.Conversation.ConversationJson 同一出口）。
// 拆分后本工程不引用 Share，故在父命名空间保留同名内部入口。
using System.Text.Json;

namespace Share.Conversation;

internal static class ConversationJson
{
    /// <summary>按给定选项序列化（调用方传 <c>JsonSerializerFactory.BclDefault</c>）。</summary>
    /// <param name="value">待序列化值。</param>
    /// <param name="options">JSON 选项。</param>
    public static string Serialize<T>(T value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(value, options);
}
