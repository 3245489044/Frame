using BasicMethod.Declarative.Spec;
using Strategy.DecisionRules;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Matrix;

/// <summary>
/// 值域矩阵发射器：<c>[Space] kind=values</c> → <see cref="ParameterSchema"/>；
/// <c>[Matrix] over=&lt;值型空间&gt;</c> → <see cref="ParameterMatrix"/>（整向量一次变换 <c>x′ = Quantize(W·x+b)</c>）。
/// <para>闸A 唯一权威 = <see cref="UsharpValidator"/>（US1003/US1010/US1004 的判据与归因）；
/// 本类只做装配：装载期闸A 不通过的行不入绑定、不重复映射诊断码（同一缺陷只报一次）。
/// 行右式不可解析（US0004）属本层判据（表达式文法），仍由本类报出。</para>
/// </summary>
public static class UsharpParameterMatrixEmitter
{
    /// <summary>装配一个值型矩阵（<paramref name="space"/> 须为 <c>over=</c> 指向的空间声明）。</summary>
    /// <param name="decl">矩阵声明。</param>
    /// <param name="space">所属值型空间。</param>
    /// <param name="reportAxisKindUnknown">
    /// 由编译期闸A 统一报 <c>US0005</c> 时传 false（单一归因点）；独立装配默认 true。
    /// </param>
    public static UsharpMatrixBinding Emit(
        UsharpMatrixDecl decl, UsharpSpaceDecl space, bool reportAxisKindUnknown = true)
    {
        ArgumentNullException.ThrowIfNull(decl);
        ArgumentNullException.ThrowIfNull(space);

        var diagnostics = new List<UsharpDiagnostic>();
        var schema = UsharpParameterSchemaFactory.Build(space, diagnostics, reportAxisKindUnknown);
        var matrix = ParameterMatrix.For(schema);
        var rows = new List<UsharpMatrixRowBinding>(decl.Rows.Count);

        foreach (var row in decl.Rows)
        {
            if (!UsharpLinearExpression.TryParse(row.Expression, out var expression, out var error))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.MatrixRowInvalid,
                    $"[Matrix] {decl.MatrixId}: 行 '{row.OutputKey}' 右式不可解析（{error}）；形如 bias + Σ weight·axis",
                    decl.SourceFile, decl.LineNumber));
                continue;
            }

            try
            {
                matrix.Row(row.OutputKey, r =>
                {
                    foreach (var term in expression.Terms) r.Plus(term.Axis, term.Weight);
                    if (expression.Bias != 0.0) r.Bias(expression.Bias);
                });
            }
            catch (ArgumentException ex)
            {
                // E52：独立 public Emit 未必先跑过闸A；装配失败必须进入 binding/result 诊断，不能静默丢行。
                // E51 未裁定时不额外增加 OutputKey 唯一性判据；这里只报告内核实际抛出的坐标/输出装配异常。
                diagnostics.Add(UsharpDiagnosticFactory.Create(UsharpCodes.MatrixRowInvalid,
                    $"[Matrix] {decl.MatrixId}: 行 '{row.OutputKey}' 装配失败（{ex.Message}）",
                    decl.SourceFile, decl.LineNumber));
                continue;
            }

            rows.Add(new UsharpMatrixRowBinding(row.OutputKey, expression));
        }

        return new UsharpMatrixBinding(decl.MatrixId, UsharpMatrixKind.Parameter, space.SpaceId, rows,
            schema, matrix, null, diagnostics, decl.SourceFile, decl.LineNumber);
    }
}
