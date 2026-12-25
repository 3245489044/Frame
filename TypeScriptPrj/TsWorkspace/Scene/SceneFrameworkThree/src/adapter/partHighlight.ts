/**
 * 部件高亮增强器（基础通用框架 · 静态合批配套）。
 *
 * 逐部件高亮原先靠克隆整份材质并写 `emissive`；对合批网格（多部件共享一份材质、一个 draw）
 * 该做法只能整批发光。本增强器在材质上安装一条极轻的顶点/片元补丁：
 * - 顶点属性 `_PART_ID`（float，合批时按部件写入全局唯一数值 ID）→ `varying float vSlPartId`；
 * - 片元 uniform `uSlHighlightPartId`（默认 -1，不命中任何顶点）匹配时把 `totalEmissiveRadiance`
 *   替换为 `uSlHighlightEmissive`（线性空间下的高亮发射色）。
 *
 * 逐像素等价性：未高亮态 `uSlHighlightPartId = -1`，分支恒假，不改变任何片元结果；
 * 只多一次比较与一个 varying 插值。高亮态与旧克隆材质的差别仅在于本方案保留原材质完整
 * 增强器栈（runtime-plan / appearance / 贴图），旧克隆会丢 `onBeforeCompile`。
 */

import * as THREE from "three";
import { installMaterialEnhancer, type MaterialEnhancer } from "./materialEnhancer.js";

/** 高亮发射色（sRGB 十六进制，与产品显示材质 `HIGHLIGHT_EMISSIVE` 同源）。 */
export const PART_HIGHLIGHT_DEFAULT_COLOR = 0x2f6fb0;
/** 高亮发射强度（与产品显示材质 `HIGHLIGHT_EMISSIVE_INTENSITY` 同源）。 */
export const PART_HIGHLIGHT_DEFAULT_INTENSITY = 0.8;
/** 增强器幂等键。 */
export const PART_HIGHLIGHT_ENHANCER_ID = "part-highlight";
/** program 缓存特征键（不含逐实例状态）。 */
export const PART_HIGHLIGHT_FEATURE_KEY = "ph1";
/** 顶点属性名（合批几何写入）。 */
export const PART_ID_ATTRIBUTE = "_PART_ID";
/** 未高亮哨兵值。 */
export const PART_HIGHLIGHT_NONE = -1;

/** 部件高亮句柄：同一材质共享一份 uniform 持有对象。 */
export interface PartHighlightHandle {
  /** 当前生效的部件数值 ID（未高亮为 `PART_HIGHLIGHT_NONE`）。 */
  readonly partNumber: number;
  /** 设置高亮的部件数值 ID；传 null 清空。 */
  setPartNumber(partNumber: number | null): void;
  /** 释放本引用；最后一个引用释放时卸载增强器并还原材质回调。 */
  dispose(): void;
}

/** 单材质增强器安装状态（引用计数：多个合批结果可共享同一材质）。 */
interface HighlightEntry {
  readonly material: THREE.Material;
  readonly idUniform: { value: number };
  readonly emissiveUniform: { value: THREE.Color };
  enhancer: MaterialEnhancer;
  uninstall: () => void;
  refs: number;
}

const ENTRIES = new WeakMap<THREE.Material, HighlightEntry>();

function highlightEmissiveColor(hex: number, intensity: number): THREE.Color {
  const color = new THREE.Color();
  color.setHex(hex);
  return color.multiplyScalar(intensity);
}

