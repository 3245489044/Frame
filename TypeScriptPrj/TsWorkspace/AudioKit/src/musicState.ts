/**
 * 音乐状态机：四态之间的转移裁决。
 *
 * 纯逻辑、不碰音频节点：时钟由外部注入（`now` 秒），便于单测快速连切与
 * 滞后窗口。滞后只挂在 `stealth ⇄ combat` 一对上：进交火要持续交火一段
 * 时间，退回潜入要安静一段；其余状态直切。每次切换后有冷却窗口，冷却内
 * 拒绝反向抖动请求，避免边界反复切歌。
 */

import type { HysteresisOptions, MusicState } from "./types.js";

export type TransitionListener = (from: MusicState, to: MusicState) => void;

export interface MusicStateMachine {
  current(): MusicState;
  request(state: MusicState, now: number): void;
  update(now: number): void;
  onTransition(cb: TransitionListener): void;
}

const HYSTERESIS_PAIRS: ReadonlySet<string> = new Set(["stealth>combat", "combat>stealth"]);

export function createMusicStateMachine(options: HysteresisOptions): MusicStateMachine {
  let current: MusicState = "idle";
  let pending: MusicState | null = null;
  let pendingAt = 0;
  let cooldownUntil = -Infinity;
  const listeners = new Set<TransitionListener>();

  const transition = (to: MusicState, now: number): void => {
    if (current === to) return;
    const from = current;
    current = to;
    pending = null;
    cooldownUntil = now + options.cooldownSeconds;
    for (const listener of listeners) listener(from, to);
  };

  const request = (state: MusicState, now: number): void => {
    if (state === current) return;
    if (now < cooldownUntil) return;
    if (HYSTERESIS_PAIRS.has(`${current}>${state}`)) {
      pending = state;
      pendingAt = now;
      return;
    }
    transition(state, now);
  };

  const update = (now: number): void => {
    if (!pending) return;
    const hold = current === "stealth" ? options.enterHoldSeconds : options.exitHoldSeconds;
    if (now - pendingAt >= hold) transition(pending, now);
  };

  return {
    current: () => current,
    request,
    update,
    onTransition(cb) {
      listeners.add(cb);
    },
  };
}
