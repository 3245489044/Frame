namespace Modules.Canon;

/// <summary>
/// 模式版本常量（单源）：声明件与绑定索引的 schema 标识只在本类出现。
/// <para>版本门只认本类给出的当前/最低版本；未知版本必须显式拒绝（见 <see cref="SchemaVersionGate"/>）。</para>
/// </summary>
public static class CanonSchema
{
    /// <summary>声明集 schema 标识。</summary>
    public const string DeclarationSchema = "canon-declarations-v1";

    /// <summary>绑定索引 schema 标识（派生件，可重建）。</summary>
    public const string BindingIndexSchema = "binding-index-v1";

    /// <summary>当前声明件版本（新增 facet 需提升）。</summary>
    public const int CurrentDeclarationVersion = 1;

    /// <summary>可读取的最低声明件版本（含迁移）。</summary>
    public const int MinSupportedDeclarationVersion = 1;
}
