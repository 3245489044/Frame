/**
 * 分层随机账本：记录"哪一层、哪个父体量、从哪张清单、抽到了什么"，并聚合四类失真门禁。
 *
 * 记账按 (层, 路径, 清单) 三个键归并，判定：
 * 1. `layer-unused`：声明了、本次生成一次没派生；
 * 2. `purpose-undeclared`：派生了一个该层没声明的目的；
 * 3. `pool-collapsed`：一张清单被抽多次却只出一个取值；
 * 4. `pool-monotone`：同一父体量下同一清单总是同一个取值。
 *
 * 账本只读旁听，不回写生成：`attach()` 挂旁路观测栈，`record()` 由抽取算子调用。
 * 层级词表与目的声明由适配层注册表注入；未提供注册表时，依赖注册表的判据自动跳过。
 */

import { observeStreams, withObservedStreams, type StreamEvent } from "./observe.js";

/** 抽取事件。 */
export interface DrawEvent {
  readonly layer: string;
  readonly path: string;
  readonly purpose: string;
  /** 清单 id（`bld` / `furn` / `room-program`…）。 */
  readonly pool: string;
  readonly value: string;
  readonly weight?: number;
}

export interface LayerUsage {
  readonly layer: string;
  readonly streams: number;
  readonly draws: number;
}

export interface PoolUsage {
  readonly pool: string;
  readonly draws: number;
  readonly values: readonly string[];
}

export interface LedgerReport {
  readonly streams: number;
  readonly draws: number;
  readonly layers: readonly LayerUsage[];
  readonly purposes: readonly { readonly purpose: string; readonly count: number }[];
  readonly pools: readonly PoolUsage[];
}

/** 注册表适配：目的声明与路径校验由层级词表提供。 */
export interface LedgerRegistry {
  isPurposeDeclared(layer: string, purpose: string): boolean;
  validatePath(segments: readonly { readonly layer: string; readonly value: string }[]): string[];
  /** 根层路径前缀（如 `raid=`）；给了才对无结构段的流做根前缀校验。 */
  rootPrefix?: string;
}

export interface LedgerGateOptions {
  /** 声明全集；给了才判 `layer-unused`。 */
  readonly declaredLayers?: readonly string[];
  /** 允许"声明未用"的层（显式列出而不是全局豁免）。 */
  readonly allowUnusedLayers?: readonly string[];
  /** 同一清单至少要出几个不同取值才算没塌缩。默认 2。 */
  readonly minDistinct?: number;
  /** 少于这个抽取次数就不判塌缩（样本太小的噪声）。默认 4。 */
  readonly minDrawsForCollapse?: number;
  /** 同一父路径下同池多次绘制只出一个值判 `pool-monotone` 的最少次数。默认 2。 */
  readonly minDrawsForMonotone?: number;
  /** 允许的路径前缀；给了才判 `unregistered-path`。 */
  readonly allowedPathPrefixes?: readonly string[];
  /** 必须被实际派生（流或抽取）的实体：id + 路径前缀；没出现判 `missing-entity`。 */
  readonly requiredEntities?: readonly { readonly id: string; readonly pathPrefix: string }[];
  /** 要求每条流事件都带 profile（缺省判 `profile-undeclared`）。 */
  readonly requireProfile?: boolean;
  /** 允许的 profile 白名单；出现白名单外的 profile 判 `profile-unexpected`。 */
  readonly allowedProfiles?: readonly string[];
}

export class RandomLedger {
  private readonly draws: DrawEvent[] = [];
  private readonly streams: StreamEvent[] = [];
  private readonly streamByLayer = new Map<string, number>();
  private readonly streamByPurpose = new Map<string, number>();
  /** 同一派生键只能对应一个身份（层 + 路径 + 目的）；不同身份共用同键即撞键。 */
  private readonly streamOwners = new Map<string, { readonly layer: string; readonly path: string; readonly purpose: string }>();
  private readonly collisions: string[] = [];
  private readonly registry?: LedgerRegistry;

