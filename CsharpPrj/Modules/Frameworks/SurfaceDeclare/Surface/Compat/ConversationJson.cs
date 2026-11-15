// SurfaceDeclare 兼容层：声明解析只经 Plate.JsonMethod（与 Share.Conversation.ConversationJson 同一实现）。
// 拆分后本工程不引用 Share，故在父命名空间保留同名内部入口，避免把 JSON 原语散落成第二真源。
using System.Text.Json;
using Plate.JsonMethod.Utilities;

namespace Share.Conversation;

internal static class ConversationJson
{
    /// <summary>解析根元素（非法即抛 <see cref="JsonException"/>，由消费方决定失败姿态）。</summary>
    /// <param name="json">JSON 文本。</param>
    public static JsonElement Root(string json) => JsonTolerantReader.ParseRoot(json, static root => root);
}
