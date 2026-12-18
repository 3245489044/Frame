/**
 * 通用闭合裁决：把「问题清单」按声明表映射成「处置计划」。
 *
 * 纯函数：问题码 → 处置类别 + 是否可程序化修复，由调用方提供映射表；
 * 本模块不掺几何判断、不选件、不读随机流。
 */

/** 单条处置规则：处置类别 + 能否程序化修复。 */
export interface DispositionRule<D extends string> {
  readonly disposition: D;
  readonly repairable: boolean;
}

/** 问题码 → 处置规则声明表。 */
export type DispositionTable<C extends string, D extends string> = Readonly<Record<C, DispositionRule<D>>>;

/** 单条问题的处置裁决（透传原始消息，供审计 / 门禁读数）。 */
export interface DispositionVerdict<C extends string, D extends string> extends DispositionRule<D> {
  readonly code: C;
  readonly message: string;
}

/** 处置计划：按问题出件顺序逐条裁决。 */
export interface DispositionPlan<C extends string, D extends string> {
  readonly verdicts: readonly DispositionVerdict<C, D>[];
}

/**
 * 由问题清单按映射表生成处置计划。
 * 同一输入恒出同一裁决；空清单返回空计划。
 */
export function planDispositions<C extends string, D extends string>(
  issues: readonly { readonly code: C; readonly message: string }[],
  table: DispositionTable<C, D>,
): DispositionPlan<C, D> {
  return {
    verdicts: issues.map((issue) => ({
      code: issue.code,
      ...table[issue.code],
      message: issue.message,
    })),
  };
}