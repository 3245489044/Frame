import { collectBreakCells, carveRadius, type ImpactLocal } from './break.js';
import { clusterize, sliceProceduralBoxes, type FragmentCluster } from './fragments.js';
import { Island } from './island.js';
import { buildGreedyMesh, type MeshData } from './mesher.js';
import { findUnsupported } from './support.js';
import {
  cellSizeM,
  materialOf,
  type CellRef,
  type DestructionProfile,
  type TargetDesc,
  type Vec3,
} from './types.js';

export type DestructionEventKind = 'damaged' | 'destroyed' | 'carved' | 'support';

export interface DestructionEvent {
  readonly kind: DestructionEventKind;
  readonly targetId: string;
  /** 本次事件涉及的格数。 */
  readonly cells: number;
  /** 本次产出的碎块数。 */
  readonly fragments: number;
  readonly tiles: number;
}

export interface AttachResult {
  readonly targetId: string;
  readonly tier: 'record' | 'carve';
  readonly downgraded: boolean;
  readonly cells: number;
}

export interface BreakOutcome {
  readonly cells: number;
  readonly fragments: number;
  readonly tiles: number;
  readonly destroyed: boolean;
  readonly clusters: readonly FragmentCluster[];
}

export interface WorldOptions {
  /** 常驻岛上限；超限的新目标降级为 L0。 */
  readonly maxIslands?: number;
  /** 单岛格数上限；超限的目标降级为 L0。 */
  readonly maxCellsPerIsland?: number;
}

interface TileRuntime {
  readonly island: Island;
}

interface TargetRuntime {
  readonly desc: TargetDesc;
  hp: number;
  dead: boolean;
  readonly tiles: Map<string, TileRuntime>;
}

export interface WorldStats {
  readonly targets: number;
  readonly islands: number;
  readonly overrides: number;
  readonly maxIslandCells: number;
}

/** 通用破坏世界：挂载 → 命中 → 挖格 → 支撑 → 碎块 → 事件。纯逻辑，不含渲染与物理。 */
export class DestructionWorld {
  private readonly targets = new Map<string, TargetRuntime>();
  private readonly maxIslands: number;
  private readonly maxCellsPerIsland: number;
  private islandCount = 0;

  constructor(
    private readonly emitEvent: (event: DestructionEvent) => void,
    options: WorldOptions = {},
  ) {
    this.maxIslands = options.maxIslands ?? 48;
    this.maxCellsPerIsland = options.maxCellsPerIsland ?? 60_000;
  }

  attach(desc: TargetDesc): AttachResult {
    const cells = (desc.tiles ?? []).reduce((sum, tile) => sum + tile.size[0] * tile.size[1] * tile.size[2], 0);
    let tier: 'record' | 'carve' = desc.tier;
    let downgraded = false;

    if (tier === 'carve') {
      const tileCount = desc.tiles?.length ?? 0;
      if (tileCount === 0) {
        tier = 'record';
        downgraded = true;
      } else if (cells > this.maxCellsPerIsland || this.islandCount + tileCount > this.maxIslands) {
        tier = 'record';
        downgraded = true;
      }
    }

    this.targets.set(desc.id, {
      desc: { ...desc, tier },
      hp: desc.profile.recordHp ?? 100,
      dead: false,
      tiles: new Map(),
    });

    return { targetId: desc.id, tier, downgraded, cells: tier === 'carve' ? cells : 0 };
  }

  has(targetId: string): boolean {
    return this.targets.has(targetId);
  }

  /** 命中：L0 扣血、到零整件切块；L1 按能量球收集格、一次事务挖掉并聚类。 */
  hit(targetId: string, pointM: Vec3, damage: number, penetration: number, seed: number): BreakOutcome | null {
    const target = this.targets.get(targetId);
    if (!target || target.dead) return null;

    if (target.desc.tier === 'record') {
      target.hp -= damage;
      if (target.hp > 0) {
        this.emitEvent({ kind: 'damaged', targetId, cells: 0, fragments: 0, tiles: 0 });
        return { cells: 0, fragments: 0, tiles: 0, destroyed: false, clusters: [] };
      }
      target.dead = true;
      const count = target.desc.profile.recordFragments ?? 6;
      const clusters = sliceProceduralBoxes(target.desc.boundsM, count, seed);
      // L0 的「碎块」是盒体切分结果，用零格簇承载包围盒。
      const outline: FragmentCluster[] = clusters.map((box) => ({
        cells: [],
        min: { i: 0, j: 0, k: 0 },
        max: { i: 0, j: 0, k: 0 },
        cellCount: 0,
        mass: 1,
        centerM: {
          x: (box.min.x + box.max.x) * 0.5,
          y: (box.min.y + box.max.y) * 0.5,
          z: (box.min.z + box.max.z) * 0.5,
        },
        boundsM: box,
      }));
      this.emitEvent({ kind: 'destroyed', targetId, cells: 0, fragments: outline.length, tiles: 0 });
      return { cells: 0, fragments: outline.length, tiles: 0, destroyed: true, clusters: outline };
    }

    const tiles = target.desc.tiles ?? [];
    let cells = 0;
    let tileHits = 0;
    const clusters: FragmentCluster[] = [];

    for (const tileDesc of tiles) {
      const island = this.ensureIsland(target, tileDesc.id);
      if (!island) continue;
      const cellM = island.cellM;
      const maxM = {
        x: island.tile.originM.x + island.size[0] * cellM,
        y: island.tile.originM.y + island.size[1] * cellM,
        z: island.tile.originM.z + island.size[2] * cellM,
      };
      const radius = carveRadius(target.desc.profile, damage);
      if (!this.sphereTouchesBox(pointM, radius, island.tile.originM, maxM)) continue;

      const impact: ImpactLocal = { pointM, normal: { x: 0, y: 1, z: 0 }, damage, penetration, seed };
      const broken = collectBreakCells(island, impact);
      if (broken.length === 0) continue;

      island.carve(broken);
      cells += broken.length;
      tileHits++;
      clusters.push(...this.clusterOf(island, broken, target.desc.profile));

      if (target.desc.profile.autoSupport === true) {
        const loose = findUnsupported(island);
        if (loose.length > 0) {
          island.carve(loose);
          cells += loose.length;
          clusters.push(...this.clusterOf(island, loose, target.desc.profile));
        }
      }
    }

    if (tileHits > 0) {
      this.emitEvent({ kind: 'carved', targetId, cells, fragments: clusters.length, tiles: tileHits });
    }
    return { cells, fragments: clusters.length, tiles: tileHits, destroyed: false, clusters };
  }

