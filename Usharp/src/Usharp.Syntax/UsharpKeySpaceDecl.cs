using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>键面声明：<c>surface &lt;family&gt;/&lt;surface&gt; | templates=a,b | prefix=x | readOnly=c</c>。</summary>
public sealed record UsharpKeySurfaceDecl(
    string FamilyId, string Surface, IReadOnlyList<string> Templates,
    string? FamilyPrefix, IReadOnlyList<string> ReadOnlyTemplates);

/// <summary>键轴声明：<c>axis &lt;family&gt;/&lt;name&gt; | shape=text | required=true | canonical=&lt;rule&gt;</c>。</summary>
public sealed record UsharpKeyAxisDecl(
    string FamilyId, string Name, string Shape, bool Required,
    IReadOnlyList<string> AllowedValues, IReadOnlyList<string> DisallowInfix,
    string? Canonical = null)
{
    public UsharpFieldState RequiredState { get; init; } = UsharpFieldState.Valid;
    public string? RequiredRaw { get; init; }
    public int LineNumber { get; init; }
}

/// <summary>坐标规范规则：<c>from=&lt;前缀|*&gt; | rule=strip-prefix|identity | on-miss=Fail|Keep</c>。</summary>
public sealed record UsharpKeyCanonicalRuleDecl(
    string From, string Rule, string OnMiss, string? Family);

/// <summary>坐标规范规则集：<c>canonical &lt;family&gt;/&lt;axis&gt;/&lt;name&gt; | idempotent=True</c>。</summary>
public sealed record UsharpKeyCanonicalSetDecl(
    string FamilyId, string Axis, string Name, bool Idempotent,
    IReadOnlyList<UsharpKeyCanonicalRuleDecl> Rules)
{
    public UsharpFieldState IdempotentState { get; init; } = UsharpFieldState.Valid;
    public string? IdempotentRaw { get; init; }
    public int LineNumber { get; init; }
}

/// <summary>键族声明：身份模板 + 面 + 轴 + 别名 + 派生前缀（+ 可逆性与坐标规则集）。</summary>
public sealed record UsharpKeyFamilyDecl(
    string Id, string Template, string? FamilyPrefix, string? Relation, string? Cardinality,
    string? BusinessKeyTemplate, IReadOnlyList<string> Aliases, IReadOnlyList<string> OrderKeys,
    IReadOnlyList<string> IdentityKeys, string? DomainId, IReadOnlyList<string> DerivedPrefixes,
    IReadOnlyDictionary<string, string> DerivedPrefixRoles,
    IReadOnlyList<UsharpKeySurfaceDecl> Surfaces, IReadOnlyList<UsharpKeyAxisDecl> Axes,
    IReadOnlyDictionary<string, bool> DerivedPrefixReversibility,
    IReadOnlyList<UsharpKeyCanonicalSetDecl> CanonicalSets,
    bool? Authority = null, string? KindLexicon = null)
{
    public UsharpFieldState AuthorityState { get; init; } = UsharpFieldState.Missing;
    public string? AuthorityRaw { get; init; }
    public int AuthorityLineNumber { get; init; }

}

/// <summary>键端口声明：<c>port &lt;name&gt; | direction=In | family=&lt;id&gt; | required=true</c>。</summary>
public sealed record UsharpKeyPortDecl(
    string Name, string Direction, string FamilyId, bool Required,
    string? DefaultValue, string? Cardinality)
{
    public UsharpFieldState RequiredState { get; init; } = UsharpFieldState.Valid;
    public string? RequiredRaw { get; init; }
    public int LineNumber { get; init; }
}

/// <summary>空集策略声明：<c>policy &lt;key&gt; | value=CreateMember</c>。</summary>
public sealed record UsharpKeyPolicyDecl(string Key, string Value);

/// <summary>必备策略声明：<c>required-policy &lt;key&gt;</c>（缺项即装配期红，防声明漂移）。</summary>
public sealed record UsharpKeyRequiredPolicyDecl(string Key);

/// <summary>回退链声明：<c>derive &lt;name&gt; | chain=a,b,c</c>。</summary>
public sealed record UsharpKeyDeriveDecl(string Name, IReadOnlyList<string> Chain);

