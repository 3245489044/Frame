# Scene（程序化场景与渲染框架组）

包原先平铺在 `TsWorkspace` 下，彼此靠 `../` 相对路径互指；现在收进 `TsWorkspace\Scene` 作为一个组。收进来之后，跨包引用（`../SceneFramework`、`../SceneFrameworkThree`）一条都没改——它们在组内仍是兄弟目录，路径语义不变。

组内分三类：**纯核心**（SceneFramework、SceneLayout，零 THREE）→ **THREE 管线**（SceneFrameworkThree、SceneBake，产 GLB）→ **消费型框架**（RenderPost、ThreeRig，只吃 `three`，供任意 Three.js 产品直接接入）。

```
Scene\
├── tsconfig.base.json        组级基线，只转发 ../tsconfig.base.json（所有包都写 "../tsconfig.base.json"，聚合后要落在这里）
├── SceneFramework\           纯核心：SceneDecl / loc 反解 / ScenePlan / 校验，零 THREE、零 DOM
│                             （另含 procedural 噪声/表面烘焙预设、RNG、AABB 物理）
├── SceneLayout\              纯核心：程序化布局（种子化房间图、门/墙、模板、锚点、连通性校验）
│                             依赖 scene-framework，输出 LayoutPlan + layoutToSceneDecl() 桥
├── SceneFrameworkThree\      THREE 适配层：PropRegistry / PartBuilder / 批处理 / 材质库 / SceneInstance
│                             实例压实（compactAssetInstances）、场景依赖走查（declareSceneDeps）
│                             贴片分批（decals：站点→批次键 / 实例矩阵，不碰画布与材质）
├── SceneBake\                配方烘焙：plan → 单文件 GLB → 低分辨率预览 → 门禁 → 批量
├── RenderPost\               后处理管线：HDR 目标池 / SSAO / 体积光 / Bloom / 曝光 / 调色 / 终合成
│                             平面反射走注入式 uniform 入口（PlanarReflectionSink），不持有产品材质
│                             ShaderPatch：按 three chunk 锚点注入世界坐标 varying 与自定义 GLSL（injectWorldSpace）
│                             目标数组按绘制顺序编号：down 大→小、up 小→大，链尾即最终 bloom
└── ThreeRig\                 程序化几何与骨架：圆角盒/管/连杆 + 刚性蒙皮 + 顶点 AO
                              程序化动画：spring/ik（math 层零 THREE）、四足步态与运行时
```

`RenderPost` 与 `ThreeRig` 的产品耦合点只有两处，都是注入式：平面反射的 uniform 入口、以及骨架构建用的材质槽。除此之外不认识任何产品名词。

与场景组并列的零依赖运行时包（位于 `TsWorkspace` 根下，不在 `Scene\` 里）：`RuntimeKit`（运行时内核：事件/时钟/文本表）、`PopulationKit`（种群调度：捕食关系 / 配额规划 / 补充导演）、`OptLoop`（参数迭代优化：旋钮 schema / 试验谱系 / 批量编排，评测器由调用方注入）。三者都不碰 THREE 与 DOM，构建由同一脚本接线并 `tsc -b`。

## 构建与调用

装配入口只有一个（依赖接线 + `tsc -b` + 产物校验）：

```
Frame\PowerShellScript\Scene\Build-SceneToolchain.ps1 [-Force] [-Clean] [-Quiet]
```

业务调用走唯一入口：`Invoke-Frame.ps1 -Action scene-*`。**不要直接 `node SceneBake\build\cli.js`** —— 动作面负责参数映射、退出码归一到 0/1/2、以及 CallGovernor 的票据检查。

脚本同时增量构建 `SceneLayout`、`PopulationKit`、`OptLoop`（`tsc -b`）并校验各自的 `build\index.js`：它们和 SceneBake 没有依赖关系，但同属场景工具链的可复用内核，缺产物同样算装配失败。

## 依赖怎么来（没装东西，是复用）

仓库根 `npm install` 走不通（各包用 `workspace:*` / `catalog:`，而根上又没有 `pnpm-workspace.yaml`，会直接 `EUNSUPPORTEDPROTOCOL`）。所以各包的依赖靠 Junction 复用在 `SceneFrameworkThree\node_modules` 与 pnpm 存储（`Frame\TypeScriptPrj\node_modules\.pnpm`）之间，由 `Build-SceneToolchain.ps1` 幂等建立。`RenderPost` / `ThreeRig` 只复用 donor 的 `three` / `@types` / `typescript` / `.bin`，不需要 `scene-framework` 链接。

**移动包目录会打断这些 Junction**（它们存的是绝对路径）。装配脚本因此带自愈：donor 侧的 `three` / `typescript` / `vitest` / `scene-framework` 断了就按 pnpm 存储路径重建，不是假设它们一直在。踩过一次，别再来第二次。

## 测试在哪

场景管线各包的测试都不在自己目录里，在 `Environment\CentralTest\Frame\TypeScriptTest\{SceneFramework.Tests, SceneFrameworkThree.Tests, SceneBake.Tests, SceneLayout.Tests}`。包里的 `npm test` 只是转发到那份中央 config。

`SceneLayout.Tests` 是新增的：6 个文件 35 例，跑 80 个种子的可玩性（无重叠 / 全连通 / 门宽 / 门洞不被墙封）、双摘要隔离、配置拒绝、计划篡改复检、模板落位与 `SceneDecl` 桥。

`RenderPost` / `ThreeRig` 目前没有独立测试目录：它们的回归由首个消费者 `Product\SaltlineExtract` 的 `test/render-*.test.ts`、`test/model-rig-animation.test.ts` 经源码 alias 覆盖（含 `dispose` 计数、渲染目标尺寸、烘焙校验和等绝对值断言）。**把测试迁到中央目录是待办**，别以为这两个包"没有测试就没人测"。

## 明确不做的事

- 不把 `SceneBake` 登记进 `TypeScriptPrj\package.json` 的 `workspaces`：登记后 pnpm 会接管 `node_modules`，与本脚本的 Junction 布局冲突。当前状态是「不登记、不安装、靠 Junction」。
- 不在组内放第二份 `tsconfig.base.json` 的真实口径：只转发，避免同一套编译选项出现在两个地方。
