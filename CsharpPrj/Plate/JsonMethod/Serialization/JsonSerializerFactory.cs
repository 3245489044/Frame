
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Plate.JsonMethod.Serialization
{
    public enum JsonContext
    {
        Default,
        UIConfig,
        ScriptCommand,
        PrettyPrint,
        Compact,
        LogExport,
        LogCompact,

        /// <summary>落库文档（等价 <c>JsonSerializerDefaults.Web</c>）：不忽略 null、无枚举字符串化、默认编码器。</summary>
        PersistedRow
    }

    public static class JsonSerializerFactory
    {
        public static class Contexts
        {
            private static readonly JsonSerializerOptions _lenientOptions = CreateLenientOptions();
            private static readonly JsonSerializerOptions _prettyOptions = CreatePrettyOptions();

            public static JsonSerializerOptions UIConfig => _lenientOptions;

            public static JsonSerializerOptions ScriptCommand => _lenientOptions;

            public static JsonSerializerOptions PrettyPrint => _prettyOptions;

            public static JsonSerializerOptions Compact { get; } = CreateCompactOptions();

            public static JsonSerializerOptions LogExport { get; } = CreateLogExportOptions();

            public static JsonSerializerOptions LogCompact { get; } = CreateLogCompactOptions();

            public static JsonSerializerOptions Default { get; } = CreateDefaultOptions();

            /// <summary>
            /// 落库文档唯一选项（等价 <c>new JsonSerializerOptions(JsonSerializerDefaults.Web)</c>）：
            /// camelCase + 忽略大小写读 + 数字可从字符串读 + **不忽略 null** + 无枚举字符串转换 + 默认编码器。
            /// <para>与 <see cref="Default"/> 的差异必须保持：后者忽略 null / 枚举字符串化 / UnsafeRelaxed 编码，
            /// 直接互换会改变已落库文档形态（零迁移前提即此差异不可动）。</para>
            /// <para>纪律：本上下文不暴露转换器注册入口（共享静态实例，逐处注册会串味到其他消费方）。</para>
            /// </summary>
            public static JsonSerializerOptions PersistedRow { get; } = CreatePersistedRowOptions();
        }

        public static JsonSerializerOptions GetOptions(JsonContext context)
        {
            return context switch
            {
                JsonContext.UIConfig => Contexts.UIConfig,
                JsonContext.ScriptCommand => Contexts.ScriptCommand,
                JsonContext.PrettyPrint => Contexts.PrettyPrint,
                JsonContext.Compact => Contexts.Compact,
                JsonContext.LogExport => Contexts.LogExport,
                JsonContext.LogCompact => Contexts.LogCompact,
                JsonContext.PersistedRow => Contexts.PersistedRow,
                _ => Contexts.Default
            };
        }

        /// <summary>
        /// BCL 默认序列化选项（等价于 <c>JsonSerializer.Serialize(obj)</c> / <c>Deserialize&lt;T&gt;(json)</c> 不传 options）：
        /// 供「须保持 BCL 默认形态（PascalCase 属性名、不忽略 null、无枚举字符串转换）」的调用方经
        /// <see cref="JsonSerializationService"/> 统一复用，避免逐处 <c>new JsonSerializerOptions()</c>（选项单源）。
        /// </summary>
        public static JsonSerializerOptions BclDefault { get; } = new();

    /// <summary>
    /// BCL 默认序列化选项 + 缩进（等价 <c>new JsonSerializerOptions { WriteIndented = true }</c>）：
    /// 供「须保持 BCL 默认形态且需人读」的生成物/诊断写入复用，避免逐处
    /// <c>new JsonSerializerOptions(BclDefault) { WriteIndented = true }</c>（选项单源）。
    /// </summary>
    public static JsonSerializerOptions BclDefaultPretty { get; } = new() { WriteIndented = true };

        public static JsonSerializerOptions Create(
            JsonContext context = JsonContext.Default,
            Action<JsonSerializerOptions>? configure = null)
        {
            var options = new JsonSerializerOptions(GetOptions(context));
            configure?.Invoke(options);
            return options;
        }

        public static void RegisterConverter(JsonConverter converter, JsonContext context)
        {
            var options = GetOptions(context);
            options.Converters.Add(converter);
        }

        private static JsonSerializerOptions CreateBaseOptions()
        {
            return new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Converters = { new JsonStringEnumConverter() }
            };
        }

        private static JsonSerializerOptions CreateLenientOptions()
        {
            var options = CreateBaseOptions();
            options.WriteIndented = false;
            options.ReadCommentHandling = JsonCommentHandling.Skip;
            options.AllowTrailingCommas = true;
            return options;
        }

        private static JsonSerializerOptions CreatePrettyOptions()
        {
            var options = CreateBaseOptions();
            options.WriteIndented = true;
            return options;
        }

        private static JsonSerializerOptions CreateCompactOptions()
        {
            var options = CreateBaseOptions();
            options.WriteIndented = false;
            return options;
        }

        private static JsonSerializerOptions CreateDefaultOptions()
        {
            var options = CreateBaseOptions();
            options.WriteIndented = false;
            options.IgnoreReadOnlyProperties = true;
            return options;
        }

        private static JsonSerializerOptions CreateLogExportOptions()
        {
            var options = CreateBaseOptions();
            options.WriteIndented = true;
            options.Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin);
            return options;
        }

        private static JsonSerializerOptions CreateLogCompactOptions()
        {
            var options = CreateBaseOptions();
            options.WriteIndented = false;
            options.Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin);
            return options;
        }

        /// <summary>
        /// Web 默认形态（落库文档）：逐项对齐 <c>JsonSerializerDefaults.Web</c>，
        /// 刻意不继承 <see cref="CreateBaseOptions"/>（后者忽略 null / 枚举字符串化，会改落库形态）。
        /// </summary>
        private static JsonSerializerOptions CreatePersistedRowOptions()
        {
            return new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                NumberHandling = JsonNumberHandling.AllowReadingFromString,
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
                WriteIndented = false
            };
        }
    }
}
