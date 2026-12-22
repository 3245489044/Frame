/**
 * 几何内核 · 接触审计（CCF 四读数 + 裸落位计数；纯函数、零 THREE）。
 *
 * 读数（全部盒级判定）：
 * - `coplanarPairs / coplanarAreaM2`：同向共面且 2D 交集面积超过阈值 → 闪烁源（I-C3）；
 * - `gapExcess`：两件相互对望却留有超过容差的缝（对不齐）；
 * - `floaters`：底面悬空且下方无可承托件；
 * - `penetrations`：三轴互相嵌入超过容差；
 * - `rawPlace`：未声明接触关系（`contact === undefined`）的件数（I-C2）。
 *
 * 坐标约定：`u/v` 为占地中心，`y` 为**底面**标高（与 SaltlineExtract 的 LocalPart 口径一致）；
 * yaw 归一到四个正交朝向（非正交朝向只参与浮空/穿透判定，不参与共面/缝判定并记 `skewed`）。
 */

import type { ContactSpec } from './contact.js';

const EPS = 1e-9;

export type ContactIssueCode = 'coplanar-overlap' | 'gap-excess' | 'float' | 'penetration' | 'raw-place';

export interface ContactIssue {
  readonly code: ContactIssueCode;
  readonly a: string;
  readonly b?: string;
  readonly face?: 'u+' | 'u-' | 'v+' | 'v-' | 'y+' | 'y-';
  readonly areaM2?: number;
  readonly depthGapM?: number;
  readonly where: { readonly u: number; readonly v: number; readonly y: number };
}

export interface ContactAuditReport {
  readonly parts: number;
  readonly coplanarPairs: number;
  readonly coplanarAreaM2: number;
  readonly gapExcess: number;
  readonly floaters: number;
  readonly penetrations: number;
  readonly rawPlace: number;
  readonly skewed: number;
  readonly issues: readonly ContactIssue[];
}

export interface AuditPart {
  readonly id: string;
  /** 占地中心 u。 */
  readonly u: number;
  /** 占地中心 v。 */
  readonly v: number;
  /** 底面标高 y。 */
  readonly y: number;
  readonly yaw?: number;
  readonly w: number;
  readonly d: number;
  readonly h: number;
  /** 斜件（带装配俯仰 pitch）：AABB 的 y 面不对应真实几何面，只参与已改进的浮空承托判定，不参与盒级共面/穿透统计。 */
  readonly sloped?: boolean;
  /** 接触声明；缺省 = 裸落位（计入 rawPlace）。 */
  readonly contact?: ContactSpec;
}

export interface ContactAuditOptions {
  readonly coplanarEpsMeters?: number;
  readonly minOverlapAreaM2?: number;
  readonly gapToleranceMeters?: number;
  readonly floatToleranceMeters?: number;
  readonly penetrationToleranceMeters?: number;
  /** 地面标高（浮空判定基准）；缺省 0。 */
  readonly groundY?: number;
  /** 是否把裸落位写成 issue（缺省 false，只计数）。 */
  readonly reportRawPlace?: boolean;
}

/** 审计默认阈值（产品侧由 `CONTACT_SPEC` 注入）。 */
export const CONTACT_AUDIT_DEFAULTS = {
  coplanarEpsMeters: 1e-4,
  minOverlapAreaM2: 4e-4,
  gapToleranceMeters: 0.03,
  floatToleranceMeters: 0.05,
  penetrationToleranceMeters: 0.1,
  groundY: 0,
  reportRawPlace: false,
} as const;

interface WorldBox {
  readonly id: string;
  readonly u0: number;
  readonly u1: number;
  readonly v0: number;
  readonly v1: number;
  readonly y0: number;
  readonly y1: number;
  readonly raw?: AuditPart;
  readonly skewed: boolean;
  readonly sloped: boolean;
}

function toBox(part: AuditPart): WorldBox {
  const yaw = part.yaw ?? 0;
  const quarter = yaw / (Math.PI / 2);
  const k = Math.round(quarter);
  const skewed = Math.abs(quarter - k) > 1e-3;
  let w = Math.abs(part.w);
  let d = Math.abs(part.d);
  if (!skewed) {
    // 归一到四朝向：奇数个 90° → 宽深互换。
    if (((k % 2) + 2) % 2 === 1) {
      const t = w;
      w = d;
      d = t;
    }
  } else {
    // 非正交：保守取旋转后 AABB 外接。
    const c = Math.abs(Math.cos(yaw));
    const s = Math.abs(Math.sin(yaw));
    const rw = w * c + d * s;
    const rd = w * s + d * c;
    w = rw;
    d = rd;
  }
  const h = Math.max(0, part.h);
  return {
    id: part.id,
    u0: part.u - w / 2,
    u1: part.u + w / 2,
    v0: part.v - d / 2,
    v1: part.v + d / 2,
    y0: part.y,
    y1: part.y + h,
    ...(part.contact ? { raw: part } : {}),
    skewed,
    sloped: part.sloped === true,
  };
}

