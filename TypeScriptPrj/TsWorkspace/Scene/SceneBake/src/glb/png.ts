/**
 * 零依赖 PNG 编码器（RGBA8）。
 *
 * 只写必要 chunk：IHDR / IDAT / IEND；不写 tIME、tEXt、pHYs —— 任何时间戳都会破坏
 * 「同一内容 → 同一字节」。压缩固定 level=9，同一 zlib 版本下输出稳定。
 */

import { deflateSync } from "node:zlib";
import { ByteWriter } from "./bytes.js";

const CRC_TABLE = (() => {
  const table = new Uint32Array(256);
  for (let index = 0; index < 256; index++) {
    let value = index;
    for (let bit = 0; bit < 8; bit++) {
      value = value & 1 ? 0xedb88320 ^ (value >>> 1) : value >>> 1;
    }
    table[index] = value >>> 0;
  }
  return table;
})();

function crc32(bytes: Uint8Array): number {
  let crc = 0xffffffff;
  for (let index = 0; index < bytes.length; index++) {
    crc = CRC_TABLE[(crc ^ bytes[index]) & 0xff] ^ (crc >>> 8);
  }
  return (crc ^ 0xffffffff) >>> 0;
}

function chunk(type: string, data: Uint8Array): Uint8Array {
  const writer = new ByteWriter();
  writer.pushUint32BE(data.length);
  const typeBytes = new Uint8Array(4);
  for (let index = 0; index < 4; index++) typeBytes[index] = type.charCodeAt(index);
  writer.push(typeBytes);
  writer.push(data);

  const crc = new ByteWriter();
  crc.push(typeBytes);
  crc.push(data);
  writer.pushUint32BE(crc32(crc.toUint8Array()));
  return writer.toUint8Array();
}

export interface PngImage {
  width: number;
  height: number;
  /** RGBA8，行优先，长度必须 = width × height × 4。 */
  rgba: Uint8Array;
}

export function encodePng(image: PngImage): Uint8Array {
  const { width, height, rgba } = image;
  if (!(width > 0 && height > 0)) throw new Error(`PNG 尺寸非法: ${width}x${height}`);
  if (rgba.length !== width * height * 4) {
    throw new Error(`PNG 像素长度不匹配: ${rgba.length} != ${width * height * 4}`);
  }

  const ihdr = new Uint8Array(13);
  const view = new DataView(ihdr.buffer);
  view.setUint32(0, width, false);
  view.setUint32(4, height, false);
  ihdr[8] = 8; // bit depth
  ihdr[9] = 6; // color type: RGBA
  ihdr[10] = 0; // compression
  ihdr[11] = 0; // filter
  ihdr[12] = 0; // interlace

  // 每行前置 filter byte = 0（None），保证逐像素可逆且实现简单。
  const raw = new Uint8Array(height * (width * 4 + 1));
  for (let y = 0; y < height; y++) {
    const rowStart = y * (width * 4 + 1);
    raw[rowStart] = 0;
    raw.set(rgba.subarray(y * width * 4, (y + 1) * width * 4), rowStart + 1);
  }

  const idat = deflateSync(raw, { level: 9 });

  const writer = new ByteWriter();
  writer.push(new Uint8Array([137, 80, 78, 71, 13, 10, 26, 10]));
  writer.push(chunk("IHDR", ihdr));
  writer.push(chunk("IDAT", idat));
  writer.push(chunk("IEND", new Uint8Array(0)));
  return writer.toUint8Array();
}
