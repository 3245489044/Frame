import * as THREE from 'three';

export type Vec3 = readonly [number, number, number];

export interface Placement {
  position?: Vec3;
  rotation?: Vec3;
  scale?: number | Vec3;
}

/**
 * 圆角盒：与参考实现的 Ei() 等价。
 * 用 3×3×3 分段的盒子，只把落在棱/角上的顶点向内收缩并重建法线，
 * 面中心仍保持平面，因此既有倒角高光，又不会丢失大面积平面。
 */
export function roundedBox(
  width: number,
  height: number,
  depth: number,
  radius = 0.02,
  pivot: 'center' | 'bottom' = 'center',
): THREE.BufferGeometry {
  const r = Math.min(radius, width / 2 - 1e-4, height / 2 - 1e-4, depth / 2 - 1e-4);
  const geometry = new THREE.BoxGeometry(width, height, depth, 3, 3, 3);
  const position = geometry.attributes.position as THREE.BufferAttribute;
  const normal = geometry.attributes.normal as THREE.BufferAttribute;
  const uv = geometry.attributes.uv as THREE.BufferAttribute;

  const hx = width / 2;
  const hy = height / 2;
  const hz = depth / 2;
  const shrink = (value: number, half: number): number => {
    const magnitude = Math.abs(value);
    const sign = Math.sign(value);
    return magnitude > half - 1e-5 ? sign * half : sign * (half - r);
  };

  const offset = new THREE.Vector3();
  for (let i = 0; i < position.count; i++) {
    let x = shrink(position.getX(i), hx);
    let y = shrink(position.getY(i), hy);
    let z = shrink(position.getZ(i), hz);
    const innerX = Math.max(-(hx - r), Math.min(hx - r, x));
    const innerY = Math.max(-(hy - r), Math.min(hy - r, y));
    const innerZ = Math.max(-(hz - r), Math.min(hz - r, z));
    offset.set(x - innerX, y - innerY, z - innerZ);
    if (offset.lengthSq() > 1e-10) {
      offset.normalize();
      const faces =
        (Math.abs(x) > hx - 1e-5 ? 1 : 0) +
        (Math.abs(y) > hy - 1e-5 ? 1 : 0) +
        (Math.abs(z) > hz - 1e-5 ? 1 : 0);
      if (faces >= 2) {
        x = innerX + offset.x * r;
        y = innerY + offset.y * r;
        z = innerZ + offset.z * r;
        normal.setXYZ(i, offset.x, offset.y, offset.z);
      }
    }
    position.setXYZ(i, x, y, z);

    const ax = Math.abs(normal.getX(i));
    const ay = Math.abs(normal.getY(i));
    const az = Math.abs(normal.getZ(i));
    if (ax >= ay && ax >= az) uv.setXY(i, z, y);
    else if (ay >= ax && ay >= az) uv.setXY(i, x, z);
    else uv.setXY(i, x, y);
  }

  position.needsUpdate = true;
  normal.needsUpdate = true;
  uv.needsUpdate = true;
  geometry.computeBoundingSphere();
  if (pivot === 'bottom') geometry.translate(0, height / 2, 0);
  return geometry;
}

/** 圆柱：与参考实现的 vt() 等价，默认沿 Y 轴。 */
export function cylinder(
  radiusTop: number,
  radiusBottom: number,
  height: number,
  segments = 16,
  options: { openEnded?: boolean; pivot?: 'center' | 'bottom'; axis?: 'x' | 'y' | 'z' } = {},
): THREE.BufferGeometry {
  const geometry = new THREE.CylinderGeometry(
    radiusTop,
    radiusBottom,
    height,
    segments,
    1,
    options.openEnded ?? false,
  );
  const uv = geometry.attributes.uv as THREE.BufferAttribute;
  const position = geometry.attributes.position as THREE.BufferAttribute;
  const normal = geometry.attributes.normal as THREE.BufferAttribute;
  const circumference = Math.PI * (radiusTop + radiusBottom);
  for (let i = 0; i < uv.count; i++) {
    if (Math.abs(normal.getY(i)) > 0.9) uv.setXY(i, position.getX(i), position.getZ(i));
    else uv.setXY(i, uv.getX(i) * circumference, uv.getY(i));
  }
  uv.needsUpdate = true;

  const pivot = options.pivot ?? 'center';
  if (pivot === 'bottom') geometry.translate(0, height / 2, 0);
  const axis = options.axis ?? 'y';
  if (axis === 'x') geometry.rotateZ(-Math.PI / 2);
  else if (axis === 'z') geometry.rotateX(Math.PI / 2);
  geometry.computeBoundingSphere();
  return geometry;
}

