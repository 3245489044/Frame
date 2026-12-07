import { fileURLToPath } from "node:url";
import { defineConfig } from "vitest/config";

export default defineConfig({
  resolve: {
    alias: {
      // 测试直接跑 scene-framework 源码，不依赖其 build 产物。
      "scene-framework": fileURLToPath(new URL("../SceneFramework/src/index.ts", import.meta.url)),
    },
  },
  test: {
    include: ["test/**/*.test.ts"],
    environment: "node",
  },
});
