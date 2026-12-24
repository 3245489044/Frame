/**
 * 稳定序列化与场景摘要：跨包唯一的「同一份数据 = 同一串字节 = 同一个摘要」实现。
 *
 * 纪律：
 * - 对象键按码元序排序（不用 localeCompare，避免 ICU/语言环境差异）。
 * - 数组保序（顺序是语义）。
 * - 数字统一四舍五入到 1e-4，-0 归一为 0，非有限数写 null。
 * - undefined 在对象里省略、在数组里写 null（与 JSON.stringify 一致）。
 *
 * 性能聚拢点（P0-3）：
 * - 只用一次 chunks 数组拼接，不再为每个数组/对象生成中间字符串再 join；
 * - 有限数字直接用 String(rounded)（与 JSON.stringify 对有限数逐位一致）；
 * - 无转义字符的字符串走快速加引号路径；
 * - 类型化数组（Float32Array / Uint32Array …）按既有对象分支的字典序键序直接输出，
 *   不分配 Object.keys/排序临时数组；结果与旧实现对拍逐位一致。
 *
 * 与 SceneBake/hash.ts 的 stableStringify 不同：那份是字节级序列化（不取整、
 * 非有限数抛错），用于 GLB 内容哈希；两者不能合并。
 */

/** 类型化数组索引键的字典序缓存：键为长度，值为 "0".."n-1" 的字典序排列。 */
const INDEX_ORDER_CACHE = new Map<number, number[]>();
const INDEX_ORDER_LIMIT = 16;

function sortedIndicesOf(length: number): number[] {
  const cached = INDEX_ORDER_CACHE.get(length);
  if (cached) return cached;
  const keys = new Array<string>(length);
  for (let i = 0; i < length; i += 1) keys[i] = String(i);
  keys.sort();
  const order = new Array<number>(length);
  for (let i = 0; i < length; i += 1) order[i] = Number(keys[i]);
  if (INDEX_ORDER_CACHE.size >= INDEX_ORDER_LIMIT) {
    const oldest = INDEX_ORDER_CACHE.keys().next().value;
    if (oldest !== undefined) INDEX_ORDER_CACHE.delete(oldest);
  }
  INDEX_ORDER_CACHE.set(length, order);
  return order;
}

/** 判断字符串是否可以不转义直接包引号（ASCII 可打印且无 " 与 \）。 */
function isPlainString(text: string): boolean {
  for (let i = 0; i < text.length; i += 1) {
    const code = text.charCodeAt(i);
    if (code < 0x20 || code === 0x22 || code === 0x5c || code >= 0xd800) return false;
  }
  return true;
}

function quoted(text: string): string {
  return isPlainString(text) ? `"${text}"` : JSON.stringify(text);
}

function numberText(value: number): string {
  if (!Number.isFinite(value)) return "null";
  // |value| ≤ 1e9 的整数乘 1e4 仍在安全整数内，roundTo(value,4) 恒等于原值。
  if (Number.isInteger(value) && Math.abs(value) <= 1e9) {
    return value === 0 ? "0" : String(value);
  }
  // 与 roundTo(value, 4) 同口径：大整数与小数都走一次 ×1e4 取整再 ÷1e4（含浮点尾数语义）。
  const rounded = Math.round(value * 1e4) / 1e4;
  return rounded === 0 ? "0" : String(rounded);
}

function pushNumber(out: string[], value: number): void {
  out.push(numberText(value));
}