/// <summary>
/// <c>[KeySpace] Name: domains=a,b</c> 语法视图（键声明面；扁平续行，一行一事实）。
/// </summary>
public sealed record UsharpKeySpaceDecl(
    string Id, IReadOnlyList<string> Domains,
    IReadOnlyList<UsharpKeyFamilyDecl> Families,
    IReadOnlyList<UsharpKeyPortDecl> Ports,
    IReadOnlyList<UsharpKeyPolicyDecl> Policies,
    IReadOnlyList<UsharpKeyDeriveDecl> Derives,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile, int LineNumber,
    IReadOnlyList<UsharpKeyRequiredPolicyDecl>? RequiredPolicies = null)
{
    /// <summary>字段袋坏段/重复键及布尔原值非法（逐次出现，含原始行号）。</summary>
    public IReadOnlyList<UsharpFieldIssue> FieldIssues { get; init; } = Array.Empty<UsharpFieldIssue>();

    /// <summary>无法识别的整行（原文 + 原始行号）。</summary>
    public IReadOnlyList<UsharpLineIssue> UnparsedLineIssues { get; init; } = Array.Empty<UsharpLineIssue>();

    /// <summary>可识别续行种类（分派体按本枚举分支）。</summary>
    private enum KeyRowKind
    {
        Family,
        Surface,
        Axis,
        Canonical,
        Alias,
        Derived,
        Port,
        Policy,
        RequiredPolicy,
        Derive,
    }

    /// <summary>
    /// 续行首词 → 行种类（**单源**，R-01）：<c>knownHead</c> 判定与分派体读同一张表。
    /// 加首词只改本表一处，两处同时生效（禁再写第二份 TryHead 清单）。
    /// </summary>
    private static readonly (string Marker, KeyRowKind Kind)[] KeyRows =
    {
        ("family", KeyRowKind.Family),
        ("surface", KeyRowKind.Surface),
        ("axis", KeyRowKind.Axis),
        ("canonical", KeyRowKind.Canonical),
        ("alias", KeyRowKind.Alias),
        ("derived", KeyRowKind.Derived),
        ("port", KeyRowKind.Port),
        ("policy", KeyRowKind.Policy),
        ("required-policy", KeyRowKind.RequiredPolicy),
        ("derive", KeyRowKind.Derive),
    };

    /// <summary>首词命中（表驱动；未命中 ⇒ false，调用方按坏行处理）。</summary>
    private static bool TryMatchRow(string head, out KeyRowKind kind, out string rest)
    {
        foreach (var (marker, rowKind) in KeyRows)
        {
            if (UsharpLineReader.TryHead(head, marker, out rest))
            {
                kind = rowKind;
                return true;
            }
        }

        kind = KeyRowKind.Family;
        rest = string.Empty;
        return false;
    }

    /// <summary>投影单条 <c>[KeySpace]</c>（无名 ⇒ null）。</summary>
    public static UsharpKeySpaceDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.KeySpacePrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var domains = UsharpLineReader.SplitList(UsharpFieldReader.Field(d, "domains"));
        var families = new List<FamilyBuilder>();
        var byFamily = new Dictionary<string, FamilyBuilder>(StringComparer.Ordinal);
        var ports = new List<UsharpKeyPortDecl>();
        var policies = new List<UsharpKeyPolicyDecl>();
        var requiredPolicies = new List<UsharpKeyRequiredPolicyDecl>();
        var derives = new List<UsharpKeyDeriveDecl>();
        var unparsed = new List<string>();
        var unparsedIssues = new List<UsharpLineIssue>();
        var issues = UsharpLineReader.DuplicateHeaderFields(d).ToList();
        CanonicalBuilder? canonical = null;

        void BadLine(string text, int lineNumber)
        {
            unparsed.Add(text);
            unparsedIssues.Add(new UsharpLineIssue(text, lineNumber));
        }

        UsharpFieldParseResult<bool> BoolField(
            IReadOnlyDictionary<string, string> fields, string key, int lineNumber,
            UsharpBoolLexicon lexicon = UsharpBoolLexicon.Extended)
        {
            var raw = fields.TryGetValue(key, out var text) ? text : null;
            var parsed = UsharpLineReader.ParseBoolField(raw, lexicon);
            if (parsed.IsInvalid)
                issues.Add(new UsharpFieldIssue(key, raw, lineNumber, UsharpFieldIssueKind.InvalidValue));
            return parsed;
        }

        FamilyBuilder Family(string id)
        {
            if (byFamily.TryGetValue(id, out var existing)) return existing;
            var created = new FamilyBuilder(id);
            byFamily[id] = created;
            families.Add(created);
            return created;
        }

        void FlushCanonical()
        {
            if (canonical is null) return;
            Family(canonical.FamilyId).CanonicalSets.Add(new UsharpKeyCanonicalSetDecl(
                canonical.FamilyId, canonical.Axis, canonical.Name, canonical.Idempotent,
                canonical.Rules.ToList())
        {
            IdempotentState = canonical.IdempotentState,
            IdempotentRaw = canonical.IdempotentRaw,
            LineNumber = canonical.LineNumber,
        });
            canonical = null;
        }

        for (var lineIndex = 0; lineIndex < d.Continuation.Count; lineIndex++)
        {
            var lineNumber = d.ContinuationLineAt(lineIndex);
            var line = (d.Continuation[lineIndex] ?? string.Empty).Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            var parts = UsharpLineReader.SplitParts(line);
            var head = parts[0];
            var bag = UsharpLineReader.ParseFieldBagStrict(parts, 1, StringComparer.OrdinalIgnoreCase);
            var fields = bag.Fields;

            // canonical 段内的规则续行（from=…）；非规则行 ⇒ 结束该段回到常规首词解析。
            if (canonical is not null)
            {
                var ruleBag = UsharpLineReader.ParseFieldBagStrict(parts, 0, StringComparer.OrdinalIgnoreCase);
                var ruleFields = ruleBag.Fields;
                if (ruleFields.TryGetValue("from", out var ruleFrom) && ruleFrom.Length > 0)
                {
                    // 规则首段 `rule ...` 是位置词，只严格收集其后的 |字段；
                    // 若首段自身就是 from=...，也纳入检查。
                    UsharpLineReader.CollectBagIssues(bag, lineNumber, issues);
                    if (parts[0].Contains('='))
                        UsharpLineReader.CollectBagIssues(
                            UsharpLineReader.ParseFieldBagStrict(new[] { parts[0] }, 0,
                                StringComparer.OrdinalIgnoreCase), lineNumber, issues);
                    var rule = UsharpLineReader.Get(ruleFields, "rule");
                    if (string.IsNullOrWhiteSpace(rule)) { BadLine(line, lineNumber); continue; }
                    canonical.Rules.Add(new UsharpKeyCanonicalRuleDecl(
                        ruleFrom, rule, UsharpLineReader.Get(ruleFields, "on-miss") ?? "Fail",
                        UsharpLineReader.Get(ruleFields, "family")));
                    continue;
                }

                FlushCanonical();
            }

            var knownHead = TryMatchRow(head, out var rowKind, out var rowRest);
            if (knownHead)
                UsharpLineReader.CollectBagIssues(bag, lineNumber, issues);

            if (knownHead && rowKind == KeyRowKind.Family)
            {
                var familyId = rowRest;
                var family = Family(familyId);
                family.Template = UsharpLineReader.Get(fields, "template") ?? family.Template;
                family.FamilyPrefix = UsharpLineReader.Get(fields, "prefix") ?? family.FamilyPrefix;
                family.Relation = UsharpLineReader.Get(fields, "relation") ?? family.Relation;
                family.Cardinality = UsharpLineReader.Get(fields, "cardinality") ?? family.Cardinality;
                family.BusinessKeyTemplate = UsharpLineReader.Get(fields, "businessKey") ?? family.BusinessKeyTemplate;
                family.DomainId = UsharpLineReader.Get(fields, "domain") ?? family.DomainId;
                family.Aliases.AddRange(UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "aliases")));
                family.OrderKeys.AddRange(UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "orderKeys")));
                family.IdentityKeys.AddRange(UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "identity")));
                family.DerivedPrefixes.AddRange(UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "derivedPrefixes")));
                var authority = BoolField(fields, "authority", lineNumber, UsharpBoolLexicon.NumericYes);
                if (authority.State != UsharpFieldState.Missing)
                {
                    family.AuthorityState = authority.State;
                    family.AuthorityRaw = authority.Raw;
                    family.AuthorityLineNumber = lineNumber;
                    if (authority.IsValid) family.Authority = authority.Value;
                }
                family.KindLexicon = UsharpLineReader.Get(fields, "kind-lexicon") ?? family.KindLexicon;
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Surface)
            {
                var (family, name) = UsharpLineReader.SplitRef(rowRest);
                if (family.Length == 0 || name.Length == 0) { BadLine(line, lineNumber); continue; }
                Family(family).Surfaces.Add(new UsharpKeySurfaceDecl(
                    family, name, UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "templates")),
                    UsharpLineReader.Get(fields, "prefix"), UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "readOnly"))));
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Axis)
            {
                var (family, name) = UsharpLineReader.SplitRef(rowRest);
                if (family.Length == 0 || name.Length == 0) { BadLine(line, lineNumber); continue; }
                var required = BoolField(fields, "required", lineNumber);
                Family(family).Axes.Add(new UsharpKeyAxisDecl(
                    family, name, UsharpLineReader.Get(fields, "shape") ?? "text",
                    required.Value ?? required.IsMissing,
                    UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "allowed")), UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "disallow")),
                    UsharpLineReader.Get(fields, "canonical"))
                {
                    RequiredState = required.State,
                    RequiredRaw = required.Raw,
                    LineNumber = lineNumber,
                });
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Canonical)
            {
                var segments = rowRest.Split('/', StringSplitOptions.TrimEntries);
                if (segments.Length != 3 || segments.Any(static s => s.Length == 0))
                {
                    BadLine(line, lineNumber);
                    continue;
                }

                var idempotent = BoolField(fields, "idempotent", lineNumber);
                canonical = new CanonicalBuilder(
                    segments[0], segments[1], segments[2],
                    idempotent.Value ?? idempotent.IsMissing, idempotent.State, idempotent.Raw, lineNumber);
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Alias)
            {
                var (family, _) = UsharpLineReader.SplitRef(rowRest);
                var template = UsharpLineReader.Get(fields, "template") ?? UsharpLineReader.Get(fields, "templates");
                if (family.Length == 0 || string.IsNullOrWhiteSpace(template)) { BadLine(line, lineNumber); continue; }
                Family(family).Aliases.AddRange(UsharpLineReader.SplitList(template));
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Derived)
            {
                var derivedBag = StrictKeyValueArguments.Parse(new[] { rowRest }, skip: 0, comparer: StringComparer.Ordinal);
                if (derivedBag.Fields.Count == 0) { BadLine(line, lineNumber); continue; }

                var derivedPair = derivedBag.Fields.First();
                var familyRole = derivedPair.Key;
                var prefix = derivedPair.Value;
                var slash = familyRole.IndexOf('/');
                if (slash <= 0 || slash >= familyRole.Length - 1 || prefix.Length == 0) { BadLine(line, lineNumber); continue; }
                var builder = Family(familyRole[..slash]);
                var reversibleField = BoolField(fields, "reversible", lineNumber);
                var reversible = reversibleField.Value ?? reversibleField.IsMissing;
                if (!builder.DerivedPrefixes.Contains(prefix, StringComparer.Ordinal))
                {
                    builder.DerivedPrefixes.Add(prefix);
                }
                builder.DerivedPrefixReversibility[prefix] = reversible;
                builder.DerivedPrefixRoles[familyRole[(slash + 1)..]] = prefix;
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Port)
            {
                var portName = rowRest;
                var required = BoolField(fields, "required", lineNumber);
                ports.Add(new UsharpKeyPortDecl(
                    portName, UsharpLineReader.Get(fields, "direction") ?? "In", UsharpLineReader.Get(fields, "family") ?? string.Empty,
                    required.Value ?? required.IsMissing,
                    UsharpLineReader.Get(fields, "default"), UsharpLineReader.Get(fields, "cardinality"))
                {
                    RequiredState = required.State,
                    RequiredRaw = required.Raw,
                    LineNumber = lineNumber,
                });
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Policy)
            {
                var policyKey = rowRest;
                var value = UsharpLineReader.Get(fields, "value");
                if (string.IsNullOrWhiteSpace(value)) { BadLine(line, lineNumber); continue; }
                policies.Add(new UsharpKeyPolicyDecl(policyKey, value));
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.RequiredPolicy)
            {
                var requiredPolicyKey = rowRest;
                if (string.IsNullOrWhiteSpace(requiredPolicyKey)) { BadLine(line, lineNumber); continue; }
                requiredPolicies.Add(new UsharpKeyRequiredPolicyDecl(requiredPolicyKey.Trim()));
                continue;
            }

            if (knownHead && rowKind == KeyRowKind.Derive)
            {
                var deriveName = rowRest;
                var chain = UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "chain"));
                if (chain.Count == 0) { BadLine(line, lineNumber); continue; }
                derives.Add(new UsharpKeyDeriveDecl(deriveName, chain));
                continue;
            }

            BadLine(line, lineNumber);
        }

        FlushCanonical();

        return new UsharpKeySpaceDecl(
            d.Name.Trim(), domains, families.Select(f => f.Build()).ToList(),
            ports, policies, derives, unparsed, d.SourceFile, d.LineNumber,
            requiredPolicies.Count > 0 ? requiredPolicies : null)
        {
            FieldIssues = issues,
            UnparsedLineIssues = unparsedIssues,
        };
    }

    private sealed class FamilyBuilder
    {
        public FamilyBuilder(string id) => Id = id;
        public string Id { get; }
        public string Template { get; set; } = string.Empty;
        public string? FamilyPrefix { get; set; }
        public string? Relation { get; set; }
        public string? Cardinality { get; set; }
        public string? BusinessKeyTemplate { get; set; }
        public string? DomainId { get; set; }
        public List<string> Aliases { get; } = new();
        public List<string> OrderKeys { get; } = new();
        public List<string> IdentityKeys { get; } = new();
        public List<string> DerivedPrefixes { get; } = new();
        public Dictionary<string, string> DerivedPrefixRoles { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, bool> DerivedPrefixReversibility { get; } = new(StringComparer.Ordinal);
        public bool? Authority { get; set; }
        public UsharpFieldState AuthorityState { get; set; } = UsharpFieldState.Missing;
        public string? AuthorityRaw { get; set; }
        public int AuthorityLineNumber { get; set; }
        public string? KindLexicon { get; set; }
        public List<UsharpKeySurfaceDecl> Surfaces { get; } = new();
        public List<UsharpKeyAxisDecl> Axes { get; } = new();
        public List<UsharpKeyCanonicalSetDecl> CanonicalSets { get; } = new();

        public UsharpKeyFamilyDecl Build() => new(
            Id, Template, FamilyPrefix, Relation, Cardinality, BusinessKeyTemplate,
            Aliases, OrderKeys, IdentityKeys, DomainId, DerivedPrefixes, DerivedPrefixRoles, Surfaces, Axes,
            DerivedPrefixReversibility, CanonicalSets, Authority, KindLexicon)
        {
            AuthorityState = AuthorityState,
            AuthorityRaw = AuthorityRaw,
            AuthorityLineNumber = AuthorityLineNumber,
        };
    }

    private sealed class CanonicalBuilder
    {
        public CanonicalBuilder(
            string familyId, string axis, string name, bool idempotent,
            UsharpFieldState idempotentState, string? idempotentRaw, int lineNumber)
        {
            FamilyId = familyId;
            Axis = axis;
            Name = name;
            Idempotent = idempotent;
            IdempotentState = idempotentState;
            IdempotentRaw = idempotentRaw;
            LineNumber = lineNumber;
        }

        public string FamilyId { get; }
        public string Axis { get; }
        public string Name { get; }
        public bool Idempotent { get; }
        public UsharpFieldState IdempotentState { get; }
        public string? IdempotentRaw { get; }
        public int LineNumber { get; }
        public List<UsharpKeyCanonicalRuleDecl> Rules { get; } = new();
    }
}