/** 球/椭球：与参考实现的 Gi / ua 等价。 */
export function sphere(
  radius: number,
  widthSegments = 14,
  heightSegments = 10,
  scale: Vec3 = [1, 1, 1],
): THREE.BufferGeometry {
  const geometry = new THREE.SphereGeometry(radius, widthSegments, heightSegments);
  geometry.scale(scale[0], scale[1], scale[2]);
  return geometry;
}

/** 圆环：参考实现中的 jn。 */
export function torus(
  radius: number,
  tubeRadius: number,
  radialSegments = 5,
  tubularSegments = 10,
): THREE.BufferGeometry {
  return new THREE.TorusGeometry(radius, tubeRadius, radialSegments, tubularSegments);
}

/** 沿折线放样的管：与参考实现的 bn() 等价。 */
export function tube(
  points: readonly Vec3[],
  radius = 0.03,
  radialSegments = 8,
  closed = false,
  tension = 0,
): THREE.BufferGeometry {
  const vectors = points.map((p) => new THREE.Vector3(p[0], p[1], p[2]));
  const curve = new THREE.CatmullRomCurve3(vectors, closed, 'catmullrom', tension);
  const length = curve.getLength();
  const tubularSegments = Math.max(2, Math.ceil(length / Math.max(0.08, radius * 3)));
  const geometry = new THREE.TubeGeometry(
    curve,
    Math.min(tubularSegments, 400),
    radius,
    radialSegments,
    closed,
  );
  const uv = geometry.attributes.uv as THREE.BufferAttribute;
  for (let i = 0; i < uv.count; i++) {
    uv.setXY(i, uv.getX(i) * length, uv.getY(i) * Math.PI * 2 * radius);
  }
  uv.needsUpdate = true;
  return geometry;
}

/** 两点之间的连杆/液压杆：与参考实现的 Vh() 等价。 */
export function strut(
  from: Vec3,
  to: Vec3,
  radiusTop = 0.02,
  radiusBottom = radiusTop,
  segments = 8,
): THREE.BufferGeometry {
  const a = new THREE.Vector3(from[0], from[1], from[2]);
  const b = new THREE.Vector3(to[0], to[1], to[2]);
  const geometry = cylinder(radiusTop, radiusBottom, a.distanceTo(b), segments);
  const direction = b.clone().sub(a).normalize();
  const quaternion = new THREE.Quaternion().setFromUnitVectors(
    new THREE.Vector3(0, 1, 0),
    direction,
  );
  const matrix = new THREE.Matrix4().compose(
    a.clone().add(b).multiplyScalar(0.5),
    quaternion,
    new THREE.Vector3(1, 1, 1),
  );
  geometry.applyMatrix4(matrix);
  return geometry;
}

/** 位置/旋转/缩放包装：与参考实现的 th() 等价。 */
export function place(geometry: THREE.BufferGeometry, spec: Placement): THREE.BufferGeometry {
  const p = spec.position ?? [0, 0, 0];
  const r = spec.rotation ?? [0, 0, 0];
  const s = spec.scale ?? 1;
  const scale =
    typeof s === 'number'
      ? new THREE.Vector3(s, s, s)
      : new THREE.Vector3(s[0], s[1], s[2]);
  const matrix = new THREE.Matrix4().compose(
    new THREE.Vector3(p[0], p[1], p[2]),
    new THREE.Quaternion().setFromEuler(new THREE.Euler(r[0], r[1], r[2])),
    scale,
  );
  geometry.applyMatrix4(matrix);
  return geometry;
}

/** 参考实现 Xe(geo, x, y, z, rx, ry, rz, scale) 的直接映射。 */
export function at(
  geometry: THREE.BufferGeometry,
  x: number,
  y: number,
  z: number,
  rx = 0,
  ry = 0,
  rz = 0,
  scale: number | Vec3 = 1,
): THREE.BufferGeometry {
  return place(geometry, { position: [x, y, z], rotation: [rx, ry, rz], scale });
}

/** 沿 X 轴 / Z 轴的圆柱快捷方式，对应参考的 Uo / ki。 */
export const alongX = (
  radiusTop: number,
  radiusBottom: number,
  height: number,
  segments = 12,
): THREE.BufferGeometry => cylinder(radiusTop, radiusBottom, height, segments, { axis: 'x' });

export const alongZ = (
  radiusTop: number,
  radiusBottom: number,
  height: number,
  segments = 12,
): THREE.BufferGeometry => cylinder(radiusTop, radiusBottom, height, segments, { axis: 'z' });
