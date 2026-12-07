/**
 * 切线（tangent）生成 —— 引擎无关纯计算。
 *
 * 用途：glTF / 切线空间法线贴图需要每顶点的切线 T（与法线 N、副切线 B 构成 TBN 基）。
 * 这里从 position / normal / uv / index 直接求出单位切线，输出 VEC4（x,y,z,w），
 * w 约定副切线方向 = sign(cross(N, T) · B)，three.js 按 glTF 约定重建 B = N × T × w。
 *
 * 纯函数纪律：不创建 THREE 对象、不依赖 DOM；输入全部为定长数组，输出可复现。
 * 退化三角形（零面积）或缺 UV 时对应切线退化为 (1,0,0,1)，不抛错——切线只影响法线贴图，
 * 不影响几何本身；门禁可据此另行报告。
 */

/** 输入：逐顶点位置/法线/UV 与索引三角形表。 */
export interface TangentSource {
  readonly positions: ArrayLike<number>;
  readonly normals: ArrayLike<number>;
  readonly uvs: ArrayLike<number> | null;
  readonly indices: ArrayLike<number>;
}

/** 输出：每顶点 4 分量 [tx, ty, tz, tw]，与顶点数等长。 */
export interface TangentResult {
  readonly tangents: Float32Array;
  readonly vertexCount: number;
}

function sub(a: ArrayLike<number>, ai: number, b: ArrayLike<number>, bi: number): [number, number, number] {
  return [a[ai] - b[bi], a[ai + 1] - b[bi + 1], a[ai + 2] - b[bi + 2]];
}

function cross(a: readonly number[], b: readonly number[]): [number, number, number] {
  return [
    a[1] * b[2] - a[2] * b[1],
    a[2] * b[0] - a[0] * b[2],
    a[0] * b[1] - a[1] * b[0],
  ];
}

function dot(a: readonly number[], b: readonly number[]): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

function normalize3(x: number, y: number, z: number): [number, number, number] {
  const length = Math.hypot(x, y, z);
  if (length < 1e-12) return [1, 0, 0];
  return [x / length, y / length, z / length];
}

/**
 * 按镜像空间切线算法（Luke Thompson 经典解法）累加每个三角形对三条边切线的贡献。
 * 顶点切线 = 所参与三角形贡献的向量和，最后投影到法线切平面并归一化。
 */
export function computeTangents(source: TangentSource): TangentResult {
  const vertexCount = source.positions.length / 3;
  const tangentX = new Float32Array(vertexCount);
  const tangentY = new Float32Array(vertexCount);
  const tangentZ = new Float32Array(vertexCount);
  const hasUv = source.uvs !== null && source.uvs.length === vertexCount * 2;

  const indices = source.indices;
  for (let tri = 0; tri + 2 < indices.length; tri += 3) {
    const i0 = indices[tri];
    const i1 = indices[tri + 1];
    const i2 = indices[tri + 2];

    const [dx1, dy1, dz1] = sub(source.positions, i1 * 3, source.positions, i0 * 3);
    const [dx2, dy2, dz2] = sub(source.positions, i2 * 3, source.positions, i0 * 3);

    let du1 = 0;
    let dv1 = 0;
    let du2 = 0;
    let dv2 = 0;
    if (hasUv) {
      du1 = source.uvs![i1 * 2] - source.uvs![i0 * 2];
      dv1 = source.uvs![i1 * 2 + 1] - source.uvs![i0 * 2 + 1];
      du2 = source.uvs![i2 * 2] - source.uvs![i0 * 2];
      dv2 = source.uvs![i2 * 2 + 1] - source.uvs![i0 * 2 + 1];
    }

    // 行列式：UV 平面到位置平面的局部缩放；近似 0 说明该三角形 UV 退化，取几何切向兜底。
    const determinant = du1 * dv2 - du2 * dv1;
    let tx: number;
    let ty: number;
    let tz: number;
    if (Math.abs(determinant) > 1e-10) {
      const inv = 1 / determinant;
      tx = (dx1 * dv2 - dx2 * dv1) * inv;
      ty = (dy1 * dv2 - dy2 * dv1) * inv;
      tz = (dz1 * dv2 - dz2 * dv1) * inv;
    } else {
      // 无 UV 或退化：用第一条边方向作为切线候选，后续再投影到法线切平面。
      tx = dx1;
      ty = dy1;
      tz = dz1;
    }

    for (const index of [i0, i1, i2]) {
      tangentX[index] += tx;
      tangentY[index] += ty;
      tangentZ[index] += tz;
    }
  }

  const tangents = new Float32Array(vertexCount * 4);
  for (let index = 0; index < vertexCount; index++) {
    const nx = source.normals[index * 3];
    const ny = source.normals[index * 3 + 1];
    const nz = source.normals[index * 3 + 2];

    let tx = tangentX[index];
    let ty = tangentY[index];
    let tz = tangentZ[index];

    if (Math.hypot(tx, ty, tz) < 1e-12) {
      // 未被任何三角形引用（孤立顶点）：给一个与法线垂直的兜底方向。
      const [ox, oy, oz] = normalize3(1, 0, 0);
      tx = ox - nx * (ox * nx + oy * ny + oz * nz);
      ty = oy - ny * (ox * nx + oy * ny + oz * nz);
      tz = oz - nz * (ox * nx + oy * ny + oz * nz);
    }

    // Gram-Schmidt：T' = T - N(T·N)，去掉沿法线的分量，再归一化。
    const projection = tx * nx + ty * ny + tz * nz;
    tx -= projection * nx;
    ty -= projection * ny;
    tz -= projection * nz;
    const [ux, uy, uz] = normalize3(tx, ty, tz);

    // 副切线方向符号：B = N × T；w = +1 表示 B 与 cross(N,T) 同向。
    const [bx, by, bz] = cross([nx, ny, nz], [ux, uy, uz]);
    const handedness = dot([bx, by, bz], [ux, uy, uz]) >= 0 ? 1 : -1;

    tangents[index * 4] = ux;
    tangents[index * 4 + 1] = uy;
    tangents[index * 4 + 2] = uz;
    tangents[index * 4 + 3] = handedness;
  }

  return { tangents, vertexCount };
}
