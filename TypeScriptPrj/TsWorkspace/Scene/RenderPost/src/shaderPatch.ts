import type * as THREE from 'three';

/** 一个注入点：在 three 的某个 chunk 锚点之后插入一段 GLSL。 */
export interface PatchChunk {
  /** three 的 chunk 锚点原文，例如 `#include <map_fragment>`。 */
  anchor: string;
  /** 插到锚点之后的 GLSL（不含换行，插入时自动补一处）。 */
  insert: string;
}

/**
 * 声明式的着色器补丁。锚点与片段都由调用方给出，
 * 本模块只负责按顺序替换并维护程序缓存键，不认识任何业务语义。
 */
export interface ShaderPatch {
  uniforms?: Record<string, THREE.IUniform>;
  vertex?: PatchChunk[];
  fragment?: PatchChunk[];
  /** 自定义缓存键成分；不填时按键由全部片段内容派生。 */
  cacheKey?: string;
}

/** 默认作用域：不传 scope 的调用与旧版「一次只能一个实现」语义一致。 */
export const DEFAULT_PATCH_SCOPE = 'default';

/** 作用域表挂在材质的 userData 上；键名对外可查（测试/排查用）。 */
export const SHADER_PATCH_USERDATA_KEY = 'renderPost.shaderPatch';

/** three 编译期传入的 shader 对象里本模块会碰的字段。 */
interface PatchedShader {
  uniforms: Record<string, THREE.IUniform>;
  vertexShader: string;
  fragmentShader: string;
}

interface ScopeEntry {
  scope: string;
  patch: ShaderPatch;
}

interface PatchTable {
  entries: ScopeEntry[];
  hadOwnCompile: boolean;
  originalCompile?: THREE.MeshStandardMaterial['onBeforeCompile'];
  hadOwnCacheKey: boolean;
  originalCacheKey?: THREE.MeshStandardMaterial['customProgramCacheKey'];
}

function applyChunks(source: string, chunks: PatchChunk[]): string {
  return chunks.reduce((acc, chunk) => acc.replace(chunk.anchor, `${chunk.anchor}\n${chunk.insert}`), source);
}

function keyOf(patch: ShaderPatch): string {
  if (patch.cacheKey) return patch.cacheKey;
  const parts = [...(patch.vertex ?? []), ...(patch.fragment ?? [])].map((c) => c.anchor + c.insert);
  return parts.join('\u0001');
}

function applyTo(shader: PatchedShader, patch: ShaderPatch): void {
  if (patch.uniforms) Object.assign(shader.uniforms, patch.uniforms);
  if (patch.vertex?.length) shader.vertexShader = applyChunks(shader.vertexShader, patch.vertex);
  if (patch.fragment?.length) shader.fragmentShader = applyChunks(shader.fragmentShader, patch.fragment);
}

function tableOf(material: THREE.MeshStandardMaterial): PatchTable | undefined {
  return (material.userData as Record<string, unknown> | undefined)?.[
    SHADER_PATCH_USERDATA_KEY
  ] as PatchTable | undefined;
}

/**
 * 首次安装时保存原回调，并换成本模块的转发器：
 * 先跑原 `onBeforeCompile`（如果有），再按作用域顺序插入各段补丁。
 */
function ensureTable(material: THREE.MeshStandardMaterial): PatchTable {
  const existing = tableOf(material);
  if (existing) return existing;

  const hadOwnCompile = Object.prototype.hasOwnProperty.call(material, 'onBeforeCompile');
  const hadOwnCacheKey = Object.prototype.hasOwnProperty.call(material, 'customProgramCacheKey');
  const table: PatchTable = {
    entries: [],
    hadOwnCompile,
    originalCompile: hadOwnCompile ? material.onBeforeCompile : undefined,
    hadOwnCacheKey,
    originalCacheKey: hadOwnCacheKey ? material.customProgramCacheKey : undefined,
  };

  material.onBeforeCompile = (shader, renderer) => {
    const current = tableOf(material);
    if (!current) return;
    current.originalCompile?.call(material, shader, renderer);
    for (const entry of current.entries) {
      applyTo(shader as PatchedShader, entry.patch);
    }
  };

  // 缓存键 = 原键（若有）+ 每个作用域的「作用域名 + 内容键」，顺序稳定。
  material.customProgramCacheKey = () => {
    const current = tableOf(material);
    if (!current) return '';
    const parts: string[] = [];
    if (current.hadOwnCacheKey && current.originalCacheKey) {
      parts.push(String(current.originalCacheKey.call(material)));
    }
    for (const entry of current.entries) {
      parts.push(`${entry.scope}\u0002${keyOf(entry.patch)}`);
    }
    return parts.join('\u0001');
  };

  (material.userData as Record<string, unknown>)[SHADER_PATCH_USERDATA_KEY] = table;
  return table;
}

/** 作用域表清空后恢复原回调：曾自有的属性写回，否则删掉自有属性回到原型默认实现。 */
function uninstall(material: THREE.MeshStandardMaterial, table: PatchTable): void {
  const writable = material as unknown as Record<string, unknown>;
  if (table.hadOwnCompile && table.originalCompile) {
    material.onBeforeCompile = table.originalCompile;
  } else {
    delete writable.onBeforeCompile;
  }
  if (table.hadOwnCacheKey && table.originalCacheKey) {
    material.customProgramCacheKey = table.originalCacheKey;
  } else {
    delete writable.customProgramCacheKey;
  }
  delete (material.userData as Record<string, unknown>)[SHADER_PATCH_USERDATA_KEY];
}

