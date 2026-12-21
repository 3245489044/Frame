/**
 * 挤出（extrude）几何 —— three 适配器层。
 *
 * 纯计算侧只给 2D 轮廓（contour.ts）；本模块把轮廓沿 +Z 拉成带厚度的实心网格，
 * 生成前后盖面 + 侧壁 + 解析法线。孔环以三角扇暂不支持（v1 只做单外环实心挤出），
 * 有孔轮廓由校验层报错，适配器不静默丢孔。
 */

import * as THREE from "three";
import type { BuilderParams } from "scene-framework";
import type { ContourPoint } from "scene-framework";
import { parseContourPoints, validateContour } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { readNumberSoft } from "../params/validate.js";

/**
 * 简单多边形三角化（耳切法）。
 *
 * 扇形三角只对凸轮廓成立：凹轮廓（驾驶室前脸、挡泥板、船艏）用扇形会漏盖，
 * 缺口处的洞还会让盖面法线算错。耳切对任意简单多边形成立，代价是 O(n²)，
 * 轮廓点数几十量级可以忽略。
 */
function earClipRing(points: readonly ContourPoint[]): number[] {
  const n = points.length;
  if (n < 3) return [];
  const xs = points.map((p) => p[0]);
  const ys = points.map((p) => p[1]);
  // 统一成逆时针（耳切要求顶点按 CCW 排列；轮廓写反了会把耳朵切到外面去）。
  let area = 0;
  for (let i = 0; i < n; i++) {
    const j = (i + 1) % n;
    area += xs[i]! * ys[j]! - xs[j]! * ys[i]!;
  }
  let order = area >= 0 ? [...Array(n).keys()] : [...Array(n).keys()].reverse();
  // 容差按轮廓尺度归一：阶梯剖面等轮廓上常有「设计上共线」的顶点（各级踏步外角都在同一条斜线上），
  // 浮点噪声下三点叉积是 1e-17 量级而非严格 0，精确判零会把它当合法耳朵切出零面积三角，
  // 量化进 GLB 后就是退化三角（geom-degenerate 门禁直接拦）。先剔除共线冗余顶点再耳切。
  let scale = 1e-6;
  for (const p of points) scale = Math.max(scale, Math.abs(p[0]), Math.abs(p[1]));
  const eps = scale * scale * 1e-9;

  const pointAt = (index: number): ContourPoint => points[index]!;
  const crossAt = (a: number, b: number, c: number): number => {
    const pa = pointAt(a);
    const pb = pointAt(b);
    const pc = pointAt(c);
    return (pb[0] - pa[0]) * (pc[1] - pa[1]) - (pb[1] - pa[1]) * (pc[0] - pa[0]);
  };
  const inside = (p: ContourPoint, a: ContourPoint, b: ContourPoint, c: ContourPoint): boolean => {
    const d1 = (p[0] - b[0]) * (a[1] - b[1]) - (a[0] - b[0]) * (p[1] - b[1]);
    const d2 = (p[0] - c[0]) * (b[1] - c[1]) - (b[0] - c[0]) * (p[1] - c[1]);
    const d3 = (p[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (p[1] - a[1]);
    const hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
    const hasPos = d1 > 0 || d2 > 0 || d3 > 0;
    return !(hasNeg && hasPos);
  };

  let pruned = true;
  while (pruned && order.length > 3) {
    pruned = false;
    for (let i = 0; i < order.length; i++) {
      const ia = order[(i + order.length - 1) % order.length]!;
      const ib = order[i]!;
      const ic = order[(i + 1) % order.length]!;
      if (Math.abs(crossAt(ia, ib, ic)) <= eps) {
        order.splice(i, 1);
        pruned = true;
        break;
      }
    }
  }

  const list = [...order];
  const out: number[] = [];
  let guard = 0;
  while (list.length > 3 && guard++ < n * n) {
    let clipped = false;
    for (let i = 0; i < list.length; i++) {
      const ia = list[(i + list.length - 1) % list.length]!;
      const ib = list[i]!;
      const ic = list[(i + 1) % list.length]!;
      if (crossAt(ia, ib, ic) <= eps) continue; // 凹角或共线点不能当耳朵
      let blocked = false;
      for (const other of list) {
        if (other === ia || other === ib || other === ic) continue;
        if (inside(pointAt(other), pointAt(ia), pointAt(ib), pointAt(ic))) { blocked = true; break; }
      }
      if (blocked) continue;
      out.push(ia, ib, ic);
      list.splice(i, 1);
      clipped = true;
      break;
    }
    if (!clipped) break; // 自交轮廓：剩下的交给上层校验，不硬凑三角
  }
  if (list.length === 3 && crossAt(list[0]!, list[1]!, list[2]!) > eps) out.push(list[0]!, list[1]!, list[2]!);
  return out;
}

/**
 * 轮廓挤出。参数：
 * - `outline`: [[x,y],...] 外环点列（局部 XY 平面，顺逆时针都行）
 * - `depth`: 挤出厚度（沿 +Z，米）
 * - `bevel`: 端部倒角半径（0 = 直切；v1 先做直切，倒角预留参数位）
 */
export function extrudeGeometry(params: BuilderParams): THREE.BufferGeometry {
  const outline = parseContourPoints(params["outline"]);
  if (!outline || outline.length < 3) {
    throw new SceneBakeError("props/param-invalid", "extrude.outline 必须是至少 3 个 [x,y] 的数组", { value: params["outline"] });
  }
  const depth = readNumberSoft(params, "depth", 0.1, 1e-4, 400);
  const bevel = readNumberSoft(params, "bevel", 0, 0, 0.2);

  const contour = { outer: { points: outline }, holes: [] };
  const issues = validateContour(contour);
  const errors = issues.filter((issue) => issue.severity === "error");
  if (errors.length > 0) {
    throw new SceneBakeError("props/contour-invalid", errors[0].message, { issues });
  }
  if (bevel > 1e-9) {
    // 倒角挤出留待第二版；先显式拒绝，避免静默退化成直切。
    throw new SceneBakeError("props/contour-unsupported", "extrude 倒角（bevel）暂未支持", { bevel });
  }
  const n = outline.length;
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];

  // 前后两层顶点：前层 z=0，后层 z=depth。
  for (const [x, y] of outline) {
    positions.push(x, y, 0);
    normals.push(0, 0, 1);
    uvs.push(x, y);
  }
  for (const [x, y] of outline) {
    positions.push(x, y, depth);
    normals.push(0, 0, -1);
    uvs.push(x, y);
  }

  // 盖面：耳切三角化（凹轮廓也成立），前后盖共用一个三角序列、索引错开一层。
  const capTris = earClipRing(outline);
  if (capTris.length === 0) {
    throw new SceneBakeError("props/contour-invalid", "extrude.outline 无法三角化（自交或退化）", { outline });
  }
  for (let t = 0; t < capTris.length; t += 3) {
    indices.push(capTris[t]!, capTris[t + 1]!, capTris[t + 2]!); // 前盖（+Z）
    indices.push(n + capTris[t + 2]!, n + capTris[t + 1]!, n + capTris[t]!); // 后盖（-Z）
  }

  // 侧壁：每边一个四边形，法线沿轮廓边的水平外法向。
  for (let i = 0; i < n; i++) {
    const j = (i + 1) % n;
    const [x1, y1] = outline[i] as ContourPoint;
    const [x2, y2] = outline[j] as ContourPoint;
    const edgeX = x2 - x1;
    const edgeY = y2 - y1;
    const length = Math.hypot(edgeX, edgeY) || 1;
    // 逆时针轮廓的外法向 = (edgeY, -edgeX)/length。
    const nx = edgeY / length;
    const ny = -edgeX / length;

    const base = positions.length / 3;
    positions.push(x1, y1, 0, x2, y2, 0, x2, y2, depth, x1, y1, depth);
    for (let k = 0; k < 4; k++) normals.push(nx, ny, 0);
    uvs.push(0, 0, length, 0, length, depth, 0, depth);
    indices.push(base, base + 1, base + 2, base, base + 2, base + 3);
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

