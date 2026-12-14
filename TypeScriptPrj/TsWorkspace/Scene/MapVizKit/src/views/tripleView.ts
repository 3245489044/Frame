/**
 * 正交三视口框架（MapVizKit，three 为 peer）。
 *
 * 基类只负责渲染器、正交相机、三格布局、取景与常驻循环；具体画什么由内容工厂提供
 * （布局示意 / 纯地形等高线）。不启动游戏循环、不依赖 dev server。三视图均为正交投影，
 * 无透视畸变；需要自由环绕查看请用示意场景的透视机位。
 */

import * as THREE from 'three';

import type { TopdownLayout } from '../contract/layout.js';
import type { TerrainField } from '../contract/terrain.js';
import type { SchematicBounds } from './schematic3d.js';
import { buildSchematic } from './schematic3d.js';
import { buildTerrainContent } from './terrain3d.js';

/** 挂进三视口场景的一份内容体。 */
export interface TripleContent {
  readonly group: THREE.Group;
  readonly bounds: SchematicBounds;
  dispose(): void;
}

/** 内容工厂：每次重建时产出一份当前结果对应的内容体。 */
export type TripleContentFactory = () => TripleContent;

type ViewKind = 'top' | 'front' | 'side';

interface Viewport {
  readonly kind: ViewKind;
  readonly label: string;
  readonly camera: THREE.OrthographicCamera;
}

const VIEW_LABELS: Readonly<Record<ViewKind, string>> = {
  top: '顶视（平面）',
  front: '前视',
  side: '侧视',
};

/** 三视图顺序：顶视 / 前视 / 侧视。 */
const VIEW_ORDER: readonly ViewKind[] = ['top', 'front', 'side'];

/** 三视口容器句柄。 */
export interface TripleViewHandle {
  /** 重建内容（切换数据后调用）。 */
  refresh(): void;
  dispose(): void;
}

export class OrthographicTripleView {
  private readonly container: HTMLElement;
  private readonly renderer: THREE.WebGLRenderer;
  private readonly scene: THREE.Scene;
  private readonly ortho: Record<ViewKind, THREE.OrthographicCamera>;
  private readonly viewports: readonly Viewport[];
  private readonly factory: TripleContentFactory;
  private content: TripleContent | null = null;
  private raf = 0;
  private readonly resizeObserver: ResizeObserver;
  private disposed = false;

  constructor(container: HTMLElement, factory: TripleContentFactory) {
    this.container = container;
    this.factory = factory;

    this.renderer = new THREE.WebGLRenderer({ antialias: true, preserveDrawingBuffer: true });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    this.renderer.setSize(container.clientWidth || 1, container.clientHeight || 1);
    this.renderer.setScissorTest(true);
    container.appendChild(this.renderer.domElement);

    this.scene = new THREE.Scene();
    this.scene.background = new THREE.Color(0x0b0f14);
    this.scene.add(new THREE.HemisphereLight(0x9fb6cc, 0x39424d, 1.2));
    const key = new THREE.DirectionalLight(0xffffff, 2.0);
    key.position.set(24, 32, -20);
    this.scene.add(key);
    const rim = new THREE.DirectionalLight(0x6f8fd6, 0.8);
    rim.position.set(-24, 14, 22);
    this.scene.add(rim);

    const makeOrtho = (): THREE.OrthographicCamera => new THREE.OrthographicCamera(-1, 1, 1, -1, 0.1, 10000);
    this.ortho = { top: makeOrtho(), front: makeOrtho(), side: makeOrtho() };

    this.viewports = VIEW_ORDER.map((kind) => ({
      kind,
      label: VIEW_LABELS[kind],
      camera: this.ortho[kind],
    }));

    this.renderLabels();

    this.resizeObserver = new ResizeObserver(() => this.resize());
    this.resizeObserver.observe(container);
    this.replaceContent();
    this.resize();

    const loop = (): void => {
      if (this.disposed) return;
      this.raf = requestAnimationFrame(loop);
      this.render();
    };
    loop();
  }

  /** 重建场景内容；旧内容先回收。 */
  refresh(): void {
    this.replaceContent();
    this.resize();
  }

  private replaceContent(): void {
    if (this.content) {
      this.scene.remove(this.content.group);
      this.content.dispose();
      this.content = null;
    }
    this.content = this.factory();
    this.scene.add(this.content.group);
    this.frameCameras();
  }

