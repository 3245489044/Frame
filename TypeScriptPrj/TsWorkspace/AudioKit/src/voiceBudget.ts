/**
 * 声部预算与虚拟语音（voice limiting）：AudioKit 的纯逻辑核心，不依赖任何 WebAudio 类型。
 *
 * 解决的问题：密集交火 / 大批量刷怪 / 运行时新增音源时，同时在播的声部数把混音器吃满，
 * 结果全是爆音或全部被丢弃。这里用一张优先级表管理同时发声的"槽位"：
 * - 全局上限 `maxVoices` + 分组上限 `groupLimits` 双重闸门，任何一类来源都不能吃满全部槽位；
 * - 槽位满时按优先级**抢占**：请求者优先级严格高于某个在播低优先级声部才可顶替它（同级不互抢）；
 * - 没抢到 / 被抢掉的语音转为**虚拟语音**：不发声，但播放位置照常随时间推进；
 * - 实体声部释放（自然播完或被抢）时腾出的槽位按优先级从高到低把虚拟语音**续播**（从已播位置起播）。
 *
 * 模块是确定性的：时间全部由调用方注入（`now`，通常为 `ctx.currentTime`，秒），便于 Node 单测。
 */

export const VOICE_BUDGET_DEFAULTS = {
  /** 0 = 不限（保持旧行为）。 */
  maxVoices: 0,
  defaultPriority: 50,
  virtualVoices: true,
} as const;

export interface VoiceBudgetOptions {
  /** 同时在播的实体语音上限；0 / 缺省 = 不限。 */
  maxVoices?: number;
  /** 分组上限：group → 并发上限（如 weapon: 8, step: 6）；未列出的分组只受全局上限约束。 */
  groupLimits?: Readonly<Record<string, number>>;
  /** 未声明优先级的语音使用的默认值（0..100，越大越重要）。 */
  defaultPriority?: number;
  /** 是否把被拒 / 被抢占的语音记为虚拟语音（记录播放位置，腾槽后按优先级续播）。缺省 true。 */
  virtualVoices?: boolean;
}

export interface VoiceRequest {
  readonly voiceId: string;
  /** 分组名；缺省 `default`。 */
  readonly group?: string;
  /** 优先级（越大越重要）；缺省取预算的 `defaultPriority`。 */
  readonly priority?: number;
  /** 语音总时长（秒）。 */
  readonly duration: number;
  /** 当前时钟（秒）；同一次调用内还用于清理已播完的虚拟语音。 */
  readonly now: number;
}

/** 声部位置公共字段：`positionAt(now) = min(duration, offset + max(0, now - startedAt))`。 */
export interface VoicePosition {
  readonly token: number;
  readonly voiceId: string;
  readonly group: string;
  readonly priority: number;
  readonly duration: number;
  readonly startedAt: number;
  /** 起播偏移（秒）：续播 / 抢占转虚拟时保留已播位置。 */
  readonly offset: number;
}

/** 实体声部（占用槽位、正在发声）。 */
export interface VoiceSlot extends VoicePosition {}

/** 虚拟语音（不占槽位、不发声，但仍记录播放位置）。 */
export interface VirtualVoice extends VoicePosition {
  /** true = 原本在播、被更高优先级请求抢占；false = 请求时就因预算不足没排上。 */
  readonly preempted: boolean;
}

/** 一次请求的抢占结果：`token` 是被停掉的实体声部；`virtual` 是它转为虚拟语音后的记录（未开虚拟语音时为 null）。 */
export interface PreemptedVoice {
  readonly token: number;
  readonly voiceId: string;
  readonly group: string;
  readonly virtual: VirtualVoice | null;
}

export type VoiceDenyReason = 'budget' | 'group' | 'virtual-disabled';

export type VoiceDecision =
  | { readonly granted: true; readonly slot: VoiceSlot; readonly preempted: readonly PreemptedVoice[] }
  | { readonly granted: false; readonly reason: VoiceDenyReason; readonly virtual: VirtualVoice | null };

/** 虚拟语音续播：`slot` 是重新占用的实体槽位（`slot.offset` = 续播起点），`voice` 是被续播的虚拟语音。 */
export interface PromotedVoice {
  readonly slot: VoiceSlot;
  readonly voice: VirtualVoice;
}

