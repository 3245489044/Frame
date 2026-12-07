/**
 * PropBuilder 注册表。kind 必须显式注册，未知 kind 不兜底。
 */

import type { PropBuilder } from "./context.js";

export class PropRegistry {
  private readonly builders = new Map<string, PropBuilder>();

  register(builder: PropBuilder): this {
    if (!builder.kind) throw new Error("PropBuilder.kind 不能为空");
    if (this.builders.has(builder.kind)) {
      throw new Error(`PropBuilder 重复注册: ${builder.kind}`);
    }
    this.builders.set(builder.kind, builder);
    return this;
  }

  registerAll(builders: readonly PropBuilder[]): this {
    for (const builder of builders) this.register(builder);
    return this;
  }

  has(kind: string): boolean {
    return this.builders.has(kind);
  }

  get(kind: string): PropBuilder | undefined {
    return this.builders.get(kind);
  }

  require(kind: string): PropBuilder {
    const builder = this.builders.get(kind);
    if (!builder) throw new Error(`未注册的 PropBuilder: ${kind}`);
    return builder;
  }

  kinds(): string[] {
    return [...this.builders.keys()].sort();
  }
}
