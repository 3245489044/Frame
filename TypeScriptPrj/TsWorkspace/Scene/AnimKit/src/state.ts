/**
 * Clip 状态机：状态 = 一段有时长、有关键帧、有事件的动画片段。
 *
 * 现状的状态是散落的手写计时器：
 * - 武器 `state: 'idle' | 'reloading' | 'switching'` + `stateTimer`（weapon.ts）；
 * - 敌人 `cooldown / burstLeft / burstTimer / telegraph`（enemies.ts）；
 * - 换弹/切枪只给了 `visualKick = 0.2` 之类常量，没有关键帧，也没有结束事件。
 *
 * 结果同样是"能用的动画"，但每加一个动作就要再写一组计时器与常量，
 * 且无法表达"抬枪 → 停顿 → 回位"这种三段式，也无法把动作结束通知给音效。
 *
 * ClipMachine 把这些统一成数据：关键帧 + 提示点（cue），带交叉淡入与事件。
 */

import { clamp, lerp } from "scene-framework";
import { curves, type Curve } from "./motion.js";
import { POSE_FIELDS, createPose, writePose, type Pose } from "./pose.js";

export interface ClipKeyframe {
  /** 片段时间（秒）。 */
  at: number;
  /** 该时刻的位姿；未写的字段沿用上一个关键帧。 */
  pose: Partial<Pose>;
}

export interface ClipCue {
  /** 片段时间（秒）。 */
  at: number;
  type: string;
  payload?: unknown;
}

export interface Clip {
  readonly name: string;
  readonly duration: number;
  readonly loop?: boolean;
  /** 段内缓动，默认 easeInOut。 */
  readonly ease?: Curve;
  readonly keys: readonly ClipKeyframe[];
  readonly cues?: readonly ClipCue[];
}

interface CompiledEntry {
  clip: Clip;
  keys: { at: number; pose: Pose }[];
  cues: readonly ClipCue[];
}

export interface ClipCueEvent {
  type: string;
  /** 片段内触发时间（秒）。 */
  at: number;
  source: string;
  payload?: unknown;
}

export interface ClipFrame {
  /** 已按权重混合的位姿差量，直接 `PoseComposer.add(frame.pose)`。 */
  pose: Pose;
  /** 本帧触发的事件（含 play 时排队的 at=0 提示点）。 */
  events: ClipCueEvent[];
  /** 非循环片段到达末尾的那一帧为 true，只报一次。 */
  finished: boolean;
  /** 当前生效片段名；淡出结束或从未播放时为 null。 */
  active: string | null;
}

interface Playback {
  clip: Clip;
  keys: { at: number; pose: Pose }[];
  cues: readonly ClipCue[];
  time: number;
  weightFrom: number;
  weightTo: number;
  fadeDuration: number;
  fadeElapsed: number;
  cueIndex: number;
  finished: boolean;
}

export interface PlayOptions {
  /** 交叉淡入时长（秒），0 = 立即切换。 */
  fade?: number;
  /** 同名片段是否重播。 */
  restart?: boolean;
}

/** 关键帧编译：把"局部写法"补成完整位姿，采样时不再判断字段缺失。 */
function compileClip(clip: Clip): Pick<CompiledEntry, 'keys' | 'cues'> {
  const sorted = [...clip.keys].sort((a, b) => a.at - b.at);
  let carry = createPose();
  const keys = sorted.map((key) => {
    carry = { ...carry };
    writePose(carry, key.pose);
    return { at: key.at, pose: { ...carry } };
  });
  const cues = [...(clip.cues ?? [])].sort((a, b) => a.at - b.at);
  return { keys, cues };
}

export class ClipMachine {
  private readonly clips = new Map<string, CompiledEntry>();
  private current: Playback | null = null;
  private previous: Playback | null = null;
  private readonly poseOut: Pose = createPose();
  private readonly poseA: Pose = createPose();
  private readonly poseB: Pose = createPose();
  private queued: ClipCueEvent[] = [];

  constructor(clips: readonly Clip[]) {
    for (const clip of clips) this.clips.set(clip.name, { clip, ...compileClip(clip) });
  }

  get activeName(): string | null {
    return this.current?.clip.name ?? null;
  }

  get weight(): number {
    return this.current ? this.playbackWeight(this.current) : 0;
  }

  has(name: string): boolean {
    return this.clips.has(name);
  }

  play(name: string, options: PlayOptions = {}): void {
    const entry = this.clips.get(name);
    if (!entry) return;
    if (this.current && this.current.clip.name === name && !options.restart) return;

    const fade = Math.max(0, options.fade ?? 0);
    if (this.current && this.current.weightTo > 0) {
      const carried = this.current;
      carried.weightFrom = this.playbackWeight(carried);
      carried.weightTo = 0;
      carried.fadeDuration = fade;
      carried.fadeElapsed = 0;
      this.previous = carried;
    }

    const playback: Playback = {
      clip: entry.clip,
      keys: entry.keys,
      cues: entry.cues,
      time: 0,
      weightFrom: 0,
      weightTo: 1,
      fadeDuration: fade,
      fadeElapsed: 0,
      cueIndex: 0,
      finished: false,
    };
    this.current = playback;
    this.queueCuesAtStart(playback);
  }

