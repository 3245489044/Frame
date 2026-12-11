/**
 * DOM 表面：把绘制帧落地成**嵌套的**绝对定位元素。
 *
 * 为什么嵌套：`clip` 与 `scroll` 只有在真实父子关系下才成立；平面兄弟节点上写
 * `overflow:hidden` 什么也裁不住。坐标仍是布局算出的绝对矩形，DOM 只在写入时
 * 换算成"相对父元素边框盒"的偏移——布局结果不变，看图与实机仍同源。
 *
 * 样式全部走内联属性而不是 class——帧里已经是解析好的数值，再落一层 class 映射等于
 * 把 token 表复制一份到 CSS 里，改主题会出现两处真相。
 *
 * 交互只有两条通路：
 * - 点击/输入：根上事件委托，读 `data-ui-action`，回调 `onAction(action, value, meta)`；
 * - 拖动：只有 `data-ui-drag` 的节点进入指针会话，回调 `onPointer`（相位/坐标/帧）。
 */

import type {
  UiActionMeta,
  UiData,
  UiFrame,
  UiMeasure,
  UiPlan,
  UiPointerEvent,
  UiScreen,
  UiTheme,
  UiComponents,
  UiRigs,
} from '../spec/types.js';
import { layoutScreen, prepareScreen, type PreparedScreen } from '../layout/solve.js';
import { estimateMeasure } from '../layout/measure.js';
import { transformCss, transformOriginCss } from './transform.js';
import { UiPainter, type UiHandle, type UiSurface } from '../paint/paint.js';
import type { UiHostLike, UiLayer, UiStage } from './stage.js';

interface HandleContext {
  parentOf(parentKey: string | null): HTMLElement;
  frameOf(key: string): UiFrame | undefined;
  track(frame: UiFrame): void;
}

class DomHandle implements UiHandle {
  private last: UiFrame | null = null;
  private lastOptions: string | null = null;
  private lastFrameParent: string | null | undefined;

  constructor(
    private readonly el: HTMLElement,
    private readonly context: HandleContext,
  ) {}