  constructor(registry?: LedgerRegistry) {
    this.registry = registry;
  }

  /** 挂全局观测口，开始收派生流；返回摘除函数。 */
  attach(): () => void {
    return observeStreams((event) => this.recordStream(event));
  }

  /** 显式作用域采集：仅在 `fn` 执行期间收流，不污染全局观测栈。 */
  capture<T>(fn: () => T): T {
    return withObservedStreams((event) => this.recordStream(event), fn);
  }

  recordStream(event: StreamEvent): void {
    this.streams.push(event);
    this.streamByLayer.set(event.layer, (this.streamByLayer.get(event.layer) ?? 0) + 1);
    const purpose = event.purpose.length > 0 ? event.purpose : '(无目的)';
    this.streamByPurpose.set(purpose, (this.streamByPurpose.get(purpose) ?? 0) + 1);
    const owner = this.streamOwners.get(event.key);
    if (!owner) {
      this.streamOwners.set(event.key, { layer: event.layer, path: event.path, purpose: event.purpose });
    } else if (owner.layer !== event.layer || owner.path !== event.path || owner.purpose !== event.purpose) {
      const identity = `${event.layer}|${event.path}|${event.purpose || '(无目的)'}`;
      this.collisions.push(
        `key-collision: 键 "${event.key}" 同时对应 ${owner.layer}|${owner.path}|${owner.purpose || '(无目的)'} 与 ${identity}`,
      );
    }
  }

  /** 本次生成中检测到的撞键（同键不同身份）。 */
  keyCollisions(): readonly string[] {
    return this.collisions;
  }

  record(event: DrawEvent): void {
    this.draws.push(event);
  }

  get drawCount(): number {
    return this.draws.length;
  }

  get streamCount(): number {
    return this.streams.length;
  }

  /** 某个父路径下的抽取记录（探针里按栋打印用）。 */
  drawsUnder(pathPrefix: string): readonly DrawEvent[] {
    return this.draws.filter((event) => event.path.startsWith(pathPrefix));
  }

  report(): LedgerReport {
    const drawByLayer = new Map<string, number>();
    const poolMap = new Map<string, { draws: number; values: Set<string> }>();
    const purposeMap = new Map<string, number>();
    for (const event of this.draws) {
      drawByLayer.set(event.layer, (drawByLayer.get(event.layer) ?? 0) + 1);
      const entry = poolMap.get(event.pool) ?? { draws: 0, values: new Set<string>() };
      entry.draws++;
      entry.values.add(event.value);
      poolMap.set(event.pool, entry);
      purposeMap.set(event.purpose, (purposeMap.get(event.purpose) ?? 0) + 1);
    }
    const layers: LayerUsage[] = [...new Set([...this.streamByLayer.keys(), ...drawByLayer.keys()])]
      .map((layer) => ({
        layer,
        streams: this.streamByLayer.get(layer) ?? 0,
        draws: drawByLayer.get(layer) ?? 0,
      }))
      .sort((a, b) => a.layer.localeCompare(b.layer));
    const purposes = [...purposeMap.entries()]
      .map(([purpose, count]) => ({ purpose, count }))
      .sort((a, b) => b.count - a.count);
    const pools = [...poolMap.entries()]
      .map(([pool, entry]) => ({ pool, draws: entry.draws, values: [...entry.values].sort() }))
      .sort((a, b) => b.draws - a.draws);
    return { streams: this.streams.length, draws: this.draws.length, layers, purposes, pools };
  }

  /** 本次生成真正派生过的层（流 + 抽取）。 */
  touchedLayers(): string[] {
    const seen = new Set<string>([...this.streamByLayer.keys()]);
    for (const event of this.draws) seen.add(event.layer);
    return [...seen].sort();
  }

  /** 声明全集里"一次没被派生"的层。 */
  unusedLayers(declared: readonly string[]): string[] {
    const seen = new Set(this.touchedLayers());
    return declared.filter((layer) => !seen.has(layer));
  }