/**
 * 给 MeshStandardMaterial 挂上声明式补丁。
 *
 * 规则（03-D）：
 * - **同作用域**再次安装 = 整体替换该作用域的内容（不会残留上一版 GLSL 段）；
 * - **不同作用域** = 合并，按首次安装顺序依次插入同一份 shader 源；
 * - 安装前保存原 `onBeforeCompile` / `customProgramCacheKey`，`restoreShaderPatch` 可还原；
 * - 缓存键由各作用域内容派生，作用域名计入键成分。
 */
export function applyShaderPatch(
  material: THREE.MeshStandardMaterial,
  patch: ShaderPatch,
  scope: string = DEFAULT_PATCH_SCOPE,
): void {
  const table = ensureTable(material);
  const index = table.entries.findIndex((entry) => entry.scope === scope);
  if (index >= 0) table.entries[index] = { scope, patch };
  else table.entries.push({ scope, patch });
}

/**
 * 卸载一个作用域的补丁并还原原回调。
 * 返回是否真的卸载了（作用域不存在时 false，便于调用方按需判断）。
 * 全部作用域卸载后，材质回到补丁前的行为。
 */
export function restoreShaderPatch(
  material: THREE.MeshStandardMaterial,
  scope: string = DEFAULT_PATCH_SCOPE,
): boolean {
  const table = tableOf(material);
  if (!table) return false;
  const index = table.entries.findIndex((entry) => entry.scope === scope);
  if (index < 0) return false;
  table.entries.splice(index, 1);
  if (table.entries.length === 0) uninstall(material, table);
  return true;
}

/** 无视作用域，一次性还原该材质的全部补丁（材质释放前的兜底）。 */
export function restoreAllShaderPatches(material: THREE.MeshStandardMaterial): boolean {
  const table = tableOf(material);
  if (!table) return false;
  uninstall(material, table);
  return true;
}

/** 已安装的作用域名（按安装顺序）；补丁链排查用。 */
export function listShaderPatchScopes(material: THREE.MeshStandardMaterial): string[] {
  return tableOf(material)?.entries.map((entry) => entry.scope) ?? [];
}

/** 世界坐标注入的内容（全部为调用方 GLSL）。 */
export interface WorldSpaceInjection {
  /** 世界坐标 varying 的名字，默认 vWorldPos。产品若已有既定命名可覆盖。 */
  varyingName?: string;
  uniforms?: Record<string, THREE.IUniform>;
  /** 追加到片元 <common> 之后（通常放自定义函数与前缀宏）。 */
  fragmentHead?: string;
  /** <map_fragment> 之后：改 diffuseColor / alpha。 */
  body?: string;
  /**
   * `body` 的插入锚点，默认 `#include <map_fragment>`。
   *
   * body 若还要写 `roughnessFactor` / `metalnessFactor`，必须改成
   * `#include <roughnessmap_fragment>`：这两个变量在 roughnessmap 之前尚未声明，
   * 写在 map_fragment 之后会直接编译失败。
   */
  bodyAnchor?: string;
  /** <normal_fragment_maps> 之后：改 normal。 */
  normalBody?: string;
  /** <opaque_fragment> 之后：改最终出射光。 */
  lightingBody?: string;
  /** 额外的缓存键成分（同一材质按参数区分程序时用）。 */
  cacheKey?: string;
}

/**
 * 世界坐标 varying + 按 chunk 锚点的自定义 GLSL。
 *
 * 顶点侧在 <begin_vertex> 处写入世界坐标（实例化网格走 instanceMatrix，
 * 否则走 modelMatrix），片元侧按锚点插入调用方内容。
 * 本质是 `applyShaderPatch` 的一个常用组合：锚点固定、内容可变。
 */
export function injectWorldSpace(
  material: THREE.MeshStandardMaterial,
  injection: WorldSpaceInjection,
  scope: string = DEFAULT_PATCH_SCOPE,
): void {
  const varying = injection.varyingName ?? 'vWorldPos';
  const fragment: PatchChunk[] = [
    { anchor: '#include <common>', insert: `varying vec3 ${varying};\n${injection.fragmentHead ?? ''}` },
    { anchor: injection.bodyAnchor ?? '#include <map_fragment>', insert: injection.body ?? '' },
  ];
  if (injection.normalBody) {
    fragment.push({ anchor: '#include <normal_fragment_maps>', insert: injection.normalBody });
  }
  if (injection.lightingBody) {
    fragment.push({ anchor: '#include <opaque_fragment>', insert: injection.lightingBody });
  }

  const patch: ShaderPatch = {
    uniforms: injection.uniforms,
    vertex: [
      { anchor: '#include <common>', insert: `varying vec3 ${varying};` },
      {
        anchor: '#include <begin_vertex>',
        insert: `#ifdef USE_INSTANCING
  ${varying} = (modelMatrix * instanceMatrix * vec4(transformed, 1.0)).xyz;
#else
  ${varying} = (modelMatrix * vec4(transformed, 1.0)).xyz;
#endif`,
      },
    ],
    fragment,
  };
  if (injection.cacheKey) patch.cacheKey = injection.cacheKey;
  applyShaderPatch(material, patch, scope);
}