  /** 淡出当前片段；淡出结束后 active 变为 null。 */
  stop(fade = 0.15): void {
    if (!this.current) return;
    this.current.weightFrom = this.playbackWeight(this.current);
    this.current.weightTo = 0;
    this.current.fadeDuration = Math.max(0, fade);
    this.current.fadeElapsed = 0;
    this.previous = null;
  }

  update(dt: number): ClipFrame {
    const events: ClipCueEvent[] = [];
    if (this.queued.length > 0) {
      events.push(...this.queued);
      this.queued = [];
    }
    for (const field of POSE_FIELDS) this.poseOut[field] = 0;
    let finished = false;

    if (dt <= 0 || !this.current) {
      return { pose: this.poseOut, events, finished, active: this.activeName };
    }

    const current = this.current;
    finished = this.advance(current, dt, events, true);
    current.fadeElapsed = Math.min(current.fadeDuration, current.fadeElapsed + dt);
    const weight = this.playbackWeight(current);
    this.samplePose(current, this.poseA);

    if (this.previous) {
      const previous = this.previous;
      // 淡出中的旧片段只贡献姿态，不再触发 cue，避免同一事件被重复派发。
      this.advance(previous, dt, events, false);
      previous.fadeElapsed = Math.min(previous.fadeDuration, previous.fadeElapsed + dt);
      this.samplePose(previous, this.poseB);
      this.blend(this.poseOut, this.poseA, weight, this.poseB);
      if (weight >= 1) this.previous = null;
    } else {
      this.blend(this.poseOut, this.poseA, weight, null);
    }

    if (weight <= 0) this.current = null;
    return { pose: this.poseOut, events, finished, active: this.activeName };
  }

  reset(): void {
    this.current = null;
    this.previous = null;
    this.queued = [];
  }

  private queueCuesAtStart(playback: Playback): void {
    while (playback.cueIndex < playback.cues.length) {
      const cue = playback.cues[playback.cueIndex];
      if (cue.at > 0) break;
      this.queued.push({ type: cue.type, at: cue.at, source: playback.clip.name, payload: cue.payload });
      playback.cueIndex++;
    }
  }

  private playbackWeight(playback: Playback): number {
    if (playback.fadeDuration <= 0) return playback.weightTo;
    const t = clamp(playback.fadeElapsed / playback.fadeDuration, 0, 1);
    return lerp(playback.weightFrom, playback.weightTo, curves.easeInOut(t));
  }

  /** 推进片段时间并按需触发 cue；返回本帧是否刚好结束（仅非循环片段）。 */
  private advance(playback: Playback, dt: number, events: ClipCueEvent[], emit: boolean): boolean {
    const duration = Math.max(1e-4, playback.clip.duration);
    if (playback.clip.loop) {
      let cursor = playback.time;
      let remaining = dt;
      let guard = 0;
      while (remaining > 1e-9 && guard < 8) {
        guard++;
        const room = duration - cursor;
        const chunk = Math.min(remaining, room);
        if (emit) this.fireCues(playback, cursor, cursor + chunk, events);
        remaining -= chunk;
        cursor += chunk;
        if (cursor >= duration - 1e-9) {
          cursor = 0;
          playback.cueIndex = 0;
        }
      }
      playback.time = cursor;
      return false;
    }

    const from = playback.time;
    const to = Math.min(duration, from + dt);
    if (emit) this.fireCues(playback, from, to, events);
    playback.time = to;
    if (to >= duration - 1e-9 && !playback.finished) {
      playback.finished = true;
      return true;
    }
    return false;
  }

  private fireCues(playback: Playback, from: number, to: number, events: ClipCueEvent[]): void {
    const cues = playback.cues;
    while (playback.cueIndex < cues.length && cues[playback.cueIndex].at <= to + 1e-9) {
      const cue = cues[playback.cueIndex];
      playback.cueIndex++;
      if (cue.at <= from + 1e-9) continue;
      events.push({ type: cue.type, at: cue.at, source: playback.clip.name, payload: cue.payload });
    }
  }

  private samplePose(playback: Playback, out: Pose): void {
    for (const field of POSE_FIELDS) out[field] = 0;
    const keys = playback.keys;
    if (keys.length === 0) return;
    const time = playback.time;
    if (time <= keys[0].at) {
      writePose(out, keys[0].pose);
      return;
    }
    const last = keys[keys.length - 1];
    if (time >= last.at) {
      writePose(out, last.pose);
      return;
    }
    let index = 0;
    while (index < keys.length - 2 && time >= keys[index + 1].at) index++;
    const a = keys[index];
    const b = keys[index + 1];
    const span = b.at - a.at;
    const local = span > 0 ? (time - a.at) / span : 1;
    const eased = (playback.clip.ease ?? curves.easeInOut)(local);
    for (const field of POSE_FIELDS) out[field] = lerp(a.pose[field], b.pose[field], eased);
  }

  /** out = current * weight (+ previous * (1 - weight))。 */
  private blend(out: Pose, current: Pose, weight: number, previous: Pose | null): void {
    const w = clamp(weight, 0, 1);
    for (const field of POSE_FIELDS) {
      out[field] = previous
        ? current[field] * w + previous[field] * (1 - w)
        : current[field] * w;
    }
  }
}