function emit(value: unknown, out: string[]): void {
  if (value === null) {
    out.push("null");
    return;
  }
  const kind = typeof value;
  if (kind === "number") {
    pushNumber(out, value as number);
    return;
  }
  if (kind === "string") {
    out.push(quoted(value as string));
    return;
  }
  if (kind === "boolean") {
    out.push(value === true ? "true" : "false");
    return;
  }
  if (kind === "undefined") {
    out.push("null");
    return;
  }
  if (Array.isArray(value)) {
    out.push("[");
    // 数字数组（几何顶点 / 索引等）按批拼接，避免为每个数字向 chunks 推一个极小字符串。
    const numBuf: string[] = [];
    let first = true;
    const flushNumbers = (): void => {
      if (numBuf.length === 0) return;
      if (!first) out.push(",");
      first = false;
      out.push(numBuf.length === 1 ? numBuf[0]! : numBuf.join(","));
      numBuf.length = 0;
    };
    for (let i = 0; i < value.length; i += 1) {
      // 稀疏数组的空槽在旧实现里被 Array.map 跳过，join 后留下空段；这里保持逐位一致。
      if (!(i in value)) {
        flushNumbers();
        if (!first) out.push(",");
        first = false;
        continue;
      }
      const item = value[i];
      if (typeof item === "number") {
        numBuf.push(numberText(item));
        if (numBuf.length >= 1024) flushNumbers();
        continue;
      }
      flushNumbers();
      if (!first) out.push(",");
      first = false;
      emit(item, out);
    }
    flushNumbers();
    out.push("]");
    return;
  }
  if (kind === "object") {
    // 类型化数组：旧实现走对象分支（键 = 索引，码元序排序）。这里直接按同一顺序输出。
    if (ArrayBuffer.isView(value) && !(value instanceof DataView)) {
      const typed = value as unknown as { readonly length: number; readonly [index: number]: number | bigint };
      const order = sortedIndicesOf(typed.length);
      out.push("{");
      for (let i = 0; i < order.length; i += 1) {
        if (i > 0) out.push(",");
        const index = order[i];
        out.push(`"${index}":`);
        const item = typed[index];
        if (typeof item === "bigint") out.push("null");
        else pushNumber(out, item);
      }
      out.push("}");
      return;
    }
    const record = value as Record<string, unknown>;
    const keys = Object.keys(record);
    keys.sort();
    out.push("{");
    let first = true;
    for (const key of keys) {
      const item = record[key];
      if (item === undefined) continue;
      if (!first) out.push(",");
      first = false;
      out.push(quoted(key), ":");
      emit(item, out);
    }
    out.push("}");
    return;
  }
  out.push("null");
}

/** 稳定序列化：键排序、数字四舍五入到 1e-4、跳过 undefined。 */
export function canonical(value: unknown): string {
  const out: string[] = [];
  emit(value, out);
  return out.join("");
}

/**
 * 对「scope + canonical 文本」做 xmur3 哈希，结果与 `hashSeed(scope, canonical(value))`
 * 逐位一致，但不做 `parts.join("")` 的整串复制（大布局文本场可达数十 MB）。
 */
function hashScopeAndCanonical(scope: string, text: string): number {
  const total = scope.length + text.length;
  let hash = 1779033703 ^ total;
  for (let i = 0; i < scope.length; i += 1) {
    hash = Math.imul(hash ^ scope.charCodeAt(i), 3432918353);
    hash = (hash << 13) | (hash >>> 19);
  }
  for (let i = 0; i < text.length; i += 1) {
    hash = Math.imul(hash ^ text.charCodeAt(i), 3432918353);
    hash = (hash << 13) | (hash >>> 19);
  }
  hash = Math.imul(hash ^ (hash >>> 16), 2246822507);
  hash = Math.imul(hash ^ (hash >>> 13), 3266489909);
  return (hash ^ (hash >>> 16)) >>> 0;
}

/** 8 位十六进制摘要；scope 是调用方的盐值，保持各自既有口径。 */
export function digestOf(scope: string, value: unknown): string {
  return hashScopeAndCanonical(scope, canonical(value))
    .toString(16)
    .padStart(8, "0");
}

/** 数值型 xmur3 摘要：等价于 `hashSeed(scope, canonical(value))`，供需要原始 32 位种子的调用点复用。 */
export function hashSeedOfCanonical(scope: string, value: unknown): number {
  return hashScopeAndCanonical(scope, canonical(value));
}

/** 复用已生成的 canonical 文本做摘要（调用方已有文本时避免再次序列化）。 */
export function digestOfCanonical(scope: string, text: string): string {
  return hashScopeAndCanonical(scope, text)
    .toString(16)
    .padStart(8, "0");
}