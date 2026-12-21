/**
 * 紧凑行契约（kind 契约的单一声明点 · RowContract）。
 *
 * 本文件是全库原语行码（c/w/p/t/l/e/x/s/f/n/r/q/h/g/z）的唯一真源：
 *   - 行层缺省（`defaults`）投影为 SceneFramework `ROW_KIND_SCHEMA`；
 *   - 尾槽 extra 字典（`extras`）与通用尾槽（`ROW_UNIVERSAL_EXTRA`）投影为 `ROW_EXTRA_SCHEMA` / `UNIVERSAL_EXTRA`；
 *   - 槽位/类型域/元信息（`slots` / `spec` / `prop` / `category` / `op` / `params`）经
 *     `renderMudulesPrimitiveMirror()` 生成 Product/Mudules 的纯 JS 镜像（`primitives.generated.mjs`），
 *     由 drift 测试对拍，禁止手改镜像。
 *
 * 新增/修改一个 kind：只改这里的一处；其余（SceneFramework 行 schema、Mudules PRIMITIVES、
 * 尾槽 extra 字典、spec 原语表）全部由投影/生成得到。
 */

export interface RowSlotContract {
  readonly name: string;
  readonly index: number | "tail";
  readonly type: string;
  readonly required?: boolean;
  readonly default?: unknown;
  readonly domain?: string;
}

export interface RowExtraContract {
  readonly key: string;
  readonly field: string;
  readonly param: string;
  readonly numeric?: boolean;
}

export interface RowContract {
  readonly code: string;
  readonly spec: string;
  readonly prop: string;
  readonly category: string;
  readonly op: string;
  readonly primitive: boolean;
  readonly basic: boolean;
  readonly open: boolean;
  readonly source: "SceneBake";
  readonly params: readonly string[];
  readonly slots: readonly RowSlotContract[];
  readonly defaults: Readonly<Record<string, unknown>>;
  readonly extras: readonly RowExtraContract[];
}

