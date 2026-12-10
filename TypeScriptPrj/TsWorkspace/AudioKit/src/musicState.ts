/**
 * 音乐状态机：状态之间的转移裁决。
 *
 * 纯逻辑、不碰音频节点：时钟由外部注入（`now` 秒），便于单测快速连切与
 * 滞后窗口。滞后对由 `options.pairs` 登记（缺省潜入 ⇄ 交火）：进交火要持续
 * 交火一段时间，退回潜入要安静一段时间；未列出的状态转移直切。每次切换后
 * 有冷却窗口，冷却内拒绝反向抖动请求，避免边界反复切歌。
 */

import type { HysteresisOptions, MusicState } from "./types.js";

export type TransitionListener = (from: MusicState, to: MusicState) => void;

export interface MusicStateMachine {
  current(): MusicState;
  request(state: MusicState, now: number): void;
  update(now: number): void;
  onTransition(cb: TransitionListener): void;
}

/** 缺省滞后对：潜入 ⇄ 交火。 */
const DEFAULT_PAIRS: ReadonlySet<string> = new Set(["stealth>combat", "combat>stealth"]);
/** 缺省“进入交火”一侧：从这一侧出发的转移吃 enterHold。 */
const DEFAULT_ENTER_STATES: ReadonlySet<MusicState> = new Set<"stealth">(["stealth"]);

/** 未在配置里登记时的出厂滞后窗口；集中在这里，kit 不再内联常量。 */
export const MUSIC_STATE_DEFAULTS: HysteresisOptions = {
  enterHoldSeconds: 1,
  exitHoldSeconds: 1.5,
  cooldownSeconds: 0.5,
};

export function createMusicStateMachine(options: HysteresisOptions): MusicStateMachine {
  const pairs = options.pairs ? new Set(options.pairs) : DEFAULT_PAIRS;
  const enterStates = options.enterStates ? new Set(options.enterStates) : DEFAULT_ENTER_STATES;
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
    if (pairs.has(`${current}>${state}`)) {
      pending = state;
      pendingAt = now;
      return;
    }
    transition(state, now);
  };

  const update = (now: number): void => {
    if (!pending) return;
    const hold = enterStates.has(current) ? options.enterHoldSeconds : options.exitHoldSeconds;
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
