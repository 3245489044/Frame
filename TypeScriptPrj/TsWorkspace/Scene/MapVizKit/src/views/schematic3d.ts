/**
 * 离线示意 3D 场景（MapVizKit，three 为 peer）。
 *
 * 纪律（与 2D 俯视同口径）：
 * - 不启动游戏循环、不挂物理、不拉外部 GLB / 模型库；几何全部来自中立 `TopdownLayout`；
 * - 房间 = 地坪板，墙 = 盒体，道具 = 按类别的实例盒，锚点 = 语义标记体；
 * - 只表达场地铺排 / 连通 / 落位与层高，不还原真实材质与模型观感。
 *
 * 边界：本模块只认中立布局子集，不依赖产品 `LayoutPlan`；类型翻译由探针适配层完成。
 */

import * as THREE from 'three';

import type { TopdownLayout } from '../contract/layout.js';

/** 场景近似包围盒（米），用于正交取景与相机距离。 */
export interface SchematicBounds {
  readonly minX: number;
  readonly maxX: number;
  readonly minZ: number;
  readonly maxZ: number;
  /** 场景近似最大高度（米）。 */
  readonly height: number;
  /** 竖向基准（地坪 / 地形最低标高）；缺省 0。 */
  readonly baseY?: number;
}

/** 示意场景句柄：几何 / 材质所有权随 `dispose()` 回收。 */
export interface SchematicHandle {
  readonly group: THREE.Group;
  readonly bounds: SchematicBounds;
  dispose(): void;
}

const ROOM_COLORS: Readonly<Record<string, number>> = {
  entry: 0x2a5f66,
  exit: 0x2c5e3a,
  main: 0x1c2733,
  branch: 0x202d3a,
  corridor: 0x18212b,
};

const WALL_COLOR = 0x5b6b7c;
const GROUND_COLOR = 0x11161d;

const PROP_BUILDING = 0x6f8fd6;
const PROP_PLANT = 0x5fa86a;
const PROP_PROP = 0xc9a35a;
const PROP_OTHER = 0x8b949e;

const ANCHOR_COLORS: Readonly<Record<string, number>> = {
  entry: 0x39c5cf,
  exit: 0x3fb950,
  loot: 0xe3c64b,
  spawn: 0xd8604a,
};

const FLOOR_HEIGHT = 3;

/** 道具按类别配色；中性契约只带资产 kind 字符串，按关键词归类。 */
function propCategory(kind: string, footprint: readonly [number, number]): { color: number; footprint: readonly [number, number] } {
  const tag = kind.toLowerCase();
  if (tag.includes('plant') || tag.includes('tree') || tag.includes('shrub')) return { color: PROP_PLANT, footprint };
  if (tag.includes('building') || tag.includes('structure') || tag.includes('wall')) return { color: PROP_BUILDING, footprint };
  if (tag.includes('prop') || tag.includes('crate') || tag.includes('box') || tag.includes('loot')) return { color: PROP_PROP, footprint };
  return { color: PROP_OTHER, footprint };
}

function computeBounds(layout: TopdownLayout): SchematicBounds {
  let minX = Infinity;
  let maxX = -Infinity;
  let minZ = Infinity;
  let maxZ = -Infinity;
  let height = FLOOR_HEIGHT;

  const grow = (x: number, z: number): void => {
    minX = Math.min(minX, x);
    maxX = Math.max(maxX, x);
    minZ = Math.min(minZ, z);
    maxZ = Math.max(maxZ, z);
  };

  for (const room of layout.rooms) {
    grow(room.rect.min.x, room.rect.min.z);
    grow(room.rect.max.x, room.rect.max.z);
  }
  for (const wall of layout.walls) height = Math.max(height, wall.height);
  for (const prop of layout.props) grow(prop.position.x, prop.position.z);
  for (const anchor of layout.anchors) grow(anchor.position.x, anchor.position.z);

  if (!Number.isFinite(minX)) {
    minX = 0;
    maxX = 4;
    minZ = 0;
    maxZ = 4;
  }

  const pad = 4;
  return { minX: minX - pad, maxX: maxX + pad, minZ: minZ - pad, maxZ: maxZ + pad, height };
}

function roomSlab(room: TopdownLayout['rooms'][number]): THREE.Mesh {
  const width = Math.max(0.2, room.rect.max.x - room.rect.min.x);
  const depth = Math.max(0.2, room.rect.max.z - room.rect.min.z);
  const geometry = new THREE.BoxGeometry(width, 0.12, depth);
  const material = new THREE.MeshStandardMaterial({
    color: ROOM_COLORS[room.role] ?? ROOM_COLORS.main,
    roughness: 0.95,
    metalness: 0.0,
    transparent: true,
    opacity: 0.92,
  });
  const mesh = new THREE.Mesh(geometry, material);
  mesh.position.set(
    (room.rect.min.x + room.rect.max.x) / 2,
    0.06,
    (room.rect.min.z + room.rect.max.z) / 2,
  );
  return mesh;
}

