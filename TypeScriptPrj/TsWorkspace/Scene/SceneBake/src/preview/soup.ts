/**
 * 三角汤：把解析后的 GLB 展开成世界空间三角形列表，供预览与几何门禁共用。
 * 法线与位置一起变换；材质基色作为着色 tint（低分辨率下靠它区分部件）。
 *
 * 同时带上 UV 与「每个三角该用哪个表面预设」——预览按预留声明逐像素求值，
 * 于是贴图（引擎里走内嵌 PNG）与预览走的是同一份图案定义。
 */

import { SURFACE_PRESETS, type SurfaceFn } from "scene-framework";
import type { ParsedGlb } from "../glb/parse.js";
import { transformDirection, transformPoint } from "../glb/parse.js";

export interface TriSoup {
  /** 每三角 9 个分量（3 顶点 × xyz）。 */
  readonly positions: Float32Array;
  /** 每三角 9 个分量（3 顶点 × xyz）。 */
  readonly normals: Float32Array;
  /** 每三角 6 个分量（3 顶点 × uv）。无 UV 时为全 0。 */
  readonly uvs: Float32Array;
  /** 每三角 3 个分量（线性基色）。 */
  readonly tints: Float32Array;
  /** 每三角一个表面函数下标；-1 表示该件无表面预设（纯基色）。 */
  readonly surfaceOfTriangle: Int32Array;
  /** 表面函数表（由材质 extras 解析出的预设实例）。 */
  readonly surfaces: readonly SurfaceFn[];
  readonly triangleCount: number;
  readonly bounds: { min: readonly [number, number, number]; max: readonly [number, number, number] };
}

export function buildTriangleSoup(parsed: ParsedGlb): TriSoup {
  let triangleEstimate = 0;
  for (const node of parsed.nodes) {
    if (node.meshIndex === undefined) continue;
    const mesh = parsed.meshes[node.meshIndex];
    if (!mesh) continue;
    triangleEstimate += mesh.indices.length / 3;
  }

  const positions = new Float32Array(triangleEstimate * 9);
  const normals = new Float32Array(triangleEstimate * 9);
  const uvs = new Float32Array(triangleEstimate * 6);
  const tints = new Float32Array(triangleEstimate * 3);
  const surfaceOfTriangle = new Int32Array(triangleEstimate);

  // 材质 → 表面函数。同一材质只实例化一次（预设工厂会给闭包捕获参数）。
  const surfaceIndexByMaterial = new Map<number, number>();
  const surfaces: SurfaceFn[] = [];
  const materialDocs = parsed.doc.materials ?? [];
  for (let materialIndex = 0; materialIndex < materialDocs.length; materialIndex++) {
    const decl = materialDocs[materialIndex] as { extras?: { surface?: { preset?: string; params?: Record<string, unknown> } } };
    const surface = decl?.extras?.surface;
    const factory = surface?.preset ? SURFACE_PRESETS[surface.preset] : undefined;
    if (!factory) {
      surfaceIndexByMaterial.set(materialIndex, -1);
      continue;
    }
    surfaceIndexByMaterial.set(materialIndex, surfaces.push(factory(surface?.params ?? {})) - 1);
  }

  const min: [number, number, number] = [Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY];
  const max: [number, number, number] = [Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY];

  let triangle = 0;
  for (const node of parsed.nodes) {
    if (node.meshIndex === undefined) continue;
    const mesh = parsed.meshes[node.meshIndex];
    if (!mesh) continue;

    const material = parsed.doc.materials?.[mesh.materialIndex];
    const base = material?.pbrMetallicRoughness?.baseColorFactor ?? [1, 1, 1, 1];
    const tintR = base[0] ?? 1;
    const tintG = base[1] ?? 1;
    const tintB = base[2] ?? 1;
    const surfaceIndex = surfaceIndexByMaterial.get(mesh.materialIndex) ?? -1;

    for (let index = 0; index < mesh.indices.length; index += 3) {
      let colorR = 0;
      let colorG = 0;
      let colorB = 0;
      for (let corner = 0; corner < 3; corner++) {
        const vertex = mesh.indices[index + corner];
        const px = mesh.positions[vertex * 3];
        const py = mesh.positions[vertex * 3 + 1];
        const pz = mesh.positions[vertex * 3 + 2];
        const world = transformPoint(node.matrix, px, py, pz);
        const at = triangle * 9 + corner * 3;
        positions[at] = world[0];
        positions[at + 1] = world[1];
        positions[at + 2] = world[2];
        for (let axis = 0; axis < 3; axis++) {
          if (world[axis] < min[axis]) min[axis] = world[axis];
          if (world[axis] > max[axis]) max[axis] = world[axis];
        }

        if (mesh.normals) {
          const nx = mesh.normals[vertex * 3];
          const ny = mesh.normals[vertex * 3 + 1];
          const nz = mesh.normals[vertex * 3 + 2];
          const normal = transformDirection(node.matrix, nx, ny, nz);
          normals[at] = normal[0];
          normals[at + 1] = normal[1];
          normals[at + 2] = normal[2];
        } else {
          normals[at] = 0;
          normals[at + 1] = 1;
          normals[at + 2] = 0;
        }
        if (mesh.uvs) {
          const uvAt = triangle * 6 + corner * 2;
          uvs[uvAt] = mesh.uvs[vertex * 2];
          uvs[uvAt + 1] = mesh.uvs[vertex * 2 + 1];
        }
        if (mesh.colors) {
          colorR += mesh.colors[vertex * 3];
          colorG += mesh.colors[vertex * 3 + 1];
          colorB += mesh.colors[vertex * 3 + 2];
        }
      }
      // 顶点色按 glTF 规则乘到 baseColor 上；预览逐三角着色，取三顶点平均即可。
      const hasColor = mesh.colors !== null;
      tints[triangle * 3] = tintR * (hasColor ? colorR / 3 : 1);
      tints[triangle * 3 + 1] = tintG * (hasColor ? colorG / 3 : 1);
      tints[triangle * 3 + 2] = tintB * (hasColor ? colorB / 3 : 1);
      surfaceOfTriangle[triangle] = surfaceIndex;
      triangle++;
    }
  }

  if (triangle === 0) {
    min[0] = 0;
    min[1] = 0;
    min[2] = 0;
    max[0] = 0;
    max[1] = 0;
    max[2] = 0;
  }

  return {
    positions,
    normals,
    uvs,
    tints,
    surfaceOfTriangle,
    surfaces,
    triangleCount: triangle,
    bounds: { min, max },
  };
}
