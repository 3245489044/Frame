using System.Text.Json;

namespace DataCenter.Slice;

/// <summary>
/// 数据切面声明（单源 = <c>Frame\PowerShellScript\Baselines\DataSlice\Scope.json</c>）：
/// 同一份文件被运行期（本类）与门禁（<c>Check-SliceIntegrity</c>/<c>Check-DataSliceLayering</c>）读取。
/// <para>只解析运行期消费的字段；<c>Reason/Tables/Exclude/CauseCoverageMin</c> 属门禁字段（由门禁直接读 JSON），
/// 不在 C# 侧镜像，避免出现第二份永不读的文本。</para>
/// </summary>
public sealed record SliceDeclaration(
    SliceMode Mode,
    int BulkRowThreshold,
    int AnchorEveryNCommits,
    IReadOnlyList<SliceSourceDeclaration> Sources)
{
    /// <summary>声明 schema 标识（与 JSON 的 <c>Schema</c> 字段同值）。</summary>
    public const string ExpectedSchema = "data-slice-scope-v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>从声明文件装载（缺失/非法 ⇒ 抛，由宿主决定可见降级）。</summary>
    public static SliceDeclaration Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FromJson(File.ReadAllText(path));
    }

    /// <summary>从声明 JSON 装载（校验：schema / mode 受控词 / 阈值为正 / 每条源 Reason 非空）。</summary>
    public static SliceDeclaration FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var dto = JsonSerializer.Deserialize<DeclarationDto>(json, JsonOptions)
                  ?? throw new InvalidOperationException("切片声明为空：无法解析 Scope.json。");

        if (!string.IsNullOrWhiteSpace(dto.Schema)
            && !string.Equals(dto.Schema, ExpectedSchema, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"切片声明 schema 不符：expected={ExpectedSchema}, actual={dto.Schema}。");
        }

        if (!Enum.TryParse<SliceMode>(dto.Mode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
        {
            throw new InvalidOperationException(
                $"切片声明 Mode 非法：'{dto.Mode}'（合法值 off|shadow|enforce）。");
        }

        if (mode != SliceMode.Off && dto.BulkRowThreshold <= 0)
        {
            throw new InvalidOperationException($"切片声明 BulkRowThreshold 必须为正：{dto.BulkRowThreshold}。");
        }

        if (mode != SliceMode.Off && dto.AnchorEveryNCommits <= 0)
        {
            throw new InvalidOperationException($"切片声明 AnchorEveryNCommits 必须为正：{dto.AnchorEveryNCommits}。");
        }

        var sources = new List<SliceSourceDeclaration>();
        foreach (var source in dto.Sources ?? Array.Empty<SourceDto>())
        {
            if (string.IsNullOrWhiteSpace(source.Key) || string.IsNullOrWhiteSpace(source.Path))
            {
                throw new InvalidOperationException("切片声明 Source 缺少 Key/Path。");
            }

            if (string.IsNullOrWhiteSpace(source.Reason))
            {
                throw new InvalidOperationException(
                    $"切片声明 Source '{source.Key}' 的 Reason 为空（门禁 S8 判据要求非空）。");
            }

            var state = source.State ?? "out";
            var tableSelection = (source.TableSelection ?? string.Empty).Trim().ToLowerInvariant();
            if (string.Equals(state, "in", StringComparison.OrdinalIgnoreCase)
                && string.Equals(source.Kind ?? "sqlite", "sqlite", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(tableSelection, "declared", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"切片声明 Source '{source.Key}' 为 in/sqlite，tableSelection 必须为 declared（实际='{source.TableSelection}'）。");
                }
            }
            else if (tableSelection.Length > 0 && !string.Equals(tableSelection, "not-applicable", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"切片声明 Source '{source.Key}' 非 in/sqlite，tableSelection 必须为 not-applicable（实际='{source.TableSelection}'）。");
            }

            sources.Add(new SliceSourceDeclaration(
                source.Key,
                source.Path,
                source.Kind ?? "sqlite",
                state,
                source.PathPrefix,
                tableSelection.Length == 0 ? null : tableSelection));
        }

        if (sources.Count == 0)
        {
            throw new InvalidOperationException("切片声明没有 Sources：无法判定捕获范围。");
        }

        return new SliceDeclaration(mode, dto.BulkRowThreshold, dto.AnchorEveryNCommits, sources);
    }

    private sealed class DeclarationDto
    {
        public string? Schema { get; set; }

        public string? Mode { get; set; }

        public int BulkRowThreshold { get; set; }

        public int AnchorEveryNCommits { get; set; }

        public SourceDto[]? Sources { get; set; }
    }

    private sealed class SourceDto
    {
        public string? Key { get; set; }

        public string? Path { get; set; }

        public string? PathPrefix { get; set; }

        public string? Kind { get; set; }

        public string? State { get; set; }

        public string? Reason { get; set; }

        /// <summary>表范围语义（<c>declared</c> | <c>not-applicable</c>；运行期校验，声明面不再是死字段）。</summary>
        public string? TableSelection { get; set; }

        public string? Tables { get; set; }

        public string? Exclude { get; set; }
    }
}
