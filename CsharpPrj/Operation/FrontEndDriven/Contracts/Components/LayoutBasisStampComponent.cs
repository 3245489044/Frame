#nullable enable

using ECS.Core;

namespace FrontEndDriven.ECS.Components;

/// <summary>
/// 布局基准戳（脏块判定的唯一真源）：记录「上一次成功重算时实际使用的父基准 + 声明输入指纹」。
/// <para>判定规则：实体是否需要重算 = 无戳 ∨ 基准戳与当前解析基准不一致 ∨ 声明输入指纹变化。
/// 该判定只在 <c>LayoutDirtyTracker</c> 内实现一次，<see cref="ControlRender.Layout.LayoutSystem"/> 的
/// 置脏/清尺寸/计算/投影四个环节统一消费其结果，禁止各调用点自行另算。</para>
/// <para>写入方：LayoutSystem 成功结算 ComputedLayout 后；消费方：LayoutDirtyTracker。</para>
/// </summary>
public struct LayoutBasisStampComponent : IComponent
{
    /// <summary>上次结算使用的父基准原点 X。</summary>
    public int ParentLeft;

    /// <summary>上次结算使用的父基准原点 Y。</summary>
    public int ParentTop;

    /// <summary>上次结算使用的父基准宽。</summary>
    public int ParentWidth;

    /// <summary>上次结算使用的父基准高。</summary>
    public int ParentHeight;

    /// <summary>上次结算使用的物理 DPI（仅 fixed 布局参与判定；比例布局为 0）。</summary>
    public int DeviceDpi;

    /// <summary>声明输入指纹（比例/像素/分割比/意图/父实体）；变化即视为脏。</summary>
    public long InputHash;
}