  /** 显式支撑检查：把与锚定断开的实心格转成刚体（并从岛中挖掉）。 */
  support(targetId: string, anchor?: (i: number, j: number, k: number) => boolean): BreakOutcome | null {
    const target = this.targets.get(targetId);
    if (!target || target.dead || target.desc.tier === 'record') return null;

    let cells = 0;
    const clusters: FragmentCluster[] = [];
    for (const runtime of target.tiles.values()) {
      const loose = findUnsupported(runtime.island, anchor);
      if (loose.length === 0) continue;
      runtime.island.carve(loose);
      cells += loose.length;
      clusters.push(...this.clusterOf(runtime.island, loose, target.desc.profile));
    }
    if (cells > 0) {
      this.emitEvent({ kind: 'support', targetId, cells, fragments: clusters.length, tiles: target.tiles.size });
    }
    return { cells, fragments: clusters.length, tiles: target.tiles.size, destroyed: false, clusters };
  }

  /** 取（或惰性创建）某叶的岛；只有命中/支撑/网格请求才创建。 */
  islandOf(targetId: string, tileId: string): Island | undefined {
    const target = this.targets.get(targetId);
    if (!target) return undefined;
    return this.ensureIsland(target, tileId);
  }

  private ensureIsland(target: TargetRuntime, tileId: string): Island | undefined {
    const existing = target.tiles.get(tileId);
    if (existing) return existing.island;
    const tiles = target.desc.tiles ?? [];
    const desc = tiles.find((tile) => tile.id === tileId);
    if (!desc) return undefined;
    const island = new Island(desc, target.desc.profile);
    target.tiles.set(tileId, { island });
    this.islandCount++;
    return island;
  }

  /** 重建某叶的贪心网格（开洞壳层：岛外视为实心，只出新表面）。 */
  meshTile(targetId: string, tileId: string): MeshData | null {
    const target = this.targets.get(targetId);
    if (!target) return null;
    const island = this.ensureIsland(target, tileId);
    if (!island) return null;
    const colorOf = (node: number): number => {
      const material = materialOf(target.desc.profile, node);
      return material ? material.color : 0xffffff;
    };
    return buildGreedyMesh({
      size: island.size,
      cellM: island.cellM,
      originM: island.tile.originM,
      solid: (i, j, k) => island.isSolid(i, j, k),
      node: (i, j, k) => {
        const value = island.read(i, j, k);
        return value.nodeA;
      },
      colorOf,
      boundarySolid: true,
    });
  }

  stats(): WorldStats {
    let overrides = 0;
    let maxIslandCells = 0;
    for (const target of this.targets.values()) {
      for (const runtime of target.tiles.values()) {
        overrides += runtime.island.overrideCount;
        maxIslandCells = Math.max(maxIslandCells, runtime.island.cellCount);
      }
    }
    return { targets: this.targets.size, islands: this.islandCount, overrides, maxIslandCells };
  }

  private clusterOf(island: Island, cells: readonly CellRef[], profile: DestructionProfile): FragmentCluster[] {
    const densityOf = (cell: CellRef): number => {
      const node = island.tile.base.sample(cell.i, cell.j, cell.k).nodeA;
      return materialOf(profile, node)?.density ?? 1;
    };
    return clusterize(cells, {
      cellM: cellSizeM(profile),
      originM: island.tile.originM,
      maxFragments: profile.fragmentMax,
      densityOf,
    });
  }

  private sphereTouchesBox(center: Vec3, radius: number, min: Vec3, max: Vec3): boolean {
    const nearest = {
      x: Math.min(Math.max(center.x, min.x), max.x),
      y: Math.min(Math.max(center.y, min.y), max.y),
      z: Math.min(Math.max(center.z, min.z), max.z),
    };
    const dx = center.x - nearest.x;
    const dy = center.y - nearest.y;
    const dz = center.z - nearest.z;
    return dx * dx + dy * dy + dz * dz <= radius * radius;
  }
}
