using DataCenter.Protocol.Views;

namespace DataCenter.DataView;

/// <summary>可变会话状态；对外快照使用 <see cref="ViewSnapshot"/>，不暴露可变选择集合。</summary>
public sealed class DataViewState
{
    public ViewQuery Query { get; internal set; }
    public ViewSelection Selection { get; internal set; }

    internal DataViewState(ViewQuery query, ViewSelectionMode selectionMode)
    {
        Query = query;
        Selection = ViewSelection.Empty(selectionMode);
    }
}
