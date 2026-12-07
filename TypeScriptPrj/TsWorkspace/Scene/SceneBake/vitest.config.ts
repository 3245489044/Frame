import { fileURLToPath } from "node:url";
import { defineConfig } from "vitest/config";

export default defineConfig({
  resolve: {
    alias: {
      // 测试直接跑源码，不依赖 build 产物；与 SceneFrameworkThree/vitest.config.ts 同构。
      "scene-framework": fileURLToPath(new URL("../SceneFramework/src/index.ts", import.meta.url)),
      "scene-framework-three": fileURLToPath(
        new URL("../SceneFrameworkThree/src/index.ts", import.meta.url),
      ),
    },
  },
  test: {
    include: ["test/**/*.test.ts"],
    environment: "node",
  },
});