function wallBox(wall: TopdownLayout['walls'][number]): THREE.Mesh {
  const length = Math.max(0.2, wall.to - wall.from);
  const thickness = Math.max(0.1, wall.thickness);
  const height = Math.max(0.3, wall.height);
  const geometry = new THREE.BoxGeometry(
    wall.axis === 'x' ? length : thickness,
    height,
    wall.axis === 'x' ? thickness : length,
  );
  const material = new THREE.MeshStandardMaterial({ color: WALL_COLOR, roughness: 0.9 });
  const mesh = new THREE.Mesh(geometry, material);
  const center = (wall.from + wall.to) / 2;
  mesh.position.set(
    wall.axis === 'x' ? center : wall.coord,
    height / 2,
    wall.axis === 'x' ? wall.coord : center,
  );
  return mesh;
}

function anchorMarker(anchor: TopdownLayout['anchors'][number]): THREE.Mesh {
  const color = ANCHOR_COLORS[anchor.kind] ?? 0x8b949e;
  const material = new THREE.MeshStandardMaterial({ color, roughness: 0.6 });
  let geometry: THREE.BufferGeometry;
  let y = 0;
  switch (anchor.kind) {
    case 'entry':
      geometry = new THREE.ConeGeometry(0.7, 1.4, 4);
      y = 0.7;
      break;
    case 'exit':
      geometry = new THREE.BoxGeometry(1.0, 1.0, 1.0);
      y = 0.5;
      break;
    case 'loot':
      geometry = new THREE.OctahedronGeometry(0.65);
      y = 0.7;
      break;
    default:
      geometry = new THREE.SphereGeometry(0.55, 12, 10);
      y = 0.55;
  }
  const mesh = new THREE.Mesh(geometry, material);
  mesh.position.set(anchor.position.x, y, anchor.position.z);
  return mesh;
}

/** 道具按类别合批成 InstancedMesh：上千件也只占很少的 draw call。 */
function buildPropInstances(props: TopdownLayout['props']): THREE.InstancedMesh | null {
  if (props.length === 0) return null;
  const geometry = new THREE.BoxGeometry(1, 1, 1);
  const material = new THREE.MeshStandardMaterial({ roughness: 0.85 });
  const instances = new THREE.InstancedMesh(geometry, material, props.length);
  const matrix = new THREE.Matrix4();
  const quat = new THREE.Quaternion();
  const scale = new THREE.Vector3();
  const position = new THREE.Vector3();

  props.forEach((prop, index) => {
    const footprint = prop.footprint ?? [0.6, 0.6];
    const { color } = propCategory(prop.kind, footprint);
    const [fx, fz] = footprint;
    const height = 0.8;
    position.set(prop.position.x, height / 2, prop.position.z);
    quat.identity();
    scale.set(Math.max(0.15, fx), height, Math.max(0.15, fz));
    matrix.compose(position, quat, scale);
    instances.setMatrixAt(index, matrix);
    instances.setColorAt(index, new THREE.Color(color));
  });

  instances.instanceMatrix.needsUpdate = true;
  if (instances.instanceColor) instances.instanceColor.needsUpdate = true;
  return instances;
}

/** 由中立布局子集构建离线示意场景；调用方负责把 group 挂进自己的 scene。 */
export function buildSchematic(layout: TopdownLayout): SchematicHandle {
  const group = new THREE.Group();
  const bounds = computeBounds(layout);
  const disposables: Array<{ dispose(): void }> = [];

  const groundWidth = bounds.maxX - bounds.minX;
  const groundDepth = bounds.maxZ - bounds.minZ;
  const groundGeometry = new THREE.BoxGeometry(groundWidth, 0.1, groundDepth);
  const groundMaterial = new THREE.MeshStandardMaterial({ color: GROUND_COLOR, roughness: 1 });
  const ground = new THREE.Mesh(groundGeometry, groundMaterial);
  ground.position.set((bounds.minX + bounds.maxX) / 2, -0.05, (bounds.minZ + bounds.maxZ) / 2);
  group.add(ground);
  disposables.push(groundGeometry, groundMaterial);

  for (const room of layout.rooms) {
    const slab = roomSlab(room);
    group.add(slab);
    disposables.push(slab.geometry, slab.material as THREE.Material);
  }

  for (const wall of layout.walls) {
    const box = wallBox(wall);
    group.add(box);
    disposables.push(box.geometry, box.material as THREE.Material);
  }

  const propInstances = buildPropInstances(layout.props);
  if (propInstances) {
    group.add(propInstances);
    disposables.push(propInstances.geometry, propInstances.material as THREE.Material);
  }

  for (const anchor of layout.anchors) {
    const marker = anchorMarker(anchor);
    group.add(marker);
    disposables.push(marker.geometry, marker.material as THREE.Material);
  }

  return {
    group,
    bounds,
    dispose(): void {
      group.removeFromParent();
      disposables.forEach((item) => item.dispose());
    },
  };
}
