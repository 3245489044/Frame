/**
 * 材质缓存键归一化（纯值层）。
 *
 * 口径：缓存键由解析后的声明唯一派生；任何影响外观的输入
 * （响应参数、贴图通道、overlay 名+参数指纹、fx 程序+look）都必须进键，
 * 否则共享材质会串色。新增外观字段时必须在本文件同步补键。
 *
 * 键只做字符串拼接，不读取 THREE 实例；贴图 uuid 由调用方在装配层补入。
 */

import type { MaterialSpec } from './types.js';
import { tintChannelDeclared, uvChannelDeclared } from './uberAttributes.js';

/** 把可序列化值拍平进键：数组按定长元组展开，对象按键排序，保证同构同键。 */
function fingerprint(value: number | boolean | readonly number[] | string | Record<string, unknown>): string {
  if (Array.isArray(value)) return `[${value.join(',')}]`;
  if (typeof value === 'object') return `{${Object.keys(value).sort().join(',')}}`;
  return String(value);
}

function recordFingerprint(
  record: Record<string, number | boolean | readonly number[] | string | Record<string, unknown>> | undefined,
): string {
  if (!record) return '-';
  return Object.keys(record)
    .sort()
    .map((key) => `${key}=${fingerprint(record[key])}`)
    .join(';');
}

/**
 * 由 spec 派生缓存键。
 *
 * 注意：本键覆盖声明层输入；实例级差异（实例色板、顶点色属性）不走材质缓存键，
 * 由几何 / 实例属性路径承担，避免把逐件颜色卷进材质归并。
 */
export function materialKey(spec: MaterialSpec): string {
  const parts: string[] = [
    spec.kind ?? 'standard',
    String(spec.color ?? '#ffffff'),
    num(spec.roughness),
    num(spec.metalness),
    num(spec.envMapIntensity),
    spec.flatShading ? '1' : '0',
    spec.vertexColors ? '1' : '0',
    spec.doubleSided ? '1' : '0',
    spec.transparent ? '1' : '0',
    num(spec.opacity),
    String(spec.emissive ?? '#000000'),
    num(spec.emissiveIntensity),
    spec.materialFamily ?? '-',
  ];

  if (spec.pbr) {
    parts.push(
      `pbr:${spec.pbr.preset}`,
      spec.pbr.repeat ? spec.pbr.repeat.join(',') : '-',
      num(spec.pbr.normalScale),
      num(spec.pbr.aoIntensity),
    );
  } else {
    parts.push('pbr:-');
  }

  if (spec.physical) {
    const p = spec.physical;
    parts.push(
      `phys:${num(p.clearcoat)}:${num(p.clearcoatRoughness)}:${num(p.sheen)}:${num(p.specularIntensity)}:${num(p.transmission)}:${num(p.thickness)}:${num(p.ior)}:${num(p.attenuation)}`,
    );
  } else {
    parts.push('phys:-');
  }

  if (spec.overlays?.length) {
    parts.push(
      'ov:' +
        spec.overlays
          .map((slot) => `${slot.name}@${slot.preset ?? '-'}(${recordFingerprint(slot.params)})`)
          .join('|'),
    );
  } else {
    parts.push('ov:-');
  }

  if (spec.fx) {
    parts.push(`fx:${spec.fx.program}:${spec.fx.blending ?? 'normal'}:${recordFingerprint(spec.fx.look)}`);
  } else {
    parts.push('fx:-');
  }

  // 做旧词汇影响外观，必须进缓存键：同族不同做旧不能共享同一材质。
  parts.push(
    spec.aging?.length ? `aging:[${[...spec.aging].sort().join(',')}]` : 'aging:-',
  );

  // 贴花槽位影响外观与图集页，必须进缓存键；排序归一避免同集不同序出两键。
  parts.push(
    spec.decals?.length ? `decal:[${[...spec.decals].sort().join(',')}]` : 'decal:-',
  );

  // Uber 逐实例通道归属：声明层决定挂哪些 attribute 通道（色调 / 图集）。
  // 通道开关是程序变体归并输入，进键；逐实例取值（色调 / UV 偏移）由几何属性承担，不进键。
  parts.push(
    `uber:${tintChannelDeclared(spec) ? 't' : '-'},${uvChannelDeclared(spec) ? 'u' : '-'}`,
  );

  return parts.join('|');
}

function num(value: number | undefined): string {
  return value === undefined ? '-' : String(value);
}
