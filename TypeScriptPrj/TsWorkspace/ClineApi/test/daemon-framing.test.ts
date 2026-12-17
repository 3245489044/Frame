import { describe, expect, it } from "vitest";
import { createLineFramer } from "../src/line-framer.js";

describe("line-framer", () => {
  it("reassembles JSON frames split at arbitrary chunk boundaries", () => {
    const lines: string[] = [];
    const framer = createLineFramer((line) => lines.push(line));
    const huge = JSON.stringify({
      id: "req-1",
      ok: true,
      result: { stage: "agent-storage-observe", payload: "x".repeat(200_000) },
    });
    const stream = `${JSON.stringify({ id: "req-0", ok: true })}\n${huge}\n`;
    // 故意用小块切分，命中多字节/JSON 内部任意位置。
    for (let i = 0; i < stream.length; i += 4093) {
      framer.push(stream.slice(i, i + 4093));
    }
    expect(framer.pendingChars()).toBe(0);
    expect(lines).toHaveLength(2);
    expect(JSON.parse(lines[0])).toEqual({ id: "req-0", ok: true });
    const parsed = JSON.parse(lines[1]) as { id: string; result: { payload: string } };
    expect(parsed.id).toBe("req-1");
    expect(parsed.result.payload.length).toBe(200_000);
  });

  it("handles CRLF, blank lines and multiple frames in one chunk", () => {
    const lines: string[] = [];
    const framer = createLineFramer((line) => lines.push(line));
    framer.push('{"a":1}\r\n\r\n{"b":2}\n{"c":3}\r\n');
    expect(lines).toEqual(['{"a":1}', "", '{"b":2}', '{"c":3}']);
    expect(framer.pendingChars()).toBe(0);
    // 仅 \r 而无 \n 时属于未完成行，等待后续分片/退出 flush，不提前误发射。
    framer.push('{"d":4}\r');
    expect(lines).toHaveLength(4);
    framer.flush();
    expect(lines[4]).toBe('{"d":4}');
  });

  it("flushes a trailing frame without newline on child exit", () => {
    const lines: string[] = [];
    const framer = createLineFramer((line) => lines.push(line));
    framer.push('{"ok":true,"id":"last"}');
    expect(lines).toHaveLength(0);
    expect(framer.pendingChars()).toBeGreaterThan(0);
    framer.flush();
    expect(lines).toEqual(['{"ok":true,"id":"last"}']);
    expect(framer.pendingChars()).toBe(0);
    framer.flush();
    expect(lines).toHaveLength(1);
  });

  it("drops oversized unterminated lines and reports overflow", () => {
    const lines: string[] = [];
    const dropped: number[] = [];
    const framer = createLineFramer((line) => lines.push(line), {
      maxLineChars: 32,
      onOverflow: (n) => dropped.push(n),
    });
    framer.push("x".repeat(40));
    expect(dropped).toEqual([40]);
    expect(lines).toHaveLength(0);
    framer.push('{"ok":true}\n');
    expect(lines).toEqual(['{"ok":true}']);
  });
});
