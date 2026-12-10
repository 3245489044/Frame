/**
 * 通道化随机源：把"根种子 + 通道名"变成稳定序列。
 *
 * 用途是替换业务侧的 Math.random：同一 seed、同一通道名、同一调用顺序 -> 同一结果。
 * 通道彼此独立，新增一个通道不会改变其它通道的序列。
 */

import { createRng, type Rng } from "scene-framework";

import type { RngService } from "./sim.js";

export class ChannelRngService implements RngService {
  private readonly channels = new Map<string, Rng>();
  private readonly presets = new Map<string, string>();

  constructor(private readonly rootSeed: string) {}

  seed(name: string, seed: string | number): void {
    this.presets.set(name, String(seed));
    this.channels.delete(name);
  }

  channel(name: string): Rng {
    let rng = this.channels.get(name);
    if (!rng) {
      rng = createRng(`${this.rootSeed}:${name}:${this.presets.get(name) ?? ""}`);
      this.channels.set(name, rng);
    }
    return rng;
  }

  fork(name: string, salt: string | number): Rng {
    return this.channel(name).fork(salt);
  }

  /** 丢弃所有已取出的通道实例（下一个人再取会从根种子重新开始）。 */
  reset(): void {
    this.channels.clear();
  }

  names(): readonly string[] {
    return [...this.channels.keys()];
  }
}