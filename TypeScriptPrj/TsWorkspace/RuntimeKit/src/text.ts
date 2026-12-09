/**
 * 文案内核：多语言表的查表、点路径取节点、占位插值与回退。
 *
 * 约定：
 * - 文本表由调用方注入（`{ locale: { ...嵌套 JSON } }`），本模块不认识任何具体语言或产品文案；
 * - key 用点路径（`objective.cutSignal`）；缺 key 先回退到 fallback 语言，仍缺则返回 key 本身，
 *   便于测试与评审直接暴露漏译条目；
 * - 占位形如 `{name}`，缺参保留占位，不静默吞掉；
 * - 不依赖 DOM、不读文件、不做格式化——数字与单位的格式化由调用方负责。
 */

/** 文案参数：`{name}` 形式占位。 */
export type TextParams = Record<string, string | number | undefined>;

/** 复合消息：标题 + 详情（对应 HUD 的双行提示）。 */
export interface TextMessage {
  readonly title: string;
  readonly detail?: string;
}

/** 单条提示载体：key + 参数；UI 侧解析成文本。 */
export interface TextRef {
  readonly key: string;
  readonly params?: TextParams;
}

type MessageTable = Record<string, unknown>;

export interface TextTableOptions {
  /** 语言表：`locale → 嵌套文案对象`。 */
  readonly tables: Readonly<Record<string, MessageTable>>;
  /** 回退语言；必须是 tables 里的键。 */
  readonly fallback: string;
}

export interface TextTable {
  /** 选择当前语言；未知语言回退到 fallback。 */
  setLocale(locale: string): void;
  locale(): string;
  /** 取文案；当前语言 → fallback → key 本身。 */
  t(key: string, params?: TextParams): string;
  /** key 是否在任一已加载语言表里登记。 */
  has(key: string): boolean;
  /** 解析提示载体；null/undefined 表示静默（无提示）。 */
  resolve(ref: TextRef | null | undefined): string | null;
  /** 取复合消息；`subKey` 取对象内的子键作为标题（如 `objective.holdout` 下的 `standBy`）。 */
  message(key: string, params?: TextParams, subKey?: string): TextMessage;
}

/** 按点路径取嵌套节点；取不到返回 undefined。 */
function lookupNode(table: MessageTable, key: string): unknown {
  let node: unknown = table;
  for (const segment of key.split(".")) {
    if (!node || typeof node !== "object") return undefined;
    node = (node as Record<string, unknown>)[segment];
  }
  return node;
}

/** 把 `{name}` 占位替换为参数；缺参保留占位。 */
function interpolate(message: string, params?: TextParams): string {
  if (!params) return message;
  return message.replace(/\{(\w+)\}/g, (match, name: string) => {
    const value = params[name];
    return value === undefined ? match : String(value);
  });
}

export function createTextTable(options: TextTableOptions): TextTable {
  const tables = options.tables;
  const fallback = options.fallback;
  if (!tables[fallback]) throw new Error(`TextTable: fallback 语言表缺失 (${fallback})`);
  let active = fallback;

  const pick = (key: string): unknown =>
    lookupNode(tables[active], key) ?? lookupNode(tables[fallback], key);

  return {
    setLocale(locale: string): void {
      active = tables[locale] ? locale : fallback;
    },
    locale(): string {
      return active;
    },
    t(key: string, params?: TextParams): string {
      const node = pick(key);
      return typeof node === "string" ? interpolate(node, params) : key;
    },
    has(key: string): boolean {
      return pick(key) !== undefined;
    },
    resolve(ref: TextRef | null | undefined): string | null {
      return ref ? interpolate(String(pick(ref.key) ?? ref.key), ref.params) : null;
    },
    message(key: string, params?: TextParams, subKey?: string): TextMessage {
      const node = pick(key);
      if (!node || typeof node !== "object") return { title: key };
      const record = node as Record<string, unknown>;
      const titleNode = subKey ? record[subKey] : record.title;
      const title = typeof titleNode === "string" ? interpolate(titleNode, params) : key;
      const detail = typeof record.detail === "string" ? interpolate(record.detail, params) : undefined;
      return { title, detail };
    },
  };
}
