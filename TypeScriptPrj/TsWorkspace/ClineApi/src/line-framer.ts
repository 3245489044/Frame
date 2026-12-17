/**
 * JSON-Line 分帧器：把任意分片的 stdout chunk 重新拼成完整行。
 *
 * 背景：执行面 engine 会输出超大的终帧/观测帧（例如编辑结果、fs-sink observe）；
 * 子进程 stdout pipe 的 chunk 边界与行边界无关，直接 `chunk.split(/\r?\n/)` 会把被切开的
 * JSON 行两半都丢掉，导致控制面 pending 永不结算、看门狗在最后阶段误杀 engine。
 * 本模块只做确定性字节流拼行，不做 JSON 解析。
 */

export interface LineFramerOptions {
  /** 单行最大缓冲字符数；超过时丢弃当前缓冲并回调 overflow（默认 64M，避免无限内存）。 */
  maxLineChars?: number;
  onOverflow?: (droppedChars: number) => void;
}

export interface LineFramer {
  push(chunk: string): void;
  flush(): void;
  pendingChars(): number;
}

const DEFAULT_MAX_LINE_CHARS = 64 * 1024 * 1024;

export function createLineFramer(onLine: (line: string) => void, options: LineFramerOptions = {}): LineFramer {
  const maxLineChars = options.maxLineChars && options.maxLineChars > 0 ? options.maxLineChars : DEFAULT_MAX_LINE_CHARS;
  let buffer = "";

  const emit = (raw: string): void => {
    const line = raw.endsWith("\r") ? raw.slice(0, -1) : raw;
    onLine(line);
  };

  return {
    push(chunk: string): void {
      if (!chunk) return;
      buffer += chunk;
      let newlineIndex = buffer.indexOf("\n");
      while (newlineIndex >= 0) {
        const raw = buffer.slice(0, newlineIndex);
        buffer = buffer.slice(newlineIndex + 1);
        emit(raw);
        newlineIndex = buffer.indexOf("\n");
      }
      if (buffer.length > maxLineChars) {
        const dropped = buffer.length;
        buffer = "";
        options.onOverflow?.(dropped);
      }
    },
    flush(): void {
      if (!buffer) return;
      const raw = buffer;
      buffer = "";
      emit(raw);
    },
    pendingChars(): number {
      return buffer.length;
    },
  };
}
