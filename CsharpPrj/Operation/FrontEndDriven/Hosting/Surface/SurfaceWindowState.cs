#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using UiBackend;

namespace FrontEndDriven.Hosting.Surface;

/// <summary>
/// 单窗口的 Surface 运行态（**所有权 = 窗口**）：承载呈现设置、材质发布与页色，以及宿主合成事实的**窗口覆盖层**。
/// <para>与旧静态开关的区别：同一进程的多窗口各持一份；一个窗口切质量/关引擎/换档不会影响另一个窗口。</para>
/// <para>宿主事实的纪律（基座层）：本类**只存覆盖字段**，不存完整槽；读取经
/// <see cref="SurfaceHostFactResolver"/> 与进程级基础层按字段合并。未声明的字段显式回落基础层
/// （<see cref="SurfaceHostFactLayer.Undeclared"/> = 两层都没声明），不把缺省值冒充成声明。</para>
/// <para>未显式设置的项**实时回落**进程级静态源：既有全局设置路径继续对所有窗口生效，
/// 只有调用 <c>Apply*</c> / <c>Declare*</c> 写入覆盖后，该窗口才与全局解耦。</para>
/// <para>写入只允许本窗口宿主（UI 线程）调用；读取方（组合器/后端/页面场）只读快照。</para>
/// </summary>
internal sealed class SurfaceWindowState
    : ISurfacePresentationSource, ISurfaceMaterialSource, IPageColorSource, ISurfaceHostFactSource
{
    private readonly object _gate = new();
    private SurfacePresentationSettings? _presentationOverride;
    private SurfaceMaterialPublication? _materialsOverride;
    private uint? _pageArgbOverride;
    private bool _bodyTransparentOverride;
    private bool _hasPageOverride;
    private long _pageRevision;
    private readonly Dictionary<string, SurfaceHostFactOverlay> _factSlots = new(StringComparer.Ordinal);

    /// <summary>按窗口 id 构造（窗口关闭即随宿主释放）。</summary>
    /// <param name="windowId">窗口 id（与刷新宿主的 <c>_windowId</c> 同源）。</param>
    public SurfaceWindowState(string windowId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowId);
        WindowId = windowId;
    }

    /// <summary>窗口 id（诊断与缓存域键）。</summary>
    public string WindowId { get; }

    /// <inheritdoc />
    /// <remarks>
    /// 未显式设置本窗口覆盖 ⇒ **实时回落**旧静态开关：既有「全局画质设置」路径继续对所有窗口生效；
    /// 一旦 <see cref="ApplyPresentation"/> 写入覆盖，本窗口才与全局解耦。
    /// </remarks>
    SurfacePresentationSettings ISurfacePresentationSource.Current
    {
        get
        {
            lock (_gate)
            {
                return _presentationOverride ?? SurfacePresentationSettings.FromLegacy();
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>未显式设置本窗口覆盖 ⇒ 实时回落进程级目录，既有全局装配路径继续生效。</remarks>
    public SurfaceMaterialPublication Materials
    {
        get
        {
            lock (_gate)
            {
                return _materialsOverride ?? SurfaceMaterialCatalog.Current;
            }
        }
    }

    /// <summary>本窗口呈现设置代次（每次显式覆盖/清除 +1；缓存/日志键用）。</summary>
    public long Revision { get; private set; }

    /// <inheritdoc />
    /// <remarks>未显式设置本窗口覆盖 ⇒ 实时回落进程级页色端口。</remarks>
    public uint? Current
    {
        get
        {
            lock (_gate)
            {
                return _hasPageOverride ? _pageArgbOverride : PageColorSource.Current;
            }
        }
    }

    /// <inheritdoc />
    public bool BodyTransparent
    {
        get
        {
            lock (_gate)
            {
                return _hasPageOverride ? _bodyTransparentOverride : PageColorSource.BodyTransparent;
            }
        }
    }

    /// <inheritdoc />
    long IPageColorSource.Revision
    {
        get
        {
            lock (_gate)
            {
                return PageColorSource.Revision + _pageRevision;
            }
        }
    }

    /// <summary>设置本窗口的呈现设置（per-window 覆盖；换值即换代次）。</summary>
    public void ApplyPresentation(SurfacePresentationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            _presentationOverride = settings;
            Revision++;
        }
    }

    /// <summary>设置本窗口的材质发布（per-window 覆盖；空发布 = 清空本窗口目录）。</summary>
    public void ApplyMaterials(SurfaceMaterialPublication publication)
    {
        ArgumentNullException.ThrowIfNull(publication);
        lock (_gate)
        {
            _materialsOverride = publication;
            Revision++;
        }
    }

    /// <summary>设置本窗口页色与 body 姿态（per-window 覆盖；两个值必须成对给出）。</summary>
    /// <param name="argb">页底色（null = 显式未声明）。</param>
    /// <param name="bodyTransparent">窗口 body 是否显式透明。</param>
    public void ApplyPageColor(uint? argb, bool bodyTransparent)
    {
        lock (_gate)
        {
            _hasPageOverride = true;
            _pageArgbOverride = argb;
            _bodyTransparentOverride = bodyTransparent;
            _pageRevision++;
        }
    }

    /// <summary>清除本窗口页色覆盖，回到「实时跟随进程级页色端口」。</summary>
    public void ClearPageColorOverride()
    {
        lock (_gate)
        {
            _hasPageOverride = false;
            _pageArgbOverride = null;
            _bodyTransparentOverride = false;
            _pageRevision++;
        }
    }

    /// <summary>清除本窗口覆盖，回到「实时跟随全局设置」。</summary>
    public void ClearPresentationOverride()
    {
        lock (_gate)
        {
            _presentationOverride = null;
            Revision++;
        }
    }

    /// <summary>清除本窗口材质覆盖，回到「实时跟随进程级目录」。</summary>
    public void ClearMaterialsOverride()
    {
        lock (_gate)
        {
            _materialsOverride = null;
            Revision++;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 宿主合成事实（窗口**覆盖层**；未声明字段按字段实时回落进程级基础层）
    // ─────────────────────────────────────────────────────────────────────────

    /// <inheritdoc />
    SurfaceHostFactsSnapshot ISurfaceHostFactSource.Current => CurrentFor(string.Empty, string.Empty);

    /// <inheritdoc />
    public SurfaceHostFactsSnapshot CurrentFor(string? carrier, string? view)
    {
        lock (_gate)
        {
            // 基础层 = 进程级声明（装配期一次）；覆盖层 = 本窗口运行期采集值。
            // 合并按**字段**进行：只写过 Backdrop 的窗口不会遮蔽 Declared/Look/Composition
            // （旧实现「槽存在即整槽返回」正是 glass-undeclared 的根因）。
            _factSlots.TryGetValue(FactKey(carrier, view), out var overlay);
            return SurfaceHostFactResolver.Resolve(SurfaceHostFacts.CurrentFor(carrier, view), overlay);
        }
    }

    /// <summary>登记本窗口的合成能力（覆盖本窗口；未设置 ⇒ 回落基础层）。</summary>
    public void DeclareComposition(string? carrier, string? view, SurfaceCompositionCapability? composition)
    {
        lock (_gate)
        {
            OverlayOfLocked(FactKey(carrier, view)).SetComposition(composition);
            Revision++;
        }
    }

    /// <summary>登记本窗口的背景源（覆盖本窗口；其余字段仍回落基础层）。</summary>
    public void DeclareBackdrop(string? carrier, string? view, SurfaceTextureFrame? backdrop)
    {
        lock (_gate)
        {
            OverlayOfLocked(FactKey(carrier, view)).SetBackdrop(backdrop);
            Revision++;
        }
    }

    /// <summary>登记本窗口的背景源（旧类型过渡重载）。</summary>
    public void DeclareBackdrop(string? carrier, string? view, SurfaceBackdropFrame? backdrop)
        => DeclareBackdrop(carrier, view, backdrop is null ? null : (SurfaceTextureFrame?)backdrop.ToTextureFrame());

    /// <summary>登记本窗口的帧预算（null ⇒ 覆盖为「未声明」，不是回落基础层）。</summary>
    public void DeclareBudget(string? carrier, string? view, SurfaceFrameBudget? budget)
    {
        lock (_gate)
        {
            OverlayOfLocked(FactKey(carrier, view)).SetBudget(budget);
            Revision++;
        }
    }

    /// <summary>登记本窗口的声明上限（null ⇒ 覆盖为「未声明」）。</summary>
    public void DeclareTier(string? carrier, string? view, SurfaceDeclaredTier? declared)
    {
        lock (_gate)
        {
            OverlayOfLocked(FactKey(carrier, view)).SetDeclared(declared);
            Revision++;
        }
    }

    /// <summary>登记本窗口的玻璃形态声明表。</summary>
    public void DeclareGlassLook(string? carrier, string? view, SurfaceGlassLookTable? look)
    {
        lock (_gate)
        {
            OverlayOfLocked(FactKey(carrier, view)).SetLook(look);
            Revision++;
        }
    }

    /// <summary>登记本窗口的契约准入结论。</summary>
    public void DeclareContract(string? carrier, string? view, SurfaceCapabilityContract? contract)
    {
        lock (_gate)
        {
            OverlayOfLocked(FactKey(carrier, view)).SetAdmission(contract?.BackdropAdmission);
            Revision++;
        }
    }

    /// <summary>清空本窗口全部覆盖（回到「逐字段回落基础层」）。</summary>
    public void ResetFacts()
    {
        lock (_gate)
        {
            _factSlots.Clear();
            Revision++;
        }
    }

    /// <summary>
    /// 取（或新建）本键的覆盖层。**只存覆盖字段**：新建即「全部未设置」，
    /// 结构上不存在「半初始化槽」（缺省值不会被当成声明）。
    /// </summary>
    private SurfaceHostFactOverlay OverlayOfLocked(string key)
    {
        if (_factSlots.TryGetValue(key, out var overlay)) return overlay;

        overlay = new SurfaceHostFactOverlay();
        _factSlots[key] = overlay;
        return overlay;
    }

    private static string FactKey(string? carrier, string? view)
        => (carrier ?? string.Empty) + '\u001F' + (view ?? string.Empty);
}
