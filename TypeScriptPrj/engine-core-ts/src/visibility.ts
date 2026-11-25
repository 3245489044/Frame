/**
 * 可见性剔除：视锥 6 平面 + 半径球 + 垂直区间，按距离升序返回区块索引。
 *
 * 与 C# `MathematicalAlgorithms.Culling.Frustum` / `CameraMath` 同一口径：
 * - yaw=0 朝 +X，pitch>0 抬头；
 * - forward = (cos yaw·cos pitch, sin pitch, sin yaw·cos pitch)；
 * - right = normalize(forward × 世界 Up)，up = right × forward（左手基）；
 * - 平面内部判据 `n·p >= D`（法线朝内）。
 *
 * 半径球以**区块中心**计距（与 C# 流式 MaxDistance 口径一致），距离排序同源。
 * 坐标单位 cm；返回值为区块索引（floor(世界坐标 / chunkSizeCm)）。
 */

export interface CameraPose {
  x: number;
  y: number;
  z: number;
  /** 弧度；0 朝 +X。 */
  yaw: number;
  /** 弧度；>0 抬头。 */
  pitch: number;
  /** 垂直 FOV，弧度，必须落在 (0, π)。 */
  fovY: number;
  /** 宽高比，必须 > 0。 */
  aspect: number;
}

export interface ChunkIndex {
  x: number;
  y: number;
  z: number;
}

interface Vec3 {
  x: number;
  y: number;
  z: number;
}

interface Plane {
  nx: number;
  ny: number;
  nz: number;
  d: number;
}

const WORLD_UP: Vec3 = { x: 0, y: 1, z: 0 };

/** 平面/AABB 判定的保守容差（cm）：边界接触算可见，避免接缝漏块。 */
const BOUNDARY_EPSILON = 1e-6;

function requireFinite(value: number, name: string): void {
  if (!Number.isFinite(value)) {
    throw new Error(`visibleChunks: ${name} 必须是有限数，实际 ${value}`);
  }
}

function cross(a: Vec3, b: Vec3): Vec3 {
  return {
    x: a.y * b.z - a.z * b.y,
    y: a.z * b.x - a.x * b.z,
    z: a.x * b.y - a.y * b.x,
  };
}

function dot(a: Vec3, b: Vec3): number {
  return a.x * b.x + a.y * b.y + a.z * b.z;
}

function add(a: Vec3, b: Vec3): Vec3 {
  return { x: a.x + b.x, y: a.y + b.y, z: a.z + b.z };
}

function sub(a: Vec3, b: Vec3): Vec3 {
  return { x: a.x - b.x, y: a.y - b.y, z: a.z - b.z };
}

function scale(a: Vec3, k: number): Vec3 {
  return { x: a.x * k, y: a.y * k, z: a.z * k };
}

function normalize(a: Vec3, what: string): Vec3 {
  const length = Math.hypot(a.x, a.y, a.z);
  if (length < 1e-12) {
    throw new Error(`visibleChunks: ${what} 退化为零向量（相机姿态非法）`);
  }
  return { x: a.x / length, y: a.y / length, z: a.z / length };
}

/** 过点、法线朝内的平面：内部判据 `n·p >= d`。 */
function planeThrough(point: Vec3, normal: Vec3): Plane {
  const n = normalize(normal, '视锥平面');
  return { nx: n.x, ny: n.y, nz: n.z, d: dot(n, point) };
}

/** AABB 是否完全落在平面外侧（外侧 = `n·p < d` 对所有点成立）。 */
function outsidePlane(
  plane: Plane,
  minX: number, minY: number, minZ: number,
  maxX: number, maxY: number, maxZ: number,
): boolean {
  const px = plane.nx >= 0 ? maxX : minX;
  const py = plane.ny >= 0 ? maxY : minY;
  const pz = plane.nz >= 0 ? maxZ : minZ;
  return plane.nx * px + plane.ny * py + plane.nz * pz < plane.d - BOUNDARY_EPSILON;
}

function buildBasis(yaw: number, pitch: number): { forward: Vec3; right: Vec3; up: Vec3 } {
  const cosPitch = Math.cos(pitch);
  const forward: Vec3 = {
    x: Math.cos(yaw) * cosPitch,
    y: Math.sin(pitch),
    z: Math.sin(yaw) * cosPitch,
  };

  let right = cross(forward, WORLD_UP);
  if (Math.hypot(right.x, right.y, right.z) < 1e-12) {
    // 垂直仰俯时 forward ∥ Up，与 C# 同口径取 +Z 作为右向。
    right = { x: 0, y: 0, z: 1 };
  } else {
    right = normalize(right, '相机右向');
  }

  return { forward, right, up: normalize(cross(right, forward), '相机上向') };
}

/**
 * 可见区块索引，按区块中心距离升序（同距按 x,y,z 字典序，保证确定性）。
 * 无可见区块时返回空数组，不抛错；参数非法时显式抛错。
 */
