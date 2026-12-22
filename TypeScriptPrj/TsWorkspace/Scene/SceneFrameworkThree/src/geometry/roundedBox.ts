/**
 * 圆角盒内核：Minkowski 和（内盒 ⊕ 球）的显式拼装。
 *
 * 为什么不是「3×3×3 盒 + 顶点内缩」：那个做法只能把棱削成**单段 45° 倒角**，
 * 半径只改倒角宽度、不改段数，斜视下是一条硬高光加两道折痕。真正的机加工棱边
 * 是圆弧，光照在圆弧上连续过渡。
 *
 * 本实现把形体拆成 6 面 + 12 棱条 + 8 角块，法线一律解析给出（轴向 / 圆弧 / 球面），
 * 因此接缝两侧法线完全相同，不需要焊接也不会出现硬缝。
 * 三角数 = 12 + 16s + 16s²（s=1:44，s=2:108，s=3:204，s=4:332）。角块在 φ 极点收成单顶点，
 * 因此没有任何零面积三角；总面数还比"整排留顶点"的写法少 2s 个/角。
 *
 * 这是全仓唯一的圆角盒实现：SceneBake 的烘焙路径、装配工厂、骨架原语都从这里取，
 * 不允许再各写一份。
 */

import * as THREE from "three";

const HALF_PI = Math.PI / 2;

/**
 * 圆角盒 UV 的世界尺度（半周期，米）：每 0.5 m 一个 UV 平铺周期 → 4 uv/m²，
 * 与 SceneBake `applyMetricUv` 默认 `metersPerTile = 0.5` 同口径。
 */
const BOX_UV_HALF_TILE = 0.25;

export interface RoundedBoxOptions {
  readonly width: number;
  readonly height: number;
  readonly depth: number;
  /** 圆角半径（米）。0 = 直角盒。 */
  readonly radius: number;
  /** 棱条 / 角块的弧度细分，1–8。越大越圆、越贵。 */
  readonly segments: number;
  /** 主面外凸量（米）：让大平面轻微鼓起，像被内容物顶起的面板。0 = 纯平。 */
  readonly bulge?: number;
  /** 原点位置：center 以几何中心为原点，bottom 以底面中心为原点（骨架/立件常用）。 */
  readonly pivot?: "center" | "bottom";
}

type Triple = [number, number, number];

function boxUv(
  px: number,
  py: number,
  pz: number,
  nx: number,
  ny: number,
  nz: number,
  hx: number,
  hy: number,
  hz: number,
): [number, number] {
  const ax = Math.abs(nx);
  const ay = Math.abs(ny);
  const az = Math.abs(nz);
  if (ax >= ay && ax >= az) return [(pz + hz) / (2 * hz || 1), (py + hy) / (2 * hy || 1)];
  if (ay >= az) return [(px + hx) / (2 * hx || 1), (pz + hz) / (2 * hz || 1)];
  return [(px + hx) / (2 * hx || 1), (py + hy) / (2 * hy || 1)];
}