/** 一维区间交集长度。 */
function overlap1D(a0: number, a1: number, b0: number, b1: number): number {
  return Math.min(a1, b1) - Math.max(a0, b0);
}

type Axis = 'u' | 'v' | 'y';

/**
 * 接触审计：对件表做盒级判定。O(n²) 以轴区间粗筛，单栋 ≤ 400 件毫秒级。
 */
export function auditContacts(parts: readonly AuditPart[], opts: ContactAuditOptions = {}): ContactAuditReport {
  const eps = opts.coplanarEpsMeters ?? CONTACT_AUDIT_DEFAULTS.coplanarEpsMeters;
  const minArea = opts.minOverlapAreaM2 ?? CONTACT_AUDIT_DEFAULTS.minOverlapAreaM2;
  const gapTol = opts.gapToleranceMeters ?? CONTACT_AUDIT_DEFAULTS.gapToleranceMeters;
  const floatTol = opts.floatToleranceMeters ?? CONTACT_AUDIT_DEFAULTS.floatToleranceMeters;
  const penTol = opts.penetrationToleranceMeters ?? CONTACT_AUDIT_DEFAULTS.penetrationToleranceMeters;
  const groundY = opts.groundY ?? CONTACT_AUDIT_DEFAULTS.groundY;

  const boxes = parts.map(toBox);
  const issues: ContactIssue[] = [];
  const coplanarSeen = new Set<string>();
  const coplanarPairSeen = new Set<string>();
  let coplanarPairs = 0;
  let coplanarAreaM2 = 0;
  let gapExcess = 0;
  let penetrations = 0;
  let rawPlace = 0;
  let skewed = 0;
  for (const b of boxes) {
    if (b.skewed) skewed += 1;
    if (!b.raw) rawPlace += 1;
  }

  const lo = (b: WorldBox, ax: Axis): number => (ax === 'u' ? b.u0 : ax === 'v' ? b.v0 : b.y0);
  const hi = (b: WorldBox, ax: Axis): number => (ax === 'u' ? b.u1 : ax === 'v' ? b.v1 : b.y1);
  const otherAxes = (ax: Axis): readonly [Axis, Axis] => (ax === 'u' ? ['v', 'y'] : ax === 'v' ? ['u', 'y'] : ['u', 'v']);

  for (let i = 0; i < boxes.length; i += 1) {
    const a = boxes[i]!;
    for (let j = i + 1; j < boxes.length; j += 1) {
      const b = boxes[j]!;
      // 三轴重叠量（正 = 相交，负 = 间隔）。
      const ovU = overlap1D(a.u0, a.u1, b.u0, b.u1);
      const ovV = overlap1D(a.v0, a.v1, b.v0, b.v1);
      const ovY = overlap1D(a.y0, a.y1, b.y0, b.y1);
      if (ovU < -gapTol || ovV < -gapTol || ovY < -gapTol) continue; // 粗筛：三轴任一隔超过容差即无接触关系

      if (ovU > -EPS && ovV > -EPS && ovY > -EPS) {
        // 相交 / 贴合：检查穿透与共面。
        if (ovU > penTol && ovV > penTol && ovY > penTol && !a.sloped && !b.sloped) {
          penetrations += 1;
          issues.push({
            code: 'penetration',
            a: a.id,
            b: b.id,
            where: {
              u: (Math.max(a.u0, b.u0) + Math.min(a.u1, b.u1)) / 2,
              v: (Math.max(a.v0, b.v0) + Math.min(a.v1, b.v1)) / 2,
              y: (Math.max(a.y0, b.y0) + Math.min(a.y1, b.y1)) / 2,
            },
          });
        }
        if (!a.skewed && !b.skewed && !a.sloped && !b.sloped) {
          // 共面：沿某轴两件**有厚度重叠**（joined > 0，排除背对背贴邻），且该轴同向面重合（同底或同顶），
          // 另两轴 2D 交集面积 > 阈值 → 两张朝同方向的皮叠在同一平面（闪烁源，I-C3）。
          for (const ax of ['u', 'v', 'y'] as const) {
            const [x, y] = otherAxes(ax);
            const joined = overlap1D(lo(a, ax), hi(a, ax), lo(b, ax), hi(b, ax));
            if (joined <= EPS) continue;
            const sameLo = Math.abs(lo(a, ax) - lo(b, ax)) <= eps;
            const sameHi = Math.abs(hi(a, ax) - hi(b, ax)) <= eps;
            if (!sameLo && !sameHi) continue;
            const ox = overlap1D(lo(a, x), hi(a, x), lo(b, x), hi(b, x));
            const oy = overlap1D(lo(a, y), hi(a, y), lo(b, y), hi(b, y));
            if (ox <= EPS || oy <= EPS) continue;
            // 薄条抑制：若沿该法向轴的重叠量本身就是三者中最大的（两盒几乎只在这个方向重叠、端面重合），
            // 只是一条端面薄条（如不同道屋面件抬升后仅端面同面），不算共面闪烁源。
            if (joined >= ox - EPS && joined >= oy - EPS) continue;
            const area = ox * oy;
            if (area <= minArea) continue;
            const faces: readonly ('-' | '+')[] = [
              ...(sameLo ? ['-'] as const : []),
              ...(sameHi ? ['+'] as const : []),
            ];
            for (const sign of faces) {
              const faceName: ContactIssue['face'] = `${ax}${sign}`;
              const key = `${Math.min(i, j)}|${Math.max(i, j)}|${faceName}`;
              if (coplanarSeen.has(key)) continue;
              coplanarSeen.add(key);
              const pairKey = `${Math.min(i, j)}|${Math.max(i, j)}`;
              if (!coplanarPairSeen.has(pairKey)) {
                coplanarPairSeen.add(pairKey);
                coplanarPairs += 1;
              }
              coplanarAreaM2 += area;
              issues.push({
                code: 'coplanar-overlap',
                a: a.id,
                b: b.id,
                face: faceName,
                areaM2: area,
                where: {
                  u: ax === 'u'
                    ? (lo(a, ax) >= lo(b, ax) ? lo(a, ax) : lo(b, ax))
                    : (Math.max(a.u0, b.u0) + Math.min(a.u1, b.u1)) / 2,
                  v: ax === 'v'
                    ? (lo(a, ax) >= lo(b, ax) ? lo(a, ax) : lo(b, ax))
                    : (Math.max(a.v0, b.v0) + Math.min(a.v1, b.v1)) / 2,
                  y: ax === 'y'
                    ? (sign === '+' ? hi(a, ax) : lo(a, ax))
                    : (Math.max(a.y0, b.y0) + Math.min(a.y1, b.y1)) / 2,
                },
              });
            }
          }
        }
        continue;
      }

      // 分离但有一轴缝隙 ∈ (gapTol, ...)：对望留缝 → gapExcess（要求另两轴有实际交集面积）。
      if (!a.skewed && !b.skewed && !a.sloped && !b.sloped) {
        for (const ax of ['u', 'v', 'y'] as const) {
          const [x, y] = otherAxes(ax);
          const sep = -overlap1D(lo(a, ax), hi(a, ax), lo(b, ax), hi(b, ax));
          if (sep <= gapTol + eps) continue;
          const ox = overlap1D(lo(a, x), hi(a, x), lo(b, x), hi(b, x));
          const oy = overlap1D(lo(a, y), hi(a, y), lo(b, y), hi(b, y));
          if (ox <= EPS || oy <= EPS || ox * oy <= minArea) continue;
          // 只统计"面向"的缝：另一件在该轴上完全位于一侧，且另两轴重叠。
          gapExcess += 1;
          issues.push({
            code: 'gap-excess',
            a: a.id,
            b: b.id,
            depthGapM: sep,
            where: {
              u: (Math.max(a.u0, b.u0) + Math.min(a.u1, b.u1)) / 2,
              v: (Math.max(a.v0, b.v0) + Math.min(a.v1, b.v1)) / 2,
              y: (Math.max(a.y0, b.y0) + Math.min(a.y1, b.y1)) / 2,
            },
          });
        }
      }
    }
  }

  // 浮空：底面高于地面容差，且没有任何他件的**实体高度区间**托住其底面（含贴顶）并占地重叠。
  // 盒级近似下，坡屋面上道件的底面位于下道件 AABB 高度区间内（下道件是斜面，顶面不是水平面），
  // 不能只用 `s.y1 == b.y0` 判定：只要 s.y0 ≤ b.y0 ≤ s.y1 + tol，底面即落在承托件实体内/顶面，非悬空。
  let floaters = 0;
  for (const b of boxes) {
    if (b.y0 <= groundY + floatTol + EPS) continue;
    let supported = false;
    for (const s of boxes) {
      if (s === b) continue;
      const minTol = Math.min(floatTol, gapTol);
      if (s.y1 < b.y0 - minTol - EPS) continue;
      if (s.y0 > b.y0 + minTol + EPS) continue;
      const ox = overlap1D(s.u0, s.u1, b.u0, b.u1);
      const oy = overlap1D(s.v0, s.v1, b.v0, b.v1);
      if (ox > EPS && oy > EPS && ox * oy > minArea) {
        supported = true;
        break;
      }
    }
    if (!supported) {
      floaters += 1;
      issues.push({
        code: 'float',
        a: b.id,
        where: { u: (b.u0 + b.u1) / 2, v: (b.v0 + b.v1) / 2, y: b.y0 },
      });
    }
  }

  if (opts.reportRawPlace) {
    for (const b of boxes) {
      if (b.raw) continue;
      issues.push({
        code: 'raw-place',
        a: b.id,
        where: { u: (b.u0 + b.u1) / 2, v: (b.v0 + b.v1) / 2, y: b.y0 },
      });
    }
  }
  return {
    parts: boxes.length,
    coplanarPairs,
    coplanarAreaM2,
    gapExcess,
    floaters,
    penetrations,
    rawPlace,
    skewed,
    issues,
  };
}