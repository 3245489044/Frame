using System.Text.Json;

namespace Share.DataSlice.Audit;

/// <summary>
/// 审计声明（单源）：缺省策略 + 每表策略 + 合同。JSON 格式（零依赖，BCL 解析）。
/// <para><c>default</c> 必填且角色可解析；缺失/非法 ⇒ 拒绝装载（fail-closed，禁静默回退）。</para>
/// </summary>
public sealed record SliceAuditDeclaration(
    SlicePolicy Default,
    IReadOnlyDictionary<string, SlicePolicy> Tables,
    IReadOnlyDictionary<string, SliceContract> Contracts)
{
    public const string ExpectedSchema = "data-slice-audit-v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public SlicePolicy PolicyFor(string table)
        => Tables.TryGetValue(table, out var policy) ? policy : Default;

    public SliceContract? Contract(string name)
        => Contracts.TryGetValue(name, out var contract) ? contract : null;

    public static SliceAuditDeclaration Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FromJson(File.ReadAllText(path));
    }

    public static SliceAuditDeclaration FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var dto = JsonSerializer.Deserialize<DeclarationDto>(json, JsonOptions)
                  ?? throw new InvalidOperationException("审计声明为空：无法解析。");

        if (!string.IsNullOrWhiteSpace(dto.Schema)
            && !string.Equals(dto.Schema, ExpectedSchema, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"审计声明 schema 不符：expected={ExpectedSchema}, actual={dto.Schema}。");
        }

        if (dto.Default is null)
        {
            throw new InvalidOperationException("审计声明缺省策略缺失（default 必填；禁以空集放行）。");
        }

        var defaultPolicy = ToPolicy(dto.Default, "*");
        var tables = new Dictionary<string, SlicePolicy>(StringComparer.Ordinal);
        foreach (var item in dto.Tables ?? Array.Empty<PolicyDto>())
        {
            var table = item.Table;
            if (string.IsNullOrWhiteSpace(table))
            {
                throw new InvalidOperationException("审计声明存在空表名策略。");
            }

            if (tables.ContainsKey(table))
            {
                throw new InvalidOperationException($"审计声明表策略重复：{table}。");
            }

            tables[table] = ToPolicy(item, table!);
        }

        var contracts = new Dictionary<string, SliceContract>(StringComparer.Ordinal);
        foreach (var item in dto.Contracts ?? Array.Empty<ContractDto>())
        {
            if (string.IsNullOrWhiteSpace(item.Name))
            {
                throw new InvalidOperationException("审计声明存在空名合同。");
            }

            if (contracts.ContainsKey(item.Name))
            {
                throw new InvalidOperationException($"审计声明合同重复：{item.Name}。");
            }

            contracts[item.Name] = ToContract(item);
        }

        return new SliceAuditDeclaration(defaultPolicy, tables, contracts);
    }

    private static SlicePolicy ToPolicy(PolicyDto dto, string table)
    {
        if (!Enum.TryParse<SliceTableRole>(dto.Role, ignoreCase: true, out var role) || !Enum.IsDefined(role))
        {
            throw new InvalidOperationException(
                $"审计声明角色非法：table={table}, role='{dto.Role}'（合法值 Truth|Event|Projection|Cache）。");
        }

        return new SlicePolicy(table, role, dto.AppendOnly, dto.ExcludedFromProgress, dto.Owner);
    }

    private static SliceContract ToContract(ContractDto dto)
    {
        var requirements = new List<SliceRequirement>();
        foreach (var requirement in dto.Requirements ?? Array.Empty<RequirementDto>())
        {
            if (!Enum.TryParse<SliceRequirementKind>(requirement.Kind, ignoreCase: true, out var kind)
                || !Enum.IsDefined(kind))
            {
                throw new InvalidOperationException(
                    $"审计声明要求种类非法：contract={dto.Name}, kind='{requirement.Kind}'。");
            }

            requirements.Add(new SliceRequirement(kind, requirement.Threshold, requirement.Table));
        }

        var forbids = (dto.Forbids ?? Array.Empty<ForbidDto>())
            .Where(f => !string.IsNullOrWhiteSpace(f.Table))
            .Select(f => new SliceForbid(
                f.Table!,
                Enum.TryParse<SliceTableRole>(f.Role, ignoreCase: true, out var role) && Enum.IsDefined(role)
                    ? role
                    : SliceTableRole.Cache))
            .ToArray();

        return new SliceContract(
            dto.Name!,
            requirements,
            forbids,
            dto.AllowEmptySegment,
            string.IsNullOrEmpty(dto.EmptyExcuseSuffix) ? ":no-progress" : dto.EmptyExcuseSuffix,
            dto.MinCauseCoverage,
            dto.RequireIntegrity);
    }

    private sealed class DeclarationDto
    {
        public string? Schema { get; set; }
        public PolicyDto? Default { get; set; }
        public PolicyDto[]? Tables { get; set; }
        public ContractDto[]? Contracts { get; set; }
    }

    private class PolicyDto
    {
        public string? Table { get; set; }
        public string? Role { get; set; }
        public bool AppendOnly { get; set; }
        public bool ExcludedFromProgress { get; set; }
        public string? Owner { get; set; }
    }

    private sealed class ContractDto
    {
        public string? Name { get; set; }
        public RequirementDto[]? Requirements { get; set; }
        public ForbidDto[]? Forbids { get; set; }
        public bool AllowEmptySegment { get; set; }
        public string? EmptyExcuseSuffix { get; set; }
        public double MinCauseCoverage { get; set; }
        public bool RequireIntegrity { get; set; } = true;
    }

    private sealed class RequirementDto
    {
        public string? Kind { get; set; }
        public double Threshold { get; set; }
        public string? Table { get; set; }
    }

    private sealed class ForbidDto
    {
        public string? Table { get; set; }
        public string? Role { get; set; }
    }
}
