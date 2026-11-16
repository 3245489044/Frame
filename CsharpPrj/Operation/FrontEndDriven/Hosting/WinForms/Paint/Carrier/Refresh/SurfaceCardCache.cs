#nullable enable

using System.Collections.Generic;
using System.Windows.Forms;
using Share.SurfacePaint.Hosting;
using Strategy.SurfaceHosting.Caching;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 卡片采集缓存的领域别名：把「窗口卡片」绑定到通用 <see cref="KeyedChangeCache{TKey,TValue}"/>。
/// <para>为什么保留这个名字：采集体/测试只认识「卡片缓存」；实现只有一份（通用键化增量缓存），
/// 本类不另写脏集/投影逻辑，避免框架层与领域层各维护一套增量语义（<c>Strategy.SingleImplementation</c>）。</para>
/// </summary>
internal sealed class SurfaceCardCache : IKeyedChangeCache<Control, SurfaceCardGeometry>
{
    private readonly KeyedChangeCache<Control, SurfaceCardGeometry> _inner;

    internal SurfaceCardCache()
        => _inner = new KeyedChangeCache<Control, SurfaceCardGeometry>(card => card.Key);

    /// <inheritdoc />
    public int LastComputed => _inner.LastComputed;

    /// <inheritdoc />
    public void NoteComputed(int count) => _inner.NoteComputed(count);

    /// <inheritdoc />
    public void MarkDirty(Control key) => _inner.MarkDirty(key);

    /// <inheritdoc />
    public void BeginPass() => _inner.BeginPass();

    /// <inheritdoc />
    public ChangeProjection Projection => _inner.Projection;

    /// <summary>
    /// 卡片级变更投影（派生自控件级脏，不是第二套脏集）：合成/多层边框线只读本投影决定重画哪些卡。
    /// </summary>
    internal ChangeProjection ChangedCards => _inner.Projection;

    /// <inheritdoc />
    public void MarkFull() => _inner.MarkFull();

    /// <inheritdoc />
    public bool CanSkip => _inner.CanSkip;

    /// <inheritdoc />
    public bool IsFull => _inner.IsFull;

    /// <inheritdoc />
    public int DirtyCount => _inner.DirtyCount;

    /// <inheritdoc />
    public SurfaceCardGeometry? Reuse(Control key) => _inner.Reuse(key);

    /// <inheritdoc />
    public void Store(Control key, SurfaceCardGeometry value) => _inner.Store(key, value);

    /// <inheritdoc />
    public void Forget(Control key) => _inner.Forget(key);

    /// <inheritdoc />
    public void Complete(IReadOnlyCollection<Control>? live, bool hasResult) => _inner.Complete(live, hasResult);
}
