# RuntimeKit

与业务无关的运行时设施，零三方依赖（不依赖 `three`，也不依赖任何框架包），浏览器与 Node 都能引用。

包从 `Product\SaltlineExtract` 的 `core/loop.ts`、`core/settings.ts` 提取而来：这两处的逻辑本身是通用的，只是原本写死在产品里、并且直接摸 `requestAnimationFrame` / 全局 `performance`，换个环境（Node、测试、离屏渲染）就没法用。

## 装了什么

| 文件 | 内容 | 关键点 |
| --- | --- | --- |
| `src/frameLoop.ts` | `FrameLoop` / `FrameScheduler` / `FrameLoopOptions` | 时钟与调度可注入（`scheduler` 端口），默认才走 `requestAnimationFrame`，且**只在 `start()` 时解析**——纯 Node 里 `import` 本包不会因为缺少 `requestAnimationFrame` 而崩 |
| `src/settingsStore.ts` | `createSettingsStore` / `KeyValueStorage` / `SettingsStore` | 类型化设置读写：默认值合并 + 可选 `sanitize` 收敛 + JSON 损坏降级 + 存储不可用时静默 |

## 用法

帧循环（浏览器默认行为与产品原实现一致）：

```ts
const loop = new FrameLoop((dt, elapsed) => update(dt, elapsed));
loop.start();
// 选项：{ maxDelta: 0.05, scheduler: 自定义时钟 }
```

可注入时钟（测试/离屏）：

```ts
const scheduler: FrameScheduler = {
  request: (cb) => { queue.push(cb); return queue.length; },
  cancel: () => {},
  now: () => fakeMs,
};
const loop = new FrameLoop(update, { scheduler });
```

设置：

```ts
const store = createSettingsStore<Settings>(DEFAULT_SETTINGS, {
  sanitize: (s) => ({ ...s, volume: Math.min(1, Math.max(0, s.volume)) }),
});
store.load('saltline:settings', localStorage);
store.save(settings, 'saltline:settings', localStorage);
```

## 接线

`node_modules` 里只需要编译期的 `typescript`（以及 `.bin`），由 `Frame\PowerShellScript\Scene\Build-SceneToolchain.ps1` 统一接线到 `SceneFrameworkThree\node_modules` 这份 donor 上——和 `RenderPost` / `ThreeRig` 同一套幂等 Junction 逻辑。构建：

```
node node_modules/typescript/bin/tsc -p tsconfig.json
node Scene\SceneFrameworkThree\node_modules\typescript\bin\tsc -b RuntimeKit   # 走 references 图
```

已登记在 `TsWorkspace\tsconfig.json` 的 `references` 里，因此参与 `tsc -b` 的整图构建；`Scene\README.md` 只描述 Scene 组，本包不在该组内。

## 测试

目前没有独立测试目录，回归由 `Product\SaltlineExtract` 的 `test/settings.test.ts`、`test/app-lifecycle.test.ts` 经源码 alias 覆盖。中央测试目录（`Environment\CentralTest\Frame\TypeScriptTest\RuntimeKit.Tests`）是待办。
