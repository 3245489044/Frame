// GLB 读取器 —— 零依赖，只做「把网格变成世界坐标的顶点 + 索引」这一件事。
//
// 为什么自己写而不是引 three：评判框架要被烘焙流水线直接调用，多一个依赖就多一处版本
// 冲突；而且评判只需要 POSITION / indices / NORMAL，不需要渲染器。
//
// 支持的子集（足够覆盖 SceneBake 的产物，也覆盖常见导出器）：
//   · glTF 2.0 二进制容器（GLB），单 BIN chunk
//   · accessor 组件类型 5126(float) / 5125(uint32) / 5123(uint16) / 5121(uint8)
//   · byteStride（交错缓冲）；非交错缓冲 stride 取元素字节宽
//   · 节点变换：matrix 或 TRS，逐级相乘下发到网格
// 不支持：稀疏 accessor、draco/meshopt 压缩、morph target。

const GLB_MAGIC = 0x46546c67; // 'glTF'

const COMP = {
  5120: { size: 1, read: (dv, o) => dv.getInt8(o), norm: (v) => Math.max(v / 127, -1) },
  5121: { size: 1, read: (dv, o) => dv.getUint8(o), norm: (v) => v / 255 },
  5122: { size: 2, read: (dv, o) => dv.getInt16(o, true), norm: (v) => Math.max(v / 32767, -1) },
  5123: { size: 2, read: (dv, o) => dv.getUint16(o, true), norm: (v) => v / 65535 },
  5125: { size: 4, read: (dv, o) => dv.getUint32(o, true), norm: (v) => v },
  5126: { size: 4, read: (dv, o) => dv.getFloat32(o, true), norm: (v) => v },
};

const TYPE_N = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4, MAT2: 4, MAT3: 9, MAT4: 16 };

function readChunks(buf) {
  const dv = new DataView(buf.buffer, buf.byteOffset, buf.byteLength);
  if (dv.getUint32(0, true) !== GLB_MAGIC) throw new Error("不是 GLB：magic 不匹配");
  const version = dv.getUint32(4, true);
  if (version !== 2) throw new Error(`只支持 glTF 2.0，实际 ${version}`);
  let off = 12;
  let json = null;
  let bin = null;
  while (off < buf.byteLength) {
    const len = dv.getUint32(off, true);
    const type = dv.getUint32(off + 4, true);
    const body = buf.subarray(off + 8, off + 8 + len);
    if (type === 0x4e4f534a) json = JSON.parse(new TextDecoder().decode(body));
    else if (type === 0x004e4942) bin = body;
    off += 8 + len + ((4 - (len % 4)) % 4);
  }
  if (!json) throw new Error("GLB 缺少 JSON chunk");
  return { json, bin };
}

function readAccessor(gltf, bin, index) {
  const acc = gltf.accessors[index];
  const comp = COMP[acc.componentType];
  if (!comp) throw new Error(`不支持的组件类型 ${acc.componentType}`);
  const n = TYPE_N[acc.type];
  if (!n) throw new Error(`不支持的 type ${acc.type}`);
  const view = gltf.bufferViews[acc.bufferView];
  if (!view) throw new Error(`accessor ${index} 没有 bufferView（稀疏访问器未实现）`);
  const base = (view.byteOffset ?? 0) + (acc.byteOffset ?? 0);
  const stride = view.byteStride ?? comp.size * n;
  const out = new Float64Array(acc.count * n);
  const dv = new DataView(bin.buffer, bin.byteOffset, bin.byteLength);
  const norm = acc.normalized === true;
  for (let i = 0; i < acc.count; i++) {
    const rowOff = base + i * stride;
    for (let c = 0; c < n; c++) {
      const v = comp.read(dv, rowOff + c * comp.size);
      out[i * n + c] = norm ? comp.norm(v) : v;
    }
  }
  return { data: out, n, count: acc.count };
}

// ── 4×4 列主序矩阵（与 glTF 一致）──
const I4 = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

function mul(a, b) {
  const o = new Array(16);
  for (let c = 0; c < 4; c++) {
    for (let r = 0; r < 4; r++) {
      let s = 0;
      for (let k = 0; k < 4; k++) s += a[k * 4 + r] * b[c * 4 + k];
      o[c * 4 + r] = s;
    }
  }
  return o;
}