  set(frame: UiFrame, z: number): void {
    const el = this.el;
    const parentKey = frame.parent;
    const parentEl = this.context.parentOf(parentKey);
    if (el.parentElement !== parentEl) parentEl.append(el);

    // 绝对子元素的 left/top 相对父元素的 padding box（边框内侧），所以原点要加父边框。
    const parentFrame = parentKey ? this.context.frameOf(parentKey) : undefined;
    const originX = parentFrame ? parentFrame.rect.x + (parentFrame.style.borderWidth ?? 0) : 0;
    const originY = parentFrame ? parentFrame.rect.y + (parentFrame.style.borderWidth ?? 0) : 0;

    const style = el.style;
    style.position = 'absolute';
    style.left = `${frame.rect.x - originX}px`;
    style.top = `${frame.rect.y - originY}px`;
    style.width = `${frame.rect.w}px`;
    style.height = `${frame.rect.h}px`;
    style.zIndex = String(z);
    style.boxSizing = 'border-box';
    style.display = 'flex';
    style.alignItems = 'center';
    style.justifyContent = frame.style.align === 'center'
      ? 'center'
      : frame.style.align === 'right' ? 'flex-end' : 'flex-start';
    style.textAlign = frame.style.align ?? 'left';
    style.backgroundColor = frame.style.bg ?? 'transparent';
    style.color = frame.style.color ?? '';
    style.opacity = frame.style.opacity === undefined ? '' : String(frame.style.opacity);
    style.borderRadius = frame.style.radius ? `${frame.style.radius}px` : '';
    style.border = frame.style.borderWidth && frame.style.borderColor
      ? `${frame.style.borderWidth}px solid ${frame.style.borderColor}`
      : '';
    style.boxShadow = frame.style.shadow ?? '';
    style.textShadow = frame.style.textShadow ?? '';
    style.transition = frame.style.transition ? `opacity ${frame.style.transition}ms linear` : '';
    style.pointerEvents = frame.style.pointerEvents
      ?? (frame.control || frame.interaction ? 'auto' : 'none');
    style.cursor = frame.style.cursor ?? (frame.control || frame.interaction ? 'pointer' : '');
    style.touchAction = frame.interaction?.drag ? 'none' : '';
    style.overflow = '';
    style.overflowX = '';
    style.overflowY = '';
    const textLike = el instanceof HTMLSpanElement || el instanceof HTMLButtonElement
      || el instanceof HTMLInputElement || el instanceof HTMLSelectElement;
    if (frame.scroll) {
      style.overflowX = frame.scroll === 'y' ? 'hidden' : 'auto';
      style.overflowY = frame.scroll === 'x' ? 'hidden' : 'auto';
      style.scrollbarWidth = 'none';
    } else if (frame.style.clip || (textLike && frame.style.ellipsis)) {
      // ellipsis 默认对所有节点为 true；只有文本类节点才该因此裁切，容器不能裁掉子帧。
      style.overflow = 'hidden';
    }
    style.textOverflow = frame.style.ellipsis ? 'ellipsis' : '';
    style.whiteSpace = frame.text?.includes('\n') ? 'pre-wrap' : 'nowrap';
    style.fontFamily = frame.style.fontFamily ?? '';
    style.fontSize = frame.style.fontSize ? `${frame.style.fontSize}px` : '';
    style.lineHeight = frame.style.lineHeight ? `${frame.style.lineHeight}px` : '';
    style.fontWeight = frame.style.fontWeight ? String(frame.style.fontWeight) : '';
    style.letterSpacing = frame.style.letterSpacing ? `${frame.style.letterSpacing}em` : '';
    style.textTransform = frame.style.uppercase ? 'uppercase' : '';
    style.padding = frame.pad ? frame.pad.map((value) => `${value}px`).join(' ') : '';
    style.transform = transformCss(frame.style.transform) ?? '';
    style.transformOrigin = transformOriginCss(frame.style.transform) ?? '';

    if (frame.style.image) {
      style.backgroundImage = `url("${frame.style.image.replace(/"/g, '%22')}")`;
      style.backgroundSize = frame.style.imageFit === 'contain' ? 'contain' : 'cover';
      style.backgroundPosition = 'center';
      style.backgroundRepeat = 'no-repeat';
    } else if (frame.style.grid) {
      const grid = frame.style.grid;
      const stepX = grid.cellW + grid.gap;
      const stepY = grid.cellH + grid.gap;
      style.backgroundImage = `linear-gradient(to right, ${grid.color} 0 1px, transparent 1px),`
        + `linear-gradient(to bottom, ${grid.color} 0 1px, transparent 1px)`;
      style.backgroundSize = `${stepX}px ${stepY}px, ${stepX}px ${stepY}px`;
      style.backgroundRepeat = 'repeat';
    } else {
      style.backgroundImage = '';
      style.backgroundSize = '';
      style.backgroundRepeat = '';
      style.backgroundPosition = '';
    }

    if (frame.text !== undefined && el.textContent !== frame.text) el.textContent = frame.text;

    const attrs = frame.attrs ?? {};
    for (const [name, value] of Object.entries(attrs)) {
      if (el.getAttribute(name) !== value) el.setAttribute(name, value);
    }
    for (const name of [...el.getAttributeNames()]) {
      if (name.startsWith('data-ui-') && attrs[name] === undefined) el.removeAttribute(name);
    }
    if (frame.scroll) el.setAttribute('data-ui-scroll', frame.scroll);
    else el.removeAttribute('data-ui-scroll');

    // 非 button 的交互节点也要能聚焦、能用回车/空格触发。
    if (frame.interaction && el.tagName !== 'BUTTON') {
      if (el.getAttribute('role') !== 'button') el.setAttribute('role', 'button');
      if (el.tabIndex !== 0) el.tabIndex = 0;
    } else if (!frame.interaction && el.getAttribute('role') === 'button') {
      el.removeAttribute('role');
      el.removeAttribute('tabindex');
    }

    const control = frame.control;
    if (control) {
      if (el instanceof HTMLButtonElement) {
        el.type = 'button';
        if (!el.getAttribute('aria-label') && frame.text) el.setAttribute('aria-label', frame.text);
      }
      if (control.disabled) {
        el.setAttribute('aria-disabled', 'true');
        if (el instanceof HTMLButtonElement || el instanceof HTMLInputElement || el instanceof HTMLSelectElement) {
          el.disabled = true;
        }
      } else {
        el.removeAttribute('aria-disabled');
        if (el instanceof HTMLButtonElement || el instanceof HTMLInputElement || el instanceof HTMLSelectElement) {
          el.disabled = false;
        }
      }
      if (control.kind === 'text' || control.kind === 'range') {
        const input = el as HTMLInputElement;
        if (control.kind === 'range') {
          input.type = 'range';
          if (control.min !== undefined) input.min = String(control.min);
          if (control.max !== undefined) input.max = String(control.max);
          if (control.step !== undefined) input.step = String(control.step);
          // 滑杆的强调色跟主题走；不写的话是浏览器默认蓝。
          input.style.accentColor = 'var(--ui-accent)';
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
    this.lastFrameParent = parentKey;
    this.context.track(frame);
  }

  ensureParent(parent: string | null): void {
    if (parent === this.lastFrameParent && this.el.parentElement === this.context.parentOf(parent)) return;
    this.context.parentOf(parent).append(this.el);
    this.lastFrameParent = parent;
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
  /** 帧挂载用的内部根；宿主自带的图层（如 HUD 准星）不受它清理影响。 */
  readonly root: HTMLElement;
  readonly size: { readonly w: number; readonly h: number };
}

type ActionHandler = (action: string, value: string | number | undefined, event?: 'click' | 'dblclick' | 'input' | 'change') => void;
type PointerHandler = (frame: UiFrame, phase: 'down' | 'move' | 'up' | 'cancel', pointer: PointerEvent) => void;

export function createDomSurface(host: HTMLElement): DomSurface {
  host.style.position = 'absolute';
  host.style.inset = '0';
  host.style.pointerEvents = 'none';
  host.style.overflow = 'hidden';

  const root = document.createElement('div');
  root.style.position = 'absolute';
  root.style.inset = '0';
  root.style.pointerEvents = 'none';
  root.style.overflow = 'hidden';
  host.append(root);

  let actionHandler: ActionHandler | null = null;
  let pointerHandler: PointerHandler | null = null;
  const elements = new Map<string, HTMLElement>();
  const frames = new Map<string, UiFrame>();

  const pick = (target: EventTarget | null): HTMLElement | null => {
    if (!(target instanceof Element)) return null;
    const el = target.closest('[data-ui-action]');
    return el instanceof HTMLElement ? el : null;
  };
  const valueOf = (el: HTMLElement): string | number | undefined => {
    if (el instanceof HTMLInputElement || el instanceof HTMLSelectElement) return el.value;
    return el.dataset.uiValue;
  };
  const emit = (target: EventTarget | null, event: 'click' | 'dblclick' | 'input' | 'change'): void => {
    const el = pick(target);
    if (!el || !actionHandler) return;
    if (el.dataset.uiDisabled === 'true') return;
    const action = el.dataset.uiAction ?? '';
    if (action === '') return;
    actionHandler(action, valueOf(el), event);
  };

  const onClick = (event: MouseEvent): void => emit(event.target, 'click');
  const onDoubleClick = (event: MouseEvent): void => emit(event.target, 'dblclick');
  const onInput = (event: Event): void => emit(event.target, 'input');
  const onChange = (event: Event): void => emit(event.target, 'change');
  const onKeyDown = (event: KeyboardEvent): void => {
    if (event.key !== 'Enter' && event.key !== ' ') return;
    const el = event.target;
    if (!(el instanceof HTMLElement)) return;
    if (el instanceof HTMLInputElement || el instanceof HTMLSelectElement || el instanceof HTMLTextAreaElement) return;
    if (!el.dataset.uiAction) return;
    event.preventDefault();
    emit(el, 'click');
  };

  interface DragSession {
    readonly frame: UiFrame;
    readonly pointerId: number;
    readonly el: HTMLElement;
  }
  let drag: DragSession | null = null;

  const dragTarget = (target: EventTarget | null): HTMLElement | null => {
    if (!(target instanceof Element)) return null;
    const el = target.closest('[data-ui-action][data-ui-drag="true"]');
    return el instanceof HTMLElement ? el : null;
  };
  const onPointerDown = (event: PointerEvent): void => {
    const el = dragTarget(event.target);
    if (!el) return;
    if (el.dataset.uiDisabled === 'true') return;
    if (event.pointerType === 'mouse' && event.button !== 0) return;
    const key = el.dataset.uiKey ?? '';
    const frame = frames.get(key);
    if (!frame || !pointerHandler) return;
    drag = { frame, pointerId: event.pointerId, el };
    try {
      el.setPointerCapture?.(event.pointerId);
    } catch {
      /* 合成事件没有活动指针：只是少了捕获，拖动会话仍可继续 */
    }
    event.preventDefault();
    pointerHandler(frame, 'down', event);
  };
  const onPointerMove = (event: PointerEvent): void => {
    if (!drag || drag.pointerId !== event.pointerId || !pointerHandler) return;
    pointerHandler(drag.frame, 'move', event);
  };
  const endDrag = (phase: 'up' | 'cancel', event: PointerEvent): void => {
    if (!drag || drag.pointerId !== event.pointerId) return;
    const session = drag;
    drag = null;
    // 捕获可能已被系统收回（pointercancel / 元素换父）：释放失败不能吞掉这次 up。
    try {
      session.el.releasePointerCapture?.(event.pointerId);
    } catch {
      /* 没有活动指针时的 NotFoundError 可以忽略 */
    }
    pointerHandler?.(session.frame, phase, event);
  };
  const onPointerUp = (event: PointerEvent): void => endDrag('up', event);
  const onPointerCancel = (event: PointerEvent): void => endDrag('cancel', event);

  root.addEventListener('click', onClick);
  root.addEventListener('dblclick', onDoubleClick);
  root.addEventListener('input', onInput);
  root.addEventListener('change', onChange);
  root.addEventListener('keydown', onKeyDown);
  root.addEventListener('pointerdown', onPointerDown);
  root.addEventListener('pointermove', onPointerMove);
  root.addEventListener('pointerup', onPointerUp);
  root.addEventListener('pointercancel', onPointerCancel);

  const context: HandleContext = {
    parentOf(parentKey) {
      return (parentKey ? elements.get(parentKey) : undefined) ?? root;
    },
    frameOf(key) {
      return frames.get(key);
    },
    track(frame) {
      frames.set(frame.key, frame);
    },
  };

  const surface: DomSurface = {
    root,
    get size() {
      const rect = host.getBoundingClientRect();
      return { w: rect.width, h: rect.height };
    },
    create(frame: UiFrame): UiHandle {
      const el = document.createElement(frame.tag);
      el.style.position = 'absolute';
      elements.set(frame.key, el);
      const handle = new DomHandle(el, context);
      return {
        set: (next, z) => handle.set(next, z),
        ensureParent: (parent) => handle.ensureParent(parent),
        remove: () => {
          elements.delete(frame.key);
          frames.delete(frame.key);
          handle.remove();
        },
      };
    },
    element(key) {
      return elements.get(key) ?? null;
    },
    setActionHandler(handler): void {
      actionHandler = handler;
    },
    setPointerHandler(handler): void {
      pointerHandler = handler;
    },
    dispose(): void {
      root.removeEventListener('click', onClick);
      root.removeEventListener('dblclick', onDoubleClick);
      root.removeEventListener('input', onInput);
      root.removeEventListener('change', onChange);
      root.removeEventListener('keydown', onKeyDown);
      root.removeEventListener('pointerdown', onPointerDown);
      root.removeEventListener('pointermove', onPointerMove);
      root.removeEventListener('pointerup', onPointerUp);
      root.removeEventListener('pointercancel', onPointerCancel);
      elements.clear();
      frames.clear();
      root.remove();
    },
  };
  return surface;
}

/** 浏览器实测宽度：canvas 度量，比等宽估算准一个量级。 */
export interface UiDomMeasure extends UiMeasure {
  /** 字体晚到后清缓存，让下一次布局用真实宽度。 */
  clear(): void;
}

export function createDomMeasure(): UiDomMeasure {
  const canvas = document.createElement('canvas');
  const context = canvas.getContext('2d');
  const cache = new Map<string, number>();
  const measure: UiDomMeasure = (text, font) => {
    // 没有 canvas：退回同一个确定性估算器，别在这里另写一份"字数 × 0.6"。
    if (!context) return estimateMeasure(text, font);
    const key = `${font.weight}|${font.size}|${font.family}|${text}`;
    const hit = cache.get(key);
    if (hit !== undefined) return hit;
    context.font = `${font.weight} ${font.size}px ${font.family}`;
    const width = context.measureText(text).width;
    cache.set(key, width);
    return width;
  };
  measure.clear = () => cache.clear();
  return measure;
}

export interface UiHostOptions {
  readonly container?: HTMLElement;
  readonly stage?: UiStage;
  readonly layer?: UiLayer;
  readonly screen: UiScreen;
  readonly theme: UiTheme;
  readonly data?: UiData;
  readonly translate?: (key: string) => string;
  readonly measure?: UiMeasure;
  /** 组件表：屏里出现 `use` 节点时必须给，展开在校验与布局之前。 */
  readonly components?: UiComponents;
  /** 骨架表（`layers/*.json`）：屏里出现 `layer` 节点时必须给。注意与上面的 `layer`（z 轴层）无关。 */
  readonly layers?: UiRigs;
  readonly onAction?: (action: string, value: string | number | undefined, meta?: UiActionMeta) => void;
  readonly onPointer?: (event: UiPointerEvent) => void;
  /** 最上层 host 才收到按键；返回 true 表示已消费。 */
  readonly onKey?: (event: KeyboardEvent) => boolean;
  readonly dismissible?: boolean;
  /** 触发关闭的按键码；缺省只认 Escape。 */
  readonly dismissKeys?: readonly string[];
  readonly onDismiss?: () => void;
  readonly autoFocus?: boolean;
}

/**
 * 宿主：一屏一个实例。`update(data)` 重新布局并差分落地；窗口尺寸变化自动重排。
 *
 * 运行期不校验、不跑门禁、不算哈希——那些是烘焙脚本的职责；高频 HUD 重绘只付布局的钱。
 * 传入 `stage` 时由舞台统管 resize、Esc 栈与层序；不传时保持自管 resize 的独立行为。
 */
export class UiHost implements UiHostLike {
  readonly container: HTMLElement;
  private readonly surface: DomSurface;
  private readonly painter: UiPainter;
  private readonly measure: UiMeasure;
  private readonly prepared: PreparedScreen;
  private readonly stage?: UiStage;
  private readonly ownsContainer: boolean;
  private readonly dismissible: boolean;
  private readonly dismissKeys: readonly string[];
  private data: UiData;
  private plan: UiPlan | null = null;
  private resizeRequest = 0;
  private disposed = false;
  private prevFocus: Element | null = null;

  constructor(private readonly options: UiHostOptions) {
    this.stage = options.stage;
    if (options.container) {
      this.container = options.container;
      this.ownsContainer = false;
    } else if (options.stage) {
      this.container = options.stage.createContainer(options.layer ?? 'overlay');
      this.ownsContainer = true;
    } else {
      throw new Error('UiHost 需要 container 或 stage 之一');
    }
    this.container.style.display = 'none';
    applyThemeVars(this.container, options.theme);
    this.surface = createDomSurface(this.container);
    this.painter = new UiPainter(this.surface);
    this.measure = options.measure ?? createDomMeasure();
    this.prepared = prepareScreen(options.screen, options.theme, options.components, options.layers);
    this.data = options.data ?? options.screen.fixtures?.default ?? {};
    this.dismissible = options.dismissible ?? false;
    this.dismissKeys = options.dismissKeys ?? ['Escape'];

    this.surface.setActionHandler((action, value, event) => {
      const meta: UiActionMeta = { event: event ?? 'click' };
      options.onAction?.(action, value, meta);
      options.stage?.notifyAction(options.screen.id, action, value, meta);
    });
    this.surface.setPointerHandler?.((frame, phase, pointer) => {
      if (!options.onPointer) return;
      const interaction = frame.interaction;
      const event: UiPointerEvent = {
        action: interaction?.action ?? frame.control?.action ?? '',
        value: interaction?.value ?? frame.control?.value,
        phase,
        clientX: pointer.clientX,
        clientY: pointer.clientY,
        pointerId: pointer.pointerId,
        pointerType: pointer.pointerType,
        button: pointer.button,
        frame,
      };
      options.onPointer?.(event);
    });

    if (this.stage) {
      this.stage.attach(this);
    } else {
      window.addEventListener('resize', this.onResize);
    }

    const fonts = document.fonts;
    void fonts?.ready.then(() => {
      if (this.disposed) return;
      (this.measure as Partial<UiDomMeasure>).clear?.();
      if (this.isShown) this.paint();
    });
  }

  get lastPlan(): UiPlan | null {
    return this.plan;
  }

  get issues(): UiPlan['issues'] {
    return this.prepared.issues;
  }

  update(data: UiData): void {
    this.data = data;
    if (this.isShown) this.paint();
  }

  /** 一次完成"显隐 + 数据"，避免先画一遍旧数据再画新数据。 */
  show(data?: UiData): void {
    this.container.style.display = 'block';
    if (data) this.data = data;
    this.prevFocus = typeof document !== 'undefined' ? document.activeElement : null;
    this.stage?.open(this);
    this.paint();
    if (this.options.autoFocus) this.focusFirst();
  }

  hide(): void {
    this.container.style.display = 'none';
    this.stage?.close(this);
    const previous = this.prevFocus;
    this.prevFocus = null;
    if (previous instanceof HTMLElement && previous.isConnected) previous.focus();
  }

  get isShown(): boolean {
    return this.container.style.display !== 'none';
  }

  /** 舞台统一 resize 时调用。 */
  resize(): void {
    if (this.disposed || !this.isShown) return;
    this.paint();
  }

  /** 产品做拖拽命中用：按绘制键取真实元素（坐标已包含滚动偏移）。 */
  element(key: string): HTMLElement | null {
    return this.painter.element(key) as HTMLElement | null;
  }

  frameOf(key: string): UiFrame | undefined {
    return this.plan?.frames.find((frame) => frame.key === key);
  }

  /** 顶层按键路由；返回 true 表示已消费。 */
  handleKey(event: KeyboardEvent): boolean {
    if (!this.isShown) return false;
    if (this.options.onKey?.(event)) return true;
    if (!this.dismissible) return false;
    if (!this.dismissKeys.includes(event.code)) return false;
    event.preventDefault();
    event.stopPropagation();
    this.options.onDismiss?.();
    return true;
  }

  focusFirst(): void {
    const first = this.container.querySelector<HTMLElement>('[data-ui-action], button, input, select, [tabindex="0"]');
    first?.focus();
  }

  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    if (this.stage) {
      this.stage.detach(this);
    } else {
      window.removeEventListener('resize', this.onResize);
    }
    this.painter.dispose();
    this.surface.dispose?.();
    if (this.ownsContainer) this.container.remove();
  }

  private readonly onResize = (): void => {
    if (this.resizeRequest !== 0) return;
    this.resizeRequest = window.requestAnimationFrame(() => {
      this.resizeRequest = 0;
      this.resize();
    });
  };

  private paint(): void {
    const rect = this.container.getBoundingClientRect();
    const viewport = {
      w: rect.width > 0 ? rect.width : window.innerWidth,
      h: rect.height > 0 ? rect.height : window.innerHeight,
    };
    this.plan = layoutScreen(this.prepared, {
      viewport,
      data: this.data,
      measure: this.measure,
      translate: this.options.translate,
      runGates: false,
      computeHash: false,
    });
    this.painter.paint(this.plan);
  }
}

/** 主题色落到宿主 CSS 变量：hover/active/focus 由宿主 CSS 统一补，配方里不写浏览器态。 */
function applyThemeVars(element: HTMLElement, theme: UiTheme): void {
  const set = (name: string, value: string | undefined): void => {
    if (value !== undefined) element.style.setProperty(name, value);
  };
  set('--ui-bg', theme.colors.bg);
  set('--ui-ink', theme.colors.ink);
  set('--ui-dim', theme.colors.dim);
  set('--ui-accent', theme.colors.accent);
  set('--ui-line', theme.colors.line);
  set('--ui-button-bg', theme.colors.buttonBg);
  set('--ui-danger', theme.colors.danger);
}
