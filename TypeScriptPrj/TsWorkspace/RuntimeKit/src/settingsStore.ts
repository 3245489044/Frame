export interface KeyValueStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
}

export interface SettingsStoreOptions<T> {
  /** 合并后的收敛钩子（钳范围、丢非法枚举值等）。默认原样返回。 */
  sanitize?: (settings: T) => T;
}

export interface SettingsStore<T> {
  load(key: string, storage: KeyValueStorage): T;
  save(settings: T, key: string, storage: KeyValueStorage): void;
}

/**
 * 类型化设置读写：默认值合并 + 可选收敛 + 存储不可用降级。
 *
 * 只认结构不认具体字段——产品定义自己的 Settings 形状与默认值，
 * 这里负责「JSON 坏了不炸、缺字段回落到默认、写不进去就静默」。
 */
export function createSettingsStore<T extends object>(
  defaults: T,
  options: SettingsStoreOptions<T> = {},
): SettingsStore<T> {
  const sanitize = options.sanitize ?? ((settings: T) => settings);
  return {
    load(key, storage) {
      try {
        const raw = storage.getItem(key);
        if (!raw) return { ...defaults };
        const parsed = JSON.parse(raw) as Partial<T>;
        return sanitize({ ...defaults, ...parsed } as T);
      } catch {
        return { ...defaults };
      }
    },
    save(settings, key, storage) {
      try {
        storage.setItem(key, JSON.stringify(settings));
      } catch {
        /* 存储可能不可用；设置属于非关键路径。 */
      }
    },
  };
}