/** 已开放行码 → 契约（键序即行码序）。 */
export const ROW_CONTRACTS = {
  "c": {
    "code": "c",
    "spec": "box",
    "prop": "crate",
    "category": "box",
    "op": "box",
    "primitive": true,
    "basic": true,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "size",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 0,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "size",
        "index": 1,
        "type": "vec3",
        "required": true,
        "domain": "positive",
      },
      {
        "name": "mi",
        "index": 2,
        "type": "index",
        "required": true,
      },
      {
        "name": "bevel",
        "index": 3,
        "type": "number",
        "default": 0.012,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "bevel": 0.012,
      "bevelSegments": 2,
    },
    "extras": [
      {
        "key": "bs",
        "field": "bs",
        "param": "bevelSegments",
        "numeric": true,
      },
      {
        "key": "bl",
        "field": "bl",
        "param": "bulge",
        "numeric": true,
      },
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
    ],
  },
  "w": {
    "code": "w",
    "spec": "wall",
    "prop": "wall",
    "category": "panel",
    "op": "box",
    "primitive": true,
    "basic": true,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "size",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "size",
        "index": 2,
        "type": "vec3",
        "required": true,
        "domain": "positive",
      },
      {
        "name": "mi",
        "index": 3,
        "type": "index",
        "required": true,
      },
      {
        "name": "bevel",
        "index": 4,
        "type": "number",
        "default": 0.008,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "bevel": 0.008,
      "bevelSegments": 2,
    },
    "extras": [
      {
        "key": "bs",
        "field": "bs",
        "param": "bevelSegments",
        "numeric": true,
      },
      {
        "key": "bl",
        "field": "bl",
        "param": "bulge",
        "numeric": true,
      },
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
    ],
  },
  "p": {
    "code": "p",
    "spec": "cyl",
    "prop": "pillar",
    "category": "cylinder",
    "op": "cylinder",
    "primitive": true,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "r",
      "h",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "r",
        "index": 2,
        "type": "number",
        "required": true,
        "domain": ">0",
      },
      {
        "name": "h",
        "index": 3,
        "type": "number",
        "required": true,
        "domain": ">0",
      },
      {
        "name": "mi",
        "index": 4,
        "type": "index",
        "required": true,
      },
      {
        "name": "seg",
        "index": 5,
        "type": "integer",
        "default": 14,
        "domain": ">=3",
      },
      {
        "name": "fil",
        "index": 6,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": 7,
        "type": "vec3",
      },
    ],
    "defaults": {
      "segments": 14,
      "fillet": 0,
    },
    "extras": [],
  },
  "t": {
    "code": "t",
    "spec": "tube",
    "prop": "pipe",
    "category": "tube",
    "op": "tube",
    "primitive": true,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "r",
      "len",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "r",
        "index": 2,
        "type": "number",
        "required": true,
        "domain": ">0",
      },
      {
        "name": "len",
        "index": 3,
        "type": "number",
        "required": true,
        "domain": ">0",
      },
      {
        "name": "mi",
        "index": 4,
        "type": "index",
        "required": true,
      },
      {
        "name": "seg",
        "index": 5,
        "type": "integer",
        "default": 14,
        "domain": ">=3",
      },
      {
        "name": "fil",
        "index": 6,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": 7,
        "type": "vec3",
      },
    ],
    "defaults": {
      "segments": 14,
      "fillet": 0,
    },
    "extras": [],
  },
  "l": {
    "code": "l",
    "spec": "rev",
    "prop": "lathe",
    "category": "lathe",
    "op": "lathe",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "profile",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "profile",
        "index": 2,
        "type": "profile2[]",
        "required": true,
      },
      {
        "name": "mi",
        "index": 3,
        "type": "index",
        "required": true,
      },
      {
        "name": "seg",
        "index": 4,
        "type": "integer",
        "default": 20,
        "domain": ">=3",
      },
      {
        "name": "refine",
        "index": 5,
        "type": "integer",
        "default": 1,
        "domain": "0..6",
      },
      {
        "name": "thick",
        "index": 6,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": 7,
        "type": "vec3",
      },
    ],
    "defaults": {
      "segments": 20,
      "refine": 1,
      "thickness": 0,
    },
    "extras": [
      {
        "key": "adaptive",
        "field": "adaptive",
        "param": "adaptive",
      },
      {
        "key": "stationBudget",
        "field": "stationBudget",
        "param": "stationBudget",
        "numeric": true,
      },
      {
        "key": "arcStartDeg",
        "field": "arcStartDeg",
        "param": "arcStartDeg",
        "numeric": true,
      },
      {
        "key": "arcLengthDeg",
        "field": "arcLengthDeg",
        "param": "arcLengthDeg",
        "numeric": true,
      },
      {
        "key": "arcStartEndDeg",
        "field": "arcStartEndDeg",
        "param": "arcStartEndDeg",
        "numeric": true,
      },
      {
        "key": "arcLengthEndDeg",
        "field": "arcLengthEndDeg",
        "param": "arcLengthEndDeg",
        "numeric": true,
      },
      {
        "key": "pleats",
        "field": "pleats",
        "param": "pleats",
      },
      {
        "key": "ringSpacing",
        "field": "ringSpacing",
        "param": "ringSpacing",
      },
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
      {
        "key": "ripple",
        "field": "ripple",
        "param": "ripple",
      },
      {
        "key": "plates",
        "field": "plates",
        "param": "plates",
      },
    ],
  },
  "e": {
    "code": "e",
    "spec": "ell",
    "prop": "ellipsoid",
    "category": "ellipsoid",
    "op": "ellipsoid",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "size",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "size",
        "index": 2,
        "type": "vec3",
        "required": true,
        "domain": "positive",
      },
      {
        "name": "mi",
        "index": 3,
        "type": "index",
        "required": true,
      },
      {
        "name": "seg",
        "index": 4,
        "type": "integer",
        "default": 14,
        "domain": ">=3",
      },
      {
        "name": "rings",
        "index": 5,
        "type": "integer",
        "default": 8,
        "domain": ">=2",
      },
      {
        "name": "rot",
        "index": 6,
        "type": "vec3",
      },
    ],
    "defaults": {
      "segments": 14,
      "rings": 8,
    },
    "extras": [
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
    ],
  },
  "x": {
    "code": "x",
    "spec": "ext",
    "prop": "extrude",
    "category": "extrude",
    "op": "extrude",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "outline",
      "mi",
      "depth",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "outline",
        "index": 2,
        "type": "vec2[]",
        "required": true,
      },
      {
        "name": "mi",
        "index": 3,
        "type": "index",
        "required": true,
      },
      {
        "name": "depth",
        "index": 4,
        "type": "number",
        "default": 0.1,
        "domain": ">0",
      },
      {
        "name": "bevel",
        "index": 5,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": 6,
        "type": "vec3",
      },
    ],
    "defaults": {
      "depth": 0.1,
      "bevel": 0,
    },
    "extras": [
      {
        "key": "path",
        "field": "path",
        "param": "path",
      },
      {
        "key": "scale",
        "field": "scale",
        "param": "scale",
      },
      {
        "key": "twist",
        "field": "twist",
        "param": "twist",
      },
      {
        "key": "holes",
        "field": "holes",
        "param": "holes",
      },
    ],
  },
  "s": {
    "code": "s",
    "spec": "swp",
    "prop": "sweep",
    "category": "sweep",
    "op": "sweep",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "spine",
      "radii",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "spine",
        "index": 2,
        "type": "vec3[]",
        "required": true,
      },
      {
        "name": "radii",
        "index": 3,
        "type": "number|[number,number]",
        "required": true,
      },
      {
        "name": "mi",
        "index": 4,
        "type": "index",
        "required": true,
      },
      {
        "name": "sides",
        "index": 5,
        "type": "integer",
        "default": 16,
        "domain": ">=3",
      },
      {
        "name": "refine",
        "index": 6,
        "type": "integer",
        "default": 2,
        "domain": "0..6",
      },
      {
        "name": "thick",
        "index": 7,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": 8,
        "type": "vec3",
      },
    ],
    "defaults": {
      "sides": 16,
      "refine": 2,
      "thickness": 0,
    },
    "extras": [
      {
        "key": "capStart",
        "field": "capStart",
        "param": "capStart",
      },
      {
        "key": "capEnd",
        "field": "capEnd",
        "param": "capEnd",
      },
      {
        "key": "ripple",
        "field": "ripple",
        "param": "ripple",
      },
      {
        "key": "plates",
        "field": "plates",
        "param": "plates",
      },
      {
        "key": "widthAxis",
        "field": "widthAxis",
        "param": "widthAxis",
      },
      {
        "key": "section",
        "field": "section",
        "param": "section",
      },
      {
        "key": "ringSpacing",
        "field": "ringSpacing",
        "param": "ringSpacing",
      },
      {
        "key": "clampToSpine",
        "field": "clampToSpine",
        "param": "clampToSpine",
      },
      {
        "key": "adaptive",
        "field": "adaptive",
        "param": "adaptive",
      },
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
      {
        "key": "relief",
        "field": "relief",
        "param": "relief",
      },
      {
        "key": "openings",
        "field": "openings",
        "param": "openings",
      },
    ],
  },
  "f": {
    "code": "f",
    "spec": "floor",
    "prop": "floor",
    "category": "panel",
    "op": "floor",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "size",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "size",
        "index": 2,
        "type": "vec3",
        "required": true,
        "domain": "positive",
      },
      {
        "name": "mi",
        "index": 3,
        "type": "index",
        "required": true,
      },
      {
        "name": "bevel",
        "index": 4,
        "type": "number",
        "default": 0.02,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "bevel": 0.02,
      "bevelSegments": 2,
    },
    "extras": [
      {
        "key": "bs",
        "field": "bs",
        "param": "bevelSegments",
        "numeric": true,
      },
      {
        "key": "bl",
        "field": "bl",
        "param": "bulge",
        "numeric": true,
      },
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
    ],
  },
  "n": {
    "code": "n",
    "spec": "panel",
    "prop": "panel",
    "category": "panel",
    "op": "panel",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "spine",
      "sections",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "spine",
        "index": 2,
        "type": "vec3[]",
        "required": true,
      },
      {
        "name": "sections",
        "index": 3,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "mi",
        "index": 4,
        "type": "index",
        "required": true,
      },
      {
        "name": "sides",
        "index": 5,
        "type": "integer",
        "default": 32,
        "domain": "3..128",
      },
      {
        "name": "thickness",
        "index": 6,
        "type": "number",
        "default": 0.008,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "sides": 32,
      "thickness": 0.008,
    },
    "extras": [
      {
        "key": "pleats",
        "field": "pleats",
        "param": "pleats",
      },
      {
        "key": "hem",
        "field": "hem",
        "param": "hem",
      },
      {
        "key": "outline",
        "field": "panelOutline",
        "param": "outline",
      },
      {
        "key": "ringSpacing",
        "field": "ringSpacing",
        "param": "ringSpacing",
      },
      {
        "key": "wrinkle",
        "field": "wrinkle",
        "param": "wrinkle",
      },
    ],
  },
  "r": {
    "code": "r",
    "spec": "strand",
    "prop": "strandAlong",
    "category": "sweep",
    "op": "strandAlong",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "from",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "from",
        "index": 2,
        "type": "vec3",
        "required": true,
      },
      {
        "name": "mi",
        "index": 3,
        "type": "index",
        "required": true,
      },
      {
        "name": "count",
        "index": 4,
        "type": "integer",
        "default": 3,
        "domain": "1..20",
      },
      {
        "name": "length",
        "index": 5,
        "type": "number",
        "default": 0.4,
        "domain": ">0",
      },
      {
        "name": "spread",
        "index": 6,
        "type": "number",
        "default": 0.1,
        "domain": ">=0",
      },
      {
        "name": "depth",
        "index": 7,
        "type": "number",
        "default": 0.02,
      },
      {
        "name": "width",
        "index": 8,
        "type": "number",
        "default": 0.06,
        "domain": ">0",
      },
      {
        "name": "widthEnd",
        "index": 9,
        "type": "number",
        "default": 0.04,
        "domain": ">0",
      },
      {
        "name": "thickness",
        "index": 10,
        "type": "number",
        "default": 0.006,
        "domain": ">=0",
      },
      {
        "name": "bend",
        "index": 11,
        "type": "number",
        "default": 0,
      },
      {
        "name": "waveCycles",
        "index": 12,
        "type": "number",
        "default": 0,
        "domain": "0..6",
      },
      {
        "name": "waveAmplitude",
        "index": 13,
        "type": "number",
        "default": 0,
        "domain": "0..0.05",
      },
      {
        "name": "sides",
        "index": 14,
        "type": "integer",
        "default": 6,
        "domain": "4..16",
      },
      {
        "name": "stations",
        "index": 15,
        "type": "integer",
        "default": 8,
        "domain": "3..24",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "count": 3,
      "length": 0.4,
      "spread": 0.1,
      "depth": 0.02,
      "width": 0.06,
      "widthEnd": 0.04,
      "thickness": 0.006,
      "bend": 0,
      "waveCycles": 0,
      "waveAmplitude": 0,
      "sides": 6,
      "stations": 8,
    },
    "extras": [],
  },
  "q": {
    "code": "q",
    "spec": "quadTopo",
    "prop": "quadTopology",
    "category": "panel",
    "op": "quadTopology",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "loops",
      "bands",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "loops",
        "index": 2,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "bands",
        "index": 3,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "mi",
        "index": 4,
        "type": "index",
        "required": true,
      },
      {
        "name": "thickness",
        "index": 5,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "thickness": 0,
    },
    "extras": [
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
    ],
  },
  "h": {
    "code": "h",
    "spec": "patchLayout",
    "prop": "patchLayout",
    "category": "panel",
    "op": "patchLayout",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "curves",
      "patches",
      "bands",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "curves",
        "index": 2,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "patches",
        "index": 3,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "bands",
        "index": 4,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "mi",
        "index": 5,
        "type": "index",
        "required": true,
      },
      {
        "name": "thickness",
        "index": 6,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "thickness": 0,
    },
    "extras": [
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
    ],
  },
  "g": {
    "code": "g",
    "spec": "paramGrid",
    "prop": "paramGrid",
    "category": "panel",
    "op": "paramGrid",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "map",
      "mi",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "map",
        "index": 2,
        "type": "object",
        "required": true,
      },
      {
        "name": "holes",
        "index": 3,
        "type": "object[]",
      },
      {
        "name": "uLines",
        "index": 4,
        "type": "number[]",
      },
      {
        "name": "vLines",
        "index": 5,
        "type": "number[]",
      },
      {
        "name": "mi",
        "index": 6,
        "type": "index",
        "required": true,
      },
      {
        "name": "nu",
        "index": 7,
        "type": "integer",
        "default": 24,
        "domain": "2..400",
      },
      {
        "name": "nv",
        "index": 8,
        "type": "integer",
        "default": 24,
        "domain": "3..400",
      },
      {
        "name": "thickness",
        "index": 9,
        "type": "number",
        "default": 0,
        "domain": ">=0",
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "nu": 24,
      "nv": 24,
      "thickness": 0,
    },
    "extras": [
      {
        "key": "f",
        "field": "gridField",
        "param": "field",
      },
      {
        "key": "w",
        "field": "warp",
        "param": "warp",
      },
    ],
  },
  "z": {
    "code": "z",
    "spec": "solidSet",
    "prop": "solidSet",
    "category": "panel",
    "op": "solidSet",
    "primitive": false,
    "basic": false,
    "open": true,
    "source": "SceneBake",
    "params": [
      "pos",
      "buckets",
      "parts",
    ],
    "slots": [
      {
        "name": "pos",
        "index": 1,
        "type": "vec3|loc",
        "required": true,
      },
      {
        "name": "buckets",
        "index": 2,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "parts",
        "index": 3,
        "type": "object[]",
        "required": true,
      },
      {
        "name": "crease",
        "index": 4,
        "type": "number",
        "default": 50,
        "domain": "0..180",
      },
      {
        "name": "ao",
        "index": 5,
        "type": "object",
        "default": {
          "strength": 0.45,
        },
      },
      {
        "name": "rot",
        "index": "tail",
        "type": "vec3",
      },
      {
        "name": "opts",
        "index": "tail",
        "type": "object",
      },
    ],
    "defaults": {
      "crease": 50,
      "ao": {
        "strength": 0.45,
      },
    },
    "extras": [],
  },
} as const satisfies Readonly<Record<string, RowContract>>;