/** 圆角盒：6 面 + 12 棱条 + 8 角块，解析法线，接缝连续。 */
export function roundedBoxGeometry(options: RoundedBoxOptions): THREE.BufferGeometry {
  const { width, height, depth } = options;
  const hx = width / 2;
  const hy = height / 2;
  const hz = depth / 2;
  const limit = Math.min(width, height, depth) * 0.45;
  const radius = Math.max(0, Math.min(options.radius, limit));
  const segments = Math.max(1, Math.min(Math.round(options.segments), 8));

  if (radius <= 1e-9) {
    const plain = new THREE.BoxGeometry(width, height, depth);
    if (options.pivot === "bottom") plain.translate(0, height / 2, 0);
    return plain;
  }

  // 内盒半尺寸：球心所在的收缩盒。
  const inner: Triple = [hx - radius, hy - radius, hz - radius];
  const bulge = Math.max(0, Math.min(options.bulge ?? 0, Math.min(width, height, depth) * 0.08));

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];

  const patch = (
    nu: number,
    nv: number,
    sample: (u: number, v: number) => { p: Triple; n: Triple },
    numeric = false,
    uvOf?: (p: Triple) => [number, number],
  ) => {
    const base = positions.length / 3;
    for (let j = 0; j <= nv; j++) {
      for (let i = 0; i <= nu; i++) {
        const { p, n } = sample(i / nu, j / nv);
        let finalNormal: Triple = n;
        if (numeric) {
          // 数值法线：曲面上取两条切线做叉积，方向由解析法线纠正。
          const du = 1 / Math.max(nu * 8, 64);
          const dv = 1 / Math.max(nv * 8, 64);
          const u1 = Math.min(1, i / nu + du);
          const v1 = Math.min(1, j / nv + dv);
          const pa = sample(i / nu, j / nv).p;
          const pu = sample(u1, j / nv).p;
          const pv = sample(i / nu, v1).p;
          const t1: Triple = [pu[0] - pa[0], pu[1] - pa[1], pu[2] - pa[2]];
          const t2: Triple = [pv[0] - pa[0], pv[1] - pa[1], pv[2] - pa[2]];
          const c: Triple = [
            t1[1] * t2[2] - t1[2] * t2[1],
            t1[2] * t2[0] - t1[0] * t2[2],
            t1[0] * t2[1] - t1[1] * t2[0],
          ];
          const length = Math.hypot(c[0], c[1], c[2]) || 1;
          const unit: Triple = [c[0] / length, c[1] / length, c[2] / length];
          finalNormal = unit[0] * n[0] + unit[1] * n[1] + unit[2] * n[2] >= 0 ? unit : [-unit[0], -unit[1], -unit[2]];
        }
        positions.push(p[0], p[1], p[2]);
        normals.push(finalNormal[0], finalNormal[1], finalNormal[2]);
        const uv = uvOf
          ? uvOf(p)
          : boxUv(p[0], p[1], p[2], finalNormal[0], finalNormal[1], finalNormal[2], hx, hy, hz);
        uvs.push(uv[0], uv[1]);
      }
    }
    for (let j = 0; j < nv; j++) {
      for (let i = 0; i < nu; i++) {
        const a = base + j * (nu + 1) + i;
        const b = a + 1;
        const c = a + (nu + 1);
        const d = c + 1;
        indices.push(a, b, d, a, d, c);
      }
    }
  };

  // 曲面片的正投影 UV：以片内中心方向为视线，把点投到与之正交的平面上。
  // 逐顶点按主轴挑投影面的老做法（boxUv）会在棱条 45° 接缝、角块极点处产生 UV 零面积三角
  // ——同一三角形的三个顶点落到不同投影面——质检的 check/uv-degenerate（阈值 1e-8）直接判死。
  //
  // 尺度：**整盒统一的世界尺**——每 0.5 m 一个 UV 平铺周期（`uv = 0.5 + d / 0.5`，所有 6 面 / 12 棱条 /
  // 8 角块共用同一把米→UV 的尺），与 SceneBake `applyMetricUv` 的 metersPerTile=0.5 同口径，
  // 米制重标对其是恒等（mu≈0.5 → scale≈1）。旧做法每片按「片自身尺度」归一化到 1×1：5 mm 圆角的
  // 棱条、角块和 0.5 m 的大面都摊成同样 1 个 UV 块 → 面间纹素密度差 10^2–10^4 倍（实测 2.5 cm 厚
  // 栏杆面板：面/棱条/角块密度比 1 : 7 : 25，整网格 92/108 三角超 3× 中位，被 uv_valid 判拉伸）。
  // 统一世界尺后每片 UV 密度 = 4 uv/m²，只剩投影余弦的天然差（面 1 / 棱条 0.707–1 / 角块 0.577–1，
  // 总跨度 ≤1.73×）；圆角小件的 UV 面积也不再被压到 1e-8 退化线以下（小三角 uv 面积 = 4× 世界面积，
  // 与盒体尺寸无关）。长箱的 UV 会超出 0..1 平铺——与 applyMetricUv「长件平铺、贴图走 REPEAT」同约定。
  const uvSpan = BOX_UV_HALF_TILE;
  const planarUv = (
    view: Triple,
    spanU: number,
    spanV: number,
    origin: Triple,
    hint?: Triple,
  ): ((p: Triple) => [number, number]) => {
    const len = Math.hypot(view[0], view[1], view[2]) || 1;
    const n: Triple = [view[0] / len, view[1] / len, view[2] / len];
    let t1: Triple;
    if (hint) {
      const d = n[0] * hint[0] + n[1] * hint[1] + n[2] * hint[2];
      t1 = [hint[0] - n[0] * d, hint[1] - n[1] * d, hint[2] - n[2] * d];
    } else {
      const up: Triple = Math.abs(n[1]) > 0.9 ? [1, 0, 0] : [0, 1, 0];
      t1 = [up[1] * n[2] - up[2] * n[1], up[2] * n[0] - up[0] * n[2], up[0] * n[1] - up[1] * n[0]];
    }
    const l1 = Math.hypot(t1[0], t1[1], t1[2]) || 1;
    const u: Triple = [t1[0] / l1, t1[1] / l1, t1[2] / l1];
    const w: Triple = [n[1] * u[2] - n[2] * u[1], n[2] * u[0] - n[0] * u[2], n[0] * u[1] - n[1] * u[0]];
    const su = 2 * (spanU || 1);
    const sv = 2 * (spanV || 1);
    return (p: Triple) => {
      const dx = p[0] - origin[0];
      const dy = p[1] - origin[1];
      const dz = p[2] - origin[2];
      return [
        0.5 + (dx * u[0] + dy * u[1] + dz * u[2]) / su,
        0.5 + (dx * w[0] + dy * w[1] + dz * w[2]) / sv,
      ];
    };
  };

  // 主面的外凸：sin² 使边界处位移与斜率都为 0，接缝不会出现折痕。
  const dome = (u: number, v: number) => bulge * Math.sin(Math.PI * u) ** 2 * Math.sin(Math.PI * v) ** 2;
  const faceCells = bulge > 1e-9 ? Math.max(2, Math.min(segments, 4)) : 1;

  // 6 个面：无外凸时 1 格足够（解析法线恒定）；有外凸时细分并用数值法线。
  for (const sx of [-1, 1]) {
    patch(faceCells, faceCells, (u, v) => {
      const d = dome(u, v);
      return {
        p: [sx * (hx + d), -inner[1] + 2 * inner[1] * v, -inner[2] + 2 * inner[2] * u],
        n: [sx, 0, 0],
      };
    }, bulge > 1e-9, planarUv([sx, 0, 0], uvSpan, uvSpan, [sx * hx, 0, 0], [0, 0, 1]));
  }
  for (const sy of [-1, 1]) {
    patch(faceCells, faceCells, (u, v) => {
      const d = dome(u, v);
      return {
        p: [-inner[0] + 2 * inner[0] * u, sy * (hy + d), -inner[2] + 2 * inner[2] * v],
        n: [0, sy, 0],
      };
    }, bulge > 1e-9, planarUv([0, sy, 0], uvSpan, uvSpan, [0, sy * hy, 0], [1, 0, 0]));
  }
  for (const sz of [-1, 1]) {
    patch(faceCells, faceCells, (u, v) => {
      const d = dome(u, v);
      return {
        p: [-inner[0] + 2 * inner[0] * u, -inner[1] + 2 * inner[1] * v, sz * (hz + d)],
        n: [0, 0, sz],
      };
    }, bulge > 1e-9, planarUv([0, 0, sz], uvSpan, uvSpan, [0, 0, sz * hz], [1, 0, 0]));
  }

  // 12 条棱条：绕某轴的 90° 圆弧 × 一条直线段。
  for (const axis of [0, 1, 2] as const) {
    const pa = (axis + 1) % 3;
    const pb = (axis + 2) % 3;
    const eAxis: Triple = [axis === 0 ? 1 : 0, axis === 1 ? 1 : 0, axis === 2 ? 1 : 0];
    for (const sa of [-1, 1]) {
      for (const sb of [-1, 1]) {
        // 视线取棱条弧的中点法线（45°），u 沿轴向、v 沿弧向。
        const view: Triple = [0, 0, 0];
        view[pa] = sa * Math.SQRT1_2;
        view[pb] = sb * Math.SQRT1_2;
        // UV 原点取弧中点（45°）：让 UV 里 u/v 都能落到 [0,1] 中部。
        const stripOrigin: Triple = [0, 0, 0];
        stripOrigin[pa] = sa * (inner[pa] + radius * Math.SQRT1_2);
        stripOrigin[pb] = sb * (inner[pb] + radius * Math.SQRT1_2);
        patch(
          segments,
          1,
          (u, v) => {
            const t = u * HALF_PI;
            const ca = Math.cos(t);
            const sbv = Math.sin(t);
            const p: Triple = [0, 0, 0];
            const n: Triple = [0, 0, 0];
            p[pa] = sa * (inner[pa] + radius * ca);
            p[pb] = sb * (inner[pb] + radius * sbv);
            p[axis] = -inner[axis] + 2 * inner[axis] * v;
            n[pa] = sa * ca;
            n[pb] = sb * sbv;
            n[axis] = 0;
            return { p, n };
          },
          false,
          // 统一尺度：u 沿轴向、v 沿 90° 弧向，都用整盒 uvSpan（不再按 2×inner 与 radius·π/2 各归一）。
          planarUv(view, uvSpan, uvSpan, stripOrigin, eAxis),
        );
      }
    }
  }

  // 8 个角块：球面八分之一。
  // φ=90° 是参数化极点（所有 θ 收敛到同一点），整排留顶点会产生 2s 个零面积三角；
  // 这里最后一行直接收成 1 个极点顶点 + 扇形，既省三角也不留退化面。
  for (const sx of [-1, 1]) {
    for (const sy of [-1, 1]) {
      for (const sz of [-1, 1]) {
        const base = positions.length / 3;
        // 视线取角块对角线；八分之一球面相对它的张角 ≤54.7°，投影不会相切也不会重叠。
        // UV 尺度同样用整盒 uvSpan（不再按半径归一：角块是 3 mm 圆角也要和面用同一把尺）。
        const cornerUv = planarUv([sx, sy, sz], uvSpan, uvSpan, [sx * inner[0], sy * inner[1], sz * inner[2]]);
        const emit = (theta: number, phi: number): void => {
          const nx = sx * Math.cos(theta) * Math.cos(phi);
          const ny = sy * Math.sin(theta) * Math.cos(phi);
          const nz = sz * Math.sin(phi);
          const px = sx * inner[0] + radius * nx;
          const py = sy * inner[1] + radius * ny;
          const pz = sz * inner[2] + radius * nz;
          positions.push(px, py, pz);
          normals.push(nx, ny, nz);
          const uv = cornerUv([px, py, pz]);
          uvs.push(uv[0], uv[1]);
        };

        for (let j = 0; j < segments; j++) {
          const phi = (j / segments) * HALF_PI;
          for (let i = 0; i <= segments; i++) emit((i / segments) * HALF_PI, phi);
        }
        const pole = positions.length / 3;
        emit(0, HALF_PI);

        for (let j = 0; j < segments - 1; j++) {
          for (let i = 0; i < segments; i++) {
            const a = base + j * (segments + 1) + i;
            const b = a + 1;
            const c = a + (segments + 1);
            const d = c + 1;
            indices.push(a, b, d, a, d, c);
          }
        }
        const lastRow = base + (segments - 1) * (segments + 1);
        for (let i = 0; i < segments; i++) {
          indices.push(lastRow + i, lastRow + i + 1, pole);
        }
      }
    }
  }

  // 统一缠绕：凸体上三角形几何法线必须与解析法线同向。
  for (let i = 0; i < indices.length; i += 3) {
    const a = indices[i]!;
    const b = indices[i + 1]!;
    const c = indices[i + 2]!;
    const e1: Triple = [
      positions[b * 3]! - positions[a * 3]!,
      positions[b * 3 + 1]! - positions[a * 3 + 1]!,
      positions[b * 3 + 2]! - positions[a * 3 + 2]!,
    ];
    const e2: Triple = [
      positions[c * 3]! - positions[a * 3]!,
      positions[c * 3 + 1]! - positions[a * 3 + 1]!,
      positions[c * 3 + 2]! - positions[a * 3 + 2]!,
    ];
    const g: Triple = [
      e1[1] * e2[2] - e1[2] * e2[1],
      e1[2] * e2[0] - e1[0] * e2[2],
      e1[0] * e2[1] - e1[1] * e2[0],
    ];
    const sum: Triple = [
      normals[a * 3]! + normals[b * 3]! + normals[c * 3]!,
      normals[a * 3 + 1]! + normals[b * 3 + 1]! + normals[c * 3 + 1]!,
      normals[a * 3 + 2]! + normals[b * 3 + 2]! + normals[c * 3 + 2]!,
    ];
    if (g[0] * sum[0] + g[1] * sum[1] + g[2] * sum[2] < 0) {
      indices[i + 1] = c;
      indices[i + 2] = b;
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  if (options.pivot === "bottom") geometry.translate(0, height / 2, 0);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

/** 圆角盒的三角数上限（用于预算估算，不作为实际统计）。 */
export function roundedBoxTriangleCount(segments: number): number {
  const s = Math.max(1, Math.min(Math.round(segments), 8));
  return 12 + 16 * s + 16 * s * s;
}
