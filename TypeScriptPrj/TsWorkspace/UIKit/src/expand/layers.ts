/**
 * 部件组展开：把 `{ "layer": "mikoto", "width": 220, "height": 380 }` 换成
 * 「一具透明的 overlay 容器 + 若干绝对落位的部件」。
 *
 * 为什么不写成一堆手摆的 `box` 节点：
 * - 一具骨架要在 HUD 头像、角色面板、结算立绘里以不同大小出现。手摆的话每处都要
 *   重算一遍坐标，改一处要改三份；骨架只有一个真源，缩放靠 `fit`。
 * - 部件的旋转支点（肩、肘、髋、膝）是骨架的**解剖信息**，不是排版信息；
 *   写进 `layers/*.json` 才能摆姿势，写进屏配方只会变成一堆魔法数。
 *
 * 与组件（`components.ts`）的分工：组件复用**结构**，骨架复用**一张画的解剖**。
 * 两者都在布局前展开，运行期与烘焙看到同一棵展开后的树。
 *
 * 规则（同样刻意做窄）：
 * - 部件位置在骨架的 `design` 坐标里；展开出的容器自带 `fit`，把设计盒子贴进实例槽位。
 * - 整具骨架的旋转支点 = `layer.pivot`（设计坐标 → 0..1 比例），实例自己的 `transform`
 *   保留 rotate/scale，只补 origin（实例写了 origin 则以实例为准）。
 * - 部件 id 统一前缀 `<实例id>/`，同一具骨架在一屏里出现两次不会撞 id。
 * - 实例多余子节点接在部件之后（挂徽章、贴血条），不覆盖部件。
 * - 不展开"骨架引用骨架"：叠加层由屏里再放一个 `layer` 节点表达，避免循环。
 */

import type { UiIssue, UiRig, UiRigPart, UiRigPose, UiRigs, UiNode, UiScreen, UiStyle } from '../spec/types.js';

export interface LayerResolveResult {
  readonly screen: UiScreen;
  readonly issues: readonly UiIssue[];
}

/** 部件尺寸/位置合法：坐标与尺寸必须是有限数，尺寸还必须 > 0。 */
function partRectOk(part: UiRigPart): string | null {
  const numbers = [part.at?.x, part.at?.y, part.size?.w, part.size?.h];
  if (numbers.some((value) => typeof value !== 'number' || !Number.isFinite(value))) {
    return 'at/size 必须是有限数';
  }
  if ((part.size?.w ?? 0) <= 0 || (part.size?.h ?? 0) <= 0) return 'size 必须 > 0';
  return null;
}

/** 部件 → 节点：一个绝对落位的 box，图走 `style.image`（仍是矩形背景，不引入 img 帧）。 */
function partNode(prefix: string, part: UiRigPart, pose?: UiRigPose): UiNode {
  const style: Record<string, unknown> = {};
  if (part.asset !== undefined) {
    style.image = part.asset;
    // 部件框通常比图略大（留出发梢/裙摆的呼吸位），contain 保证不裁。
    style.imageFit = 'contain';
  }
  if (part.color !== undefined) style.bg = part.color;
  if (part.radius !== undefined) style.radius = part.radius;
  if (part.opacity !== undefined) style.opacity = part.opacity;
  // 姿势是**增量**：叠加在骨架的静态角度上，不替换——骨架写的是默认站姿。
  const rotate = (part.rotate ?? 0) + (pose?.rotate ?? 0);
  if (rotate !== 0 || part.pivot !== undefined) {
    const transform: Record<string, unknown> = {};
    if (rotate !== 0) transform.rotate = rotate;
    if (part.pivot !== undefined) transform.origin = { x: part.pivot.x, y: part.pivot.y };
    style.transform = transform;
  }
  return {
    id: `${prefix}${part.id}`,
    kind: 'box',
    width: part.size.w,
    height: part.size.h,
    offset: { x: part.at.x, y: part.at.y },
    // 部件是纸片人偶的一片：绝对落位、伸进邻居的框，门禁不按容器溢出判它。
    outOfFlow: true,
    ...(part.z !== undefined ? { z: part.z } : {}),
    ...(part.when !== undefined ? { visibleWhen: part.when } : {}),
    ...(Object.keys(style).length > 0 ? { style: style as UiStyle } : {}),
  };
}

