/**
 * 固定步长模拟契约：系统签名 + 宿主接口 + 通道化随机源接口。
 *
 * 只定义形状，不引入引擎、DOM 或业务词；实现见 fixedStep.ts / events.ts / channelRng.ts。
 *
 * 三条约束（与调用方既有口径一致）：
 * - 系统只产出状态与事件，不直接碰渲染 / UI / 音频；
 * - 模拟只读固定步长 dt，不读外层帧率；
 * - 随机只从 RngService 取，禁止直接用 Math.random。
 */

import type { Rng } from "scene-framework";

/** 固定步长时钟：只随模拟步进前进，与浏览器帧率解耦。 */
export interface SimClock {
  /** 模拟时钟（秒）。 */
  readonly time: number;
  /** 已执行的固定步数。 */
  readonly tickIndex: number;
  /** 固定步长（秒）。 */
  readonly dt: number;
}

/**
 * 系统拿到的上下文 = 时钟 + 调用方注入的服务对象。
 *
 * `S` 由调用方定义（rng / events，或任意追加的服务），本包不认识具体字段，
 * 因此不需要为每个业务新增一份上下文类型。
 */
export type SimContext<S> = SimClock & S;

export interface SimSystem<S> {
  readonly id: string;
  /** 越小越先执行；同序按 id 字典序，保证跨运行稳定。 */
  readonly order: number;
  start?(ctx: SimContext<S>): void;
  update(ctx: SimContext<S>, dt: number): void;
  stop?(ctx: SimContext<S>): void;
}

export interface SimulationHost<S> {
  register(system: SimSystem<S>): void;
  unregister(id: string): void;
  /** 启动前必须先给服务；未启动时 tick 不推进。 */
  start(services: S): void;
  /** 外层可变帧率；内部按固定步长累加。 */
  tick(frameDt: number): void;
  stop(): void;
  readonly time: number;
  readonly tickIndex: number;
  readonly fixedDt: number;
}

/** 命名通道随机源：同名同根种子 -> 同序列；新增通道不影响其它通道。 */
export interface RngService {
  /** 取（必要时创建）一个命名通道。 */
  channel(name: string): Rng;
  /** 从命名通道派生独立子序列。 */
  fork(name: string, salt: string | number): Rng;
  /** 预置通道种子；已取出的通道实例会被作废。 */
  seed(name: string, seed: string | number): void;
}