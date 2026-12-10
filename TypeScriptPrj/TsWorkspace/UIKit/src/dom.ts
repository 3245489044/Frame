/**
 * DOM 表面：把绘制帧落地成绝对定位元素。
 *
 * 样式全部走内联属性而不是 class——帧里已经是解析好的数值，再落一层 class 映射等于
 * 把 token 表复制一份到 CSS 里，改主题会出现两处真相。
 *
 * 交互只有一条通路：根节点上做事件委托，读 `data-ui-action`，回调 `onAction`。
 * 面板不再各自给元素绑监听，也就不会出现"有的按钮能点、有的不能"。
 */

import type { UiData, UiFrame, UiMeasure, UiPlan, UiScreen, UiTheme } from './types.js';
import { bakeScreen } from './layout.js';
import { UiPainter, type UiHandle, type UiSurface } from './paint.js';

class DomHandle implements UiHandle {
  private last: UiFrame | null = null;
  private lastOptions: string | null = null;

  constructor(private readonly el: HTMLElement) {}

  set(frame: UiFrame, z: number): void {
    const el = this.el;
    const style = el.style;
    style.left = `${frame.rect.x}px`;
    style.top = `${frame.rect.y}px`;
    style.width = `${frame.rect.w}px`;
    style.height = `${frame.rect.h}px`;
    style.zIndex = String(z);
    style.background = frame.style.bg ?? 'transparent';
    style.color = frame.style.color ?? '';
    style.opacity = frame.style.opacity === undefined ? '' : String(frame.style.opacity);
    style.borderRadius = frame.style.radius ? `${frame.style.radius}px` : '';
    style.border = frame.style.borderWidth && frame.style.borderColor
      ? `${frame.style.borderWidth}px solid ${frame.style.borderColor}`
      : '';
    style.boxShadow = frame.style.shadow ?? '';
    style.pointerEvents = frame.style.pointerEvents ?? (frame.control ? 'auto' : 'none');
    style.cursor = frame.style.cursor ?? (frame.control ? 'pointer' : '');
    style.overflow = frame.style.clip || frame.style.ellipsis ? 'hidden' : '';
    style.textOverflow = frame.style.ellipsis ? 'ellipsis' : '';
    style.whiteSpace = frame.text?.includes('\n') ? 'pre-wrap' : 'nowrap';
    style.fontFamily = frame.style.fontFamily ?? '';
    style.fontSize = frame.style.fontSize ? `${frame.style.fontSize}px` : '';
    style.lineHeight = frame.style.lineHeight ? `${frame.style.lineHeight}px` : '';
    style.fontWeight = frame.style.fontWeight ? String(frame.style.fontWeight) : '';
    style.letterSpacing = frame.style.letterSpacing ? `${frame.style.letterSpacing}em` : '';
    style.textTransform = frame.style.uppercase ? 'uppercase' : '';
    style.display = 'flex';
    style.alignItems = 'center';
    style.justifyContent = frame.style.align === 'center' ? 'center' : frame.style.align === 'right' ? 'flex-end' : 'flex-start';
    style.textAlign = frame.style.align ?? 'left';
    style.boxSizing = 'border-box';
    style.padding = frame.pad ? frame.pad.map((value) => `${value}px`).join(' ') : '';

    if (frame.text !== undefined && el.textContent !== frame.text) el.textContent = frame.text;

    const attrs = frame.attrs ?? {};
    for (const [name, value] of Object.entries(attrs)) {
      if (el.getAttribute(name) !== value) el.setAttribute(name, value);
    }
    for (const name of [...el.getAttributeNames()]) {
      if (name.startsWith('data-ui-') && attrs[name] === undefined) el.removeAttribute(name);
    }

    const control = frame.control;
    if (control) {
      if (el instanceof HTMLButtonElement) {
        el.type = 'button';
        if (!el.getAttribute('aria-label') && frame.text) el.setAttribute('aria-label', frame.text);
      }
      if (control.kind === 'text' || control.kind === 'range') {
        const input = el as HTMLInputElement;
        if (control.kind === 'range') {
          input.type = 'range';
          if (control.min !== undefined) input.min = String(control.min);
          if (control.max !== undefined) input.max = String(control.max);
          if (control.step !== undefined) input.step = String(control.step);
        } else {
          input.type = 'text';
        }
        if (control.placeholder !== undefined) input.placeholder = control.placeholder;
        // 正在输入的控件不要回写，否则光标会跳。
        if (document.activeElement !== input) input.value = control.value === undefined ? '' : String(control.value);
      }
      if (control.kind === 'select') {
        const select = el as HTMLSelectElement;
        const options = control.options ?? [];
        const signature = options.map((option) => `${option.value}\u0000${option.label}`).join('\u0001');
        if (signature !== this.lastOptions) {
          select.textContent = '';
          for (const option of options) {
            const node = document.createElement('option');
            node.value = option.value;
            node.textContent = option.label;
            select.append(node);
          }
          this.lastOptions = signature;
        }
        if (document.activeElement !== select) select.value = control.value === undefined ? '' : String(control.value);
      }
    }
    this.last = frame;
  }

  remove(): void {
    this.el.remove();
    this.last = null;
  }

  /** 只用于排查：当前帧是否已被写过。 */
  get painted(): boolean {
    return this.last !== null;
  }
}