export function visibleChunks(
  pose: CameraPose,
  maxDistanceCm: number,
  chunkSizeCm: number,
  verticalRange: { minY: number; maxY: number },
): Array<{ x: number; y: number; z: number }> {
  requireFinite(pose.x, 'pose.x');
  requireFinite(pose.y, 'pose.y');
  requireFinite(pose.z, 'pose.z');
  requireFinite(pose.yaw, 'pose.yaw');
  requireFinite(pose.pitch, 'pose.pitch');
  requireFinite(pose.fovY, 'pose.fovY');
  requireFinite(pose.aspect, 'pose.aspect');
  requireFinite(maxDistanceCm, 'maxDistanceCm');
  requireFinite(chunkSizeCm, 'chunkSizeCm');
  requireFinite(verticalRange.minY, 'verticalRange.minY');
  requireFinite(verticalRange.maxY, 'verticalRange.maxY');

  if (!(pose.fovY > 0) || !(pose.fovY < Math.PI)) {
    throw new Error(`visibleChunks: fovY 必须落在 (0, π)，实际 ${pose.fovY}`);
  }
  if (!(pose.aspect > 0)) {
    throw new Error(`visibleChunks: aspect 必须为正，实际 ${pose.aspect}`);
  }
  if (!(maxDistanceCm >= 0)) {
    throw new Error(`visibleChunks: maxDistanceCm 不能为负，实际 ${maxDistanceCm}`);
  }
  if (!(chunkSizeCm > 0)) {
    throw new Error(`visibleChunks: chunkSizeCm 必须为正，实际 ${chunkSizeCm}`);
  }
  if (!(verticalRange.minY <= verticalRange.maxY)) {
    throw new Error(
      `visibleChunks: verticalRange.minY 不能大于 maxY（${verticalRange.minY} > ${verticalRange.maxY}）`,
    );
  }

  const { forward, right, up } = buildBasis(pose.yaw, pose.pitch);
  const eye: Vec3 = { x: pose.x, y: pose.y, z: pose.z };

  const tanV = Math.tan(pose.fovY * 0.5);
  const tanH = tanV * pose.aspect;
  const planes: Plane[] = [
    planeThrough(eye, cross(sub(forward, scale(right, tanH)), up)),
    planeThrough(eye, cross(up, add(forward, scale(right, tanH)))),
    planeThrough(eye, cross(right, sub(forward, scale(up, tanV)))),
    planeThrough(eye, cross(add(forward, scale(up, tanV)), right)),
    planeThrough(eye, forward),
    planeThrough(add(eye, scale(forward, maxDistanceCm)), scale(forward, -1)),
  ];

  const cs = chunkSizeCm;
  const radius = maxDistanceCm;
  const radiusSquared = radius * radius;

  const minCX = Math.floor((eye.x - radius) / cs);
  const maxCX = Math.floor((eye.x + radius) / cs);
  const minCZ = Math.floor((eye.z - radius) / cs);
  const maxCZ = Math.floor((eye.z + radius) / cs);
  // 垂直区间与半径球在 Y 上的投影取交集，避免空跑整段世界高度。
  const minCY = Math.max(Math.floor(verticalRange.minY / cs), Math.floor((eye.y - radius) / cs));
  const maxCY = Math.min(Math.floor(verticalRange.maxY / cs), Math.floor((eye.y + radius) / cs));

  const candidates: Array<ChunkIndex & { dist2: number }> = [];

  for (let cy = minCY; cy <= maxCY; cy++) {
    const minY = cy * cs;
    const maxY = minY + cs;
    if (maxY < verticalRange.minY - BOUNDARY_EPSILON) continue;
    if (minY > verticalRange.maxY + BOUNDARY_EPSILON) continue;

    const centerY = minY + cs * 0.5;
    const dy = centerY - eye.y;

    for (let cx = minCX; cx <= maxCX; cx++) {
      const minX = cx * cs;
      const maxX = minX + cs;
      const centerX = minX + cs * 0.5;
      const dx = centerX - eye.x;

      for (let cz = minCZ; cz <= maxCZ; cz++) {
        const minZ = cz * cs;
        const maxZ = minZ + cs;
        const centerZ = minZ + cs * 0.5;
        const dz = centerZ - eye.z;

        const dist2 = dx * dx + dy * dy + dz * dz;
        if (dist2 > radiusSquared + BOUNDARY_EPSILON) continue;

        let culled = false;
        for (const plane of planes) {
          if (outsidePlane(plane, minX, minY, minZ, maxX, maxY, maxZ)) {
            culled = true;
            break;
          }
        }
        if (culled) continue;

        candidates.push({ x: cx, y: cy, z: cz, dist2 });
      }
    }
  }

  candidates.sort(
    (a, b) => a.dist2 - b.dist2 || a.x - b.x || a.y - b.y || a.z - b.z,
  );

  return candidates.map(({ x, y, z }) => ({ x, y, z }));
}
