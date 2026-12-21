/**
 * 内容寻址键（Content-Addressed Key）—— 引擎无关纯计算，构建期与运行期同一份实现。
 *
 * 为什么不用 `node:crypto`：SceneBake（Node 构建期）与产品运行时（浏览器 / Worker）必须算出
 * **逐字节相同**的键，否则「构建期预烘的产物」在运行期永远查不到、等于白烘。
 * 这里用纯 TS 实现 SHA-256（同算法同输出，Node 侧 `sha256Hex` 对同一字符串结果一致），
 * 再加规范化 JSON 序列化，保证同一逻辑输入只有一种字节表示。
 *
 * 键的组成（Godot DDC / Unreal DDC 同口径）：
 *   key = sha256(canonicalJson({ kind, input, params, builderVersion }))
 * - `input`：输入内容摘要（配方字节 / 源网格字节的 SHA-256），不是路径；
 * - `params`：影响产物的参数（表面层口径、档位表……），按规范化 JSON 入账；
 * - `builderVersion`：生成器版本（见 `CONTENT_BUILDERS`），生成器算法变了键必须跟着变。
 *
 * 位置：`SceneFramework/src/cache/contentAddress.ts`（纯 TS，零依赖；SceneBake 与产品运行时共用）。
 */

const SHA256_K = new Uint32Array([
  0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
  0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
  0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
  0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
  0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
  0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
  0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
  0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
]);

function rotr(value: number, bits: number): number {
  return (value >>> bits) | (value << (32 - bits));
}

/** 统一把字符串 / 字节数组转成 UTF-8 字节视图（手写编码，不依赖 DOM 的 TextEncoder）。 */
export function utf8Bytes(input: string | Uint8Array): Uint8Array {
  if (typeof input !== "string") return input;
  const out: number[] = [];
  for (let i = 0; i < input.length; i += 1) {
    let code = input.charCodeAt(i);
    if (code >= 0xd800 && code <= 0xdbff && i + 1 < input.length) {
      const next = input.charCodeAt(i + 1);
      if (next >= 0xdc00 && next <= 0xdfff) {
        code = 0x10000 + ((code - 0xd800) << 10) + (next - 0xdc00);
        i += 1;
      }
    }
    if (code < 0x80) out.push(code);
    else if (code < 0x800) out.push(0xc0 | (code >> 6), 0x80 | (code & 0x3f));
    else if (code < 0x10000) out.push(0xe0 | (code >> 12), 0x80 | ((code >> 6) & 0x3f), 0x80 | (code & 0x3f));
    else {
      out.push(
        0xf0 | (code >> 18),
        0x80 | ((code >> 12) & 0x3f),
        0x80 | ((code >> 6) & 0x3f),
        0x80 | (code & 0x3f),
      );
    }
  }
  return Uint8Array.from(out);
}

/**
 * SHA-256 → 64 位小写十六进制。
 *
 * 纯 TS、同步、确定性；与 Node `crypto.createHash("sha256")` 对同一字节序列结果一致。
 */
export function sha256Hex(input: string | Uint8Array): string {
  const bytes = utf8Bytes(input);
  const byteLength = bytes.length;
  // 填充：原文 + 0x80 + 若干 0x00 + 64 位大端位长，总长为 64 字节整数倍。
  const paddedLength = (((byteLength + 8) >> 6) + 1) << 6;
  const padded = new Uint8Array(paddedLength);
  padded.set(bytes);
  padded[byteLength] = 0x80;
  const view = new DataView(padded.buffer);
  const bitLength = byteLength * 8;
  view.setUint32(paddedLength - 8, Math.floor(bitLength / 0x100000000), false);
  view.setUint32(paddedLength - 4, bitLength >>> 0, false);

  const hash = new Uint32Array([
    0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19,
  ]);
  const w = new Uint32Array(64);

  for (let offset = 0; offset < paddedLength; offset += 64) {
    for (let i = 0; i < 16; i += 1) w[i] = view.getUint32(offset + i * 4, false);
    for (let i = 16; i < 64; i += 1) {
      const x = w[i - 15] as number;
      const y = w[i - 2] as number;
      const s0 = rotr(x, 7) ^ rotr(x, 18) ^ (x >>> 3);
      const s1 = rotr(y, 17) ^ rotr(y, 19) ^ (y >>> 10);
      w[i] = ((w[i - 16] as number) + s0 + (w[i - 7] as number) + s1) >>> 0;
    }
    let a = hash[0] as number;
    let b = hash[1] as number;
    let c = hash[2] as number;
    let d = hash[3] as number;
    let e = hash[4] as number;
    let f = hash[5] as number;
    let g = hash[6] as number;
    let h = hash[7] as number;
    for (let i = 0; i < 64; i += 1) {
      const s1 = rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25);
      const ch = (e & f) ^ (~e & g);
      const temp1 = (h + s1 + ch + (SHA256_K[i] as number) + (w[i] as number)) >>> 0;
      const s0 = rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22);
      const maj = (a & b) ^ (a & c) ^ (b & c);
      const temp2 = (s0 + maj) >>> 0;
      h = g;
      g = f;
      f = e;
      e = (d + temp1) >>> 0;
      d = c;
      c = b;
      b = a;
      a = (temp1 + temp2) >>> 0;
    }
    hash[0] = ((hash[0] as number) + a) >>> 0;
    hash[1] = ((hash[1] as number) + b) >>> 0;
    hash[2] = ((hash[2] as number) + c) >>> 0;
    hash[3] = ((hash[3] as number) + d) >>> 0;
    hash[4] = ((hash[4] as number) + e) >>> 0;
    hash[5] = ((hash[5] as number) + f) >>> 0;
    hash[6] = ((hash[6] as number) + g) >>> 0;
    hash[7] = ((hash[7] as number) + h) >>> 0;
  }

  let hex = "";
  for (let i = 0; i < 8; i += 1) hex += (hash[i] as number).toString(16).padStart(8, "0");
  return hex;
}