function trsMatrix(node) {
  if (Array.isArray(node.matrix) && node.matrix.length === 16) return node.matrix.slice();
  const t = node.translation ?? [0, 0, 0];
  const r = node.rotation ?? [0, 0, 0, 1];
  const s = node.scale ?? [1, 1, 1];
  const [x, y, z, w] = r;
  const x2 = x + x, y2 = y + y, z2 = z + z;
  const xx = x * x2, xy = x * y2, xz = x * z2;
  const yy = y * y2, yz = y * z2, zz = z * z2;
  const wx = w * x2, wy = w * y2, wz = w * z2;
  return [
    (1 - (yy + zz)) * s[0], (xy + wz) * s[0], (xz - wy) * s[0], 0,
    (xy - wz) * s[1], (1 - (xx + zz)) * s[1], (yz + wx) * s[1], 0,
    (xz + wy) * s[2], (yz - wx) * s[2], (1 - (xx + yy)) * s[2], 0,
    t[0], t[1], t[2], 1,
  ];
}

function apply(m, x, y, z) {
  return [
    m[0] * x + m[4] * y + m[8] * z + m[12],
    m[1] * x + m[5] * y + m[9] * z + m[13],
    m[2] * x + m[6] * y + m[10] * z + m[14],
  ];
}

/**
 * 读取 GLB，把所有网格烘焙成一张**全局**顶点表 + 索引表。
 *
 * 每个网格记录 `firstVertex / vertexCount / firstIndex / indexCount`，
 * 供拓扑测量器区分「跨网格的贴合」与「同网格的自交」——这两件事的判定完全不同。
 */
export function loadGlb(path, fs) {
  const buf = fs.readFileSync(path);
  const { json, bin } = readChunks(buf);
  if (!bin) throw new Error("GLB 缺少 BIN chunk");

  const positions = [];
  const indices = [];
  const meshes = [];
  let vertexCount = 0;
  let indexCount = 0;

  const scene = json.scenes?.[json.scene ?? 0];
  const roots = scene?.nodes ?? json.nodes.map((_, i) => i);

  const walk = (nodeIndex, parentM) => {
    const node = json.nodes[nodeIndex];
    const m = mul(parentM, trsMatrix(node));
    if (node.mesh !== undefined) {
      const mesh = json.meshes[node.mesh];
      for (const prim of mesh.primitives) {
        if (prim.mode !== undefined && prim.mode !== 4) continue; // 只要三角形
        const posAcc = prim.attributes?.POSITION;
        if (posAcc === undefined) continue;
        const pos = readAccessor(json, bin, posAcc);
        const firstVertex = vertexCount;
        for (let i = 0; i < pos.count; i++) {
          const [x, y, z] = apply(m, pos.data[i * 3], pos.data[i * 3 + 1], pos.data[i * 3 + 2]);
          positions.push(x, y, z);
        }
        vertexCount += pos.count;

        const firstIndex = indexCount;
        if (prim.indices !== undefined) {
          const idx = readAccessor(json, bin, prim.indices);
          for (let i = 0; i < idx.count; i++) indices.push(firstVertex + idx.data[i]);
          indexCount += idx.count;
        } else {
          for (let i = 0; i < pos.count; i++) indices.push(firstVertex + i);
          indexCount += pos.count;
        }

        meshes.push({
          name: mesh.name ?? node.name ?? `mesh${meshes.length}`,
          material: json.materials?.[prim.material]?.name ?? null,
          firstVertex,
          vertexCount: pos.count,
          firstIndex,
          indexCount: indexCount - firstIndex,
          triangleCount: (indexCount - firstIndex) / 3,
        });
      }
    }
    for (const child of node.children ?? []) walk(child, m);
  };
  for (const r of roots) walk(r, I4);

  return {
    path,
    byteLength: buf.byteLength,
    positions: Float64Array.from(positions),
    indices: Uint32Array.from(indices),
    meshes,
    vertexCount,
    indexCount,
    triangleCount: indexCount / 3,
    materialCount: json.materials?.length ?? 0,
    textureCount: json.textures?.length ?? 0,
    nodeCount: json.nodes?.length ?? 0,
    gltf: json,
  };
}
