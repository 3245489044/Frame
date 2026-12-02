namespace Modules.Canon;

/// <summary>选择模式（分类 facet）：不可选 / 单选 / 多选。</summary>
public enum SelectionMode
{
    /// <summary>该类型不可被选择（只读或纯容器）。</summary>
    None = 0,

    /// <summary>至多一个键。</summary>
    Single = 1,

    /// <summary>零到多个键（排序稳定、去重）。</summary>
    Multiple = 2,
}

/// <summary>
/// 实体类型声明（唯一手写维度）：把一个 <c>(LevelId, Kind)</c> 的全部呈现与写面 facet 收在一处。
/// <para>缺失任一必填 facet ⇒ 装配期失败（禁空串兜底）；非面类型必须显式登记为非面，不得在此含糊放过。</para>
/// <para>本记录只承载声明值，不承载运行期状态；运行期只读不可变快照（见 <see cref="CanonCatalog"/>）。</para>
/// </summary>
public sealed record EntityTypeDeclaration(
    string LevelId,
    string Kind,
    int Order,
    SelectionMode SelectionMode,
    int Cap,
    string KeyGrammar,
    string Domain,
    string Bucket,
    string Container,
    string StorageTable,
    string WriteFace,
    string DetailFace,
    string Lifecycle,
    string DisplayLoc,
    int SchemaVersion = CanonSchema.CurrentDeclarationVersion)
{
    /// <summary>分类键（层内唯一）。</summary>
    public EntityTypeKey TypeKey => new(LevelId, Kind);

    /// <summary>
    /// 声明是否完整可判（结构事实，不含执行者叙述）。
    /// <para>失败时 <paramref name="facet"/> = 首个缺失/非法的 facet 名（供调用方组码，禁在此拼原因码）。</para>
    /// </summary>
    public bool IsWellFormed(out string? facet)
    {
        facet = null;
        if (string.IsNullOrWhiteSpace(LevelId)) { facet = "levelId"; return false; }
        if (string.IsNullOrWhiteSpace(Kind)) { facet = "kind"; return false; }
        if (string.IsNullOrWhiteSpace(KeyGrammar)) { facet = "keyGrammar"; return false; }
        if (string.IsNullOrWhiteSpace(Domain)) { facet = "domain"; return false; }
        if (string.IsNullOrWhiteSpace(Bucket)) { facet = "bucket"; return false; }
        if (string.IsNullOrWhiteSpace(Container)) { facet = "container"; return false; }
        if (string.IsNullOrWhiteSpace(StorageTable)) { facet = "storageTable"; return false; }
        if (string.IsNullOrWhiteSpace(WriteFace)) { facet = "writeFace"; return false; }
        if (string.IsNullOrWhiteSpace(DetailFace)) { facet = "detailFace"; return false; }
        if (string.IsNullOrWhiteSpace(Lifecycle)) { facet = "lifecycle"; return false; }
        if (string.IsNullOrWhiteSpace(DisplayLoc)) { facet = "displayLoc"; return false; }
        if (Order < 0) { facet = "order"; return false; }
        if (SchemaVersion <= 0) { facet = "schemaVersion"; return false; }

        if (SelectionMode == SelectionMode.None)
        {
            if (Cap != 0) { facet = "cap"; return false; }
            return true;
        }

        if (Cap <= 0) { facet = "cap"; return false; }
        if (SelectionMode == SelectionMode.Single && Cap != 1) { facet = "cap"; return false; }
        return true;
    }
}
