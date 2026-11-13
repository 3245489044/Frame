using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace ContractFramework.Observability;

/// <summary>
/// 未知可见化占位词门面（禁静默出口 U；占位形态单源 I3）—— 把「缺值显式占位」的文本 / 短字段形态与维度绑定
/// 收敛为一处声明；各处禁手写「未知」/「-」/「N/A」。
/// <para>
/// 两层解析（框架缺省 ⊕ 产品覆盖，二者物理分属不同程序集）：
/// ① 框架缺省 = 本程序集嵌入资源 <c>Observability\unknown_tokens.default.json</c>（恒存在，缺失即抛）；
/// ② 产品覆盖 = 宿主程序集嵌入资源 <c>Observability\unknown_tokens.json</c>，经 <see cref="BindProduct(Assembly)"/>
///    / <see cref="BindProduct(Func{Assembly})"/> 声明所属程序集。逐键合并，产品覆盖优先。
/// 未声明产品时**缺省可判定地生效**（<see cref="Resolution"/> 的
/// <see cref="UnknownTokensResolution.ProductOverrideApplied"/> = false），不存在
/// 「资源缺失 ⇒ 空词表 ⇒ 渲染空串」的静默降级。
/// </para>
/// <para>
/// 绑定是**惰性**的：登记时只记住「产品程序集从哪来」，不解析、不抛；解析在首次取值时发生，
/// 失败一律以 <see cref="UnknownTokensException"/> 携带受控码 + 资源名 + 键归因（禁兜底成空）。
/// 因此登记本身不会失败，也不会把故障放大成 CLR 级类型初始化错误（登记点须在组合根，禁 [ModuleInitializer]）。
/// </para>
/// </summary>
public static class UnknownTokens
{
    /// <summary>框架缺省声明资源后缀（本程序集）。</summary>
    public const string FrameworkDefaultSuffix = "unknown_tokens.default.json";

    /// <summary>产品覆盖声明资源后缀（宿主程序集）。</summary>
    public const string ProductOverrideSuffix = "unknown_tokens.json";

    /// <summary>缺省维度键（未声明维度回落此键，fail-visible：宁显示不缺省）。</summary>
    private const string FallbackKey = "unknown";

    /// <summary>门面必备 token 键（缺一即单源损坏）。</summary>
    private static readonly string[] RequiredKeys = ["unknown", "dash", "narrow"];

    private static readonly object Gate = new();

    private static Func<Assembly?>? _productProvider;
    private static Assembly? _resolvedProduct;
    private static Model? _model;
    private static UnknownTokensResolution? _resolution;
    private static bool _replacedAfterResolve;

    /// <summary>缺值文本维度占位（如执行体 / 子智能体 / 目标集）。</summary>
    public static string Unknown => Token("unknown");

    /// <summary>缺值数值 / 短字段占位（如轮次 / 时长）。</summary>
    public static string Dash => Token("dash");

    /// <summary>缺值占位（窄载体：ASCII / 日志；仍可断言，不是裸 ?）。</summary>
    public static string Narrow => Token("narrow");

    /// <summary>占位样式类（可见 / 可样式化 / 可断言）。</summary>
    public static string CssClass => GetModel().CssClass;

    /// <summary>按维度取占位形态（未声明维度回落文本占位 <see cref="Unknown"/>，fail-visible：宁显示不缺省）。</summary>
    public static string For(string? dimension)
    {
        var model = GetModel();
        var key = dimension is not null && model.Dimensions.TryGetValue(dimension, out var token) ? token : FallbackKey;
        return Token(key);
    }

    /// <summary>当前生效的单源解析结论（框架缺省源 / 产品覆盖源 / 是否覆盖 / 计数 / 是否发生过解析后补绑）。</summary>
    public static UnknownTokensResolution Resolution
    {
        get
        {
            lock (Gate)
            {
                _ = ResolveLocked();
                return _resolution!;
            }
        }
    }

    /// <summary>产品覆盖声明是否存在（未绑定产品 ⇒ false；用于「缺省生效」的诊断可见性）。</summary>
    public static bool Exists()
    {
        lock (Gate)
        {
            var assembly = ProductAssemblyLocked();
            return assembly is not null && FindResource(assembly, ProductOverrideSuffix) is not null;
        }
    }

    /// <summary>
    /// 登记产品覆盖声明所在程序集（**惰性**：只登记来源，不解析、不抛；须在组合根调用，禁 [ModuleInitializer]）。
    /// 同程序集重复登记幂等；若登记的新程序集与已生效的不同，下次取值会重建解析并把
    /// <see cref="UnknownTokensResolution.ReplacedAfterResolve"/> 置为 true（可判定的补绑，而非静默沿用缺省）。
    /// </summary>
    /// <param name="provider">产品程序集来源（可为 null ⇒ 视作无产品声明）。</param>
    public static void BindProduct(Func<Assembly?> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        lock (Gate)
        {
            if (_model is not null)
            {
                if (ReferenceEquals(_resolvedProduct, provider()))
                {
                    _productProvider = provider;
                    return;
                }

                _replacedAfterResolve = true;
                _model = null;
                _resolution = null;
            }

            _productProvider = provider;
        }
    }

    /// <summary>登记产品覆盖声明所在程序集（<see cref="BindProduct(Func{Assembly})"/> 的常量形式）。</summary>
    public static void BindProduct(Assembly productAssembly)
    {
        ArgumentNullException.ThrowIfNull(productAssembly);
        BindProduct(() => productAssembly);
    }

