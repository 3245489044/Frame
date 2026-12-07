/**
 * 参数化道具构建器（生成文件，勿手改；重生成：node Product/Mudules/tools/gen_parametric_props.mjs）。
 *
 * 每一组都是从既有配方反推出来的：组内变体的每个数值单元都被拟合成 (span, height, width) 的
 * 仿射组合，反推的精度以「重放回原配方逐字节相同」为门禁（tools/verify_parametric.mjs）。
 *
 * 运行时用法：
 *   buildPropRecipe("mun_dumpster", { span: 1.9, palette: "green" }, { seed: 2026120900 })
 */
import type { PropGroup } from "./archetypeRuntime.js";

export const SYNTH_GROUPS: Record<string, PropGroup> = {
  "vessel_workboat": {
    note: "20 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 4.0725, max: 37.51, default: 9.05, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 1.503, max: 11.308, default: 3.34, unit: "m", zh: "宽" },
      { name: "palette", type: "enum", values: ["blue", "orange", "white"], default: "blue", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.72, 0], size: [span-1.05, 1.25, width-0.140000000002], bevel: 0.06, mat: palette },
        { k: "c", pos: [0, 1.4, 0], size: [0.96*span-1.008, 0.12, 0.98*width-0.1372], bevel: 0.01, mat: "dark" },
        { k: "e", pos: [0.5*span-0.224999999999, 0.72, 0], size: [1.5, 1.2, 0.98*width-0.1372], seg: 16, rings: 8, mat: palette },
        { k: "w", pos: [-0.05*span+0.0524999999999, 1.62, -0.500000000001*width+0.110000000001], size: [0.86*span-0.902999999998, 0.4, 0.07], bevel: 0.004, mat: palette },
        { k: "w", pos: [-0.05*span+0.0524999999999, 1.62, 0.500000000001*width-0.110000000001], size: [0.86*span-0.902999999998, 0.4, 0.07], bevel: 0.004, mat: palette },
        { k: "w", pos: [0.5*span-1.125, 1.62, 0], size: [0.07, 0.4, 0.900000000001*width-0.126000000001], bevel: 0.004, mat: palette },
        { k: "c", pos: [-0.16*span+0.168, 2.2, 0], size: [3.1, 1.35, 0.780000000001*width-0.109200000001], bevel: 0.03, mat: "white" },
        { k: "w", pos: [-0.16*span+0.168, 2.55, 0.39*width-0.0546000000005], size: [3.05, 0.42, 0.04], bevel: 0.004, mat: "glass" },
        { k: "w", pos: [-0.16*span+0.168, 2.55, -0.39*width+0.0546000000005], size: [3.05, 0.42, 0.04], bevel: 0.004, mat: "glass" },
        { k: "w", pos: [-0.16*span+1.698, 2.55, 0], size: [0.04, 0.42, 0.760000000001*width-0.106400000001], bevel: 0.004, mat: "glass" },
        { k: "c", pos: [-0.2*span+0.21, 3.3, 0], size: [1.4, 0.9, 0.62*width-0.0868], bevel: 0.02, mat: "galv" },
        { k: "p", pos: [-0.42*span+0.440999999998, 2.9, 0], r: 0.34, h: 1.1, seg: 12, fil: 0, mat: "dark" },
        { k: "p", pos: [0.3*span-0.314999999999, 2.9, 0], r: 0.06, h: 2.2, seg: 8, fil: 0, mat: "steel" },
        { k: "c", pos: [0.3*span-0.314999999999, 4, 0], size: [1.2, 0.14, 0.1], bevel: 0, mat: "galv" },
        { k: "c", pos: [-0.3*span+0.314999999999, 1.75, -0.500000000001*width+0.0900000000008], size: [1.1, 0.35, 0.18], bevel: 0.03, mat: "rubber" },
        { k: "c", pos: [-0.02*span+0.021, 1.75, -0.500000000001*width+0.0900000000008], size: [1.1, 0.35, 0.18], bevel: 0.03, mat: "rubber" },
        { k: "c", pos: [0.26*span-0.273, 1.75, -0.500000000001*width+0.0900000000008], size: [1.1, 0.35, 0.18], bevel: 0.03, mat: "rubber" },
        { k: "c", pos: [-0.3*span+0.314999999999, 1.75, 0.500000000001*width-0.0900000000008], size: [1.1, 0.35, 0.18], bevel: 0.03, mat: "rubber" },
        { k: "c", pos: [-0.02*span+0.021, 1.75, 0.500000000001*width-0.0900000000008], size: [1.1, 0.35, 0.18], bevel: 0.03, mat: "rubber" },
        { k: "c", pos: [0.26*span-0.273, 1.75, 0.500000000001*width-0.0900000000008], size: [1.1, 0.35, 0.18], bevel: 0.03, mat: "rubber" },
      ];
    },
  },
  "vessel_pontoon": {
    note: "13 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 2.7, max: 30.8, default: 8, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 1.08, max: 7.92, default: 2.8, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.1, 0], size: [span, 0.5, width], bevel: 0.03, mat: "steel" },
        { k: "c", pos: [0, 0.39, 0], size: [span, 0.08, width], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.5, -0.5*width+0.0800000000001], size: [span-0.200000000001, 0.22, 0.16], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0, 0.5, 0.5*width-0.0800000000001], size: [span-0.200000000001, 0.22, 0.16], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.0799999999994, 0.5, 0], size: [0.16, 0.22, width-0.2], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0.5*span-0.0799999999994, 0.5, 0], size: [0.16, 0.22, width-0.2], bevel: 0.006, mat: "galv" },
        { k: "p", pos: [-0.38*span, 0.67, -0.5*width+0.2], r: 0.12, h: 0.35, seg: 10, fil: 0, mat: "dark" },
        { k: "p", pos: [-0.38*span, 0.67, 0.5*width-0.2], r: 0.12, h: 0.35, seg: 10, fil: 0, mat: "dark" },
        { k: "p", pos: [0.38*span, 0.67, -0.5*width+0.2], r: 0.12, h: 0.35, seg: 10, fil: 0, mat: "dark" },
        { k: "p", pos: [0.38*span, 0.67, 0.5*width-0.2], r: 0.12, h: 0.35, seg: 10, fil: 0, mat: "dark" },
        { k: "c", pos: [-0.2*span, 0.48, -0.5*width+0.2], size: [1.2, 0.1, 0.3], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 0.48, -0.5*width+0.2], size: [1.2, 0.1, 0.3], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.2*span, 0.48, -0.5*width+0.2], size: [1.2, 0.1, 0.3], bevel: 0, mat: "galv" },
      ];
    },
  },
  "crane_gantry": {
    note: "61 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.05,
    params: [
      { name: "span", type: "number", min: 12.0825, max: 92.07, default: 26.85, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 7.398, max: 55.968, default: 16.44, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 5.94, max: 53.24, default: 13.2, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [-0.454545454546*width, 0.499999999999*height-0.719999999999, -0.454545454546*width], size: [1.3, height-1.44, 0.5], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.125*height-0.18, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.374999999999*height-0.539999999998, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.625000000001*height-0.900000000002, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.875000000002*height-1.26, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.499999999999*height-0.719999999999, 0.454545454546*width], size: [1.3, height-1.44, 0.5], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.125*height-0.18, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.374999999999*height-0.539999999998, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.625000000001*height-0.900000000002, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.875000000002*height-1.26, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.499999999999*height-0.719999999999, -0.454545454546*width], size: [1.3, height-1.44, 0.5], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.125*height-0.18, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.374999999999*height-0.539999999998, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.625000000001*height-0.900000000002, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.875000000002*height-1.26, -0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.499999999999*height-0.719999999999, 0.454545454546*width], size: [1.3, height-1.44, 0.5], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.125*height-0.18, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.374999999999*height-0.539999999998, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.625000000001*height-0.900000000002, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.875000000002*height-1.26, 0.454545454546*width], size: [1.7, 0.15, 0.15], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.25*height-0.36, 0], size: [0.16, 0.16, 0.909090909092*width], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.499999999999*height-0.719999999999, 0], size: [0.16, 0.16, 0.909090909092*width], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.454545454546*width, 0.749999999997*height-1.08, 0], size: [0.16, 0.16, 0.909090909092*width], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.25*height-0.36, 0], size: [0.16, 0.16, 0.909090909092*width], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.499999999999*height-0.719999999999, 0], size: [0.16, 0.16, 0.909090909092*width], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.454545454546*width, 0.749999999997*height-1.08, 0], size: [0.16, 0.16, 0.909090909092*width], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, height-2.54, 0], size: [2, 2.2, width], bevel: 0.03, mat: "dark" },
        { k: "c", pos: [-0.500000000005*span+0.227272727276*width+1.42499999999, height-3.64, 0], size: [span-0.454545454552*width+1.15000000002, 1.1, 1.5], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-0.500000000005*span+0.227272727276*width+1.42499999999, height-2.84, -0.7], size: [0.900000000011*span-0.409090909098*width+1.03500000002, 0.22, 0.22], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.500000000005*span+0.227272727276*width+1.42499999999, height-2.84, 0.7], size: [0.900000000011*span-0.409090909098*width+1.03500000002, 0.22, 0.22], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.820000000011*span+0.372727272734*width-0.943000000018, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.820000000011*span+0.372727272734*width-0.943000000018, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.720000000005*span+0.327272727276*width-0.828000000008, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.720000000005*span+0.327272727276*width-0.828000000008, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.620000000005*span+0.281818181821*width-0.713000000007, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.620000000005*span+0.281818181821*width-0.713000000007, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.520000000003*span+0.236363636366*width-0.598000000005, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.520000000003*span+0.236363636366*width-0.598000000005, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.420000000003*span+0.190909090911*width-0.483000000005, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.420000000003*span+0.190909090911*width-0.483000000005, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.320000000001*span+0.145454545455*width-0.368000000002, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.320000000001*span+0.145454545455*width-0.368000000002, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.220000000001*span+0.1*width-0.253000000001, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.220000000001*span+0.1*width-0.253000000001, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.120000000001*span+0.0545454545463*width-0.138000000002, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.120000000001*span+0.0545454545463*width-0.138000000002, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.0200000000001*span+0.00909090909096*width-0.0230000000001, height-3.14, -0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.0200000000001*span+0.00909090909096*width-0.0230000000001, height-3.14, 0.7], size: [0.12, 1.6, 0.12], bevel: 0, mat: "dark" },
        { k: "c", pos: [-6, height-3.54, 0], size: [3, 0.6, 2.1], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-6, height-7.64, 0], size: [3.6, 0.4, 2.2], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-7.35, height-7.34, -0.75], size: [0.55, 0.22, 0.45], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-7.3, height-9.14, -0.78], size: [0.06, 3.4, 0.06], bevel: 0, mat: "steel" },
        { k: "c", pos: [-7.35, height-7.34, 0.75], size: [0.55, 0.22, 0.45], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-7.3, height-9.14, 0.78], size: [0.06, 3.4, 0.06], bevel: 0, mat: "steel" },
        { k: "c", pos: [-4.65, height-7.34, -0.75], size: [0.55, 0.22, 0.45], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-4.7, height-9.14, -0.78], size: [0.06, 3.4, 0.06], bevel: 0, mat: "steel" },
        { k: "c", pos: [-4.65, height-7.34, 0.75], size: [0.55, 0.22, 0.45], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-4.7, height-9.14, 0.78], size: [0.06, 3.4, 0.06], bevel: 0, mat: "steel" },
        { k: "c", pos: [0.454545454546*width-1.6, height-4.84, 0], size: [3.2, 2.2, 3], bevel: 0.03, mat: "white" },
        { k: "w", pos: [0.454545454546*width-1.6, height-4.44, 1.52], size: [2.6, 0.5, 0.04], bevel: 0.004, mat: "glass" },
        { k: "l", pos: [0, height-0.239999999998, 0], profile: [[0.02, 0], [0.16, 0.05], [0.14, 0.18], [0.02, 0.24]], seg: 10, refine: 1, thick: 0, mat: "lampRed" },
      ];
    },
  },
  "crane_rtg": {
    note: "27 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.06,
    params: [
      { name: "span", type: "number", min: 3.555, max: 26.62, default: 8.9, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 4.2975, max: 36.41, default: 10.55, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 4.455, max: 30.58, default: 10.9, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [-0.499999999997*width+1.45000165293, 0.5*height-0.275000275479, -0.499999999997*width+1.45000165293], size: [0.9, height-0.550000550958, 0.4], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [-0.499999999997*width+1.45000165293, 0.45, -0.500000000003*width+0.150001652949], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.499999999997*width+1.45000165293, 0.45, -0.499999999997*width+1.45000165293], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.499999999997*width+1.45000165293, 0.45, -0.5*width+2.75000165294], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.499999999997*width+1.45000165293, 0.5*height-0.275000275479, 0.499999999997*width-1.45000165293], size: [0.9, height-0.550000550958, 0.4], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [-0.499999999997*width+1.45000165293, 0.45, 0.5*width-2.75000165294], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.499999999997*width+1.45000165293, 0.45, 0.499999999997*width-1.45000165293], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.499999999997*width+1.45000165293, 0.45, 0.500000000003*width-0.150001652949], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [0.499999999997*width-1.45000165293, 0.5*height-0.275000275479, -0.499999999997*width+1.45000165293], size: [0.9, height-0.550000550958, 0.4], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [0.499999999997*width-1.45000165293, 0.45, -0.500000000003*width+0.150001652949], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.499999999997*width-1.45000165293, 0.45, -0.499999999997*width+1.45000165293], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.499999999997*width-1.45000165293, 0.45, -0.5*width+2.75000165294], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [0.499999999997*width-1.45000165293, 0.5*height-0.275000275479, 0.499999999997*width-1.45000165293], size: [0.9, height-0.550000550958, 0.4], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [0.499999999997*width-1.45000165293, 0.45, 0.5*width-2.75000165294], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.499999999997*width-1.45000165293, 0.45, 0.499999999997*width-1.45000165293], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.499999999997*width-1.45000165293, 0.45, 0.500000000003*width-0.150001652949], r: 0.45, h: 0.3, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.499999999997*width+1.45000165293, height-1.15000055095, 0], size: [0.14, 0.14, width-2.90000330587], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.499999999997*width-1.45000165293, height-1.15000055095, 0], size: [0.14, 0.14, width-2.90000330587], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, height-1.25000055092, 0], size: [1.6, 1.4, 1.04*width-3.01600343812], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0, height-0.350000550966, 0], size: [1.1*width-3.19000363648, 0.7, 1.1], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0, height-1.95000055093, 0], size: [2.6, 0.5, 1.6], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0, 4.2, 0], size: [3.2, 0.35, 1.9], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-1.2, 4, -0.6], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-1.2, 4, 0.6], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [1.2, 4, -0.6], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [1.2, 4, 0.6], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0.5*width-2.75000165294, 1.2, 0], size: [1.9, 1.5, 1.5], bevel: 0.03, mat: "white" },
      ];
    },
  },
  "crane_straddle": {
    note: "15 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 2.88, max: 20.68, default: 7.4, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 4.3875, max: 34.65, default: 10.75, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [-0.5*span+0.7, 0.5*height-0.375000330586, -1.5], size: [0.7, height-0.750000661173, 0.6], bevel: 0.02, mat: "yellow" },
        { k: "p", pos: [-0.5*span+0.7, 0.7, -1.5], r: 0.7, h: 0.36, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.5*span+0.7, 0.5*height-0.375000330586, 1.5], size: [0.7, height-0.750000661173, 0.6], bevel: 0.02, mat: "yellow" },
        { k: "p", pos: [-0.5*span+0.7, 0.7, 1.5], r: 0.7, h: 0.36, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [0.5*span-0.7, 0.5*height-0.375000330586, -1.5], size: [0.7, height-0.750000661173, 0.6], bevel: 0.02, mat: "yellow" },
        { k: "p", pos: [0.5*span-0.7, 0.7, -1.5], r: 0.7, h: 0.36, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [0.5*span-0.7, 0.5*height-0.375000330586, 1.5], size: [0.7, height-0.750000661173, 0.6], bevel: 0.02, mat: "yellow" },
        { k: "p", pos: [0.5*span-0.7, 0.7, 1.5], r: 0.7, h: 0.36, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [0, height-0.450000661173, 0], size: [span-1.4, 0.9, 3.2], bevel: 0.03, mat: "yellow" },
        { k: "c", pos: [-0.3*span+0.42, height-2.15000066117, 0.9], size: [2.2, 1.8, 1.6], bevel: 0.03, mat: "white" },
        { k: "c", pos: [0, height-2.35000066117, 0], size: [0.8*span-1.12, 0.4, 2.2], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-1.4, height-2.65000066117, -0.8], size: [0.4, 0.18, 0.3], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-1.4, height-2.65000066117, 0.8], size: [0.4, 0.18, 0.3], bevel: 0, mat: "yellow" },
        { k: "c", pos: [1.4, height-2.65000066117, -0.8], size: [0.4, 0.18, 0.3], bevel: 0, mat: "yellow" },
        { k: "c", pos: [1.4, height-2.65000066117, 0.8], size: [0.4, 0.18, 0.3], bevel: 0, mat: "yellow" },
      ];
    },
  },
  "crane_reach": {
    note: "15 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 4.698, max: 25.96, default: 10.76, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 1.17, max: 7.48, default: 2.8, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 1, 0], size: [2.5*span-20.5, 0.9, width], bevel: 0.04, mat: "yellow" },
        { k: "c", pos: [span-8.20000000003, 2.2, 0], size: [2.2, 2.1, 0.900000000002*width], bevel: 0.04, mat: "yellow" },
        { k: "w", pos: [span-8.20000000003, 2.6, 0.450000000001*width], size: [1.9, 0.8, 0.04], bevel: 0.004, mat: "glass" },
        { k: "p", pos: [-0.800000000003*span+6.56000000002, 0.72, -0.499999999998*width+0.250000000005], r: 0.72, h: 0.42, seg: 16, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.800000000003*span+6.56000000002, 0.72, 0.499999999998*width-0.250000000005], r: 0.72, h: 0.42, seg: 16, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.3*span-2.46, 0.72, -0.499999999998*width+0.250000000005], r: 0.72, h: 0.42, seg: 16, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.3*span-2.46, 0.72, 0.499999999998*width-0.250000000005], r: 0.72, h: 0.42, seg: 16, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-1.6, 3.6, 0], size: [7.2, 0.4, 0.5], bevel: 0.02, rot: [0, 0, 0.32], mat: "yellow" },
        { k: "c", pos: [-4.6, 4.4, 0], size: [2.6, 0.18, 0.4], bevel: 0.01, rot: [0, 0, 0.32], mat: "dark" },
        { k: "c", pos: [-5.6, 3.4, 0], size: [3, 0.5, 2.2], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [-6.7, 3.15, -0.8], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-6.7, 3.15, 0.8], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-4.5, 3.15, -0.8], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-4.5, 3.15, 0.8], size: [0.5, 0.2, 0.4], bevel: 0, mat: "yellow" },
        { k: "c", pos: [-0.75*span+6.15, 2, 0], size: [1.4, 1.2, 1.2], bevel: 0.02, mat: "dark" },
      ];
    },
  },
  "pallet_plastic": {
    note: "15 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.36, max: 2.64, default: 1.2, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 0.27, max: 2.42, default: 0.8, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.155, 0], size: [span, 0.05, width], bevel: 0.006, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.07, 0], size: [span-0.06, 0.12, width-0.06], bevel: 0.01, mat: "plasticGrey" },
        { k: "c", pos: [-0.5*span+0.1, 0.06, -0.5*width+0.1], size: [0.14, 0.1, 0.14], bevel: 0.004, mat: "plasticGrey" },
        { k: "c", pos: [-0.5*span+0.1, 0.06, 0.5*width-0.1], size: [0.14, 0.1, 0.14], bevel: 0.004, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.06, -0.5*width+0.1], size: [0.14, 0.1, 0.14], bevel: 0.004, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.06, 0.5*width-0.1], size: [0.14, 0.1, 0.14], bevel: 0.004, mat: "plasticGrey" },
        { k: "c", pos: [0.5*span-0.1, 0.06, -0.5*width+0.1], size: [0.14, 0.1, 0.14], bevel: 0.004, mat: "plasticGrey" },
        { k: "c", pos: [0.5*span-0.1, 0.06, 0.5*width-0.1], size: [0.14, 0.1, 0.14], bevel: 0.004, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.185, -0.5*width+0.05], size: [span-0.1, 0.02, 0.05], bevel: 0, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.185, 0.0000921052631495*span-0.333302631579*width+0.0332105263158], size: [span-0.1, 0.02, 0.05], bevel: 0, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.185, -0.0000921052631646*span-0.166697368421*width+0.0167894736842], size: [span-0.1, 0.02, 0.05], bevel: 0, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.185, 0], size: [span-0.1, 0.02, 0.05], bevel: 0, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.185, 0.0000921052631646*span+0.166697368421*width-0.0167894736842], size: [span-0.1, 0.02, 0.05], bevel: 0, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.185, -0.0000921052631495*span+0.333302631579*width-0.0332105263158], size: [span-0.1, 0.02, 0.05], bevel: 0, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.185, 0.5*width-0.05], size: [span-0.1, 0.02, 0.05], bevel: 0, mat: "plasticGrey" },
      ];
    },
  },
  "pallet_display": {
    note: "6 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.36, max: 2.64, default: 1.2, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 0.27, max: 2.2, default: 0.8, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.05, 0], size: [span, 0.1, width], bevel: 0.008, mat: "wood" },
        { k: "w", pos: [0, 0.55, -0.5*width+0.05], size: [span, 0.9, 0.04], bevel: 0.004, mat: "woodLight" },
        { k: "w", pos: [0, 0.55, 0.5*width-0.05], size: [span, 0.9, 0.04], bevel: 0.004, mat: "woodLight" },
        { k: "c", pos: [0, 0.42, 0], size: [span-0.06, 0.04, width-0.08], bevel: 0.003, mat: "woodLight" },
        { k: "c", pos: [0, 0.95, 0], size: [span-0.06, 0.04, width-0.08], bevel: 0.003, mat: "woodLight" },
        { k: "w", pos: [0, 0.75, 0.5*width-0.03], size: [span-0.02, 0.25, 0.03], bevel: 0, mat: "white" },
      ];
    },
  },
  "drum_keg": {
    note: "3 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.12,
    params: [
      { name: "span", type: "number", min: 0.2, max: 1.0771, default: 0.408, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2183, max: 1.507, default: 0.665, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "l", pos: [0, 0, 0], profile: [[0.294117647059*span, 0], [0.352941176471*span, 0.03], [0.490196078431*span, 0.18*height-0.0117], [0.490196078431*span, 0.82*height-0.0533], [0.352941176471*span, height-0.095], [0.294117647059*span, height-0.065]], seg: 22, refine: 2, thick: 0, mat: "steel" },
        { k: "p", pos: [0, 0.5*height-0.0325, 0], r: 0.5*span, h: 0.06, seg: 22, fil: 0, mat: "dark" },
        { k: "p", pos: [0, height-0.035, 0], r: 0.171568627451*span, h: 0.07, seg: 12, fil: 0, mat: "dark" },
      ];
    },
  },
  "ibc": {
    note: "17 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.12,
    params: [
      { name: "span", type: "number", min: 0.306, max: 2.332, default: 1.06, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.387, max: 2.64, default: 1.2, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.05, 0], size: [span-0.04, 0.1, span-0.04], bevel: 0.008, mat: "wood" },
        { k: "c", pos: [0, 0.5*height-0.05, 0], size: [span-0.1, height-0.2, span-0.1], bevel: 0.05, mat: "white" },
        { k: "c", pos: [0, height-0.1, 0], size: [span-0.06, 0.05, span-0.06], bevel: 0.004, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.03, 0.5*height, -0.5*span+0.03], size: [0.05, height-0.2, 0.05], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.03, 0.5*height, 0.5*span-0.03], size: [0.05, height-0.2, 0.05], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.03, 0.5*height, -0.5*span+0.03], size: [0.05, height-0.2, 0.05], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.03, 0.5*height, 0.5*span-0.03], size: [0.05, height-0.2, 0.05], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.34*height+0.032, -0.5*span+0.02], size: [span-0.06, 0.04, 0.04], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.34*height+0.032, 0.5*span-0.02], size: [span-0.06, 0.04, 0.04], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.02, 0.34*height+0.032, 0], size: [0.04, 0.04, span-0.06], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.02, 0.34*height+0.032, 0], size: [0.04, 0.04, span-0.06], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.68*height-0.036, -0.5*span+0.02], size: [span-0.06, 0.04, 0.04], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.68*height-0.036, 0.5*span-0.02], size: [span-0.06, 0.04, 0.04], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.02, 0.68*height-0.036, 0], size: [0.04, 0.04, span-0.06], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.02, 0.68*height-0.036, 0], size: [0.04, 0.04, span-0.06], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, height-0.04, 0.5*span-0.03], size: [0.3, 0.08, 0.08], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.333272431136*span+0.000121032043489*height-0.0333950714879, 0.55*height-0.01, 0.5*span-0.03], size: [0.2, 0.16, 0.02], bevel: 0, mat: "yellow" },
      ];
    },
  },
  "bin_steel": {
    note: "8 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.12,
    params: [
      { name: "span", type: "number", min: 0.2925, max: 3.19, default: 1.25, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2, max: 2.651, default: 0.705, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.2, max: 2.288, default: 0.84, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.5*height-0.0525, 0], size: [span-0.05, height-0.105, width-0.04], bevel: 0.02, mat: "galv" },
        { k: "c", pos: [0, height-0.085, 0], size: [span-0.02, 0.06, width-0.01], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0, height-0.025, 0.5*width-0.02], size: [0.3, 0.05, 0.05], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.025, 0.12, 0], size: [0.05, 0.05, 0.8*width-0.032], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.025, 0.12, 0], size: [0.05, 0.05, 0.8*width-0.032], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.025, 0.12, 0], size: [0.05, 0.05, 0.8*width-0.032], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.025, 0.12, 0], size: [0.05, 0.05, 0.8*width-0.032], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.55*height-0.05775, 0.5*width-0.005], size: [0.4*span-0.02, 0.4*height-0.042, 0.015], bevel: 0, mat: "white" },
      ];
    },
  },
  "tote": {
    note: "5 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.12,
    params: [
      { name: "span", type: "number", min: 0.2, max: 2.684, default: 0.62, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2, max: 1.595, default: 0.325, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.2, max: 1.826, default: 0.43, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.5*height-0.0125, 0], size: [span-0.02, height-0.025, width-0.03], bevel: 0.02, mat: "plasticBlue" },
        { k: "c", pos: [0, height-0.025, 0], size: [span, 0.05, width-0.01], bevel: 0.008, mat: "plasticBlue" },
        { k: "w", pos: [0, 0.55*height-0.01375, -0.5*width+0.005], size: [span-0.08, 0.5*height-0.0125, 0.01], bevel: 0, mat: "white" },
        { k: "w", pos: [0, 0.55*height-0.01375, 0.5*width-0.005], size: [span-0.08, 0.5*height-0.0125, 0.01], bevel: 0, mat: "white" },
        { k: "c", pos: [0, 0.15*height-0.00375, 0], size: [0.5*span-0.01, 0.03, 0.3], bevel: 0, mat: "dark" },
      ];
    },
  },
  "reel": {
    note: "7 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.2, max: 2.64, default: 0.6, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2722, max: 5.2272, default: 0.972, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.2722, max: 5.2272, default: 1.002, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "l", pos: [-0.5*span+0.00000183660307801*height+0.049999999999, 0.05, 0], profile: [[0.03, 0], [0.462962962969*height-1.7e-7, 0], [0.500000000005*height-1.84e-7, 0.05], [0.462962962969*height-1.7e-7, 0.1], [0.03, 0.1]], seg: 24, refine: 1, thick: 0, rot: [0, 0, 1.5708], mat: "wood" },
        { k: "l", pos: [0.5*span-0.00000183660307801*height-0.049999999999, 0.05, 0], profile: [[0.03, 0], [0.462962962969*height-1.7e-7, 0], [0.500000000005*height-1.84e-7, 0.05], [0.462962962969*height-1.7e-7, 0.1], [0.03, 0.1]], seg: 24, refine: 1, thick: 0, rot: [0, 0, 1.5708], mat: "wood" },
        { k: "p", pos: [0, 0.05, 0], r: 0.254629629633*height-9.4e-8, h: span-0.00000367320615601*height-0.099999999998, seg: 18, fil: 0, rot: [0, 0, 1.5708], mat: "dark" },
        { k: "p", pos: [0, 0.05, -0.3*span+0.0000011019610811*height+0.0299999999994], r: 0.361111111116*height-1.33e-7, h: 0.12*span-4.41e-7*height-0.0119999999998, seg: 22, fil: 0, rot: [0, 0, 1.5708], mat: "rubber" },
        { k: "p", pos: [0, 0.05, -0.1*span+3.67e-7*height+0.0099999999998], r: 0.361111111116*height-1.33e-7, h: 0.12*span-4.41e-7*height-0.0119999999998, seg: 22, fil: 0, rot: [0, 0, 1.5708], mat: "rubber" },
        { k: "p", pos: [0, 0.05, 0.1*span-3.67e-7*height-0.0099999999998], r: 0.361111111116*height-1.33e-7, h: 0.12*span-4.41e-7*height-0.0119999999998, seg: 22, fil: 0, rot: [0, 0, 1.5708], mat: "rubber" },
        { k: "p", pos: [0, 0.05, 0.3*span-0.0000011019610811*height-0.0299999999994], r: 0.361111111116*height-1.33e-7, h: 0.12*span-4.41e-7*height-0.0119999999998, seg: 22, fil: 0, rot: [0, 0, 1.5708], mat: "rubber" },
      ];
    },
  },
  "truck_box": {
    note: "9 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 2.457, max: 24.024, default: 5.46, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 1.2173, max: 7.271, default: 2.705, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["blue", "green", "red", "white", "yellow"], default: "white", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [-0.131868131868*span, 0.500000000001*height+0.247499761241, 0], size: [0.725274725275*span, height-0.505000477502, -0.274725274724*span+2.99999999999*height-4.41500143252], bevel: 0.03, mat: palette },
        { k: "c", pos: [0.395604395604*span, 0.31*height+0.343449851972, 0], size: [0.21978021978*span, 0.619999999997*height-0.313100296051, -0.263736263735*span+2.87999999999*height-4.23840137521], bevel: 0.03, mat: "white" },
        { k: "w", pos: [0.395604395604*span, 0.45*height+0.272749785119, -0.131868131867*span+1.43999999999*height-2.11920068761], size: [0.208791208791*span, 0.299999999998*height-0.15150014325, 0.04], bevel: 0.004, mat: "glass" },
        { k: "c", pos: [0, 0.42, 0], size: [0.989010989011*span, 0.18, -0.236263736263*span+2.57999999999*height-3.79690123197], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [-0.307692307692*span, 0.42, 0.137362637362*span-1.5*height+2.38750071627], r: 0.42, h: 0.26, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.307692307692*span, 0.42, -0.137362637362*span+1.5*height-2.38750071627], r: 0.42, h: 0.26, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.285714285714*span, 0.42, 0.137362637362*span-1.5*height+2.38750071627], r: 0.42, h: 0.26, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.285714285714*span, 0.42, -0.137362637362*span+1.5*height-2.38750071627], r: 0.42, h: 0.26, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.131868131868*span, height-0.0250004775045, 0], size: [0.725274725275*span, 0.05, -0.236263736263*span+2.57999999999*height-3.79690123197], bevel: 0.004, mat: "galv" },
      ];
    },
  },
  "truck_flat": {
    note: "11 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 1.6155, max: 28.578, default: 5.99, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 0.864, max: 5.544, default: 2.32, unit: "m", zh: "宽" },
      { name: "palette", type: "enum", values: ["blue", "orange", "red", "white"], default: "blue", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [-0.09*span-0.000899999999896, 0.9, 0], size: [0.82*span+0.00819999999884, 0.16, width-0.0199999999999], bevel: 0.01, mat: "wood" },
        { k: "c", pos: [0.4*span+0.0039999999997, 1.2, 0], size: [0.18*span+0.00179999999979, 1.5, 0.96*width-0.0191999999996], bevel: 0.03, mat: palette },
        { k: "c", pos: [0, 0.6, 0], size: [0.9*span+0.00899999999963, 0.2, 0.86*width-0.0171999999998], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [-0.3*span-0.00299999999975, 0.45, -0.5*width+0.19], r: 0.44, h: 0.28, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.3*span-0.00299999999975, 0.45, 0.5*width-0.19], r: 0.44, h: 0.28, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.28*span+0.00279999999964, 0.45, -0.5*width+0.19], r: 0.44, h: 0.28, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.28*span+0.00279999999964, 0.45, 0.5*width-0.19], r: 0.44, h: 0.28, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.5*span+0.0550000000004, 1.2, 0], size: [0.1, 0.7, 0.9*width-0.0179999999998], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.5*span-0.0550000000004, 1.2, 0], size: [0.1, 0.7, 0.9*width-0.0179999999998], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 1.25, -0.5*width+0.03], size: [0.8*span+0.0079999999994, 0.06, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 1.25, 0.5*width-0.03], size: [0.8*span+0.0079999999994, 0.06, 0.06], bevel: 0, mat: "galv" },
      ];
    },
  },
  "truck_van": {
    note: "9 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 1.5804, max: 15.4308, default: 5.057, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 1.1025, max: 7.37, default: 2.55, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.765, max: 4.84, default: 1.9, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.5*height+0.274999779609, 0], size: [0.970873786408*span-0.00970873786317, height-0.550000440782, width], bevel: 0.05, mat: "white" },
        { k: "c", pos: [0.0194174757282*span-0.000194174757248, 0.75*height+0.137499669414, 0], size: [0.873786407767*span-0.00873786407629, 0.32*height-0.17600014105, 0.98*width], bevel: 0.02, mat: "glass" },
        { k: "c", pos: [0, 0.5, 0], size: [0.970873786408*span-0.00970873786317, 0.14, width], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [-0.330097087379*span+0.00330097087317, 0.4, -0.5*width+0.15], r: 0.4, h: 0.24, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.330097087379*span+0.00330097087317, 0.4, 0.5*width-0.15], r: 0.4, h: 0.24, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.330097087379*span-0.00330097087317, 0.4, -0.5*width+0.15], r: 0.4, h: 0.24, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.330097087379*span-0.00330097087317, 0.4, 0.5*width-0.15], r: 0.4, h: 0.24, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.485436893204*span-0.00514563106858, 0.3*height+0.384999867765, -0.3*width], size: [0.0582524271845*span-0.00058252427186, 0.5*height-0.275000220391, 0.03], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.485436893204*span-0.00514563106858, 0.3*height+0.384999867765, 0.3*width], size: [0.0582524271845*span-0.00058252427186, 0.5*height-0.275000220391, 0.03], bevel: 0, mat: "dark" },
      ];
    },
  },
  "hand_truck": {
    note: "7 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "height", type: "number", min: 0.495, max: 3.74, default: 1.2, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.5*height-0.0500001101956, -0.25], size: [0.06, height-0.100000220391, 0.05], bevel: 0, mat: "steel" },
        { k: "c", pos: [0, 0.5*height-0.0500001101956, 0.25], size: [0.06, height-0.100000220391, 0.05], bevel: 0, mat: "steel" },
        { k: "c", pos: [0.15, 0.1, 0], size: [0.4, 0.06, 0.55], bevel: 0.004, mat: "steel" },
        { k: "c", pos: [-0.02, 0.2*height-0.0200000440782, 0], size: [0.3, 0.3, 0.5], bevel: 0.004, mat: "steel" },
        { k: "p", pos: [0, 0.17, -0.25], r: 0.17, h: 0.12, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0, 0.17, 0.25], r: 0.17, h: 0.12, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [0, height-0.100000220391, 0], size: [0.06, 0.2, 0.5], bevel: 0, mat: "steel" },
      ];
    },
  },
  "stacker": {
    note: "9 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "height", type: "number", min: 0.7875, max: 6.93, default: 1.75, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.1, 0], size: [1.2, 0.15, 1], bevel: 0.01, mat: "dark" },
        { k: "c", pos: [-0.4, 0.5*height+0.0249998898044, -0.35], size: [0.1, height-0.150000220391, 0.1], bevel: 0.004, mat: "yellow" },
        { k: "c", pos: [-0.4, 0.5*height+0.0249998898044, 0.35], size: [0.1, height-0.150000220391, 0.1], bevel: 0.004, mat: "yellow" },
        { k: "c", pos: [-0.4, height-0.0500002203913, 0], size: [0.1, 0.1, 0.8], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0.15, 0.35, -0.25], size: [1, 0.1, 0.12], bevel: 0, mat: "steel" },
        { k: "c", pos: [0.15, 0.35, 0.25], size: [1, 0.1, 0.12], bevel: 0, mat: "steel" },
        { k: "c", pos: [-0.5, 0.4, 0], size: [0.35, 0.5, 0.9], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [-0.45, 0.15, -0.42], r: 0.15, h: 0.12, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.45, 0.15, 0.42], r: 0.15, h: 0.12, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
      ];
    },
  },
  "scissor": {
    note: "16 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 0.72, max: 6.16, default: 1.6, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.81, max: 7.92, default: 1.8, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.15, 0], size: [span, 0.2, 1], bevel: 0.02, mat: "yellow" },
        { k: "c", pos: [0, height-0.600000220391, 0], size: [span-0.2, 0.12, 1.1], bevel: 0.01, mat: "dark" },
        { k: "c", pos: [0, 0.5*height-0.300000110196, -0.4], size: [1.6, 0.1, 0.12], bevel: 0, rot: [0, 0, 0.5], mat: "yellow" },
        { k: "c", pos: [0, 0.5*height-0.300000110196, -0.4], size: [1.6, 0.1, 0.12], bevel: 0, rot: [0, 0, -0.5], mat: "yellow" },
        { k: "c", pos: [0, 0.5*height-0.300000110196, 0.4], size: [1.6, 0.1, 0.12], bevel: 0, rot: [0, 0, 0.5], mat: "yellow" },
        { k: "c", pos: [0, 0.5*height-0.300000110196, 0.4], size: [1.6, 0.1, 0.12], bevel: 0, rot: [0, 0, -0.5], mat: "yellow" },
        { k: "c", pos: [0, height-0.250000220391, -0.52], size: [span-0.3, 0.5, 0.06], bevel: 0.004, mat: "galv" },
        { k: "c", pos: [0, height-0.250000220391, 0.52], size: [span-0.3, 0.5, 0.06], bevel: 0.004, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.2, height-0.350000220391, -0.52], size: [0.06, 0.5, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.5*span-0.2, height-0.350000220391, -0.52], size: [0.06, 0.5, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.2, height-0.350000220391, 0.52], size: [0.06, 0.5, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.5*span-0.2, height-0.350000220391, 0.52], size: [0.06, 0.5, 0.06], bevel: 0, mat: "galv" },
        { k: "p", pos: [-0.5*span+0.3, 0.16, -0.5], r: 0.16, h: 0.12, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.5*span-0.3, 0.16, -0.5], r: 0.16, h: 0.12, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.5*span+0.3, 0.16, 0.5], r: 0.16, h: 0.12, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.5*span-0.3, 0.16, 0.5], r: 0.16, h: 0.12, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
      ];
    },
  },
  "workbench": {
    note: "7 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 0.45, max: 5.28, default: 1.2, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.63, max: 3.19, default: 1.45, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [0, height-0.55, 0], size: [span, 0.08, 0.7], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.0999999999982, 0.5*height-0.275, -0.27], size: [0.08, height-0.55, 0.08], bevel: 0.004, mat: "steel" },
        { k: "c", pos: [-0.5*span+0.0999999999982, 0.5*height-0.275, 0.27], size: [0.08, height-0.55, 0.08], bevel: 0.004, mat: "steel" },
        { k: "c", pos: [0.5*span-0.0999999999982, 0.5*height-0.275, -0.27], size: [0.08, height-0.55, 0.08], bevel: 0.004, mat: "steel" },
        { k: "c", pos: [0.5*span-0.0999999999982, 0.5*height-0.275, 0.27], size: [0.08, height-0.55, 0.08], bevel: 0.004, mat: "steel" },
        { k: "c", pos: [0, 0.4, 0], size: [span-0.199999999996, 0.05, 0.6], bevel: 0.004, mat: "galv" },
        { k: "w", pos: [0, height-0.250000000001, -0.3], size: [span-0.199999999996, 0.5, 0.04], bevel: 0.004, mat: "galv" },
      ];
    },
  },
  "rollcage": {
    note: "14 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 0.4275, max: 3.63, default: 1.05, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.6413, max: 4.015, default: 1.425, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.1, 0], size: [span-0.0499999999999, 0.12, 1], bevel: 0.01, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.0249999999999, 0.5*height-0.0124999999998, -0.5], size: [0.05, height-0.0249999999997, 0.05], bevel: 0, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.0249999999999, 0.5*height-0.0124999999998, 0.5], size: [0.05, height-0.0249999999997, 0.05], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.5*span-0.0249999999999, 0.5*height-0.0124999999998, -0.5], size: [0.05, height-0.0249999999997, 0.05], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.5*span-0.0249999999999, 0.5*height-0.0124999999998, 0.5], size: [0.05, height-0.0249999999997, 0.05], bevel: 0, mat: "galv" },
        { k: "w", pos: [0, 0.5*height-0.0124999999998, -0.5], size: [span-0.0499999999999, height-0.0249999999997, 0.02], bevel: 0, mat: "galv" },
        { k: "w", pos: [0, 0.5*height-0.0124999999998, 0.5], size: [span-0.0499999999999, height-0.0249999999997, 0.02], bevel: 0, mat: "galv" },
        { k: "w", pos: [-0.5*span+0.0249999999999, 0.5*height-0.0124999999998, 0], size: [0.02, height-0.0249999999997, 1], bevel: 0, mat: "galv" },
        { k: "w", pos: [0.5*span-0.0249999999999, 0.5*height-0.0124999999998, 0], size: [0.02, height-0.0249999999997, 1], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, height-0.0249999999997, 0], size: [span-0.0499999999999, 0.05, 1], bevel: 0.004, mat: "galv" },
        { k: "p", pos: [-0.5*span+0.125, 0.08, -0.4], r: 0.08, h: 0.1, seg: 10, fil: 0, mat: "rubber" },
        { k: "p", pos: [-0.5*span+0.125, 0.08, 0.4], r: 0.08, h: 0.1, seg: 10, fil: 0, mat: "rubber" },
        { k: "p", pos: [0.5*span-0.125, 0.08, -0.4], r: 0.08, h: 0.1, seg: 10, fil: 0, mat: "rubber" },
        { k: "p", pos: [0.5*span-0.125, 0.08, 0.4], r: 0.08, h: 0.1, seg: 10, fil: 0, mat: "rubber" },
      ];
    },
  },
  "mil_ammo_box": {
    note: "9 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.2, max: 2.794, default: 0.51, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2, max: 1.529, default: 0.315, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.2, max: 1.6632, default: 0.336, unit: "m", zh: "宽" },
      { name: "palette", type: "enum", values: ["green", "sand"], default: "green", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.5*height-0.0375, 0], size: [span-0.03, height-0.075, width-0.036], bevel: 0.018, mat: palette },
        { k: "c", pos: [0, height-0.055, 0], size: [span, 0.05, width-0.00600000000001], bevel: 0.004, mat: "dark" },
        { k: "c", pos: [0, 0.18*height-0.0135, -0.5*width+0.012], size: [span-0.016, 0.06, 0.024], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.820000000001*height-0.0615, -0.5*width+0.012], size: [span-0.016, 0.06, 0.024], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.18*height-0.0135, 0.5*width-0.012], size: [span-0.016, 0.06, 0.024], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, 0.820000000001*height-0.0615, 0.5*width-0.012], size: [span-0.016, 0.06, 0.024], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.06*span+0.0018, 0.55*height-0.04125, 0.499999999999*width-0.01], size: [0.36*span-0.0108, 0.24*height-0.018, 0.014], bevel: 0, mat: "white" },
        { k: "c", pos: [0.28*span-0.0084, 0.55*height-0.04125, 0.499999999999*width-0.01], size: [0.12*span-0.0036, 0.24*height-0.018, 0.016], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0, height-0.025, 0], size: [0.1, 0.05, 0.05], bevel: 0, mat: "galv" },
      ];
    },
  },
  "mil_mine": {
    note: "6 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.2, max: 1.4362, default: 0.5712, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2, max: 0.88, default: 0.26, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["blue", "camo", "plasticGreen", "red", "wood"], default: "camo", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "l", pos: [0, 0, 0], profile: [[0.46568627451*span, 0], [0.490196078431*span, 0.05], [0.490196078431*span, 0.72*height-0.072], [0.421568627451*span, height-0.1], [0.147058823529*span, height-0.06]], seg: 18, refine: 1, thick: 0, mat: palette },
        { k: "p", pos: [0, 0.5*height-0.05, 0], r: 0.5*span, h: 0.05, seg: 18, fil: 0, mat: "dark" },
        { k: "p", pos: [0, height-0.05, 0], r: 0.107843137255*span, h: 0.1, seg: 10, fil: 0, mat: "galv" },
        { k: "c", pos: [0.343137254902*span, 0.3*height-0.03, 0], size: [0.245098039216*span, 0.03, 0.05], bevel: 0, rot: [0, 0, 0], mat: "dark" },
        { k: "c", pos: [-0.171568627451*span, 0.3*height-0.03, 0.297200362462*span-0.0000960058182112*height-0.0000127854693329], size: [0.245098039216*span, 0.03, 0.05], bevel: 0, rot: [0, -2.0944, 0], mat: "dark" },
        { k: "c", pos: [-0.171568627451*span, 0.3*height-0.03, -0.297200362462*span+0.0000960058182112*height+0.0000127854693329], size: [0.245098039216*span, 0.03, 0.05], bevel: 0, rot: [0, -4.1888, 0], mat: "dark" },
      ];
    },
  },
  "mil_ordnance_crate": {
    note: "19 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.2025, max: 2.75, default: 0.61, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2, max: 1.232, default: 0.3, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.2, max: 1.65, default: 0.45, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.5*height, 0], size: [span-0.0499999999999, height, width-0.05], bevel: 0.012, mat: "wood" },
        { k: "c", pos: [0, 0.06, -0.5*width+0.025], size: [span-0.0399999999999, 0.07, 0.05], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0, 0.06, 0.5*width-0.025], size: [span-0.0399999999999, 0.07, 0.05], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.025, 0.06, 0], size: [0.05, 0.07, width-0.04], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0.5*span-0.025, 0.06, 0], size: [0.05, 0.07, width-0.04], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0, 0.5*height, -0.5*width+0.025], size: [span-0.0399999999999, 0.07, 0.05], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0, 0.5*height, 0.5*width-0.025], size: [span-0.0399999999999, 0.07, 0.05], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.025, 0.5*height, 0], size: [0.05, 0.07, width-0.04], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0.5*span-0.025, 0.5*height, 0], size: [0.05, 0.07, width-0.04], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0, height-0.06, -0.5*width+0.025], size: [span-0.0399999999999, 0.07, 0.05], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0, height-0.06, 0.5*width-0.025], size: [span-0.0399999999999, 0.07, 0.05], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.025, height-0.06, 0], size: [0.05, 0.07, width-0.04], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0.5*span-0.025, height-0.06, 0], size: [0.05, 0.07, width-0.04], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.065, 0.5*height, -0.5*width+0.065], size: [0.08, height, 0.08], bevel: 0.004, mat: "wood" },
        { k: "c", pos: [-0.5*span+0.065, 0.5*height, 0.5*width-0.065], size: [0.08, height, 0.08], bevel: 0.004, mat: "wood" },
        { k: "c", pos: [0.5*span-0.065, 0.5*height, -0.5*width+0.065], size: [0.08, height, 0.08], bevel: 0.004, mat: "wood" },
        { k: "c", pos: [0.5*span-0.065, 0.5*height, 0.5*width-0.065], size: [0.08, height, 0.08], bevel: 0.004, mat: "wood" },
        { k: "c", pos: [0, 0.72*height, 0.5*width-0.011], size: [0.34, 0.22*height, 0.012], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0, 0.62*height, 0.5*width-0.011], size: [0.34, 0.05, 0.012], bevel: 0, mat: "dark" },
      ];
    },
  },
  "mil_watch_post": {
    note: "29 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.05,
    params: [
      { name: "span", type: "number", min: 0.8505, max: 6.93, default: 2.1, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 2.0475, max: 21.01, default: 5.55, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [-0.47619047619*span+0.1, 0.5*height-0.775, -0.47619047619*span+0.1], size: [0.16, height-1.55, 0.16], bevel: 0.01, mat: "wood" },
        { k: "c", pos: [-0.47619047619*span+0.1, 0.5*height-0.775, 0.47619047619*span-0.1], size: [0.16, height-1.55, 0.16], bevel: 0.01, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.1, 0.5*height-0.775, -0.47619047619*span+0.1], size: [0.16, height-1.55, 0.16], bevel: 0.01, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.1, 0.5*height-0.775, 0.47619047619*span-0.1], size: [0.16, height-1.55, 0.16], bevel: 0.01, mat: "wood" },
        { k: "c", pos: [-0.47619047619*span+0.1, 0.3*height-0.465, 0], size: [0.08, 0.08, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.1, 0.3*height-0.465, 0], size: [0.08, 0.08, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, 0.3*height-0.465, -0.47619047619*span+0.1], size: [0.952380952381*span, 0.08, 0.08], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, 0.3*height-0.465, 0.47619047619*span-0.1], size: [0.952380952381*span, 0.08, 0.08], bevel: 0, mat: "wood" },
        { k: "c", pos: [-0.47619047619*span+0.1, 0.6*height-0.93, 0], size: [0.08, 0.08, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.1, 0.6*height-0.93, 0], size: [0.08, 0.08, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, 0.6*height-0.93, -0.47619047619*span+0.1], size: [0.952380952381*span, 0.08, 0.08], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, 0.6*height-0.93, 0.47619047619*span-0.1], size: [0.952380952381*span, 0.08, 0.08], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, height-1.48, 0], size: [0.952380952381*span, 0.14, 0.952380952381*span], bevel: 0.01, mat: "woodLight" },
        { k: "c", pos: [0, height-0.95, -0.47619047619*span+0.06], size: [0.952380952381*span, 0.07, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, height-0.95, 0.47619047619*span-0.06], size: [0.952380952381*span, 0.07, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [-0.47619047619*span+0.06, height-0.95, 0], size: [0.07, 0.07, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.06, height-0.95, 0], size: [0.07, 0.07, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, height-0.55, -0.47619047619*span+0.06], size: [0.952380952381*span, 0.07, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, height-0.55, 0.47619047619*span-0.06], size: [0.952380952381*span, 0.07, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [-0.47619047619*span+0.06, height-0.55, 0], size: [0.07, 0.07, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.06, height-0.55, 0], size: [0.07, 0.07, 0.952380952381*span], bevel: 0, mat: "wood" },
        { k: "c", pos: [-0.47619047619*span+0.06, height-0.95, -0.47619047619*span+0.06], size: [0.07, 1, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [-0.47619047619*span+0.06, height-0.95, 0.47619047619*span-0.06], size: [0.07, 1, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.06, height-0.95, -0.47619047619*span+0.06], size: [0.07, 1, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [0.47619047619*span-0.06, height-0.95, 0.47619047619*span-0.06], size: [0.07, 1, 0.07], bevel: 0, mat: "wood" },
        { k: "c", pos: [0, height-0.05, 0], size: [span, 0.1, span], bevel: 0.01, mat: "dark" },
        { k: "c", pos: [0, height-0.3, -0.47619047619*span], size: [span, 0.6, 0.04], bevel: 0.004, rot: [-0.35, 0, 0], mat: "tarp" },
        { k: "c", pos: [0, height-0.3, 0.47619047619*span], size: [span, 0.6, 0.04], bevel: 0.004, rot: [0.35, 0, 0], mat: "tarp" },
        { k: "c", pos: [0, height-1.25, 0], size: [0.7, 0.06, 0.5], bevel: 0, mat: "dark" },
      ];
    },
  },
  "mil_stove": {
    note: "9 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.2745, max: 2.222, default: 0.61, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2048, max: 1.529, default: 0.455, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.2633, max: 1.507, default: 0.585, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.5*height-0.0474999999997, 0], size: [1.25*span-0.362500229574, height-0.0949999999993, 2*width-0.869999999999], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0, height-0.0749999999999, 0], size: [1.125*span-0.326250206616, 0.05, 1.8*width-0.782999999999], bevel: 0.004, mat: "dark" },
        { k: "c", pos: [0, 0.8*height-0.0760000000001, -width+0.425], size: [span-0.290000183659, 0.1, 0.04], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 0.8*height-0.0760000000001, width-0.425], size: [span-0.290000183659, 0.1, 0.04], bevel: 0, mat: "galv" },
        { k: "p", pos: [0, height-0.0249999999995, 0], r: 0.09, h: 0.05, seg: 12, fil: 0, mat: "steel" },
        { k: "c", pos: [-0.625*span+0.161250114786, 0.5*height-0.0474999999997, 0], size: [0.04, 0.9*height-0.0854999999999, 0.04], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.625*span-0.161250114786, 0.5*height-0.0474999999997, 0], size: [0.04, 0.9*height-0.0854999999999, 0.04], bevel: 0, mat: "galv" },
        { k: "p", pos: [0.375*span-0.108750068872, 0.85*height-0.08075, 0], r: 0.05, h: 0.5, seg: 8, fil: 0, rot: [0, 0, 1.5708], mat: "steel" },
        { k: "c", pos: [0, 0.03, 0.28], size: [0.25, 0.06, 0.25], bevel: 0.004, mat: "galv" },
      ];
    },
  },
  "mil_cargo_trailer": {
    note: "13 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.06,
    params: [
      { name: "span", type: "number", min: 1.1745, max: 11.902, default: 2.81, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 0.585, max: 4.4, default: 1.4, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [0, 0.62, 0], size: [span-0.41, 0.12, width], bevel: 0.01, mat: "camo" },
        { k: "c", pos: [-0.5*span+0.265, 0.76, 0], size: [0.12, 0.3, width], bevel: 0.006, mat: "camo" },
        { k: "c", pos: [0.5*span-0.265, 0.76, 0], size: [0.12, 0.3, width], bevel: 0.006, mat: "camo" },
        { k: "c", pos: [0, 0.76, -0.5*width+0.05], size: [span-0.41, 0.3, 0.1], bevel: 0.006, mat: "camo" },
        { k: "c", pos: [0, 0.76, 0.5*width-0.05], size: [span-0.41, 0.3, 0.1], bevel: 0.006, mat: "camo" },
        { k: "c", pos: [-0.3*span+0.123, 0.36, 0], size: [0.1, 0.5, 0.9*width], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.25*span-0.1025, 0.36, 0], size: [0.1, 0.5, 0.9*width], bevel: 0, mat: "dark" },
        { k: "p", pos: [-0.3*span+0.123, 0.32, -0.5*width+0.12], r: 0.32, h: 0.22, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.3*span+0.123, 0.32, 0.5*width-0.12], r: 0.32, h: 0.22, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.25*span-0.1025, 0.32, -0.5*width+0.12], r: 0.32, h: 0.22, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.25*span-0.1025, 0.32, 0.5*width-0.12], r: 0.32, h: 0.22, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.5*span+0.00500000000006, 0.62, 0], size: [0.08, 0.08, 0.5], bevel: 0, mat: "dark" },
        { k: "c", pos: [-0.5*span-0.155, 0.62, 0], size: [0.1, 0.1, 0.6*width], bevel: 0, mat: "dark" },
      ];
    },
  },
  "mil_tow_bar": {
    note: "6 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.04,
    params: [
      { name: "span", type: "number", min: 0.333, max: 5.588, default: 0.94, unit: "m", zh: "长" },
    ],
    build: (p) => {
      const span = p.span as number;
      return [
        { k: "p", pos: [0, 0.3, 0], r: 0.05, h: span-0.140000183661, seg: 10, fil: 0, rot: [0, 0, 1.5708], mat: "dark" },
        { k: "c", pos: [0.500000000002*span-0.0900000918304, 0.3, 0], size: [0.08, 0.08, 0.5], bevel: 0, mat: "steel" },
        { k: "c", pos: [-0.500000000002*span+0.17000009183, 0.3, -0.14], size: [0.06, 0.06, 0.3], bevel: 0, rot: [-0.5, 0, 0], mat: "dark" },
        { k: "c", pos: [-0.500000000002*span+0.17000009183, 0.3, 0.14], size: [0.06, 0.06, 0.3], bevel: 0, rot: [0.5, 0, 0], mat: "dark" },
        { k: "p", pos: [0.500000000002*span-0.0200000918304, 0.3, 0], r: 0.09, h: 0.06, seg: 12, fil: 0, rot: [1.5708, 0, 0], mat: "steel" },
        { k: "c", pos: [-0.500000000002*span+0.15000009183, 0.3, 0], size: [0.16, 0.12, 0.16], bevel: 0, mat: "yellow" },
      ];
    },
  },
  "con_screw_jack": {
    note: "7 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.01,
    params: [
      { name: "height", type: "number", min: 0.585, max: 9.46, default: 1.9, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.02, 0], size: [0.12, 0.03, 0.12], bevel: 0.004, mat: "dark" },
        { k: "p", pos: [0, 0.5*height-0.02, 0], r: 0.035, h: height-0.1, seg: 10, fil: 0, mat: "galv" },
        { k: "p", pos: [0, 0.15, 0], r: 0.05, h: 0.22, seg: 10, fil: 0, mat: "dark" },
        { k: "c", pos: [0, height-0.05, 0], size: [0.24, 0.05, 0.24], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0, height-0.01, 0], size: [0.34, 0.03, 0.2], bevel: 0.004, mat: "steel" },
        { k: "c", pos: [-0.06, height-0.4, 0], size: [0.05, 0.05, 0.3], bevel: 0, rot: [0, -0.5, 0], mat: "galv" },
        { k: "c", pos: [0.06, height-0.4, 0], size: [0.05, 0.05, 0.3], bevel: 0, rot: [0, 0.5, 0], mat: "galv" },
      ];
    },
  },
  "con_hoist": {
    note: "11 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.03,
    params: [
      { name: "span", type: "number", min: 0.81, max: 6.6, default: 2, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 1.026, max: 31.416, default: 4.28, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.07, 0], size: [1, 0.14, 0.9], bevel: 0.02, mat: "concreteDark" },
        { k: "c", pos: [0, 0.5*height-0.14, 0], size: [0.16, height-0.28, 0.16], bevel: 0.01, mat: "yellow" },
        { k: "c", pos: [0.4, 0.3*height-0.084, 0], size: [0.9, 0.1, 0.1], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0.4, 0.6*height-0.168, 0], size: [0.9, 0.1, 0.1], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0.4, 0.9*height-0.252, 0], size: [0.9, 0.1, 0.1], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0.5*span-0.2, 0.55*height-0.154, 0], size: [span-0.6, 0.8, 0.12], bevel: 0.02, mat: "steel" },
        { k: "c", pos: [0.5*span-0.2, 0.45, 0], size: [span-0.6, 0.9, 0.9], bevel: 0.02, mat: "galv" },
        { k: "c", pos: [0.5*span-0.2, 0.9, -0.45], size: [span-0.6, 0.06, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0.5*span-0.2, 0.9, 0.45], size: [span-0.6, 0.06, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, height-0.18, 0], size: [0.04, 0.04, 0.04], bevel: 0, mat: "dark" },
        { k: "p", pos: [0, height-0.08, 0], r: 0.18, h: 0.16, seg: 12, fil: 0, mat: "dark" },
      ];
    },
  },
  "con_dumper": {
    note: "11 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.06,
    params: [
      { name: "span", type: "number", min: 0.7403, max: 6.589, default: 1.915, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 0.3825, max: 3.3, default: 1, unit: "m", zh: "宽" },
      { name: "palette", type: "enum", values: ["green", "orange", "yellow"], default: "orange", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const width = p.width as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [-0.111111111111*span+0.0527777777778, 0.55, 0], size: [0.888888888889*span-0.422222222222, 0.5, width], bevel: 0.03, mat: palette },
        { k: "c", pos: [-0.111111111111*span+0.0527777777778, 0.32, 0], size: [0.888888888889*span-0.422222222222, 0.1, width], bevel: 0.008, mat: "dark" },
        { k: "c", pos: [0.388888888889*span-0.184722222222, 0.65, 0], size: [0.5, 0.7, 0.5], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0.388888888889*span-0.184722222222, 0.9, 0], size: [0.4, 0.3, 0.7*width], bevel: 0.02, mat: "dark" },
        { k: "c", pos: [0.388888888889*span-0.184722222222, 0.85, -0.2], size: [0.06, 0.5, 0.06], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.388888888889*span-0.184722222222, 0.85, 0.2], size: [0.06, 0.5, 0.06], bevel: 0, mat: "dark" },
        { k: "p", pos: [-0.355555555556*span+0.168888888889, 0.3, -0.5*width+0.12], r: 0.3, h: 0.2, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [-0.355555555556*span+0.168888888889, 0.3, 0.5*width-0.12], r: 0.3, h: 0.2, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.333333333333*span-0.158333333333, 0.3, -0.5*width+0.12], r: 0.3, h: 0.2, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "p", pos: [0.333333333333*span-0.158333333333, 0.3, 0.5*width-0.12], r: 0.3, h: 0.2, seg: 14, fil: 0, rot: [1.5708, 0, 0], mat: "rubber" },
        { k: "c", pos: [-0.611111111111*span+0.290277777778, 0.45, 0], size: [0.45, 0.1, 0.3], bevel: 0.01, mat: "dark" },
      ];
    },
  },
  "con_cabin": {
    note: "8 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.06,
    params: [
      { name: "span", type: "number", min: 1.377, max: 22.132, default: 4.06, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 1.1835, max: 11.286, default: 2.73, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.927, max: 6.292, default: 2.26, unit: "m", zh: "宽" },
      { name: "palette", type: "enum", values: ["blue", "green", "white"], default: "white", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.08, 0], size: [span-0.059999999998, 0.16, width-0.06], bevel: 0.01, mat: "dark" },
        { k: "c", pos: [0, 0.5*height-0.00499999999934, 0], size: [span-0.059999999998, height-0.33, width-0.06], bevel: 0.02, mat: palette },
        { k: "c", pos: [0, height-0.129999999999, 0], size: [span, 0.1, width], bevel: 0.01, mat: "dark" },
        { k: "c", pos: [0.3*span-0.0179999999989, 0.5*height-0.00499999999934, 0.500000000001*width-0.0200000000019], size: [0.3*span-0.0179999999989, 0.86*height-0.283799999998, 0.04], bevel: 0.004, mat: "dark" },
        { k: "c", pos: [-0.28*span+0.0167999999983, 0.62*height-0.0446000000015, 0.500000000001*width-0.0200000000019], size: [0.22*span-0.0131999999985, 0.5*height-0.165, 0.03], bevel: 0.004, mat: "glass" },
        { k: "c", pos: [0.5*span-0.0599999999986, 0.5*height-0.00499999999934, -0.5*width+0.0600000000009], size: [0.06, 0.9*height-0.296999999996, 0.06], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.0599999999986, 0.5*height-0.00499999999934, 0.5*width-0.0600000000009], size: [0.06, 0.9*height-0.296999999996, 0.06], bevel: 0, mat: "dark" },
        { k: "c", pos: [0, height-0.0299999999972, 0.5*width-0.03], size: [0.4*span-0.0239999999975, 0.06, 0.06], bevel: 0, mat: "dark" },
      ];
    },
  },
  "con_toilet": {
    note: "6 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.423, max: 4.928, default: 1.14, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 1.0395, max: 5.742, default: 2.41, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.4388, max: 2.805, default: 1.175, unit: "m", zh: "宽" },
      { name: "palette", type: "enum", values: ["plasticBlue", "plasticGreen", "plasticGrey"], default: "plasticBlue", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.06, 0], size: [span-0.0400000000003, 0.12, width-0.0749999999996], bevel: 0.01, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.5*height+0.0149999999998, 0], size: [span-0.0400000000003, height-0.21, width-0.0749999999996], bevel: 0.02, mat: palette },
        { k: "c", pos: [0, height-0.0500000000008, 0], size: [span, 0.1, width-0.0349999999999], bevel: 0.01, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.45*height-0.0944999999998, 0.5*width-0.0275000000001], size: [0.62*span-0.0248000000002, 0.72*height-0.1512, 0.04], bevel: 0.004, mat: "plasticGrey" },
        { k: "c", pos: [0, 0.86*height-0.180600000001, 0.5*width-0.00749999999981], size: [0.6*span-0.024, 0.05, 0.05], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.2*span-0.00800000000007, 0.9*height-0.189, 0.5*width-0.0175], size: [0.2*span-0.00800000000007, 0.16, 0.03], bevel: 0, mat: "white" },
      ];
    },
  },
  "con_drying_rack": {
    note: "14 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.04,
    views: ["iso","front"],
    params: [
      { name: "span", type: "number", min: 0.54, max: 9.24, default: 1.8, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.315, max: 3.74, default: 1, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [-0.5*span+0.05, 0.5*height, -0.4], size: [0.07, height, 0.07], bevel: 0.004, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.05, 0.5*height, 0.4], size: [0.07, height, 0.07], bevel: 0.004, mat: "galv" },
        { k: "c", pos: [0.5*span-0.05, 0.5*height, -0.4], size: [0.07, height, 0.07], bevel: 0.004, mat: "galv" },
        { k: "c", pos: [0.5*span-0.05, 0.5*height, 0.4], size: [0.07, height, 0.07], bevel: 0.004, mat: "galv" },
        { k: "c", pos: [0, 0.4*height, -0.4], size: [span, 0.06, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 0.4*height, 0.4], size: [span, 0.06, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 0.8*height, -0.4], size: [span, 0.06, 0.06], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 0.8*height, 0.4], size: [span, 0.06, 0.06], bevel: 0, mat: "galv" },
        { k: "p", pos: [0, 0.4*height+0.06, 0], r: 0.05, h: 0.9*span, seg: 8, fil: 0, rot: [0, 0, 1.5708], mat: "steel" },
        { k: "p", pos: [0, 0.4*height+0.08, 0], r: 0.05, h: 0.9*span, seg: 8, fil: 0, rot: [0, 0, 1.5708], mat: "steel" },
        { k: "p", pos: [0, 0.4*height+0.1, 0], r: 0.05, h: 0.9*span, seg: 8, fil: 0, rot: [0, 0, 1.5708], mat: "steel" },
        { k: "p", pos: [0, 0.4*height+0.12, 0], r: 0.05, h: 0.9*span, seg: 8, fil: 0, rot: [0, 0, 1.5708], mat: "steel" },
        { k: "p", pos: [0, 0.4*height+0.14, 0], r: 0.05, h: 0.9*span, seg: 8, fil: 0, rot: [0, 0, 1.5708], mat: "steel" },
        { k: "p", pos: [0, 0.4*height+0.16, 0], r: 0.05, h: 0.9*span, seg: 8, fil: 0, rot: [0, 0, 1.5708], mat: "steel" },
      ];
    },
  },
  "mun_cone": {
    note: "3 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.06,
    params: [
      { name: "span", type: "number", min: 0.2, max: 1.2584, default: 0.312, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2, max: 2.64, default: 0.45, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["orange", "red", "yellow"], default: "orange", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.02, 0], size: [span, 0.04, span], bevel: 1000000, mat: "dark" },
        { k: "l", pos: [0, 0, 0], profile: [[0.442307692308*span, 0.04], [0.330769230769*span, 0.3*height], [0.192307692308*span, 0.62*height], [0.0692307692308*span, height]], seg: 14, refine: 1, thick: 0, mat: palette },
        { k: "l", pos: [0, 0, 0], profile: [[0.307692307692*span, 0.34*height], [0.276923076923*span, 0.42*height], [0.238461538462*span, 0.52*height], [0.215384615385*span, 0.6*height]], seg: 14, refine: 1, thick: 0, mat: "white" },
      ];
    },
  },
  "mun_delineator": {
    note: "5 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.02,
    views: ["iso","front"],
    params: [
      { name: "height", type: "number", min: 0.288, max: 2.728, default: 0.64, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["orange", "red", "white"], default: "white", zh: "配色" },
    ],
    build: (p) => {
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.03, 0], size: [0.24, 0.06, 0.24], bevel: 0.008, mat: "dark" },
        { k: "c", pos: [0, 0.5*height+0.02, 0], size: [0.1, height-0.04, 0.1], bevel: 0.008, mat: palette },
        { k: "c", pos: [0, 0.62*height-0.0248, 0], size: [0.11, 0.1, 0.11], bevel: 0.004, mat: "lampWhite" },
        { k: "c", pos: [0, 0.85*height-0.034, 0], size: [0.11, 0.1, 0.11], bevel: 0.004, mat: "lampWhite" },
        { k: "c", pos: [0, 0.3*height-0.012, 0], size: [0.11, 0.16, 0.11], bevel: 0.004, mat: "red" },
      ];
    },
  },
  "mun_hoarding": {
    note: "9 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.06,
    params: [
      { name: "span", type: "number", min: 0.9, max: 8.8, default: 3, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.936, max: 5.456, default: 2.08, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["blue", "green", "white"], default: "white", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.5*height+0.0399999999999, 0], size: [span, height-0.0800000000001, 0.06], bevel: 0.01, mat: palette },
        { k: "c", pos: [-0.5*span+0.0400000000001, 0.5*height+0.0399999999999, 0], size: [0.08, height-0.0800000000001, 0.1], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0.5*span-0.0400000000001, 0.5*height+0.0399999999999, 0], size: [0.08, height-0.0800000000001, 0.1], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0, 0.4, 0], size: [0.98*span, 0.05, 0.09], bevel: 0, mat: "galv" },
        { k: "c", pos: [0, 0.7*height-0.0559999999998, 0], size: [0.98*span, 0.05, 0.09], bevel: 0, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.2, 0.07, 0], size: [0.12, 0.14, 0.5], bevel: 0.004, mat: "dark" },
        { k: "c", pos: [0.5*span-0.2, 0.07, 0], size: [0.12, 0.14, 0.5], bevel: 0.004, mat: "dark" },
        { k: "c", pos: [0, 0.62*height-0.0495999999999, 0.04], size: [0.7*span, 0.3*height-0.024, 0.01], bevel: 0, mat: "blue" },
        { k: "c", pos: [0, 0.44*height-0.0352, 0.04], size: [0.4*span, 0.1*height-0.008, 0.01], bevel: 0, mat: "yellow" },
      ];
    },
  },
  "mun_beacon": {
    note: "6 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.05,
    params: [
      { name: "height", type: "number", min: 0.324, max: 4.664, default: 1.52, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["lampRed", "yellow"], default: "lampRed", zh: "配色" },
    ],
    build: (p) => {
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.04, 0], size: [0.3, 0.08, 0.3], bevel: 0.006, mat: "dark" },
        { k: "p", pos: [0, 0.5*height-0.16, 0], r: 0.05, h: height-0.32, seg: 8, fil: 0, mat: "galv" },
        { k: "c", pos: [0, height-0.29, 0], size: [0.3, 0.1, 0.3], bevel: 0.01, mat: "dark" },
        { k: "l", pos: [0, height-0.24, 0], profile: [[0.14, 0], [0.13, 0.12], [0.1, 0.2], [0.04, 0.24]], seg: 12, refine: 1, thick: 0, mat: palette },
        { k: "c", pos: [0, 0.7*height-0.224, -0.16], size: [0.34, 0.03, 0.12], bevel: 0, mat: "yellow" },
        { k: "c", pos: [0, 0.7*height-0.224, 0.16], size: [0.34, 0.03, 0.12], bevel: 0, mat: "yellow" },
      ];
    },
  },
  "mun_signal_mast": {
    note: "10 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.04,
    views: ["iso","front"],
    params: [
      { name: "span", type: "number", min: 0.8325, max: 11.99, default: 3.65, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 1.35, max: 17.6, default: 5, unit: "m", zh: "高" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      return [
        { k: "c", pos: [0, 0.1, 0], size: [0.9, 0.2, 0.9], bevel: 0.02, mat: "concreteDark" },
        { k: "p", pos: [0, 0.5*height, 0], r: 0.14, h: height, seg: 12, fil: 0, mat: "galv" },
        { k: "p", pos: [0.500000000002*span-0.225000183661, height-0.2, 0], r: 0.1, h: span-0.450000367322, seg: 10, fil: 0, rot: [0, 0, 1.5708], mat: "galv" },
        { k: "c", pos: [0.350000000001*span-0.157500128563, height-0.7, 0], size: [0.24, 0.7, 0.2], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [0.350000000001*span-0.157500128563, height-0.55, 0.1], r: 0.06, h: 0.04, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "lampRed" },
        { k: "p", pos: [0.350000000001*span-0.157500128563, height-0.85, 0.1], r: 0.06, h: 0.04, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "lampWhite" },
        { k: "c", pos: [0.850000000003*span-0.382500312224, height-0.7, 0], size: [0.24, 0.7, 0.2], bevel: 0.02, mat: "dark" },
        { k: "p", pos: [0.850000000003*span-0.382500312224, height-0.55, 0.1], r: 0.06, h: 0.04, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "lampRed" },
        { k: "p", pos: [0.850000000003*span-0.382500312224, height-0.85, 0.1], r: 0.06, h: 0.04, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "lampWhite" },
        { k: "c", pos: [0, 0.6, 0], size: [0.3, 0.4, 0.3], bevel: 0.01, mat: "dark" },
      ];
    },
  },
  "mun_skip": {
    note: "12 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.1,
    params: [
      { name: "span", type: "number", min: 0.873, max: 10.868, default: 3.34, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.7695, max: 4.422, default: 1.71, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["blue", "green", "orange", "red", "yellow"], default: "yellow", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.5*height+0.0449999081704, -0.79], size: [span-0.14, height-0.310000183659, 0.12], bevel: 0.02, mat: palette },
        { k: "c", pos: [0, 0.5*height+0.0449999081704, 0.79], size: [span-0.14, height-0.310000183659, 0.12], bevel: 0.02, mat: palette },
        { k: "c", pos: [-0.5*span+0.13, 0.5*height+0.0449999081704, 0], size: [0.12, height-0.310000183659, 1.7], bevel: 0.02, mat: palette },
        { k: "c", pos: [0.5*span-0.13, 0.5*height+0.0449999081704, 0], size: [0.12, height-0.310000183659, 1.7], bevel: 0.02, mat: palette },
        { k: "c", pos: [0, 0.25, 0], size: [span-0.14, 0.1, 1.7], bevel: 0.01, mat: "dark" },
        { k: "c", pos: [0, height-0.0700001836593, -0.8], size: [span-0.04, 0.14, 0.14], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0, height-0.0700001836593, 0.8], size: [span-0.04, 0.14, 0.14], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.0699999999999, height-0.0700001836593, 0], size: [0.14, 0.14, 1.8], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0.5*span-0.0699999999999, height-0.0700001836593, 0], size: [0.14, 0.14, 1.8], bevel: 0.006, mat: "dark" },
        { k: "p", pos: [-0.32*span+0.0448, 0.14, 0.1], r: 0.14, h: 0.1, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "dark" },
        { k: "p", pos: [0.32*span-0.0448, 0.14, 0.1], r: 0.14, h: 0.1, seg: 10, fil: 0, rot: [1.5708, 0, 0], mat: "dark" },
        { k: "c", pos: [0, 0.6*height-0.186000110196, 0.86], size: [0.4*span-0.056, 0.4*height-0.124000073464, 0.02], bevel: 0, mat: "white" },
      ];
    },
  },
  "mun_litter_bin": {
    note: "5 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 0.2, max: 2.288, default: 0.624, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.3353, max: 2.519, default: 0.945, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["blue", "green", "plasticGrey"], default: "green", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "p", pos: [0, 0.03, 0], r: 0.5*span, h: 0.05, seg: 14, fil: 0, mat: "dark" },
        { k: "p", pos: [0, 0.5*height-0.0225, 0], r: 0.384615384615*span, h: height-0.145, seg: 16, fil: 0, mat: palette },
        { k: "p", pos: [0, height-0.065, 0], r: 0.415384615385*span, h: 0.06, seg: 16, fil: 0, mat: "dark" },
        { k: "c", pos: [0, height-0.0250000000001, 0], size: [0.461538461538*span, 0.06, 0.192307692308*span], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0, 0.7*height-0.1015, 0.384615384615*span+0.01], size: [0.230769230769*span, 0.1, 0.02], bevel: 0, mat: "white" },
      ];
    },
  },
  "mun_compost_bin": {
    note: "7 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.08,
    params: [
      { name: "span", type: "number", min: 0.3105, max: 3.278, default: 1.09, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.342, max: 3.432, default: 1.16, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.297, max: 2.772, default: 1.06, unit: "m", zh: "宽" },
      { name: "palette", type: "enum", values: ["plasticGreen", "wood"], default: "wood", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.5*height+0.03, 0], size: [span-0.09, height-0.06, width-0.06], bevel: 0.02, mat: palette },
        { k: "c", pos: [0, height+0.03, 0], size: [span-0.05, 0.06, width-0.02], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.7*height-0.042, -0.5*width+0.015], size: [0.8*span-0.072, 0.06, 0.03], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0, 0.7*height-0.042, 0.5*width-0.015], size: [0.8*span-0.072, 0.06, 0.03], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.03, 0.7*height-0.042, 0], size: [0.06, 0.06, 0.8*width-0.048], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0.5*span-0.03, 0.7*height-0.042, 0], size: [0.06, 0.06, 0.8*width-0.048], bevel: 0, mat: "woodLight" },
        { k: "c", pos: [0, 0.4*height-0.024, 0.5*width-0.00999999999999], size: [0.5*span-0.045, 0.2, 0.02], bevel: 0, mat: "green" },
      ];
    },
  },
  "mun_bollard": {
    note: "6 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.03,
    views: ["iso","front"],
    params: [
      { name: "span", type: "number", min: 0.2, max: 0.6864, default: 0.26, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.2385, max: 3.366, default: 1.13, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["dark", "white", "yellow"], default: "dark", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "p", pos: [0, 0.03, 0], r: 0.5*span, h: 0.06, seg: 12, fil: 0, mat: "dark" },
        { k: "p", pos: [0, 0.5*height-0.015, 0], r: 0.384615384615*span, h: height-0.13, seg: 14, fil: 0, mat: palette },
        { k: "p", pos: [0, 0.8*height-0.104, 0], r: 0.392307692308*span, h: 0.12, seg: 14, fil: 0, mat: "yellow" },
        { k: "l", pos: [0, height-0.08, 0], profile: [[0.392307692308*span, 0], [0.346153846154*span, 0.04], [0.192307692308*span, 0.08]], seg: 14, refine: 1, thick: 0, mat: "steel" },
        { k: "c", pos: [-0.384615384615*span, 0.88*height-0.1144, 0], size: [0.03, 0.1, 0.06], bevel: 0, mat: "lampRed" },
        { k: "c", pos: [0.384615384615*span, 0.88*height-0.1144, 0], size: [0.03, 0.1, 0.06], bevel: 0, mat: "lampRed" },
      ];
    },
  },
  "mun_bench": {
    note: "13 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.04,
    params: [
      { name: "span", type: "number", min: 0.45, max: 6.16, default: 1.8, unit: "m", zh: "长" },
    ],
    build: (p) => {
      const span = p.span as number;
      return [
        { k: "c", pos: [0, 0.45, -0.18], size: [span, 0.05, 0.12], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.45, -0.05], size: [span, 0.05, 0.12], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.45, 0.08], size: [span, 0.05, 0.12], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.45, 0.21], size: [span, 0.05, 0.12], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.75, 0.24], size: [span, 0.1, 0.04], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.63, 0.24], size: [span, 0.1, 0.04], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [0, 0.51, 0.24], size: [span, 0.1, 0.04], bevel: 0.006, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.15, 0.225, 0], size: [0.08, 0.45, 0.5], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.15, 0.75, 0.26], size: [0.08, 0.6, 0.06], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.15, 1.07, 0.1], size: [0.08, 0.06, 0.4], bevel: 0, mat: "dark" },
        { k: "c", pos: [0.5*span-0.15, 0.225, 0], size: [0.08, 0.45, 0.5], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0.5*span-0.15, 0.75, 0.26], size: [0.08, 0.6, 0.06], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0.5*span-0.15, 1.07, 0.1], size: [0.08, 0.06, 0.4], bevel: 0, mat: "dark" },
      ];
    },
  },
  "mun_shelter": {
    note: "12 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.05,
    params: [
      { name: "span", type: "number", min: 0.855, max: 13.42, default: 3.3, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 1.0125, max: 5.61, default: 2.45, unit: "m", zh: "高" },
      { name: "width", type: "number", min: 0.54, max: 4.18, default: 1.5, unit: "m", zh: "宽" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const width = p.width as number;
      return [
        { k: "c", pos: [-0.5*span+0.11, 0.5*height-0.0250000000001, -0.5*width+0.11], size: [0.08, height-0.0500000000001, 0.08], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [-0.5*span+0.11, 0.5*height-0.0250000000001, 0.5*width-0.11], size: [0.08, height-0.0500000000001, 0.08], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0.5*span-0.11, 0.5*height-0.0250000000001, -0.5*width+0.11], size: [0.08, height-0.0500000000001, 0.08], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0.5*span-0.11, 0.5*height-0.0250000000001, 0.5*width-0.11], size: [0.08, height-0.0500000000001, 0.08], bevel: 0.006, mat: "galv" },
        { k: "c", pos: [0, height-0.0500000000001, 0], size: [span, 0.1, width], bevel: 0.01, mat: "galv" },
        { k: "w", pos: [0, 0.5*height-0.0250000000001, -0.5*width+0.11], size: [span-0.199999999999, height-0.35, 0.03], bevel: 0.004, mat: "glass" },
        { k: "w", pos: [-0.5*span+0.11, 0.5*height-0.0250000000001, -0.2*width+0.0199999999998], size: [0.03, height-0.35, 0.6*width-0.0599999999995], bevel: 0.004, mat: "glass" },
        { k: "w", pos: [0.5*span-0.11, 0.5*height-0.0250000000001, -0.2*width+0.0199999999998], size: [0.03, height-0.35, 0.6*width-0.0599999999995], bevel: 0.004, mat: "glass" },
        { k: "c", pos: [0, 0.5, 0.1], size: [span-0.299999999999, 0.06, 0.4], bevel: 0.01, mat: "woodLight" },
        { k: "c", pos: [-0.5*span+0.45, 0.25, 0.1], size: [0.1, 0.5, 0.4], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0.5*span-0.45, 0.25, 0.1], size: [0.1, 0.5, 0.4], bevel: 0.006, mat: "dark" },
        { k: "c", pos: [0, height-0.499999999999, -0.5*width+0.129999999999], size: [0.5*span-0.0499999999997, 0.3, 0.02], bevel: 0, mat: "blue" },
      ];
    },
  },
  "mun_hydrant": {
    note: "6 行零件，参数由既有配方反推（包围盒口径）",
    coverage: 0.05,
    params: [
      { name: "span", type: "number", min: 0.2001, max: 1.0926, default: 0.4966, unit: "m", zh: "长" },
      { name: "height", type: "number", min: 0.3825, max: 3.19, default: 1.1, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["red", "yellow"], default: "red", zh: "配色" },
    ],
    build: (p) => {
      const span = p.span as number;
      const height = p.height as number;
      const palette = p.palette as string;
      return [
        { k: "c", pos: [0, 0.05, 0], size: [0.34, 0.1, 0.34], bevel: 0.01, mat: "concreteDark" },
        { k: "l", pos: [0, 0.1, 0], profile: [[0.5*span-0.092312179383, 0], [0.461538461538*span-0.0852112425074, 0.06], [0.384615384615*span-0.0710093687561, 0.14], [0.384615384615*span-0.0710093687561, height-0.39], [0.461538461538*span-0.0852112425074, height-0.3], [0.5*span-0.092312179383, height-0.25]], seg: 16, refine: 1, thick: 0, mat: palette },
        { k: "p", pos: [0, height-0.13, 0], r: 0.576923076923*span-0.106514053134, h: 0.08, seg: 16, fil: 0, mat: "dark" },
        { k: "c", pos: [-0.5*span+0.092312179383, 0.55, 0], size: [0.16, 0.14, 0.2], bevel: 0.02, rot: [0, 0, -0.2], mat: "dark" },
        { k: "c", pos: [0.5*span-0.092312179383, 0.55, 0], size: [0.16, 0.14, 0.2], bevel: 0.02, rot: [0, 0, 0.2], mat: "dark" },
        { k: "p", pos: [0, height-0.0499999999999, 0], r: 0.06, h: 0.1, seg: 10, fil: 0, mat: "yellow" },
      ];
    },
  },
};