  /** 门禁判据。空数组 = 通过。 */
  issues(options: LedgerGateOptions = {}): string[] {
    const allow = new Set(options.allowUnusedLayers ?? []);
    const minDistinct = options.minDistinct ?? 2;
    const minDraws = options.minDrawsForCollapse ?? 4;
    const minMonotone = options.minDrawsForMonotone ?? 2;
    const issues: string[] = [];
    const seenIssue = new Set<string>();
    const push = (issue: string): void => {
      if (seenIssue.has(issue)) return;
      seenIssue.add(issue);
      issues.push(issue);
    };

    if (options.declaredLayers) {
      for (const layer of this.unusedLayers(options.declaredLayers)) {
        if (!allow.has(layer)) push(`layer-unused: ${layer} 声明了但本次一次没派生`);
      }
    }
    for (const collision of this.collisions) push(collision);
    const allowedProfiles = options.allowedProfiles ? new Set(options.allowedProfiles) : null;
    for (const event of this.streams) {
      if (options.requireProfile && !event.profile) {
        push(`profile-undeclared: ${event.path} 的流 "${event.key}" 未标派生 profile`);
      }
      if (allowedProfiles && event.profile && !allowedProfiles.has(event.profile)) {
        push(`profile-unexpected: ${event.path} 的流 "${event.key}" 使用未允许 profile "${event.profile}"`);
      }
      if (this.registry?.validatePath) {
        if (event.segments) {
          const pathIssues = this.registry.validatePath(event.segments);
          for (const pathIssue of pathIssues) push(`unregistered-path: ${event.path}（${pathIssue}）`);
        } else if (this.registry.rootPrefix && !event.path.startsWith(this.registry.rootPrefix)) {
          push(`unregistered-path: ${event.path}（路径必须以根层为起点）`);
        }
      }
      if (options.allowedPathPrefixes && options.allowedPathPrefixes.length > 0) {
        if (!options.allowedPathPrefixes.some((prefix) => event.path.startsWith(prefix))) {
          push(`unregistered-path: ${event.path} 不在允许的路径前缀内`);
        }
      }
    }
    if (this.registry) {
      for (const event of this.draws) {
        if (!this.registry.isPurposeDeclared(event.layer, event.purpose)) {
          push(`purpose-undeclared: ${event.layer} 层的 "${event.purpose}" 没在层级表声明`);
        }
      }
    }
    // 局部分组：按 (层, 父路径, 清单) 聚合，避免全局聚合掩盖单栋写死或误报。
    const localPools = new Map<string, { draws: number; values: Set<string>; pool: string; path: string }>();
    for (const event of this.draws) {
      const key = `${event.layer}|${event.path}|${event.pool}`;
      const entry = localPools.get(key) ?? { draws: 0, values: new Set<string>(), pool: event.pool, path: event.path };
      entry.draws++;
      entry.values.add(event.value);
      localPools.set(key, entry);
    }
    for (const entry of localPools.values()) {
      if (entry.draws >= minDraws && entry.values.size < minDistinct) {
        push(
          `pool-collapsed: ${entry.pool} @ ${entry.path} 抽了 ${entry.draws} 次，只出 ${entry.values.size} 个取值`,
        );
      }
      if (entry.draws >= minMonotone && entry.values.size < 2) {
        push(
          `pool-monotone: ${entry.pool} @ ${entry.path} 同一父体量下抽了 ${entry.draws} 次只出一个取值`,
        );
      }
    }
    if (options.requiredEntities) {
      const paths = [...this.streams.map((event) => event.path), ...this.draws.map((event) => event.path)];
      for (const entity of options.requiredEntities) {
        if (!paths.some((path) => path.startsWith(entity.pathPrefix))) {
          push(`missing-entity: ${entity.id} 在路径 ${entity.pathPrefix} 下没有任何随机流/抽取`);
        }
      }
    }
    return issues;
  }
}
