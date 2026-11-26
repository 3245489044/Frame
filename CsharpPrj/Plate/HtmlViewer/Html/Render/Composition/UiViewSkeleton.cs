#nullable enable

using System;
using System.Text;
using Modules.Parsing.Markup;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 视图根骨架（框架件）：把视图程序声明的容器投影为一段 DOM 骨架。
/// <para>骨架只描述结构（根 + 空容器），内容由同拍区域写填充；「容器不存在」由「不产该容器」表达，
/// 因此不需要任何清空动词（权威:「axioms:AX.NoSilentOutlet」的对称面：缺即结构性缺失，非静默省略）。</para>
/// <para>本类零领域类型依赖：容器键/角色全部来自编译产物。</para>
/// </summary>
public static class UiViewSkeleton
{
    /// <summary>页面视图宿主（<c>data-name</c>）默认名（转发 <see cref="UiViewNames.RootName"/>）。</summary>
    public const string DefaultRootName = UiViewNames.RootName;

    /// <summary>视图根节点标记属性（DOM 断言口径：<c>[data-view-root=history]</c>）。</summary>
    public const string ViewRootAttribute = "data-view-root";

    /// <summary>视图根节点（<paramref name="inner"/> = 壳/容器内容）；带稳定键 ⇒ 根子集投影可按键增删。</summary>
    public static string Wrap(string viewKey, string inner)
    {
        if (string.IsNullOrWhiteSpace(viewKey)) throw new ArgumentException("视图键不可为空。", nameof(viewKey));
        var key = viewKey.Trim();
        var attrs = new MarkupAttrBatch()
            .Class("view-root", "view-root")
            .Add("data-view", key)
            .Add(ViewRootAttribute, key)
            .Key("view:" + key);
        return MarkupTag.Element("section", attrs, UiMarkup.Trusted(inner));
    }

    /// <summary>
    /// 视图根骨架已退役：容器骨架唯一出处 = 装配单源（HtmlShellProjector 的容器循环）。
    /// <para>保留 <see cref="Wrap"/>（视图根包装）作为唯一结构出口；<c>Build</c>/<c>ContainsAllContainers</c>
    /// 因零消费且构成「第二骨架」已删除（2026-11-26 布局单源方案 C3）。</para>
    /// </summary>
    private const string SkeletonRetired = "see: 2026-11-26 框架层区域布局与装配单源";
}
