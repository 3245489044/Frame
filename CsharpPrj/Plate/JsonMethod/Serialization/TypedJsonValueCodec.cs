using System;
using System.Text.Json;

namespace Plate.JsonMethod.Serialization
{
    /// <summary>
    /// 类型保真值编解码（平台级动态值单源）：把任意 object 编码为「类型名 + JSON」、按类型解码还原。
    /// <para>
    /// 语义（逐字保留，自 Operation 侧 NodeOutputCodec 上收）：
    /// <list type="bullet">
    /// <item><see cref="Encode"/>：非 null 值存「运行时类型 + JSON」；不可序列化（<see cref="NotSupportedException"/> /
    /// <see cref="JsonException"/>）→ 降级为 <c>string</c>（保数据，仍可还原为 string）。</item>
    /// <item><see cref="Decode"/>：按类型名还原；类型不可解析 / 反序列化失败 → 回退 <c>JsonElement.Clone()</c>
    /// （不抛、不中断，读取侧不因单个值降级而失败）。</item>
    /// </list>
    /// </para>
    /// <para>纯 BCL，无类型白名单（如需白名单，由宿主经注入钩子提供，平台不内建）。</para>
    /// </summary>
    /// <summary>
    /// 可选类型解析器（组合根注入）：按**当前装载面**解析端口类型名。
    /// <para>禁止静态全局可变解析器；未注入 ⇒ v1 走 <see cref="Type.GetType(string)"/>，v2 恒 JSON 优先。</para>
    /// </summary>
    public interface IPortTypeResolver
    {
        /// <summary>解析类型名（不可解析 ⇒ null；禁抛）。</summary>
        Type? Resolve(string typeName);
    }

    public static class TypedJsonValueCodec
    {
        /// <summary>旧端口 Schema：类型名 + JSON（类型身份为权威）。</summary>
        public const string PortSchemaV1 = "port-schema-v1";

        /// <summary>新端口 Schema：JSON 为权威，类型名仅为提示。</summary>
        public const string PortSchemaV2 = "port-schema-v2";

        /// <summary>编码：泛型值 → JSON 权威信封（v2；null 值 → 空位）。</summary>
        public static TypedJsonValue Encode(object? value)
        {
            if (value is null)
            {
                return new TypedJsonValue { Schema = PortSchemaV2, Type = null, Value = null };
            }

            var type = value.GetType();
            try
            {
                return new TypedJsonValue
                {
                    Schema = PortSchemaV2,
                    Type = type.AssemblyQualifiedName,
                    Value = JsonSerializer.SerializeToElement(value, type),
                };
            }
            catch (Exception ex) when (ex is NotSupportedException or JsonException)
            {
                // 非可序列化值：降级为字符串表达，仍保留数据（读取侧还原为 string）。
                return new TypedJsonValue
                {
                    Schema = PortSchemaV2,
                    Type = typeof(string).AssemblyQualifiedName,
                    Value = JsonSerializer.SerializeToElement(value.ToString() ?? string.Empty),
                };
            }
        }

        /// <summary>解码：v2 JSON 优先；v1 保持类型保真（不可解析/失败回退 <see cref="JsonElement"/>）。</summary>
        public static object? Decode(TypedJsonValue? typed) => Decode(typed, null);

        /// <summary>
        /// 解码（可注入类型解析器）：v2 恒返回 <see cref="JsonElement"/>（字段即契约，跨 ALC 判定一致）；
        /// v1 经 <paramref name="resolver"/>（未注入则 <see cref="Type.GetType(string)"/>）还原。
        /// </summary>
        public static object? Decode(TypedJsonValue? typed, IPortTypeResolver? resolver)
        {
            if (typed is null || typed.Value is not JsonElement element)
            {
                return null;
            }

            // v2：JSON 为权威（类型身份不参与判定，缺 Type 也可读）。消费侧统一经 PortValueJson 读取字段。
            if (string.Equals(typed.Schema, PortSchemaV2, StringComparison.Ordinal))
            {
                return element.Clone();
            }

            if (typed.Type is null) return null;
            var type = resolver?.Resolve(typed.Type) ?? Type.GetType(typed.Type);
            if (type is null)
            {
                return element.Clone();
            }

            try
            {
                return element.Deserialize(type);
            }
            catch (JsonException)
            {
                return element.Clone();
            }
        }
    }
}
