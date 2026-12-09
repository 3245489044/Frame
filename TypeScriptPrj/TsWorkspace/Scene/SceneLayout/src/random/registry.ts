/**
 * 随机路径登记表：所有合法随机路径都以这里的"根"开头。
 *
 * 为什么要有这张表：随机路径一旦随手写，三个月后就没人知道"哪些值与种子绑定"。
 * 未登记的路径不报错（历史代码还在用裸 `createRng`），但会被记录进
 * `unregisteredStreamPaths()`，测试与脚本可以断言它为空——这是刻意的摩擦。
 *
 * 根的含义（`根` 或 `根/子路径` 都合法）：
 * - `layout`   结构主序列：房间生长、组、门、墙、对外开口（历史等价，保位用）
 * - `loot`     搜刮点落位
 * - `spawn`    刷怪点落位
 * - `decor`    模板/散件/骨架填充
 * - `building` 围合组外壳与对外开口
 * - `content`  内容语义（program 绑定、配额、主题）——S2 起
 * - `terrain`  地形台地/坡道/缓坡细节
 * - `art`      贴图噪声、贴花等"呈现层可非确定"的量
 * - `fx`       运行期特效（爆破碎块、粒子），不影响结构与碰撞
 * - `rt`       玩法子树（掉落、命中、AI），禁止反写场景
 */

export const STREAM_ROOTS = [
  "layout",
  "loot",
  "spawn",
  "decor",
  "building",
  "content",
  "terrain",
  "art",
  "fx",
  "rt",
] as const;

export type StreamRoot = (typeof STREAM_ROOTS)[number];

/** 路径是否登记：等于根，或以 `根/` 开头。 */
export function isRegisteredStreamPath(path: string): boolean {
  if (!path) return false;
  return STREAM_ROOTS.some((root) => path === root || path.startsWith(`${root}/`));
}

/** 路径的根；未登记返回 undefined（便于把"随手写的名字"单独统计）。 */
export function streamRootOf(path: string): StreamRoot | undefined {
  return STREAM_ROOTS.find((root) => path === root || path.startsWith(`${root}/`));
}
