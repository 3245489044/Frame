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
import { SceneBakeError } from "../errors.js";

function num(params: BuilderParams, key: string, fallback: number, min: number, max: number): number {
  const value = params[key];
  if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
  if (value < min || value > max) {
    throw new SceneBakeError("props/param-invalid", `参数 ${key}=${value} 超出 [${min}, ${max}]`, { key, value });
  }
  return value;
}

/**
 * 轮廓挤出。参数：
 * - `outline`: [[x,y],...] 外环点列（局部 XY 平面）
 * - `depth`: 挤出厚度（沿 +Z，米）
 * - `bevel`: 端部倒角半径（0 = 直切；v1 先做直切，倒角预留参数位）
 */
export function extrudeGeometry(params: BuilderParams): THREE.BufferGeometry {
  const outline = parseContourPoints(params["outline"]);
  if (!outline || outline.length < 3) {
    throw new SceneBakeError("props/param-invalid", "extrude.outline 必须是至少 3 个 [x,y] 的数组", { value: params["outline"] });
  }
  const depth = num(params, "depth", 0.1, 1e-4, 40);
  const bevel = num(params, "bevel", 0, 0, 0.2);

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

  // 盖面：用扇形三角（轮廓为凸/凹简单多边形；凹多边形扇形可能漏盖，交由后续三角剖分替换）。
  for (let i = 1; i < n - 1; i++) {
    indices.push(0, i, i + 1); // 前盖（+Z）
    indices.push(n, n + i + 1, n + i); // 后盖（-Z）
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