  private frameCameras(): void {
    const bounds = this.content?.bounds;
    if (!bounds) return;

    const centerX = (bounds.minX + bounds.maxX) / 2;
    const centerZ = (bounds.minZ + bounds.maxZ) / 2;
    const baseY = bounds.baseY ?? 0;
    const centerY = baseY + bounds.height / 2;
    const spanX = Math.max(4, bounds.maxX - bounds.minX);
    const spanZ = Math.max(4, bounds.maxZ - bounds.minZ);
    const height = Math.max(3, bounds.height);
    const span = Math.max(spanX, spanZ, height);

    const rects = this.layoutRects();

    const placeOrtho = (
      camera: THREE.OrthographicCamera,
      view: ViewKind,
      worldW: number,
      worldH: number,
    ): void => {
      const rect = rects[view];
      // 等比纳入场地：取景尺度取宽 / 高适配的较小值，取景框宽高比严格等于视口，
      // 世界单位在 X / Y 方向屏幕尺度一致，方块既不被拉伸也不被压扁。
      const scale = Math.min(rect.w / worldW, rect.h / worldH);
      const viewWorldW = rect.w / scale;
      const viewWorldH = rect.h / scale;

      camera.left = -viewWorldW / 2;
      camera.right = viewWorldW / 2;
      camera.top = viewWorldH / 2;
      camera.bottom = -viewWorldH / 2;
      camera.position.set(centerX, centerY, centerZ);

      if (view === 'top') {
        camera.position.set(centerX, centerY + span * 2, centerZ);
      } else if (view === 'front') {
        camera.position.set(centerX, centerY, centerZ + span * 2);
      } else {
        camera.position.set(centerX + span * 2, centerY, centerZ);
      }
      camera.lookAt(centerX, centerY, centerZ);
      camera.updateProjectionMatrix();
    };

    placeOrtho(this.ortho.top, 'top', spanX, spanZ);
    placeOrtho(this.ortho.front, 'front', spanX, height);
    placeOrtho(this.ortho.side, 'side', spanZ, height);
  }

  /** 三视口布局：顶视占左列全高，前视 / 侧视在右列上下均分。 */
  private layoutRects(): Record<ViewKind, { x: number; y: number; w: number; h: number }> {
    const width = this.container.clientWidth || 1;
    const height = this.container.clientHeight || 1;
    const halfW = width / 2;
    const halfH = height / 2;
    return {
      top: { x: 0, y: 0, w: halfW, h: height },
      front: { x: halfW, y: 0, w: halfW, h: halfH },
      side: { x: halfW, y: halfH, w: halfW, h: halfH },
    };
  }

  private renderLabels(): void {
    for (const viewport of this.viewports) {
      const label = document.createElement('div');
      label.className = 'viz-3d-label';
      label.dataset.view = viewport.kind;
      label.textContent = viewport.label;
      this.container.appendChild(label);
    }
  }

  private resize(): void {
    const width = this.container.clientWidth || 1;
    const height = this.container.clientHeight || 1;
    this.renderer.setSize(width, height);
    // 视口宽高比变化后，正交取景框要跟着重拟合，避免几何拉伸。
    this.frameCameras();
  }

  private render(): void {
    const rects = this.layoutRects();

    for (const viewport of this.viewports) {
      const rect = rects[viewport.kind];
      this.renderer.setViewport(rect.x, rect.y, rect.w, rect.h);
      this.renderer.setScissor(rect.x, rect.y, rect.w, rect.h);
      this.renderer.render(this.scene, viewport.camera);
    }

    this.placeLabels(rects);
  }

  private placeLabels(rects: Record<ViewKind, { x: number; y: number; w: number; h: number }>): void {
    for (const viewport of this.viewports) {
      const label = this.container.querySelector<HTMLElement>(`[data-view="${viewport.kind}"]`);
      if (!label) continue;
      const rect = rects[viewport.kind];
      label.style.left = `${rect.x + 8}px`;
      label.style.top = `${this.container.clientHeight - rect.y - rect.h + 8}px`;
    }
  }

  dispose(): void {
    this.disposed = true;
    cancelAnimationFrame(this.raf);
    this.resizeObserver.disconnect();
    if (this.content) {
      this.scene.remove(this.content.group);
      this.content.dispose();
      this.content = null;
    }
    this.renderer.dispose();
    if (this.renderer.domElement.parentElement === this.container) {
      this.container.removeChild(this.renderer.domElement);
    }
  }
}

/** 挂载布局示意三视口到容器。 */
export function mountSchematicTriple(container: HTMLElement, layout: TopdownLayout): TripleViewHandle {
  return new OrthographicTripleView(container, () => {
    const handle = buildSchematic(layout);
    return { group: handle.group, bounds: handle.bounds, dispose: () => handle.dispose() };
  });
}

/** 挂载纯地形三视口到容器。 */
export function mountTerrainTriple(container: HTMLElement, field: TerrainField): TripleViewHandle {
  return new OrthographicTripleView(container, () => {
    const handle = buildTerrainContent(field);
    return { group: handle.group, bounds: handle.bounds, dispose: () => handle.dispose() };
  });
}

/**
 * 由实测 three 包围盒构造正交取景包络。
 * 单件模型 / 装配件 / lot 子树接入三视图时，用本适配器把 `Box3` 折算成取景 bounds，
 * 不再要求内容体来自布局示意或地形场。
 */
export function boundsFromBox(box: THREE.Box3): SchematicBounds {
  const size = box.getSize(new THREE.Vector3());
  return {
    minX: box.min.x,
    maxX: box.max.x,
    minZ: box.min.z,
    maxZ: box.max.z,
    height: Math.max(0.1, size.y),
    baseY: box.min.y,
  };
}

/**
 * 挂载通用内容三视口：内容工厂由调用方提供（任意几何根 + 包络 + 释放回调）。
 * 与布局示意 / 地形场解耦，单件模型、装配件、建筑 lot 都可作为三视口内容。
 */
export function mountContentTriple(container: HTMLElement, factory: TripleContentFactory): TripleViewHandle {
  return new OrthographicTripleView(container, factory);
}
