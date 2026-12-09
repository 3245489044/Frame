/**
 * 旋钮（knob）声明：把可调参数显式写成带边界、步长、泳道的标量。
 *
 * 两层旋钮：
 * - `generative`：映射到生成侧配置（数量/密度），Node 快环即可度量；
 * - `render`：映射到渲染/氛围调参，需要无头探针度量，快环只记录、不下发结构。
 *
 * 只允许改动 schema 内声明的参数；越界值在 clamp 阶段收敛，避免试验直接动结构不变量。
 */

/** 旋钮所属泳道：生成侧 vs 渲染侧。 */
export type OptLane = 'generative' | 'render';

export interface OptKnob {
  id: string;
  /** 嵌套键路径，落到调用方的配置对象；渲染泳道为空数组。 */
  path: readonly string[];
  min: number;
  max: number;
  step: number;
  default: number;
  lane: OptLane;
  /** scalar 直接下发数值；range 下发闭区间 { min, max }。 */
  kind: 'scalar' | 'range';
  description: string;
}

export interface KnobSchema {
  readonly knobs: readonly OptKnob[];
  readonly generative: readonly OptKnob[];
  readonly render: readonly OptKnob[];
  readonly defaults: Readonly<Record<string, number>>;
  /** 收敛到边界与步长；未声明的键不保留。 */
  clamp(params: Readonly<Record<string, number>>): Record<string, number>;
  /** 生成侧参数 → 嵌套配置覆盖；渲染侧旋钮不进入结构配置。 */
  toOverrides(params: Readonly<Record<string, number>>): Record<string, unknown>;
  /** 渲染侧参数 → 扁平覆盖；未提供的键不在对象内，消费方回退默认。 */
  toRenderOverrides(params: Readonly<Record<string, number>>): Record<string, number>;
  /** 读取单个旋钮当前值；缺省回退 schema 默认。 */
  value(params: Readonly<Record<string, number>>, id: string): number;
}

export interface KnobGroups {
  generative: readonly OptKnob[];
  render?: readonly OptKnob[];
}

export function roundToStep(value: number, step: number): number {
  if (step >= 1) return Math.round(value);
  const factor = 1 / step;
  return Math.round(value * factor) / factor;
}

/** 建 schema：默认值、收敛、下发三件事都由旋钮表推出来，调用方只声明表。 */
export function createKnobSchema(groups: KnobGroups): KnobSchema {
  const render = groups.render ?? [];
  const knobs = [...groups.generative, ...render];
  const byId = new Map(knobs.map((knob) => [knob.id, knob]));
  const defaults: Record<string, number> = Object.fromEntries(knobs.map((knob) => [knob.id, knob.default]));

  const clampOne = (knob: OptKnob, raw: number): number =>
    roundToStep(Math.min(knob.max, Math.max(knob.min, raw)), knob.step);

  return {
    knobs,
    generative: groups.generative,
    render,
    defaults,
    clamp(params) {
      const out: Record<string, number> = {};
      for (const knob of knobs) {
        out[knob.id] = clampOne(knob, params[knob.id] ?? knob.default);
      }
      return out;
    },
    toOverrides(params) {
      const overrides: Record<string, unknown> = {};
      for (const knob of groups.generative) {
        const value = clampOne(knob, params[knob.id] ?? knob.default);
        let node = overrides;
        for (let i = 0; i < knob.path.length - 1; i += 1) {
          const key = knob.path[i];
          node[key] = node[key] ?? {};
          node = node[key] as Record<string, unknown>;
        }
        const leaf = knob.path[knob.path.length - 1];
        // range 旋钮下发闭区间 { min, max }；scalar 旋钮直接下发数值。
        node[leaf] = knob.kind === 'range' ? { min: Math.round(value), max: Math.round(value) } : value;
      }
      return overrides;
    },
    toRenderOverrides(params) {
      const out: Record<string, number> = {};
      for (const knob of render) {
        if (!(knob.id in params)) continue;
        out[knob.id] = clampOne(knob, params[knob.id]);
      }
      return out;
    },
    value(params, id) {
      const knob = byId.get(id);
      if (!knob) return Number.NaN;
      return params[id] ?? knob.default;
    },
  };
}
