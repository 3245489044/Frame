/** 字节缓冲：GLB / PNG 都是手工二进制，统一用这个累加器（小端、4 字节对齐）。 */

export class ByteWriter {
  private readonly chunks: Uint8Array[] = [];
  private length = 0;

  get size(): number {
    return this.length;
  }

  push(bytes: Uint8Array | number[]): this {
    const chunk = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    if (chunk.length === 0) return this;
    this.chunks.push(chunk);
    this.length += chunk.length;
    return this;
  }

  pushZero(count: number): this {
    if (count <= 0) return this;
    return this.push(new Uint8Array(count));
  }

  /** 补齐到 boundary 的整数倍（GLB 的 bufferView / chunk 都要求 4 字节对齐）。 */
  align(boundary = 4): this {
    const remainder = this.length % boundary;
    return remainder === 0 ? this : this.pushZero(boundary - remainder);
  }

  pushUint32LE(value: number): this {
    const bytes = new Uint8Array(4);
    bytes[0] = value & 0xff;
    bytes[1] = (value >>> 8) & 0xff;
    bytes[2] = (value >>> 16) & 0xff;
    bytes[3] = (value >>> 24) & 0xff;
    return this.push(bytes);
  }

  /** PNG 的 chunk 长度与 CRC 是大端；GLB 的 chunk 长度是小端，两者不可混用。 */
  pushUint32BE(value: number): this {
    const bytes = new Uint8Array(4);
    bytes[0] = (value >>> 24) & 0xff;
    bytes[1] = (value >>> 16) & 0xff;
    bytes[2] = (value >>> 8) & 0xff;
    bytes[3] = value & 0xff;
    return this.push(bytes);
  }

  toUint8Array(): Uint8Array {
    const output = new Uint8Array(this.length);
    let offset = 0;
    for (const chunk of this.chunks) {
      output.set(chunk, offset);
      offset += chunk.length;
    }
    return output;
  }
}
