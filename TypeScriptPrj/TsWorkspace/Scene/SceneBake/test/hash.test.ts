import { describe, expect, it } from "vitest";
import { contentHash, sha256Hex, stableStringify, stableStringifyPretty } from "../src/hash.js";

describe("stableStringify", () => {
  it("按键字节序排序，与插入顺序无关", () => {
    const a = stableStringify({ b: 1, a: 2, c: { z: true, y: false } });
    const b = stableStringify({ c: { y: false, z: true }, a: 2, b: 1 });
    expect(a).toBe(b);
    expect(a).toBe('{"a":2,"b":1,"c":{"y":false,"z":true}}');
  });

  it("数组保序（顺序是语义）", () => {
    expect(stableStringify([3, 1, 2])).toBe("[3,1,2]");
  });

  it("-0 归一为 0；非有限数字直接抛", () => {
    expect(stableStringify(-0)).toBe("0");
    expect(() => stableStringify(Number.NaN)).toThrow();
    expect(() => stableStringify(Number.POSITIVE_INFINITY)).toThrow();
  });

  it("对象里的 undefined 省略、数组里的 undefined 写 null", () => {
    expect(stableStringify({ a: undefined, b: 1 })).toBe('{"b":1}');
    expect(stableStringify([undefined, 1])).toBe("[null,1]");
  });

  it("缩进版与紧凑版是同一份内容", () => {
    const value = { b: [1, { d: 2 }], a: "x" };
    expect(stableStringifyPretty(value)).toContain("\n");
    expect(JSON.parse(stableStringifyPretty(value))).toEqual(value);
  });
});

describe("contentHash / sha256Hex", () => {
  it("同一内容同串哈希（与键顺序无关）", () => {
    expect(contentHash({ a: 1, b: 2 })).toBe(contentHash({ b: 2, a: 1 }));
    expect(contentHash({ a: 1 })).not.toBe(contentHash({ a: 2 }));
  });

  it("字节输入与字符串输入都受支持", () => {
    expect(sha256Hex(new Uint8Array([1, 2, 3]))).toHaveLength(64);
    expect(sha256Hex("abc")).toBe("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
  });
});
