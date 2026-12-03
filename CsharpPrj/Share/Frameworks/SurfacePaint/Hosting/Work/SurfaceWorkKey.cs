#nullable enable

using System;
using Modules.Frameworks.WorkIdentity;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 表面工作项的**车道键唯一构造点**（K1 适配器：把窗口/阶段投影为 <see cref="WorkKey"/>）。
/// <para>为什么需要阶段维度：同一窗口有两个上下游阶段（帧合成 → 整窗上屏合成），二者都向
/// <c>ThreadLane.Compose</c> 提交、都按窗口合并；裸 <c>windowId</c> 会让上游的新票被下游判成
/// <c>R-DUPLICATE</c>／<c>R-GENERATION-REGRESSION</c>，每拍都有一张票被丢弃（2026-12-03 复发签名：
/// <c>rejected == generation</c>）。</para>
/// <para>键形态 = <c>WorkScope("surface.window", windowId) + WorkPurpose("surface.compose") + Stage</c>；
/// 阶段是受控词，禁止调用方自拼字符串。</para>
/// </summary>
public static class SurfaceWorkKey
{
    /// <summary>帧合成阶段的工作键（gather → <c>SurfaceFrameSnapshot</c>：页场 + 逐卡面）。</summary>
    public static WorkKey Frame(string windowId) => Of(SurfaceComposeStage.Frame, windowId);

    /// <summary>整窗上屏合成阶段的工作键（快照 → 最终整窗位图）。</summary>
    public static WorkKey Present(string windowId) => Of(SurfaceComposeStage.Present, windowId);

    /// <summary>唯一键构造入口：空窗口身份 ⇒ 抛（车道键是合并/代次账的唯一主键）。</summary>
    public static WorkKey Of(SurfaceComposeStage stage, string windowId)
    {
        if (string.IsNullOrWhiteSpace(windowId))
            throw new ArgumentException("windowId 不能为空（车道键是合并/代次账的唯一主键）", nameof(windowId));

        return new WorkKey(
            new WorkScope("surface.window", windowId),
            new WorkPurpose("surface.compose"),
            SurfaceComposeStageText.Of(stage));
    }

    /// <summary>旧字符串形态（迁移通道：票据 CoalesceKey 与日志口径；新代码以 <see cref="WorkKey"/> 为准）。</summary>
    public static string Text(in WorkKey key) => key.Scope.Id + "|" + key.Stage;
}

/// <summary>表面合成阶段（车道具名空间的身份维度；不是「由谁提交」）。</summary>
public enum SurfaceComposeStage
{
    /// <summary>帧合成：聚拢 → 快照（中间产物）。</summary>
    Frame,

    /// <summary>整窗上屏合成：快照 → 最终位图。</summary>
    Present,
}

/// <summary>阶段受控词（键与票面共用；未登记值抛，防拼写漂移产生第二命名空间）。</summary>
public static class SurfaceComposeStageText
{
    public static string Of(SurfaceComposeStage stage) => stage switch
    {
        SurfaceComposeStage.Frame => "frame",
        SurfaceComposeStage.Present => "present",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "未登记的表面合成阶段"),
    };
}