    private static string Token(string key)
    {
        var model = GetModel();
        if (!model.Tokens.TryGetValue(key, out var value) || string.IsNullOrEmpty(value))
        {
            throw new UnknownTokensException(
                UnknownTokensErrorCodes.TokenMissing,
                $"占位词单源缺 token '{key}'（占位形态单源损坏）",
                _resolution?.ProductSource ?? _resolution?.FrameworkSource,
                key);
        }

        return value;
    }

    private static Model GetModel()
    {
        lock (Gate)
        {
            return ResolveLocked();
        }
    }

    private static Model ResolveLocked()
    {
        if (_model is not null)
        {
            return _model;
        }

        var frameworkName = FindResource(typeof(UnknownTokens).Assembly, FrameworkDefaultSuffix)
            ?? throw new UnknownTokensException(
                UnknownTokensErrorCodes.FrameworkDefaultMissing,
                $"框架缺省占位词单源缺失：{typeof(UnknownTokens).Assembly.GetName().Name}!{FrameworkDefaultSuffix}"
                + "（禁止以空词表降级——渲染将退化为空串）",
                FrameworkDefaultSuffix);

        var merged = ParseDeclaration(
            Read(frameworkName, typeof(UnknownTokens).Assembly, UnknownTokensErrorCodes.FrameworkDefaultMissing),
            frameworkName,
            UnknownTokensErrorCodes.FrameworkDefaultInvalid);

        var product = ProductAssemblyLocked();
        string? productName = null;
        if (product is not null && FindResource(product, ProductOverrideSuffix) is { } name)
        {
            productName = name;
            merged = Merge(
                merged,
                ParseDeclaration(
                    Read(name, product, UnknownTokensErrorCodes.ProductOverrideInvalid),
                    name,
                    UnknownTokensErrorCodes.ProductOverrideInvalid));
        }

        var source = productName ?? frameworkName;
        Validate(merged, source);

        _resolvedProduct = product;
        _model = merged;
        _resolution = new UnknownTokensResolution(
            frameworkName,
            productName,
            ProductOverrideApplied: productName is not null,
            merged.Tokens.Count,
            merged.Dimensions.Count,
            ReplacedAfterResolve: _replacedAfterResolve);
        return merged;
    }

    private static Assembly? ProductAssemblyLocked() => _productProvider?.Invoke();

    private static void Validate(Model model, string source)
    {
        foreach (var key in RequiredKeys)
        {
            if (!model.Tokens.TryGetValue(key, out var value) || string.IsNullOrEmpty(value))
            {
                throw new UnknownTokensException(
                    UnknownTokensErrorCodes.TokenMissing,
                    $"占位词单源缺必备 token '{key}'（来源 {source}）",
                    source,
                    key);
            }
        }

        if (string.IsNullOrWhiteSpace(model.CssClass))
        {
            throw new UnknownTokensException(
                UnknownTokensErrorCodes.CssClassMissing,
                $"占位词单源缺 cssClass（来源 {source}）",
                source);
        }

        foreach (var pair in model.Dimensions)
        {
            if (!model.Tokens.ContainsKey(pair.Value))
            {
                throw new UnknownTokensException(
                    UnknownTokensErrorCodes.DimensionUndeclared,
                    $"占位词单源维度 '{pair.Key}' 指向未声明 token '{pair.Value}'（来源 {source}）",
                    source,
                    pair.Key);
            }
        }
    }

    private static Model Merge(Model framework, Model product)
    {
        var tokens = new Dictionary<string, string>(framework.Tokens, StringComparer.Ordinal);
        foreach (var pair in product.Tokens)
        {
            tokens[pair.Key] = pair.Value;
        }

        var dimensions = new Dictionary<string, string>(framework.Dimensions, StringComparer.Ordinal);
        foreach (var pair in product.Dimensions)
        {
            dimensions[pair.Key] = pair.Value;
        }

        return new Model(tokens, dimensions, product.CssClass ?? framework.CssClass);
    }

    private static Model ParseDeclaration(string text, string source, string invalidCode)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new UnknownTokensException(
                invalidCode,
                $"占位词单源不是合法 JSON（来源 {source}）：{ex.Message}",
                source);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new UnknownTokensException(
                    invalidCode,
                    $"占位词单源根节点不是对象（来源 {source}）",
                    source);
            }

            var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("tokens", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in tokenElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var value = property.Value.GetString();
                    if (!string.IsNullOrEmpty(value))
                    {
                        tokens[property.Name] = value;
                    }
                }
            }

            var dimensions = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("dimensions", out var dimensionElement) && dimensionElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in dimensionElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var value = property.Value.GetString();
                    if (string.IsNullOrEmpty(value))
                    {
                        throw new UnknownTokensException(
                            invalidCode,
                            $"占位词单源维度 '{property.Name}' 的 token 名为空（来源 {source}）",
                            source,
                            property.Name);
                    }

                    dimensions[property.Name] = value;
                }
            }

            var cssClass = doc.RootElement.TryGetProperty("cssClass", out var cssElement)
                           && cssElement.ValueKind == JsonValueKind.String
                           && !string.IsNullOrWhiteSpace(cssElement.GetString())
                ? cssElement.GetString()
                : null;

            return new Model(tokens, dimensions, cssClass);
        }
    }

    private static string? FindResource(Assembly assembly, string suffix)
        => assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private static string Read(string resourceName, Assembly assembly, string missingCode)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new UnknownTokensException(
                missingCode,
                $"无法打开嵌入资源 {resourceName}（占位词单源不可读）",
                resourceName);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private sealed record Model(
        IReadOnlyDictionary<string, string> Tokens,
        IReadOnlyDictionary<string, string> Dimensions,
        string? CssClass);
}
