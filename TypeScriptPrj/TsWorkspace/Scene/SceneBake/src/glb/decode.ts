/**
 * PNG 解码（只支持本包写出的形态：8bit RGBA、filter=0、非隔行）。
 *
 * 为什么需要它：预览差异必须基于「基线图」的实际像素，而不是重算的指标；
 * 只存指标会让 diff 退化成不可验证的二次源。
 */

import { inflateSync } from "node:zlib";
import { SceneBakeError } from "../errors.js";

export interface DecodedPng {
  readonly width: number;
  readonly height: number;
  readonly rgba: Uint8Array;
}

function u32(bytes: Uint8Array, offset: number): number {
  return (
    ((bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3]) >>> 0
  );
}

export function decodePng(bytes: Uint8Array): DecodedPng {
  if (bytes.length < 8) throw new SceneBakeError("png/truncated", "PNG 长度不足");
  const signature = [137, 80, 78, 71, 13, 10, 26, 10];
  for (let index = 0; index < 8; index++) {
    if (bytes[index] !== signature[index]) {
      throw new SceneBakeError("png/magic-mismatch", "不是 PNG 文件");
    }
  }

  let width = 0;
  let height = 0;
  let bitDepth = 0;
  let colorType = 0;
  let interlace = 0;
  const idat: Uint8Array[] = [];

  let offset = 8;
  while (offset + 8 <= bytes.length) {
    const length = u32(bytes, offset);
    const type = String.fromCharCode(
      bytes[offset + 4],
      bytes[offset + 5],
      bytes[offset + 6],
      bytes[offset + 7],
    );
    const dataStart = offset + 8;
    const dataEnd = dataStart + length;
    if (dataEnd > bytes.length) throw new SceneBakeError("png/chunk-overflow", "PNG chunk 越界");

    if (type === "IHDR") {
      width = u32(bytes, dataStart);
      height = u32(bytes, dataStart + 4);
      bitDepth = bytes[dataStart + 8];
      colorType = bytes[dataStart + 9];
      interlace = bytes[dataStart + 12];
    } else if (type === "IDAT") {
      idat.push(bytes.subarray(dataStart, dataEnd));
    } else if (type === "IEND") {
      break;
    }
    offset = dataEnd + 4; // 跳过 CRC
  }

  if (width <= 0 || height <= 0) throw new SceneBakeError("png/ihdr-missing", "PNG 缺少有效 IHDR");
  if (bitDepth !== 8 || colorType !== 6) {
    throw new SceneBakeError(
      "png/format-unsupported",
      `只支持 8bit RGBA（实际 bitDepth=${bitDepth} colorType=${colorType}）`,
    );
  }
  if (interlace !== 0) throw new SceneBakeError("png/interlace-unsupported", "不支持隔行 PNG");
  if (idat.length === 0) throw new SceneBakeError("png/idat-missing", "PNG 缺少 IDAT");

  const total = idat.reduce((sum, part) => sum + part.length, 0);
  const compressed = new Uint8Array(total);
  let cursor = 0;
  for (const part of idat) {
    compressed.set(part, cursor);
    cursor += part.length;
  }

  const raw = inflateSync(compressed);
  const stride = width * 4;
  if (raw.length !== height * (stride + 1)) {
    throw new SceneBakeError(
      "png/data-length-mismatch",
      `解压后长度 ${raw.length} 与期望 ${height * (stride + 1)} 不符`,
    );
  }

  const rgba = new Uint8Array(height * stride);
  for (let y = 0; y < height; y++) {
    const rowStart = y * (stride + 1);
    const filter = raw[rowStart];
    if (filter !== 0) {
      throw new SceneBakeError("png/filter-unsupported", `只支持 filter=0（实际 ${filter}）`);
    }
    rgba.set(raw.subarray(rowStart + 1, rowStart + 1 + stride), y * stride);
  }

  return { width, height, rgba };
}
