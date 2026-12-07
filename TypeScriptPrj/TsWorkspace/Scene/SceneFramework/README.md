# scene-framework

通用声明式场景核心。与引擎无关：不 import `three`、DOM、Canvas 或 WebGL，所有产物都是纯数据与纯函数，便于在 Node 里单测。

## 组成

| 模块 | 入口 | 作用 |
|---|---|---|
| 场景声明 | `src/decl.ts`、`src/validation.ts` | `SceneDecl`、`loc` 受控词表、声明校验 |
| 反解与计划 | `src/loc/`、`src/planner.ts`、`src/plan.ts` | `loc → placement`、节点与放置 join 成 `ScenePlan` |
| 程序化几何 | `src/geometry/`、`src/procedural/` | 车削 / 挤出 / 置换 / 采样等形状生成 |
| 物理与光线 | `src/physics/`、`src/render/` | 碰撞形状、遮挡与烘焙辅助 |
| **交互内核** | `src/interaction/`（导出名 `InteractionKit`） | 注册表、目标仲裁、press/hold 读条状态机 |

公共入口是 `src/index.ts`，编译产物是 `build/index.js` + `build/index.d.ts`（`exports` 只暴露 `.`）。

## 交互内核

内核只回答三个问题：**够不够近、看没看准、按住多久**。它不认识“箱子、门、撤离点”，业务语义全在 `spec.kind` 上，由产品侧的 handler 解释。

```ts
import {
  InteractionController,
  InteractionRegistry,
  resolveFocus,
  type InteractionSpec,
} from "scene-framework";

const registry = new InteractionRegistry<MyPayload>();
registry.put({ spec, payload });          // 场景同步时登记；同一 entry 对象重复 put 是空操作
registry.remove(spec.id);                  // 目标被破坏 / 收空 / 开了之后摘掉

// 每帧
const focus = resolveFocus(registry.list(), view); // view: 位置、水平朝向、canSee()
const events = controller.update({ dt, held, focus });
if (events.pressed) onPress(events.pressed);       // press：可重复触发，handler 必须幂等
if (events.completed) onComplete(events.completed); // hold：读完只触发一次，需松开再按
```

要点：

- `anchor` 是站位点（进 `radius` 算到跟前），`focus` 是观察中心（朝向与视线打到这里），两者可以不同；
- `ready` 永远压过 `blocked`，避免“站在撤离圈里却因为旁边有个背对的箱子而撤不了”；同权时按距离；
- `hold` 换目标即清零；`cancelPolicy: "decay"` 用于需要“松手缓慢回退”的动作；
- 门、帘子这类自己就是遮挡物的目标要设 `requiresLineOfSight: false`，否则射线先撞到自己，永远 `blocked-los`；
- `id` 约定 `kind:业务 id`，日志与测试都靠它定位；`enabled: false` 表示不参与仲裁。

产品适配层负责把世界折成 `InteractionSpec`、把玩家/相机折成 `InteractionView`、并按 `kind` 注册 handler。参考实现见 `Product/SaltlineExtract/src/gameplay/interaction/`。

## 接入方式

- **源码别名（联合开发推荐）**：消费方 `tsconfig` 的 `paths` 与打包工具的 alias 指向 `SceneFramework/src/index.ts`，改内核不用先构建。
- **包依赖**：先在本包 `npm run build` 生成 `build/`，再按 `scene-framework` 安装/链接。

## 测试

```powershell
npm test        # = 中央套件 Environment/CentralTest/Frame/TypeScriptTest/SceneFramework.Tests
npm run build   # tsc -p tsconfig.json，Node16 模块解析，相对 import 必须带 .js
```

新增能力时先给 `InteractionSpec` 加**可选字段**并在 resolver/controller 里给默认值，再迁移调用方，避免一次性改动所有产品。
