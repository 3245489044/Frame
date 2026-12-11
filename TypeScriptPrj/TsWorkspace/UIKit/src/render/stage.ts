/**
 * 舞台：一个全屏根 + 四层 + 唯一的 resize / 键盘入口。
 *
 * 以前每个面板各自挂 `window` resize、各自在捕获阶段抢 Esc，结果"有的面板能 Esc、
 * 有的不能"。这里把共性收成一份：
 * - 层序：hud < overlay < panel < system（根 z-index 低于暂停/加载遮罩、高于触控层）；
 * - resize：一次监听，rAF 合并后广播给所有可见 host；
 * - 键盘：只发给最上层的 host；输入框聚焦时不路由，避免在种子框里按 R 触发旋转。
 *
 * 舞台不拥有业务：动作只往宿主回调，Esc 只调宿主的 `onDismiss`。
 */

import type { UiActionMeta } from '../spec/types.js';

export type UiLayer = 'hud' | 'overlay' | 'panel' | 'system';

const LAYER_ORDER: readonly UiLayer[] = ['hud', 'overlay', 'panel', 'system'];
const LAYER_Z: Readonly<Record<UiLayer, number>> = { hud: 10, overlay: 20, panel: 30, system: 40 };

/** 舞台需要的最小宿主接口；`UiHost` 结构上满足它。 */
export interface UiHostLike {
  readonly container: HTMLElement;
  readonly isShown: boolean;
  resize(): void;
  handleKey(event: KeyboardEvent): boolean;
  dispose(): void;
}

export interface UiStageOptions {
  readonly container?: HTMLElement;
  readonly onAction?: (
    screen: string,
    action: string,
    value: string | number | undefined,
    meta: UiActionMeta,
  ) => void;
}

export class UiStage {
  readonly root: HTMLElement;
  private readonly layers = new Map<UiLayer, HTMLElement>();
  private readonly hosts = new Set<UiHostLike>();
  private readonly stack: UiHostLike[] = [];
  private resizeRequest = 0;
  private disposed = false;

  constructor(private readonly options: UiStageOptions = {}) {
    const parent = options.container ?? document.body;
    this.root = document.createElement('div');
    this.root.id = 'ui-stage';
    this.root.style.position = 'fixed';
    this.root.style.inset = '0';
    this.root.style.zIndex = '16';
    this.root.style.pointerEvents = 'none';
    this.root.style.overflow = 'hidden';
    for (const layer of LAYER_ORDER) {
      const el = document.createElement('div');
      el.dataset.uiLayer = layer;
      el.style.position = 'absolute';
      el.style.inset = '0';
      el.style.pointerEvents = 'none';
      el.style.zIndex = String(LAYER_Z[layer]);
      this.layers.set(layer, el);
      this.root.append(el);
    }
    parent.append(this.root);

    window.addEventListener('resize', this.onResize);
    // 捕获阶段：画布/玩法的按键处理在冒泡阶段，先一步决定这一下归不归 UI。
    window.addEventListener('keydown', this.onKey, true);
  }

  createContainer(layer: UiLayer): HTMLElement {
    const el = document.createElement('div');
    el.dataset.uiLayer = layer;
    el.style.position = 'absolute';
    el.style.inset = '0';
    el.style.pointerEvents = 'none';
    this.layers.get(layer)?.append(el);
    return el;
  }

  attach(host: UiHostLike): void {
    this.hosts.add(host);
  }

  detach(host: UiHostLike): void {
    this.hosts.delete(host);
    this.close(host);
    // 容器归 host 所有：舞台创建的由 host.dispose 移除，外部传入的不该被舞台删掉。
  }

  /** 已打开：登记到 Esc 栈顶，并把容器挪到同层末尾（后开的压在上面）。 */
  open(host: UiHostLike): void {
    this.close(host);
    this.stack.push(host);
    host.container.parentElement?.append(host.container);
  }

  close(host: UiHostLike): void {
    const index = this.stack.indexOf(host);
    if (index >= 0) this.stack.splice(index, 1);
  }

  notifyAction(
    screen: string,
    action: string,
    value: string | number | undefined,
    meta: UiActionMeta,
  ): void {
    this.options.onAction?.(screen, action, value, meta);
  }

  private readonly onResize = (): void => {
    if (this.resizeRequest !== 0) return;
    this.resizeRequest = window.requestAnimationFrame(() => {
      this.resizeRequest = 0;
      if (this.disposed) return;
      for (const host of this.hosts) {
        if (host.isShown) host.resize();
      }
    });
  };

  private readonly onKey = (event: KeyboardEvent): void => {
    if (event.defaultPrevented) return;
    const target = event.target;
    if (target instanceof HTMLInputElement
      || target instanceof HTMLSelectElement
      || target instanceof HTMLTextAreaElement
      || (target instanceof HTMLElement && target.isContentEditable)) {
      return;
    }
    for (let index = this.stack.length - 1; index >= 0; index--) {
      const host = this.stack[index];
      if (host.isShown && host.handleKey(event)) return;
    }
  };

  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    window.removeEventListener('resize', this.onResize);
    window.removeEventListener('keydown', this.onKey, true);
    this.hosts.clear();
    this.stack.length = 0;
    this.root.remove();
  }
}
