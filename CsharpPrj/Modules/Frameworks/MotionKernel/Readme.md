# Modules.Frameworks.MotionKernel

运动/装配动画内核：时钟、状态机、沿路径标量推进、每帧预算。

## 边界

- 只依赖 `Plate.Mathematics`（插值单源 = `MathematicalAlgorithms.Geometry.AssemblyMotion`）。
- 禁止引用 `System.Drawing` / `System.Windows.Forms` / `Card.*` / `Agent.*` / `GameEditor.*` / `ECS.*`。
- 只出标量与状态：不持有节点身份、不含几何、不含业务语义。

## 唯一性（SingleImplementation）

| 事实 | 唯一实现 | 禁止 |
|---|---|---|
| 插值标量（Progress / Approach / RevealScale / RevealAlpha / SeparationFactor） | `Plate\Mathematics\Geometry\AssemblyMotion.cs` | 本工程再写第二套 `Lerp/Clamp/缓动曲线` |
| 节点级动画状态（显形/分离/脉冲，按 id 粘住） | `MotionStateMachine` | 调用方再维护一份状态字典 |
| dt 钳制 / 单调时间 | `MotionClock` | 调用方各自 `Math.Max(0, now - last)` |
| 沿路径推进 `T += speed*dt/len` | `FlowAdvance` | 调用方各自推导 |
| 每帧动画预算 | `MotionBudget` | 调用方各自截断且不报被裁项 |

## 接线状态

| 消费方 | 委托目标 | 说明 |
|---|---|---|
| `Projects\Card\Card.Engine\Rendering\GraphMeshAnimator.cs` | `MotionStateMachine` | 保留类与公开签名，内部状态字典下沉；Reveal 0.35s / Separation 0.28s 由构造参数注入（观感零变化） |
| `Projects\Card\Card.Engine\Rendering\GraphMeshSceneRenderer.cs` | `MotionClock` / `FlowAdvance` / `MotionBudget` | 流动物料的每帧推进与裁剪 |

## 登记状态

已登记：`modules.json` → `Modules\Modules.csproj`（`$(Proj_Modules_Frameworks_MotionKernel)`）→ `ModulesDefinition.md`；
`Card.Engine` 经烘焙产物 `HintPath` 引用（`Private=false`，禁 `ProjectReference` 进 Frame）。