export interface DomSurface extends UiSurface {
  readonly root: HTMLElement;
  readonly size: { readonly w: number; readonly h: number };
}

export function createDomSurface(host: HTMLElement): DomSurface {
  host.style.position = 'absolute';
  host.style.inset = '0';
  host.style.pointerEvents = 'none';
  host.style.overflow = 'hidden';

  let actionHandler: ((action: string, value: string | number | undefined) => void) | null = null;
  const elements = new Map<string, HTMLElement>();

  const pick = (target: EventTarget | null): HTMLElement | null => {
    if (!(target instanceof Element)) return null;
    const el = target.closest('[data-ui-action]');
    return el instanceof HTMLElement ? el : null;
  };
  const emit = (event: Event): void => {
    const el = pick(event.target);
    if (!el || !actionHandler) return;
    const action = el.dataset.uiAction ?? '';
    if (action === '') return;
    const value = el instanceof HTMLInputElement || el instanceof HTMLSelectElement
      ? el.value
      : undefined;
    actionHandler(action, value);
  };

  host.addEventListener('click', emit);
  host.addEventListener('input', emit);
  host.addEventListener('change', emit);

  const surface: DomSurface = {
    root: host,
    get size() {
      const rect = host.getBoundingClientRect();
      return { w: rect.width, h: rect.height };
    },
    create(frame: UiFrame): UiHandle {
      const el = document.createElement(frame.tag);
      host.append(el);
      elements.set(frame.key, el);
      const handle = new DomHandle(el);
      return {
        set: (next, z) => handle.set(next, z),
        remove: () => {
          elements.delete(frame.key);
          handle.remove();
        },
      };
    },
    setActionHandler(handler): void {
      actionHandler = handler;
    },
    dispose(): void {
      host.removeEventListener('click', emit);
      host.removeEventListener('input', emit);
      host.removeEventListener('change', emit);
      elements.clear();
      host.textContent = '';
    },
  };
  return surface;
}

/** 浏览器实测宽度：canvas 度量，比等宽估算准一个量级。 */
export function createDomMeasure(): UiMeasure {
  const canvas = document.createElement('canvas');
  const context = canvas.getContext('2d');
  const cache = new Map<string, number>();
  return (text, font) => {
    if (!context) return text.length * font.size * 0.6;
    const key = `${font.weight}|${font.size}|${font.family}|${text}`;
    const hit = cache.get(key);
    if (hit !== undefined) return hit;
    context.font = `${font.weight} ${font.size}px ${font.family}`;
    const width = context.measureText(text).width;
    cache.set(key, width);
    return width;
  };
}

export interface UiHostOptions {
  readonly container: HTMLElement;
  readonly screen: UiScreen;
  readonly theme: UiTheme;
  readonly data?: UiData;
  readonly translate?: (key: string) => string;
  readonly measure?: UiMeasure;
  readonly onAction?: (action: string, value: string | number | undefined) => void;
}

/**
 * 宿主：一屏一个实例。`update(data)` 重新烘焙并差分落地；窗口尺寸变化自动重排。
 *
 * 运行期不解释配方——每次 update 都是"新数据 → 新帧序列"，绘制层负责把差异压到最小。
 * 这和建模侧"运行期只实例化烘焙产物"是同一个取舍：烘焙便宜，解释才贵。
 */
export class UiHost {
  private readonly surface: DomSurface;
  private readonly painter: UiPainter;
  private readonly measure: UiMeasure;
  private data: UiData;
  private plan: UiPlan | null = null;
  private resizeRequest = 0;
  private disposed = false;

  constructor(private readonly options: UiHostOptions) {
    this.surface = createDomSurface(options.container);
    this.painter = new UiPainter(this.surface);
    this.measure = options.measure ?? createDomMeasure();
    this.data = options.data ?? options.screen.fixtures?.default ?? {};
    if (options.onAction) this.surface.setActionHandler(options.onAction);
    window.addEventListener('resize', this.onResize);
    this.paint();
  }

  get lastPlan(): UiPlan | null {
    return this.plan;
  }

  update(data: UiData): void {
    this.data = data;
    this.paint();
  }

  /** 一次完成"显隐 + 数据"，避免先画一遍旧数据再画新数据。 */
  show(data?: UiData): void {
    this.options.container.style.display = 'block';
    if (data) this.data = data;
    this.paint();
  }

  hide(): void {
    this.options.container.style.display = 'none';
  }

  get isShown(): boolean {
    return this.options.container.style.display !== 'none';
  }

  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    window.removeEventListener('resize', this.onResize);
    this.painter.dispose();
    this.surface.dispose?.();
  }

  private readonly onResize = (): void => {
    if (this.resizeRequest !== 0) return;
    this.resizeRequest = window.requestAnimationFrame(() => {
      this.resizeRequest = 0;
      if (!this.disposed && this.isShown) this.paint();
    });
  };

  private paint(): void {
    const rect = this.options.container.getBoundingClientRect();
    const viewport = {
      w: rect.width > 0 ? rect.width : window.innerWidth,
      h: rect.height > 0 ? rect.height : window.innerHeight,
    };
    this.plan = bakeScreen(this.options.screen, this.options.theme, {
      viewport,
      data: this.data,
      measure: this.measure,
      translate: this.options.translate,
    });
    this.painter.paint(this.plan);
  }
}