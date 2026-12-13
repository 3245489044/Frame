/**
 * 指针锁定输入层：键鼠 + 触控统一成一份可查询状态。
 *
 * 口径（各项目共用，与具体画面无关）：
 * - 视角增量按帧消费（`consumeLook`），消费后归零；未锁定指针时不累计。
 * - 界面夺走输入（`captured`）时，移动/射击/摇杆一律归零，但按键集合仍然记录，
 *   面板自己还能读 Esc/Tab；捕获瞬间清掉鼠标按住与触控脉冲，避免关面板后"隔空开一枪"。
 * - 鼠标左右键只在指针锁定态才记入原始态；未锁定 / 被捕获时的按压不落地，
 *   避免失焦瞬间的残留按住污染 ADS 或开火。
 * - 触控按钮用 `data-touch` 标出动作名；摇杆由宿主的 zone/knob 两个元素给出。
 * - 触摸拖视角的落点若命中界面元素（选择器由宿主注入），一律忽略。
 */

export interface PointerInputStick {
  /** 触点区（决定最大位移半径）。 */
  readonly zone: HTMLElement;
  /** 滑块（只在按下时被平移，不改尺寸）。 */
  readonly knob: HTMLElement;
}

export interface PointerInputOptions {
  /** 指针锁定的目标画布。 */
  readonly canvas: HTMLCanvasElement;
  /** 虚拟摇杆；不传则关闭触控摇杆（纯桌面项目）。 */
  readonly stick?: PointerInputStick;
  /** 触控按钮选择器；命中元素的 `data-touch` 即动作名。不传则无触控按钮。 */
  readonly touchSelector?: string;
  /** 视作"按住开火"的触控动作名；默认 `fire`。 */
  readonly fireAction?: string;
  /** 触摸拖视角时忽略落点的选择器（界面面板、触控按钮等）。 */
  readonly lookBlockSelectors?: string;
  /** 触摸拖动的视角灵敏度；鼠标走 `movementX`，不受它影响。默认 1.6。 */
  readonly touchLookScale?: number;
  /** 需要吞掉默认行为的按键码（指针锁下空格会滚动、Tab 会切焦点）。 */
  readonly preventDefaultCodes?: readonly string[];
  /**
   * 是否拦截 `contextmenu` 右键菜单。FPS 类输入默认拦截，避免抬枪（ADS）时弹出
   * 浏览器原生菜单打断锁定与视角；纯检视 / 轨道面板可显式关掉。
   */
  readonly suppressContextMenu?: boolean;
}

export class PointerInput {
  readonly keys = new Set<string>();
  mouseDX = 0;
  mouseDY = 0;
  /**
   * 界面夺走输入（面板打开）时为真：移动、射击、视角一律归零，
   * 但按键集合仍然记录，面板自己读 Esc/Tab。
   */
  captured = false;

  private mouseDownRaw = false;
  private rightDownRaw = false;
  private stickXRaw = 0;
  private stickYRaw = 0;
  /** 触控按钮单帧脉冲。 */
  private readonly pulses = new Set<string>();
  /** 触控按钮按住状态。 */
  private readonly touchHeld = new Set<string>();
  private readonly moveTouchId = new Map<number, { x: number; y: number }>();
  private readonly preventCodes: readonly string[];
  private readonly suppressContextMenu: boolean;
  /** 已挂载的全局 / 画布监听，dispose 时逐一摘除，避免面板重建后泄漏订阅。 */
  private readonly detach: Array<() => void> = [];
  private disposed = false;

  constructor(private readonly options: PointerInputOptions) {
    this.preventCodes = options.preventDefaultCodes ?? [];
    this.suppressContextMenu = options.suppressContextMenu ?? true;
    this.bindWindow('keydown', this.onKeyDown);
    this.bindWindow('keyup', this.onKeyUp);
    this.bindWindow('mousedown', this.onMouseDown);
    this.bindWindow('mouseup', this.onMouseUp);
    this.bindWindow('mousemove', this.onMouseMove);
    this.bindDocument('contextmenu', this.onContextMenu);
    this.bindElement(this.options.canvas, 'click', this.requestLock);
    this.bindTouch();
  }

  get mouseDown(): boolean {
    return this.captured ? false : this.mouseDownRaw;
  }

  get rightDown(): boolean {
    return this.captured ? false : this.rightDownRaw;
  }

  /** 触控摇杆向量，范围 [-1, 1]。 */
  get stickX(): number {
    return this.captured ? 0 : this.stickXRaw;
  }

  get stickY(): number {
    return this.captured ? 0 : this.stickYRaw;
  }

  get locked(): boolean {
    return document.pointerLockElement === this.options.canvas;
  }

