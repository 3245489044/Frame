/**
 * 实体内核 · 旋转 `revolve`：闭合剖面 (r, y) 绕 Y 轴旋转为闭合实体（柱础 / 宝珠 / 圆台）。
 *
 * - `profile`：剖面点 `[半径 r, 高度 y]`（米），r ≥ 0，至少 3 点，自动统一为逆时针；
 * - 剖面边在 (r, y) 平面的外法线 = (dy, -dx)，映射到 3D 为 `(nr·cosθ, ny, nr·sinθ)`；
 * - 剖面接触旋转轴（r = 0）时顶点自动焊接为极点，退化三角由 Builder 丢弃；
 * - 纯函数、零 THREE、米制 UV。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, SolidVec2, Vec3 } from "./types.js";
import { signedArea } from "./triangulate2d.js";

export interface RevolveOptions extends SolidBuildOptions {
  /** 周向分段数，默认 24（≥ 3）。 */
  readonly segments?: number;
}

/** 闭合剖面绕 Y 轴旋转 360° 为闭合实体。 */
export function revolve(profile: readonly SolidVec2[], options: RevolveOptions = {}): SolidMesh {
  if (!Array.isArray(profile) || profile.length < 3) {
    throw new Error(`revolve: 剖面至少需要 3 个点，当前 ${Array.isArray(profile) ? profile.length : String(profile)}`);
  }
  for (let i = 0; i < profile.length; i++) {
    const p = profile[i]!;
    if (!Number.isFinite(p[0]) || !Number.isFinite(p[1])) throw new Error(`revolve: 剖面第 ${i} 点存在非有限坐标`);
    if (p[0] < -1e-9) throw new Error(`revolve: 剖面半径必须 ≥ 0，第 ${i} 点 ${p[0]}`);
  }
  const segments = Math.max(3, Math.floor(options.segments ?? 24));
  const pts = signedArea(profile) >= 0 ? [...profile] : [...profile].reverse();
  const count = pts.length;

  const builder = new SolidMeshBuilder();
  // 环编号：[角度 0..segments-1][剖面点 0..count-1]；角度 0 与 2π 共用同一批顶点（首尾焊接）
  const rings: number[][] = [];
  for (let s = 0; s < segments; s++) {
    const angle = (s / segments) * Math.PI * 2;
    const c = Math.cos(angle);
    const sn = Math.sin(angle);
    rings.push(pts.map((p) => builder.vertex(Math.max(0, p[0]) * c, p[1], Math.max(0, p[0]) * sn)));
  }

  for (let s = 0; s < segments; s++) {
    const s2 = (s + 1) % segments;
    const mid = ((s + 0.5) / segments) * Math.PI * 2;
    const cm = Math.cos(mid);
    const sm = Math.sin(mid);
    for (let i = 0; i < count; i++) {
      const j = (i + 1) % count;
      const a = pts[i]!;
      const b = pts[j]!;
      const dx = b[0] - a[0];
      const dy = b[1] - a[1];
      const edgeLen = Math.hypot(dx, dy);
      if (edgeLen <= 1e-12) continue;
      const nr = dy / edgeLen;
      const ny = -dx / edgeLen;
      const normal: Vec3 = [nr * cm, ny, nr * sm];
      const a0 = rings[s]![i]!;
      const b0 = rings[s]![j]!;
      const b1 = rings[s2]![j]!;
      const a1 = rings[s2]![i]!;
      // 四边面拆两三角；接触轴时其中一个/两个三角退化，Builder 自动丢弃
      builder.triangle(a0, b0, b1, normal);
      builder.triangle(a0, b1, a1, normal);
    }
  }

  return builder.build(options);
}