/**
 * 环境贴图兜底：PMREM 烘焙失败（上下文丢失 / 半浮点 RT 不可用 / fromScene 抛错）时，
 * 退回 6 面纯色 `CubeTexture` 直接作 `scene.environment`，牺牲少量模糊反射换取不崩、
 * 金属件仍有基础环境反射。
 *
 * 边界：纯工具函数，不持场景语义；颜色由调用方按天空档位 / 工作室基调注入。
 * 兜底纹理与 PMREM 一样由持有方在 `dispose()` 时释放。
 */
import * as THREE from 'three';

/**
 * 由六个纯色面构造一张 CubeTexture。
 *
 * @param base  环境基色（六面统一；缺省取工作室冷灰）。
 * @param sky   上向面单独提亮（天空天光）；缺省取 base 的 1.25 倍。
 */
export function createFallbackEnvironment(
  base: THREE.ColorRepresentation = 0x8fa3b8,
  sky?: THREE.ColorRepresentation,
): THREE.CubeTexture {
  const baseColor = new THREE.Color(base);
  const skyColor = new THREE.Color(sky ?? base).multiplyScalar(sky === undefined ? 1.25 : 1);
  const groundColor = baseColor.clone().multiplyScalar(0.62);

  // CubeTexture 面序：+x, -x, +y, -y, +z, -z。+y 天光、-y 地面，其余取基色。
  const faces = [baseColor, baseColor, skyColor, groundColor, baseColor, baseColor];
  const size = 1;
  const images = faces.map((color) => {
    const data = new Uint8Array(size * size * 4);
    data[0] = Math.round(THREE.MathUtils.clamp(color.r, 0, 1) * 255);
    data[1] = Math.round(THREE.MathUtils.clamp(color.g, 0, 1) * 255);
    data[2] = Math.round(THREE.MathUtils.clamp(color.b, 0, 1) * 255);
    data[3] = 255;
    return new THREE.DataTexture(data, size, size, THREE.RGBAFormat, THREE.UnsignedByteType);
  });

  const cube = new THREE.CubeTexture(images);
  cube.needsUpdate = true;
  cube.colorSpace = THREE.SRGBColorSpace;
  return cube;
}
