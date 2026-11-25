# Share.EditSurface（通用编辑面）

> 状态：**已实施**（E0 契约 / E1 内核 / E2 声明链 / E4 载体 / E5 运行时）。
> 完整方案见 `Docs\analysis\2026\11\11.25\2026-11-25-通用文本选择编辑面-框架层方案.md`。

## 职责

通用、零领域词的「单一编辑面」内核：把可编辑内容建模为 `EditBlock` + `EditFacet`，
支持文本、选择、只读三类 facet，并由一个事务写回。

```text
EditSurfaceDocument = TextFacet 的 canonical 文本
                    + SelectionFacet 的侧车选择集
                    + Digest（文本 + 选择）
```

## 分层

```text
Contracts\    EditSurfaceDocument / EditBlockSpec / EditFacetSpec / EditOp / EditFault
              ITextSelectionSource / TextSelectionSourceCatalog
Kernel\       Composer / Parser / Differ / Validator / Projector（纯函数）
Runtime\      EditSurfaceSession / EditSurfaceWriter / EditOpHandlerRegistry
Declarations\ 冻结声明产物解析（edit-surface-v1）
```

## 依赖铁律

1. 本目录内不得出现领域词（`prompt/task/history/round/node`）；实体只用不透明 `EditSubject(Kind, Identity)`。
2. `Compose` 定义点唯一；两次 Compose 必须逐字节相等。
3. `EditSurfaceWriter.ApplyAsync` 是唯一事务入口；UI 不得直呼底层写单点。
4. `SelectionFacet` 不写文本：选择只进 `Selections`，由 `ITextSelectionSource` 负责候选与写回。
5. 每个 `SourceId` 注册点唯一；未解析 ⇒ 显式 fault，不静默降级。

## 载体

通用 HTML 载体在 Frame：

```text
Frame\CsharpPrj\Plate\HtmlViewer\Abstractions\TextSelectionState.cs
Frame\CsharpPrj\Plate\HtmlViewer\Abstractions\TextSelectionStore.cs
Frame\CsharpPrj\Plate\HtmlViewer\Html\Render\Components\EditSurface\*
```

导航选择仍走既有 `UiSelectionStore`；内容选择走 `TextSelectionStore`，两者分账。

## 领域适配（不在本目录）

```text
Projects\Plug\Agent\src\Agent.Ui\Ui\Ports\EditSurface\
  WorkspaceEditSurfaceFactsSource.cs
  WorkspaceTextSelectionSources.cs
  WorkspaceEditOpHandlers.cs
  WorkspaceEditSurfaceComposition.cs

Projects\Plug\Agent\Config\ui\edit-surface.ushar
```

- 基础提示词 = `SelectionFacet`（provider = `prompt.snapshot`），不再作为可自由编辑文本。
- 节点文本 = `TextFacet`，写回仍走既有单点（`CommitNodeFieldAsync` / `CommitRoundFramesAsync` / 行命令）。
- 节点枚举 = `SelectionFacet`（provider = `domain.enum`）。

## 项目接线（实施时）

1. 新建 `Share.EditSurface.csproj`。
2. `modules.json` 登记 `Proj_Share_EditSurface`。
3. 重生成 `Frame\generated\ModulePaths.generated.props`。
4. `Frame\CsharpPrj\Share\Share.csproj` 增加 ProjectReference。
5. 声明生成：`Generate-UiDeclaration.ps1 -Target edit-surface -Apply`；发射器 `UsharpEditSurfaceEmitter`。