function buildEnhancer(entry: HighlightEntry): MaterialEnhancer {
  return {
    id: PART_HIGHLIGHT_ENHANCER_ID,
    featureKey: PART_HIGHLIGHT_FEATURE_KEY,
    attributes: [
      { name: PART_ID_ATTRIBUTE, itemSize: 1, semantic: "flat", defaultValue: [0], interpolate: "nearest" },
    ],
    apply(shader) {
      const vertex = shader.vertexShader;
      if (vertex.includes("#include <common>") && vertex.includes("#include <begin_vertex>")) {
        shader.vertexShader = vertex
          .replace(
            "#include <common>",
            `#include <common>\nattribute float ${PART_ID_ATTRIBUTE};\nvarying float vSlPartId;`,
          )
          .replace("#include <begin_vertex>", "#include <begin_vertex>\nvSlPartId = _PART_ID;");
      }
      const fragment = shader.fragmentShader;
      if (fragment.includes("#include <common>") && fragment.includes("#include <emissivemap_fragment>")) {
        shader.fragmentShader = fragment
          .replace(
            "#include <common>",
            "#include <common>\nvarying float vSlPartId;\nuniform float uSlHighlightPartId;\nuniform vec3 uSlHighlightEmissive;",
          )
          .replace(
            "#include <emissivemap_fragment>",
            "#include <emissivemap_fragment>\nif ( abs( vSlPartId - uSlHighlightPartId ) < 0.5 ) {\n\ttotalEmissiveRadiance = uSlHighlightEmissive;\n}",
          );
      }
      shader.uniforms.uSlHighlightPartId = entry.idUniform;
      shader.uniforms.uSlHighlightEmissive = entry.emissiveUniform;
    },
    dispose() {
      entry.idUniform.value = PART_HIGHLIGHT_NONE;
    },
  };
}

/** 材质是否支持部件高亮补丁（带 emissive 通道的 standard/physical 系）。 */
export function partHighlightSupported(material: THREE.Material): boolean {
  return (material as THREE.MeshStandardMaterial).isMeshStandardMaterial === true;
}

export interface PartHighlightOptions {
  readonly colorHex?: number;
  readonly intensity?: number;
}

/**
 * 为材质确保安装部件高亮增强器并返回句柄（幂等、按材质引用计数）。
 * 不支持 emissive 的材质返回 null（调用方退化为“不可高亮”，与旧 clone 行为一致）。
 */
export function ensurePartHighlight(
  material: THREE.Material,
  options: PartHighlightOptions = {},
): PartHighlightHandle | null {
  if (!partHighlightSupported(material)) return null;
  let entry = ENTRIES.get(material);
  if (!entry) {
    const created: HighlightEntry = {
      material,
      idUniform: { value: PART_HIGHLIGHT_NONE },
      emissiveUniform: {
        value: highlightEmissiveColor(
          options.colorHex ?? PART_HIGHLIGHT_DEFAULT_COLOR,
          options.intensity ?? PART_HIGHLIGHT_DEFAULT_INTENSITY,
        ),
      },
      enhancer: undefined as unknown as MaterialEnhancer,
      uninstall: () => undefined,
      refs: 0,
    };
    created.enhancer = buildEnhancer(created);
    created.uninstall = installMaterialEnhancer(material, created.enhancer);
    ENTRIES.set(material, created);
    entry = created;
  }
  const target = entry;
  target.refs += 1;
  let released = false;
  return {
    get partNumber() {
      return target.idUniform.value;
    },
    setPartNumber(partNumber: number | null) {
      if (released) return;
      const next = partNumber === null ? PART_HIGHLIGHT_NONE : partNumber;
      if (target.idUniform.value === next) return;
      target.idUniform.value = next;
      // 标准材质在未置脏时不重传自定义 uniform：置版本位触发重取 program（缓存命中同 key，不重编译）。
      target.material.needsUpdate = true;
    },
    dispose() {
      if (released) return;
      released = true;
      target.refs -= 1;
      if (target.refs > 0) return;
      target.idUniform.value = PART_HIGHLIGHT_NONE;
      ENTRIES.delete(target.material);
      target.uninstall();
    },
  };
}

/** 读取材质当前高亮数值 ID（未安装或未高亮为 -1）；诊断/测试用。 */
export function currentPartHighlightNumber(material: THREE.Material): number {
  return ENTRIES.get(material)?.idUniform.value ?? PART_HIGHLIGHT_NONE;
}