export interface VoiceBudgetStats {
  /** 当前在播的实体声部数。 */
  readonly active: number;
  /** 当前虚拟语音数（已播完的会被清理，不计入）。 */
  readonly virtual: number;
  /** 实体上限；0 表示不限。 */
  readonly maxVoices: number;
  readonly peakActive: number;
  readonly preempted: number;
  readonly denied: number;
  readonly promoted: number;
  readonly completed: number;
}

/** 语音在 `now` 时刻的播放位置（秒）。 */
export function voicePositionAt(voice: VoicePosition, now: number): number {
  const elapsed = Math.max(0, now - voice.startedAt);
  return Math.min(voice.duration, voice.offset + elapsed);
}

function normalizeLimit(value: number, label: string): number {
  if (!Number.isFinite(value) || value <= 0) return Number.POSITIVE_INFINITY;
  if (!Number.isInteger(value)) throw new Error(`${label} 必须是整数`);
  return value;
}

export class VoiceBudget {
  private readonly maxVoices: number;
  private readonly groupLimits: ReadonlyMap<string, number>;
  private readonly defaultPriority: number;
  private readonly virtualEnabled: boolean;
  private readonly active = new Map<number, VoiceSlot>();
  private readonly virtuals: VirtualVoice[] = [];
  private nextToken = 1;
  private counters = { peakActive: 0, preempted: 0, denied: 0, promoted: 0, completed: 0 };

  constructor(options: VoiceBudgetOptions = {}) {
    const maxVoices = options.maxVoices ?? VOICE_BUDGET_DEFAULTS.maxVoices;
    if (!Number.isFinite(maxVoices) || maxVoices < 0) throw new Error('voiceBudget.maxVoices 不能为负');
    this.maxVoices = normalizeLimit(maxVoices, 'voiceBudget.maxVoices');
    const groups = new Map<string, number>();
    for (const [group, limit] of Object.entries(options.groupLimits ?? {})) {
      if (!Number.isFinite(limit) || limit < 1) throw new Error(`voiceBudget.groupLimits[${group}] 必须是不小于 1 的整数`);
      groups.set(group, normalizeLimit(limit, `voiceBudget.groupLimits[${group}]`));
    }
    this.groupLimits = groups;
    const defaultPriority = options.defaultPriority ?? VOICE_BUDGET_DEFAULTS.defaultPriority;
    if (!Number.isFinite(defaultPriority)) throw new Error('voiceBudget.defaultPriority 必须是有限数');
    this.defaultPriority = defaultPriority;
    this.virtualEnabled = options.virtualVoices ?? VOICE_BUDGET_DEFAULTS.virtualVoices;
  }

  /**
   * 申请一个实体声部。
   * 有空位直接放行；没空位则尝试抢占优先级严格更低的在播声部（同级不互抢）；
   * 仍抢不到就记为虚拟语音（若开启）并返回未放行原因。
   */
  request(req: VoiceRequest): VoiceDecision {
    const now = req.now;
    this.prune(now);
    const group = req.group ?? 'default';
    const priority = req.priority ?? this.defaultPriority;
    const duration = Math.max(0, req.duration);
    const groupOver = this.countGroup(group) >= this.limitOf(group);
    const globalOver = this.active.size >= this.maxVoices;

    if (!groupOver && !globalOver) {
      return { granted: true, slot: this.admit(req.voiceId, group, priority, duration, now, 0), preempted: [] };
    }

    // 分组超限时只能在同组里找让位者；仅全局超限时任意分组的低优先级声部都可让位。
    const victim = this.pickVictim(priority, groupOver ? group : null);
    if (!victim) {
      this.counters.denied += 1;
      const reason: VoiceDenyReason = groupOver ? 'group' : 'budget';
      const virtual = this.virtualEnabled
        ? this.rememberVirtual(req.voiceId, group, priority, duration, now, 0, false)
        : null;
      return { granted: false, reason: this.virtualEnabled ? reason : 'virtual-disabled', virtual };
    }

    this.active.delete(victim.token);
    const position = voicePositionAt(victim, now);
    const virtual = this.virtualEnabled
      ? this.rememberVirtual(victim.voiceId, victim.group, victim.priority, victim.duration, now, position, true)
      : null;
    this.counters.preempted += 1;
    const slot = this.admit(req.voiceId, group, priority, duration, now, 0);
    return {
      granted: true,
      slot,
      preempted: [{ token: victim.token, voiceId: victim.voiceId, group: victim.group, virtual }],
    };
  }