  setCaptured(value: boolean): void {
    if (this.captured === value) return;
    this.captured = value;
    if (!value) return;
    // 捕获瞬间清掉卡住的鼠标按住、触控脉冲与视角增量，避免关闭面板后"隔空开一枪"。
    this.mouseDownRaw = false;
    this.rightDownRaw = false;
    this.pulses.clear();
    this.touchHeld.clear();
    this.mouseDX = 0;
    this.mouseDY = 0;
  }

  requestLock = (): void => {
    if (this.locked || 'ontouchstart' in window) return;
    try {
      const request = this.options.canvas.requestPointerLock() as void | Promise<void>;
      if (request && typeof request.catch === 'function') {
        request.catch(() => {
          // 嵌入/自动化环境可能拒绝指针锁定；点击画面仍可重试，不应产生未处理 rejection。
        });
      }
    } catch {
      // 不支持 Pointer Lock 的环境仍允许键盘操作；暂停由页面失焦逻辑处理。
    }
  };

  releaseLock(): void {
    if (document.pointerLockElement === this.options.canvas) document.exitPointerLock();
  }

  /** 局次切换时清除卡住的按键、触控和视角增量。 */
  resetTransient(): void {
    this.keys.clear();
    this.mouseDX = 0;
    this.mouseDY = 0;
    this.mouseDownRaw = false;
    this.rightDownRaw = false;
    this.stickXRaw = 0;
    this.stickYRaw = 0;
    this.captured = false;
    this.pulses.clear();
    this.touchHeld.clear();
    this.moveTouchId.clear();
    const knob = this.options.stick?.knob;
    if (knob) knob.style.transform = 'translate(-50%, -50%)';
  }

  /** 消费本帧的鼠标增量；捕获时清零但不返回位移。 */
  consumeLook(): { dx: number; dy: number } {
    const dx = this.mouseDX;
    const dy = this.mouseDY;
    this.mouseDX = 0;
    this.mouseDY = 0;
    return this.captured ? { dx: 0, dy: 0 } : { dx, dy };
  }

  pressed(code: string): boolean {
    return this.captured ? false : this.keys.has(code);
  }

  consumeTouch(name: string): boolean {
    // 捕获态（面板/菜单）直接拒绝，且不要删脉冲：否则关面板后这次按压被静默吞掉。
    if (this.captured || !this.pulses.has(name)) return false;
    this.pulses.delete(name);
    return true;
  }

  heldTouch(name: string): boolean {
    return this.captured ? false : this.touchHeld.has(name);
  }

