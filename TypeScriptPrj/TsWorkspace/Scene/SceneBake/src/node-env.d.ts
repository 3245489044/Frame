/**
 * 极简 Node 运行时类型声明。
 *
 * 本仓 TypeScript 工作区没有安装 `@types/node`（依赖装配走 pnpm 的 workspace:/catalog:，
 * 根 `npm install` 不可用），因此 SceneBake 只声明自己实际用到的运行时表面。
 * 目的不是伪造 Node 类型，而是让编译期只覆盖真实调用点，避免多装一套类型定义。
 *
 * 约束：新增 Node API 必须先在此声明，禁止用 `any` 绕过。
 */

declare const process: {
  argv: string[];
  execPath: string;
  platform: string;
  env: Record<string, string | undefined>;
  cwd(): string;
  exit(code?: number): never;
  exitCode?: number;
  pid: number;
  stdout: { write(chunk: string): boolean };
  stderr: { write(chunk: string): boolean };
};

declare module "node:fs" {
  export function readFileSync(path: string, encoding: "utf8"): string;
  export function readFileSync(path: string): Uint8Array;
  export function writeFileSync(path: string, data: string | Uint8Array): void;
  export function existsSync(path: string): boolean;
  export function mkdirSync(path: string, options?: { recursive?: boolean }): void;
  export function renameSync(from: string, to: string): void;
  export function rmSync(path: string, options?: { recursive?: boolean; force?: boolean }): void;
  export function copyFileSync(from: string, to: string): void;
  export function linkSync(existing: string, newPath: string): void;
  export function readdirSync(path: string): string[];
  export function statSync(path: string): {
    size: number;
    mtimeMs: number;
    isDirectory(): boolean;
    isFile(): boolean;
  };
}

declare module "node:path" {
  export function join(...parts: string[]): string;
  export function dirname(path: string): string;
  export function basename(path: string, ext?: string): string;
  export function extname(path: string): string;
  export function resolve(...parts: string[]): string;
  export function relative(from: string, to: string): string;
  export function isAbsolute(path: string): boolean;
  export const sep: string;
}

declare module "node:crypto" {
  interface HashLike {
    update(data: string | Uint8Array): HashLike;
    digest(encoding: "hex"): string;
  }
  export function createHash(algorithm: string): HashLike;
}

declare module "node:zlib" {
  export function deflateSync(data: Uint8Array, options?: { level?: number }): Uint8Array;
  export function inflateSync(data: Uint8Array): Uint8Array;
}

declare module "node:url" {
  export function pathToFileURL(path: string): { href: string };
  export function fileURLToPath(url: string | { href: string }): string;
}

declare module "node:os" {
  export function availableParallelism(): number;
  export function tmpdir(): string;
}

declare module "node:child_process" {
  interface ChildStream {
    on(event: "data", listener: (chunk: unknown) => void): void;
  }
  interface ChildProcess {
    pid?: number;
    readonly stdout: ChildStream | null;
    readonly stderr: ChildStream | null;
    on(event: "error", listener: (error: Error) => void): void;
    on(event: "exit", listener: (code: number | null, signal: string | null) => void): void;
    kill(signal?: string): boolean;
  }
  export function spawn(
    command: string,
    args: readonly string[],
    options: { cwd?: string; stdio?: "pipe" | "ignore" | "inherit" },
  ): ChildProcess;
}
