/**
 * 材质库：按 key 存放内容材质，并负责 program cache key 的显式声明。
 *
 * 材质归库所有：SceneInstance.dispose 不会释放库内材质，由调用方统一 dispose()。
 */

import type * as THREE from "three";

export interface RegisterMaterialOptions {
  /**
   * 覆盖材质的 customProgramCacheKey。
   * 同一 shader 模板派生出的材质必须给不同 key，避免 Three 复用错误的 program。
   */
  programCacheKey?: string;
}

export class MaterialLibrary {
  private readonly byKey = new Map<string, THREE.Material>();
  private readonly owned = new Set<THREE.Material>();

  register(key: string, material: THREE.Material, options: RegisterMaterialOptions = {}): this {
    if (!key) throw new Error("MaterialLibrary.register: key 不能为空");
    if (this.byKey.has(key)) throw new Error(`MaterialLibrary 重复注册: ${key}`);

    if (options.programCacheKey !== undefined) {
      const cacheKey = options.programCacheKey;
      material.customProgramCacheKey = () => cacheKey;
    }

    this.byKey.set(key, material);
    this.owned.add(material);
    return this;
  }

  has(key: string): boolean {
    return this.byKey.has(key);
  }

  get(key: string): THREE.Material | undefined {
    return this.byKey.get(key);
  }

  require(key: string): THREE.Material {
    const material = this.byKey.get(key);
    if (!material) throw new Error(`未注册的材质: ${key}`);
    return material;
  }

  owns(material: THREE.Material): boolean {
    return this.owned.has(material);
  }

  keys(): string[] {
    return [...this.byKey.keys()].sort();
  }

  dispose(): void {
    for (const material of this.owned) material.dispose();
    this.owned.clear();
    this.byKey.clear();
  }
}