export type RowKind = keyof typeof ROW_CONTRACTS;

/** 与行码无关的通用尾槽（所有行码都接受，排在行码专属键之后）。 */
export const ROW_UNIVERSAL_EXTRA = [
  {
    "key": "ops",
    "field": "ops",
    "param": "ops",
  },
] as const satisfies readonly RowExtraContract[];

/** SceneBake 已实现、但产品行格式尚未开放的 prop 清单（G3 待接入）。 */
export const ROW_PENDING_PROPS = [
  {
    "name": "skullCap",
    "kind": "skullCap",
    "source": "SceneBake",
    "note": "发盖 / 弧顶盖",
  },
  {
    "name": "domeShell",
    "kind": "domeShell",
    "source": "SceneBake",
    "note": "穹顶壳",
  },
  {
    "name": "boot",
    "kind": "boot",
    "source": "SceneBake",
    "note": "靴形 / 包覆件",
  },
  {
    "name": "implicit",
    "kind": "implicit",
    "source": "SceneBake",
    "note": "隐式装配族（按主导 prim 分区）",
  },
  {
    "name": "rug",
    "kind": "int.rug",
    "source": "SceneBake",
    "note": "地毯（compose 通道描述器）",
  },
  {
    "name": "lampCeiling",
    "kind": "int.lamp.ceiling",
    "source": "SceneBake",
    "note": "吸顶灯（compose 通道描述器）",
  },
] as const;
