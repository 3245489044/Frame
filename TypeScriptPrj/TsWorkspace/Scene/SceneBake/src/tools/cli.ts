/**
 * 工具入口：`node build/tools/cli.js migrate-boxes --in <params.json|json> [--out <result.json>]`
 *
 * 与主 CLI 同一套约定：stdout 单行 JSON，退出码 0/1。
 */
import { existsSync, writeFileSync } from "node:fs";
import { readText } from "../io.js";
import { runMigrateBoxes } from "./migrateBoxes.js";

const args = process.argv.slice(2);
const action = args[0];
const flag = (name: string): string | undefined => {
  const index = args.indexOf(name);
  return index >= 0 ? args[index + 1] : undefined;
};

function emit(result: Record<string, unknown>, outPath?: string): never {
  const line = JSON.stringify(result);
  if (outPath) writeFileSync(outPath, `${JSON.stringify(result, null, 2)}\n`);
  console.log(line);
  process.exit(result["status"] === "success" ? 0 : 1);
}

try {
  const input = flag("--in");
  if (!input) throw new Error("缺少 --in");
  const payload = existsSync(input) ? readText(input) : input;
  if (action === "migrate-boxes") {
    const result = runMigrateBoxes(payload) as unknown as Record<string, unknown>;
    emit(result, flag("--out"));
  }
  throw new Error(`未知工具动作: ${String(action)}`);
} catch (error) {
  const message = error instanceof Error ? error.message : String(error);
  emit({ status: "failure", message }, flag("--out"));
}
