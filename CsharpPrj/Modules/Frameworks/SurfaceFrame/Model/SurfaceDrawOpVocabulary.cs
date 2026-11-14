#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 绘制算子词表单源：序 = <see cref="SurfaceDrawOp"/> 声明序，不另立手写数组。
/// <para>门禁判据：本类必须经 <c>Enum.GetValues</c> 派生（禁止第二份字面量清单）。</para>
/// </summary>
public static class SurfaceDrawOpVocabulary
{
    /// <summary>全部算子（固定序）。</summary>
    public static readonly IReadOnlyList<SurfaceDrawOp> Ordered = Array.AsReadOnly(Enum.GetValues<SurfaceDrawOp>());

    /// <summary>词表容量。</summary>
    public static int Count => Ordered.Count;

    /// <summary>该算子是否在词表内（未定义枚举值 ⇒ false）。</summary>
    /// <param name="op">算子。</param>
    public static bool IsDefined(SurfaceDrawOp op) => Enum.IsDefined(op);

    /// <summary>稳定机器词（指纹与诊断用；随枚举名固定）。</summary>
    /// <param name="op">算子。</param>
    public static string CanonicalName(SurfaceDrawOp op) => op.ToString();
}
