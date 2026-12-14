/**
 * 圆角盒 / 端部圆角圆柱原语。
 *
 * 收编自 `geometry.ts`。低模观感的根因不在三角数，而在**曲面被拆成平直大面**：
 * 90° 硬棱 + 平法线，斜视下每个面都一块一块。真实道具的棱边是机加工圆角，
 * 光照在圆角上连续过渡。
 */

import * as THREE from "three";
import { roundedBoxGeometry as roundedBoxSolid } from "scene-framework-three";

const HALF_PI = Math.PI / 2;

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
}

/** 圆角盒：委托给全仓唯一的 Minkowski 内核（scene-framework-three），本包不再保留第二份实现。 */
export function roundedBoxGeometry(options: RoundedBoxOptions): THREE.BufferGeometry {
  return roundedBoxSolid({
    width: options.width,
    height: options.height,
    depth: options.depth,
    radius: options.radius,
    segments: options.segments,
    bulge: options.bulge,
  });
}

export interface RoundedCylinderOptions {
  readonly radius: number;
  readonly height: number;
  readonly segments: number;
  /** 端部圆角半径（米）。0 = 直角切口。 */
  readonly fillet: number;
}

/** 带端部圆角的圆柱：沿 +Y，剖面用旋转（Lathe）生成，法线随剖面连续。 */
export function roundedCylinderGeometry(options: RoundedCylinderOptions): THREE.BufferGeometry {
  const radius = Math.max(1e-4, options.radius);
  const height = Math.max(1e-4, options.height);
  const segments = Math.max(3, Math.min(Math.round(options.segments), 64));
  const fillet = Math.max(0, Math.min(options.fillet, Math.min(radius, height / 2) * 0.9));

  if (fillet <= 1e-9) {
    return new THREE.CylinderGeometry(radius, radius, height, segments, 1, false);
  }

  const half = height / 2;
  const arcSteps = 3;
  const profile: THREE.Vector2[] = [new THREE.Vector2(0, -half)];
  for (let i = 0; i <= arcSteps; i++) {
    const angle = (i / arcSteps) * HALF_PI;
    profile.push(new THREE.Vector2(radius - fillet + fillet * Math.sin(angle), -half + fillet - fillet * Math.cos(angle)));
  }
  for (let i = 0; i <= arcSteps; i++) {
    const angle = (i / arcSteps) * HALF_PI;
    // 上端圆角：从侧壁 (r, h-f) 走到顶面 (r-f, h)，沿 +y 单调，Lathe 才不自交。
    profile.push(new THREE.Vector2(radius - fillet + fillet * Math.cos(angle), half - fillet + fillet * Math.sin(angle)));
  }
  profile.push(new THREE.Vector2(0, half));

  const geometry = new THREE.LatheGeometry(profile, segments);
  geometry.computeVertexNormals();
  return geometry;
}