/**
 * 规范化 JSON：对象键按字典序、丢弃 `undefined` 字段、-0 归一为 0、数组保持顺序。
 * 同一逻辑对象只有一种字节表示，键才不会因字段书写顺序不同而漂移。
 */
export function canonicalJson(value: unknown): string {
  return JSON.stringify(normalizeValue(value, ""));
}

function normalizeValue(value: unknown, path: string): unknown {
  if (value === null) return null;
  const kind = typeof value;
  if (kind === "string" || kind === "boolean") return value;
  if (kind === "number") {
    const num = value as number;
    if (!Number.isFinite(num)) {
      throw new TypeError(`contentAddress: 非有限数字不能进入内容寻址键（${path || "$"}）`);
    }
    return Object.is(num, -0) ? 0 : num;
  }
  if (kind === "bigint") throw new TypeError(`contentAddress: bigint 不能进入内容寻址键（${path || "$"}）`);
  if (kind === "undefined" || kind === "function" || kind === "symbol") {
    throw new TypeError(`contentAddress: 不可序列化值不能进入内容寻址键（${path || "$"}）`);
  }
  if (Array.isArray(value)) {
    return value.map((item, index) => {
      if (item === undefined) return null;
      return normalizeValue(item, `${path}[${index}]`);
    });
  }
  if (ArrayBuffer.isView(value)) {
    return { $bytes: sha256Hex(new Uint8Array(value.buffer, value.byteOffset, value.byteLength)) };
  }
  const record = value as Record<string, unknown>;
  const out: Record<string, unknown> = {};
  for (const key of Object.keys(record).sort()) {
    const item = record[key];
    if (item === undefined) continue;
    out[key] = normalizeValue(item, `${path}.${key}`);
  }
  return out;
}

/** 生成器版本表：键名与产物 `kind`（键前缀 / 缓存目录名）一一对应；构建期与运行期共同引用。 */
export const CONTENT_BUILDERS = Object.freeze({
  /** SceneBake 单件烘焙（配方 → GLB）。 */
  bake: "scene-bake/1.0.0",
  /** 运行时 / 构建期共用的 LOD 链生成器（LodChain/v1）。 */
  "lod-chain": "lod-chain/1.0.0",
  /** 运行时模型产物（RuntimeModelSpec → 实例 + 层级）。 */
  "runtime-model": "runtime-model/1.0.0",
});

export type ContentBuilderKind = keyof typeof CONTENT_BUILDERS;

export interface ContentAddressParts {
  /** 产物类别（`bake` / `lod-chain` / …），进键前缀也进键体。 */
  readonly kind: string;
  /** 输入内容摘要（SHA-256 hex）或稳定标识串。 */
  readonly input: string;
  /** 影响产物的参数；缺省 null。 */
  readonly params?: unknown;
  /** 生成器版本；缺省取 `CONTENT_BUILDERS[kind]`（未知 kind 必须显式给）。 */
  readonly builderVersion?: string;
}

export interface ContentAddressKey {
  /** 完整键串：`<kind>/v1:<sha256 hex>`，可直接作为目录名 / 文件名。 */
  readonly key: string;
  readonly kind: string;
  readonly digest: string;
  readonly builderVersion: string;
}

/** 计算内容寻址键（带组成部分，便于诊断时解释键从哪来）。 */
export function contentAddressOf(parts: ContentAddressParts): ContentAddressKey {
  const builderVersion =
    parts.builderVersion ?? (CONTENT_BUILDERS as Readonly<Record<string, string>>)[parts.kind];
  if (!builderVersion) {
    throw new Error(`contentAddress: 未知产物类别 ${parts.kind}，必须显式提供 builderVersion`);
  }
  if (typeof parts.input !== "string" || parts.input.length === 0) {
    throw new Error("contentAddress: input 不能为空");
  }
  const digest = sha256Hex(
    canonicalJson({
      kind: parts.kind,
      input: parts.input,
      params: parts.params ?? null,
      builderVersion,
    }),
  );
  return { key: `${parts.kind}/v1:${digest}`, kind: parts.kind, digest, builderVersion };
}

/** 只要键串时用这个（内容寻址缓存 / 目录名）。 */
export function contentAddressKey(parts: ContentAddressParts): string {
  return contentAddressOf(parts).key;
}

/** 字节数组 / 浮点数组的内容摘要（LOD 源几何、GLB 等二进制输入的 inputHash）。 */
export function contentDigestOfBytes(...chunks: readonly (Uint8Array | Float32Array | Uint32Array)[]): string {
  let total = 0;
  for (const chunk of chunks) total += chunk.byteLength;
  const merged = new Uint8Array(total);
  let offset = 0;
  for (const chunk of chunks) {
    const view = new Uint8Array(chunk.buffer, chunk.byteOffset, chunk.byteLength);
    merged.set(view, offset);
    offset += view.byteLength;
  }
  return sha256Hex(merged);
}