  /** 摘除全部已挂载监听；宿主卸载 / 面板重建时调用，杜绝泄漏的全局订阅。 */
  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    for (const off of this.detach) off();
    this.detach.length = 0;
    this.resetTransient();
  }

  private bindWindow<K extends keyof WindowEventMap>(type: K, handler: (event: WindowEventMap[K]) => void): void {
    window.addEventListener(type, handler);
    this.detach.push(() => window.removeEventListener(type, handler));
  }

  private bindElement<K extends keyof HTMLElementEventMap>(
    target: HTMLElement,
    type: K,
    handler: (event: HTMLElementEventMap[K]) => void,
  ): void {
    target.addEventListener(type, handler);
    this.detach.push(() => target.removeEventListener(type, handler));
  }

  private bindDocument<K extends keyof DocumentEventMap>(type: K, handler: (event: DocumentEventMap[K]) => void): void {
    document.addEventListener(type, handler);
    this.detach.push(() => document.removeEventListener(type, handler));
  }

  private readonly onKeyDown = (e: KeyboardEvent): void => {
    this.keys.add(e.code);
    if (this.preventCodes.includes(e.code)) e.preventDefault();
  };

  private readonly onKeyUp = (e: KeyboardEvent): void => {
    this.keys.delete(e.code);
  };

  /**
   * 鼠标按压只在锁定且未被捕获时落地；未锁定（菜单 / 面板 / 失焦）与捕获态的按压
   * 一律忽略，避免残留按住抬枪或开火。触控按钮走自己的 `pointerdown` 通道，不经此门控。
   *
   * 右键（button 2）无论门控是否通过，按下即 `preventDefault()`：在浏览器 / 鼠标手势
   * 扩展把按下拖拽判定为页面手势之前，先切断其默认右键拖拽路径，降低「无效手势」浮层
   * 被触发的概率。该兜底只作用于右键，不影响左键 / 滚轮的默认行为。
   */
  private readonly onMouseDown = (e: MouseEvent): void => {
    if (e.button === 2) e.preventDefault();
    if (!this.locked || this.captured) return;
    if (e.button === 0) this.mouseDownRaw = true;
    if (e.button === 2) this.rightDownRaw = true;
  };

  private readonly onMouseUp = (e: MouseEvent): void => {
    if (e.button === 0) this.mouseDownRaw = false;
    if (e.button === 2) this.rightDownRaw = false;
  };

  private readonly onMouseMove = (e: MouseEvent): void => {
    if (!this.locked || this.captured) return;
    this.mouseDX += e.movementX;
    this.mouseDY += e.movementY;
  };

  /**
   * 拦截原生右键菜单。与按键门控解耦：即便处于捕获态 / 未锁定，只要 `suppressContextMenu`
   * 开启，右键菜单也继续压住，避免面板失焦瞬间弹出浏览器菜单打断操作。
   */
  private readonly onContextMenu = (e: Event): void => {
    if (this.suppressContextMenu) e.preventDefault();
  };

  private bindTouch(): void {
    const stick = this.options.stick;
    if (stick) this.bindStick(stick);
    if (this.options.touchSelector) this.bindTouchButtons(this.options.touchSelector);
    this.bindTouchLook();
  }

  private bindStick(stick: PointerInputStick): void {
    const rect = (el: HTMLElement): DOMRect => el.getBoundingClientRect();

    const updateStick = (clientX: number, clientY: number, origin: { x: number; y: number }): void => {
      const max = rect(stick.zone).width * 0.42;
      let dx = clientX - origin.x;
      let dy = clientY - origin.y;
      const len = Math.hypot(dx, dy);
      if (len > max) {
        dx = (dx / len) * max;
        dy = (dy / len) * max;
      }
      this.stickXRaw = dx / max;
      this.stickYRaw = dy / max;
      stick.knob.style.transform = `translate(calc(-50% + ${dx}px), calc(-50% + ${dy}px))`;
    };

    this.bindElement(stick.zone, 'pointerdown', (e) => {
      const r = rect(stick.zone);
      const centre = { x: r.left + r.width / 2, y: r.top + r.height / 2 };
      this.moveTouchId.set(e.pointerId, centre);
      updateStick(e.clientX, e.clientY, centre);
    });

    this.bindElement(stick.zone, 'pointermove', (e) => {
      const origin = this.moveTouchId.get(e.pointerId);
      if (origin) updateStick(e.clientX, e.clientY, origin);
    });

    const endStick = (e: PointerEvent): void => {
      if (!this.moveTouchId.delete(e.pointerId)) return;
      this.stickXRaw = 0;
      this.stickYRaw = 0;
      stick.knob.style.transform = 'translate(-50%, -50%)';
    };
    this.bindElement(stick.zone, 'pointerup', endStick);
    this.bindElement(stick.zone, 'pointercancel', endStick);
  }

  private bindTouchButtons(selector: string): void {
    const fire = this.options.fireAction ?? 'fire';
    document.querySelectorAll<HTMLElement>(selector).forEach((btn) => {
      const name = btn.dataset.touch ?? '';
      this.bindElement(btn, 'pointerdown', (e) => {
        e.stopPropagation();
        this.pulses.add(name);
        this.touchHeld.add(name);
        if (name === fire) this.mouseDownRaw = true;
      });
      this.bindElement(btn, 'pointerup', () => {
        this.touchHeld.delete(name);
        if (name === fire) this.mouseDownRaw = false;
      });
    });
  }

  private bindTouchLook(): void {
    const scale = this.options.touchLookScale ?? 1.6;
    // 右侧空白区域拖动 = 触摸转视角
    let lookId = -1;
    let lastX = 0;
    let lastY = 0;
    this.bindWindow('pointerdown', (e) => {
      // 右键按下先切断默认右键拖拽路径，配合 mousedown 兜底，压低手势浮层概率。
      if (e.pointerType === 'mouse' && e.button === 2) e.preventDefault();
      if (e.pointerType === 'mouse' || lookId !== -1) return;
      const target = e.target as HTMLElement | null;
      if (this.options.lookBlockSelectors && target?.closest(this.options.lookBlockSelectors)) return;
      lookId = e.pointerId;
      lastX = e.clientX;
      lastY = e.clientY;
    });
    this.bindWindow('pointermove', (e) => {
      if (e.pointerId !== lookId) return;
      this.mouseDX += (e.clientX - lastX) * scale;
      this.mouseDY += (e.clientY - lastY) * scale;
      lastX = e.clientX;
      lastY = e.clientY;
    });
    const endLook = (e: PointerEvent): void => {
      if (e.pointerId === lookId) lookId = -1;
    };
    this.bindWindow('pointerup', endLook);
    this.bindWindow('pointercancel', endLook);
  }
}