  /**
   * 释放一个实体声部（自然播完 / 被停）；返回因此得以续播的虚拟语音（按优先级从高到低，已登记为新槽位）。
   * 未知 token 静默忽略。
   */
  release(token: number, now: number): readonly PromotedVoice[] {
    if (!this.active.has(token)) return [];
    this.active.delete(token);
    return this.promote(now);
  }

  /** 清理已播完的虚拟语音（计入 completed），返回清理条数。 */
  prune(now: number): number {
    let removed = 0;
    for (let i = this.virtuals.length - 1; i >= 0; i -= 1) {
      const voice = this.virtuals[i];
      if (voicePositionAt(voice, now) >= voice.duration) {
        this.virtuals.splice(i, 1);
        this.counters.completed += 1;
        removed += 1;
      }
    }
    return removed;
  }

  stats(now?: number): VoiceBudgetStats {
    if (now !== undefined) this.prune(now);
    return {
      active: this.active.size,
      virtual: this.virtuals.length,
      maxVoices: Number.isFinite(this.maxVoices) ? this.maxVoices : 0,
      peakActive: this.counters.peakActive,
      preempted: this.counters.preempted,
      denied: this.counters.denied,
      promoted: this.counters.promoted,
      completed: this.counters.completed,
    };
  }

  activeVoices(): readonly VoiceSlot[] {
    return [...this.active.values()];
  }

  virtualVoices(): readonly VirtualVoice[] {
    return this.virtuals.slice();
  }

  clear(): void {
    this.active.clear();
    this.virtuals.length = 0;
    this.nextToken = 1;
    this.counters = { peakActive: 0, preempted: 0, denied: 0, promoted: 0, completed: 0 };
  }

  // ---- 内部 ----------------------------------------------------------------

  private admit(voiceId: string, group: string, priority: number, duration: number, now: number, offset: number): VoiceSlot {
    const slot: VoiceSlot = { token: this.nextToken++, voiceId, group, priority, duration, startedAt: now, offset };
    this.active.set(slot.token, slot);
    this.counters.peakActive = Math.max(this.counters.peakActive, this.active.size);
    return slot;
  }

  private rememberVirtual(
    voiceId: string,
    group: string,
    priority: number,
    duration: number,
    now: number,
    offset: number,
    preempted: boolean,
  ): VirtualVoice {
    const voice: VirtualVoice = { token: this.nextToken++, voiceId, group, priority, duration, startedAt: now, offset, preempted };
    this.virtuals.push(voice);
    return voice;
  }

  private promote(now: number): readonly PromotedVoice[] {
    this.prune(now);
    if (this.virtuals.length === 0 || this.active.size >= this.maxVoices) {
      // 全局已满时仍可能有个别分组有空位？不会：全局满 = 没有任何空槽位可给虚拟语音。
      return [];
    }
    const order = this.virtuals.slice().sort((a, b) => b.priority - a.priority || a.startedAt - b.startedAt || a.token - b.token);
    const promoted: PromotedVoice[] = [];
    for (const voice of order) {
      if (this.active.size >= this.maxVoices) break;
      if (this.countGroup(voice.group) >= this.limitOf(voice.group)) continue;
      const index = this.virtuals.indexOf(voice);
      if (index < 0) continue;
      this.virtuals.splice(index, 1);
      const offset = voicePositionAt(voice, now);
      const slot = this.admit(voice.voiceId, voice.group, voice.priority, voice.duration, now, offset);
      this.counters.promoted += 1;
      promoted.push({ slot, voice });
    }
    return promoted;
  }

  private pickVictim(priority: number, group: string | null): VoiceSlot | null {
    let victim: VoiceSlot | null = null;
    for (const slot of this.active.values()) {
      if (group !== null && slot.group !== group) continue;
      if (slot.priority >= priority) continue; // 同级或更高不抢
      if (
        !victim ||
        slot.priority < victim.priority ||
        (slot.priority === victim.priority && slot.startedAt < victim.startedAt)
      ) {
        victim = slot;
      }
    }
    return victim;
  }

  private countGroup(group: string): number {
    let count = 0;
    for (const slot of this.active.values()) if (slot.group === group) count += 1;
    return count;
  }

  private limitOf(group: string): number {
    return this.groupLimits.get(group) ?? Number.POSITIVE_INFINITY;
  }
}

export function createVoiceBudget(options?: VoiceBudgetOptions): VoiceBudget {
  return new VoiceBudget(options);
}