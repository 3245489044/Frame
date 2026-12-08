using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// <c>[NameSpace] Name:</c> 语法视图（数据层：族 → 物理表名前缀的**唯一声明面**）。
/// <para>书写：<c>[NameSpace] core: prefix=ur_</c>；<c>prefix=</c> 缺省/空 ⇒ 该族表名不加前缀。</para>
/// <para>消费方：<c>UsharpDataTableCatalog</c>（族 → 物理名派生）；门禁 <c>Check-TableWriteDeclaration</c>
/// 复算「族前缀唯一 / 表必归属族 / capture 受控词」。</para>
/// </summary>
/// <param name="NamespaceId">族标识（受控名；重复 ⇒ 门禁红）。</param>
/// <param name="Prefix">物理名前缀（非空前缀全库唯一；空 = 不加前缀）。</param>
/// <param name="SourceFile">声明文件（诊断归因）。</param>
/// <param name="LineNumber">声明行（诊断归因）。</param>
public sealed record UsharpNameSpaceDecl(
    string NamespaceId,
    string Prefix,
    string SourceFile,
    int LineNumber)
{

    /// <summary>投影单条 <c>[NameSpace]</c>（无名 ⇒ null）。</summary>
    public static UsharpNameSpaceDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.NameSpacePrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        return new UsharpNameSpaceDecl(
            d.Name.Trim(), UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldPrefix), d.SourceFile, d.LineNumber);
    }
}
