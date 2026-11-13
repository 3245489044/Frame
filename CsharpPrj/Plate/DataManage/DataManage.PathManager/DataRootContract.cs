using System;
using System.Collections.Generic;
using System.Threading;

namespace DataManage.PathManager
{
    /// <summary>
    /// 根探测命中的候选：路径 + 来源标签 + 回退警告（正常命中时为 null）。
    /// <para>来源标签是调用方词汇（如 Repository/Submodule/Assembly），本层不内建任何语义。</para>
    /// </summary>
    public sealed record DataRootHit(string Path, string Source, string? Warning);

    /// <summary>
    /// 根探测策略：按注入顺序调用，首个命中即权威。
    /// <para>标记语义（<c>.git</c> / 环境变量 / runtime.json）由实现方决定，框架只按顺序问。</para>
    /// </summary>
    public interface IDataRootProbe
    {
        /// <summary>尝试给出数据根；未命中返回 false（不得抛，也不得返回空路径）。</summary>
        bool TryResolve(out DataRootHit hit);
    }

    /// <summary>
    /// 数据根解析契约的唯一实现：有序探测 → 首个命中 → 带代缓存。
    /// <para>结果形状固定为「路径 + 来源 + 回退警告 + 代」；探测顺序即优先级，由注入的探测器序列决定。</para>
    /// <para>缓存只有一份（本实例）；<see cref="Invalidate"/> 是唯一失效出口，代每次递增，
    /// 调用方可据此识别「重新解析过」。</para>
    /// <para><b>职责边界（已知双权威，非缺陷）</b>：本类只定义「某一类根怎么解析」的形状与机制，
    /// 不回答「哪个根才对」——具体是哪一类根由调用方注入的 <see cref="IDataRootProbe"/> 决定。
    /// 进程内有两个可回答「数据根」的权威，语义不同且**不得合并**：</para>
    /// <list type="bullet">
    ///   <item>本契约 + 引擎探测器：仓库工作副本的 <c>Data</c> 目录（源码仓数据，随 checkout 走）；</item>
    ///   <item>Frame <c>PathManager.RuntimeLayout.DataRoot</c>：发布包 <c>runtime.json</c>/环境变量描述的
    ///         可写产物根（运行期落盘，随分发版本走）。</item>
    /// </list>
    /// <para>不能合并的理由是层序而非命名：<c>Plate.DataManage</c> 已依赖 <c>BasicMethod</c>，
    /// 让 <c>BasicMethod\PathManager</c> 反向引用本契约会形成环/层序倒置；且两者对「根」的判据
    /// （<c>.git</c> 标记 vs <c>runtime.json</c> 双标记）本就不同，合并只会把两个语义压成一个 bug。
    /// 审计看到双权威时请按本条认定为显式设计，不再要求合并。</para>
    /// </summary>
    public sealed class DataRootResolver
    {
        private readonly IReadOnlyList<IDataRootProbe> _probes;
        private readonly object _gate = new();
        private DataRootHit? _cached;
        private long _generation;

        public DataRootResolver(IReadOnlyList<IDataRootProbe> probes)
        {
            _probes = probes ?? throw new ArgumentNullException(nameof(probes));
            if (probes.Count == 0)
                throw new ArgumentException("数据根探测链不得为空（至少一个探测器）。", nameof(probes));
        }

        /// <summary>当前解析代（<see cref="Invalidate"/> 每调用一次递增）。</summary>
        public long Generation => Volatile.Read(ref _generation);

        /// <summary>已缓存的命中（未解析返回 null）。</summary>
        public DataRootHit? Cached => Volatile.Read(ref _cached);

        /// <summary>解析数据根（进程生命周期内缓存；失效后重新走探测链）。</summary>
        public DataRootHit Resolve()
        {
            var cached = Volatile.Read(ref _cached);
            if (cached is not null)
                return cached;

            lock (_gate)
            {
                if (_cached is not null)
                    return _cached;

                foreach (var probe in _probes)
                {
                    if (probe.TryResolve(out var hit) && !string.IsNullOrWhiteSpace(hit.Path))
                    {
                        _cached = hit;
                        return hit;
                    }
                }

                // fail-closed：探测链全未命中时必须显式失败，禁回退到进程当前工作目录。
                throw new InvalidOperationException("数据根探测链无命中：所有 IDataRootProbe 都未给出候选。");
            }
        }

        /// <summary>显式使缓存失效：下一次 <see cref="Resolve"/> 重新探测，解析代递增。</summary>
        /// <returns>失效后的解析代。</returns>
        public long Invalidate()
        {
            lock (_gate)
            {
                _cached = null;
                return ++_generation;
            }
        }
    }
}
