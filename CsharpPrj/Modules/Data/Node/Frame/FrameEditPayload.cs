using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Node.Frame;

/// <summary>行内编辑载荷（结构事实；BCL 序列化，禁手写转义）。</summary>
/// <param name="Command">行内编辑命令 id（宿主注入，框架不自带命令词）。</param>
/// <param name="Domain">写域（宿主注入）。</param>
/// <param name="Key">基底记录键。</param>
/// <param name="Field">槽字段（<c>f{seq}.{slot}</c>）。</param>
/// <param name="Actions">允许动作集（渲染侧角标）。</param>
public sealed record FrameEditPayload(
    [property: JsonPropertyName("cmd")] string Command,
    [property: JsonPropertyName("domain")] string Domain,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("field")] string Field,
    [property: JsonPropertyName("actions")] FrameEditAction Actions)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    /// <summary>序列化为载荷 JSON（唯一实现；键名与既有行内编辑桥约定一致）。</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Options);
}