export function resolveLayers(screen: UiScreen, layers?: UiRigs): LayerResolveResult {
  if (!layers || Object.keys(layers).length === 0) {
    if (!hasLayer(screen.root)) return { screen, issues: [] };
  }
  const table = layers ?? {};
  const issues: UiIssue[] = [];

  const expand = (node: UiNode): UiNode => {
    if (node.layer === undefined) {
      const children = node.children?.map(expand);
      return children ? { ...node, children } : node;
    }

    const { layer: layerRef, pose: _pose, ...rest } = node;
    const layer: UiRig | undefined = table[layerRef];
    if (!layer) {
      issues.push({
        code: 'ui/unknown-layer',
        severity: 'fail',
        screen: screen.id,
        node: node.id,
        detail: `layer="${layerRef}" 不在骨架表里（已装载：${Object.keys(table).join(', ') || '无'}）`,
      });
      return rest;
    }
    const design = layer.design;
    if (!design || !(design.w > 0) || !(design.h > 0)) {
      issues.push({
        code: 'ui/bad-layer',
        severity: 'fail',
        screen: screen.id,
        node: node.id,
        detail: `骨架 "${layer.id}" 的 design 必须是正的 w/h，收到 ${String(design?.w)}×${String(design?.h)}`,
      });
      return rest;
    }
    if (!Array.isArray(layer.parts) || layer.parts.length === 0) {
      issues.push({
        code: 'ui/bad-layer',
        severity: 'fail',
        screen: screen.id,
        node: node.id,
        detail: `骨架 "${layer.id}" 没有任何部件`,
      });
      return rest;
    }

    const prefix = `${node.id}/`;
    const pose = node.pose ?? {};
    const partIds = new Set(layer.parts.map((part) => part.id));
    for (const key of Object.keys(pose)) {
      if (!partIds.has(key)) {
        issues.push({
          code: 'ui/unknown-part',
          severity: 'fail',
          screen: screen.id,
          node: `${node.id}/${key}`,
          detail: `pose 指向骨架 "${layer.id}" 里没有的部件（有：${[...partIds].join(', ')}）`,
        });
      }
    }
    const parts: UiNode[] = [];
    const valid = new Map<string, UiRigPart>();
    for (const part of layer.parts) {
      const bad = partRectOk(part);
      if (bad) {
        issues.push({
          code: 'ui/bad-layer',
          severity: 'fail',
          screen: screen.id,
          node: `${node.id}/${part?.id ?? '?'}`,
          detail: `骨架 "${layer.id}" 的部件 ${part?.id ?? '?'}：${bad}`,
        });
        continue;
      }
      if (part.asset === undefined && part.color === undefined) {
        issues.push({
          code: 'ui/bad-layer',
          severity: 'fail',
          screen: screen.id,
          node: `${node.id}/${part.id}`,
          detail: `部件必须至少有 asset 或 color，否则它画不出任何东西`,
        });
        continue;
      }
      // 部件框必须落在 design 框里：这是"整具骨架不会被裁"的唯一静态保证。
      // 运行时旋转可以临时出框（姿势的角度问题），但出框的静态件一定是坐标写错了。
      const outX = Math.max(0, -part.at.x, part.at.x + part.size.w - design.w);
      const outY = Math.max(0, -part.at.y, part.at.y + part.size.h - design.h);
      if (outX > 0.5 || outY > 0.5) {
        issues.push({
          code: 'ui/bad-layer',
          severity: 'fail',
          screen: screen.id,
          node: `${node.id}/${part.id}`,
          detail: `部件框越出 design ${design.w}×${design.h} ${Math.max(outX, outY).toFixed(1)}px`,
        });
        continue;
      }
      valid.set(part.id, part);
    }

    // 父子链：`parent` 必须存在且不成环，否则当根级处理并报错——宁可画得平，也不能挂死。
    const parentOf = new Map<string, string>();
    for (const part of valid.values()) {
      const parent = part.parent;
      if (parent === undefined) continue;
      if (!valid.has(parent)) {
        issues.push({
          code: 'ui/bad-layer',
          severity: 'fail',
          screen: screen.id,
          node: `${node.id}/${part.id}`,
          detail: `部件 ${part.id} 的 parent="${parent}" 不在骨架里（有：${[...valid.keys()].join(', ')}）`,
        });
        continue;
      }
      const seen = new Set<string>([part.id]);
      let cursor: string | undefined = parent;
      let cyclic = false;
      while (cursor !== undefined) {
        if (seen.has(cursor)) {
          cyclic = true;
          break;
        }
        seen.add(cursor);
        cursor = valid.get(cursor)?.parent;
      }
      if (cyclic) {
        issues.push({
          code: 'ui/bad-layer',
          severity: 'fail',
          screen: screen.id,
          node: `${node.id}/${part.id}`,
          detail: `部件父子链成环：${[...seen, parent].join(' → ')}`,
        });
        continue;
      }
      parentOf.set(part.id, parent);
    }

    const poseOf = (id: string): UiRigPose | undefined => pose[id];
    const childrenOf = new Map<string, UiRigPart[]>();
    for (const part of valid.values()) {
      const parent = parentOf.get(part.id);
      if (parent === undefined) continue;
      const list = childrenOf.get(parent) ?? [];
      list.push(part);
      childrenOf.set(parent, list);
    }

    const build = (part: UiRigPart): UiNode | null => {
      if (poseOf(part.id)?.hide) return null;
      const own = partNode(prefix, part, poseOf(part.id));
      const kids = (childrenOf.get(part.id) ?? [])
        .flatMap((kid): UiNode[] => {
          const built = build(kid);
          if (!built) return [];
          // `at` 写的是设计坐标，父的局部原点在父左上角，所以减去父位置。
          return [{ ...built, offset: { x: round2(kid.at.x - part.at.x), y: round2(kid.at.y - part.at.y) } }];
        })
        .sort((a, b) => (a.z ?? 0) - (b.z ?? 0));
      return kids.length === 0 ? own : { ...own, flow: 'overlay', children: kids };
    };

    for (const part of valid.values()) {
      if (parentOf.get(part.id) !== undefined) continue;
      const built = build(part);
      if (built) parts.push(built);
    }
    // z 缺省时按声明顺序叠：声明顺序即层级（先画腿、再画裙、最后画头发）。
    parts.sort((a, b) => (a.z ?? 0) - (b.z ?? 0));

    const baseStyle: UiStyle = node.style ?? {};
    const pivot = layer.pivot;
    const transform = pivot
      ? {
        ...(baseStyle.transform ?? {}),
        origin: baseStyle.transform?.origin
          ?? { x: clamp01(pivot.x / design.w), y: clamp01(pivot.y / design.h) },
      }
      : baseStyle.transform;

    const extra = node.children?.map(expand) ?? [];

    return {
      ...rest,
      kind: rest.kind ?? 'box',
      flow: 'overlay',
      // 设计尺寸是骨架的唯一真源；实例的 fit 只用来改 mode，不许另写一份 w/h。
      fit: { w: design.w, h: design.h, ...(node.fit?.mode ? { mode: node.fit.mode } : {}) },
      style: transform ? { ...baseStyle, transform } : baseStyle,
      children: [...parts, ...extra],
    };
  };

  return { screen: { ...screen, root: expand(screen.root) }, issues };
}

function clamp01(value: number): number {
  if (!Number.isFinite(value)) return 0.5;
  return Math.min(1, Math.max(0, value));
}

/** 布局里所有坐标保留两位小数：父局部偏移也照同一口径，避免 0.30000000000000004 进 DOM。 */
function round2(value: number): number {
  return Math.round(value * 100) / 100;
}

function hasLayer(node: UiNode): boolean {
  if (node.layer !== undefined) return true;
  return (node.children ?? []).some((child) => hasLayer(child));
}