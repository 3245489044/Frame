#nullable enable

using System;
using System.Collections.Generic;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 写边界键唯一性守卫（C2）——**判据单点**：同父身份键重复 + 具名锚跨父重复。
/// <para>存在理由：键生成侧（<see cref="KeyPlanner"/>）只在「经规划器分配」时 fail-fast；
/// 模板静态键与领域侧直构节点不经过它，重复键会被 JS 侧 <c>reconcile</c> 发现并按序错位复用
/// （23:08 段 <c>region-bubbles</c> 同键三份 ⇒ 整节失败）。本守卫把该判定前移到写边界，
/// 使「重复键」在落地前成为可裁决事实。</para>
/// <para>判据载体 = 节点树结构（兄弟集合内的派生键 + 具名锚全局集合），纯函数、零 IO、零领域语义。</para>
/// </summary>
public static class KeyPathGuard
{
    /// <summary>
    /// 查找同父重复键。<paramref name="keys"/> 缺省 = <see cref="HtmlKey.NodeKey"/>（对齐键单一源）。
    /// 返回冲突描述（<c>parentPath/key</c>），空集 = 无冲突；<paramref name="max"/> 截断防大文档刷屏。
    /// </summary>
    public static IReadOnlyList<string> FindDuplicates(UiNode? root, UiNodeKey? keys = null, int max = 8)
    {
        var conflicts = new List<string>();
        if (root is null || max <= 0) return conflicts;

        var keySet = keys ?? HtmlKey.NodeKey;
        Walk(root, keySet, conflicts, max, Describe(root, keySet));
        return conflicts;
    }

    /// <summary>
    /// 查找**具名锚**跨父重复（<see cref="HtmlKey.NamedAnchorKey"/>：<c>id</c> / <c>data-name</c>）。
    /// <para>存在理由（ERR-6）：对齐内核按 find-by-name 取「第一个命中」，同名锚出现两处 ⇒ 写回落到错误节点，
    /// 而同父判据对此完全无感（两个锚不同父）。默认键集 = 具名锚单一源。</para>
    /// </summary>
    public static IReadOnlyList<string> FindNamedAnchorDuplicates(UiNode? root, UiNodeKey? anchors = null, int max = 8)
    {
        var conflicts = new List<string>();
        if (root is null || max <= 0) return conflicts;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        WalkAnchors(root, anchors ?? HtmlKey.NamedAnchorKey, seen, conflicts, max);
        return conflicts;
    }

    /// <summary>
    /// 写边界**唯一判据入口**：同父身份键 + 全局具名锚（合并两条判据，来源前缀可辨：<c>anchor:</c>）。
    /// 模板校验（<see cref="HtmlKeyContract"/>）与运行期写回（<see cref="HtmlTreeWriter"/>）共用本方法。
    /// </summary>
    public static IReadOnlyList<string> FindAll(UiNode? root, int max = 8)
    {
        var all = new List<string>();
        if (root is null || max <= 0) return all;

        all.AddRange(FindDuplicates(root, null, max));
        if (all.Count >= max) return all;
        all.AddRange(FindNamedAnchorDuplicates(root, null, max - all.Count));
        return all;
    }

    private static void Walk(UiNode node, UiNodeKey keys, List<string> conflicts, int max, string path)
    {
        if (conflicts.Count >= max) return;

        var children = node.Children;
        if (children is null or { Count: 0 }) return;

        // 同父集合：只在兄弟之间判重（跨父同名键是合法的，DOM 对齐按父作用域进行）。
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in children)
        {
            var key = keys.Derive(child);
            if (key is null) continue;
            if (!seen.Add(key)) conflicts.Add(path + "/" + key);
            if (conflicts.Count >= max) return;
        }

        foreach (var child in children)
        {
            if (conflicts.Count >= max) return;
            Walk(child, keys, conflicts, max, path + "/" + Describe(child, keys));
        }
    }

    private static void WalkAnchors(UiNode node, UiNodeKey anchors, HashSet<string> seen, List<string> conflicts, int max)
    {
        if (conflicts.Count >= max) return;

        var key = anchors.Derive(node);
        if (key is not null && !seen.Add(key)) conflicts.Add("anchor:" + key);
        if (conflicts.Count >= max) return;

        var children = node.Children;
        if (children is null or { Count: 0 }) return;
        foreach (var child in children)
        {
            if (conflicts.Count >= max) return;
            WalkAnchors(child, anchors, seen, conflicts, max);
        }
    }

    private static string Describe(UiNode node, UiNodeKey keys)
    {
        var key = keys.Derive(node);
        if (key is not null) return key;
        return node.IsText ? "#text" : node.Tag;
    }
}
