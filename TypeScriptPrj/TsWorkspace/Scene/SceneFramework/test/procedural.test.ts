import { describe, expect, it } from "vitest";
import {
  bakeMapPixels,
  clamp01,
  createRng,
  fbm2,
  hashSeed,
  noise2,
  smooth01,
  tileFbm,
  toSRGB,
} from "../src/index.js";

describe("createRng", () => {
  it("同 seed 序列一致，不同 seed 不同", () => {
    const a = createRng(42);
    const b = createRng(42);
    const c = createRng(43);
    const seqA = [a.next(), a.next(), a.next()];
    const seqB = [b.next(), b.next(), b.next()];
    const seqC = [c.next(), c.next(), c.next()];
    expect(seqA).toEqual(seqB);
    expect(seqA).not.toEqual(seqC);
  });

  it("范围与整数边界", () => {
    const rng = createRng(7);
    for (let i = 0; i < 200; i++) {
      const value = rng.next();
      expect(value).toBeGreaterThanOrEqual(0);
      expect(value).toBeLessThan(1);
      const int = rng.int(2, 5);
      expect(int).toBeGreaterThanOrEqual(2);
      expect(int).toBeLessThanOrEqual(5);
      expect(Number.isInteger(int)).toBe(true);
    }
  });

  it("pick 空数组抛出错误，fork 可复现", () => {
    const rng = createRng(1);
    expect(() => rng.pick([])).toThrow();
    expect(rng.pick(["a"])).toBe("a");
    const left = createRng(9).fork(3);
    const right = createRng(9).fork(3);
    expect(left.next()).toBe(right.next());
  });

  it("hashSeed 稳定", () => {
    expect(hashSeed("dock", 3)).toBe(hashSeed("dock", 3));
    expect(hashSeed("dock", 3)).not.toBe(hashSeed("dock", 4));
  });
});

describe("noise", () => {
  it("值噪声在 0..1，且按整数周期平铺", () => {
    for (let i = 0; i < 100; i++) {
      const value = noise2(i * 0.37, i * 0.11);
      expect(value).toBeGreaterThanOrEqual(0);
      expect(value).toBeLessThanOrEqual(1);
    }
    expect(noise2(1.3, 2.7, 8)).toBeCloseTo(noise2(9.3, 2.7, 8), 12);
  });

  it("fbm / tileFbm 在 0..1，且确定性", () => {
    const a = fbm2(1.7, 2.3, 4);
    expect(a).toBe(fbm2(1.7, 2.3, 4));
    expect(a).toBeGreaterThanOrEqual(0);
    expect(a).toBeLessThanOrEqual(1);

    const tiled = tileFbm(0.3, 0.6, 8, 4);
    expect(tiled).toBe(tileFbm(0.3, 0.6, 8, 4));
    expect(tiled).toBeGreaterThanOrEqual(0);
    expect(tiled).toBeLessThanOrEqual(1);
    expect(tileFbm(0.3, 0.6, 8, 4)).toBeCloseTo(tileFbm(1.3, 0.6, 8, 4), 12);
  });

  it("clamp01 / smooth01 / toSRGB 边界", () => {
    expect(clamp01(-1)).toBe(0);
    expect(clamp01(2)).toBe(1);
    expect(smooth01(0, 1, -1)).toBe(0);
    expect(smooth01(0, 1, 2)).toBe(1);
    expect(toSRGB(0)).toBe(0);
    expect(toSRGB(1)).toBeCloseTo(1, 6);
  });
});

describe("bakeMapPixels", () => {
  it("保持尺寸、alpha 与常量采样结果", () => {
    const pixels = bakeMapPixels(4, () => ({
      r: 1,
      g: 0,
      b: 0,
      height: 0.5,
      rough: 0,
      metal: 1,
      ao: 1,
    }));
    expect(pixels.albedo).toHaveLength(4 * 4 * 4);
    expect(pixels.normal).toHaveLength(4 * 4 * 4);
    expect(pixels.orm).toHaveLength(4 * 4 * 4);

    expect(Array.from(pixels.albedo.slice(0, 4))).toEqual([255, 0, 0, 255]);
    expect(Array.from(pixels.orm.slice(0, 4))).toEqual([255, 0, 255, 255]);
    expect(pixels.normal[0]).toBeGreaterThanOrEqual(127);
    expect(pixels.normal[0]).toBeLessThanOrEqual(128);
    expect(pixels.normal[1]).toBeGreaterThanOrEqual(127);
    expect(pixels.normal[1]).toBeLessThanOrEqual(128);
    expect(pixels.normal[2]).toBe(255);
    expect(pixels.normal[3]).toBe(255);
  });

  it("高度沿 u 递增时法线 X 分量为负", () => {
    const pixels = bakeMapPixels(8, (u) => ({
      r: 0.5,
      g: 0.5,
      b: 0.5,
      height: u,
      rough: 0.5,
      metal: 0,
      ao: 1,
    }), false, 8);
    const index = (4 * 8 + 4) * 4;
    expect(pixels.normal[index]).toBeLessThan(128);
    expect(pixels.normal[index + 2]).toBeGreaterThan(128);
  });
});
