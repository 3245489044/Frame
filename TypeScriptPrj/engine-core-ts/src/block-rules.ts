/**
 * 方块规则表：C# `GameEditor.VirtualMatrix.Gameplay.BlockRegistry` 规则域的 TS 对等实现。
 *
 * 声明形态与 usharp 生成物 `config/voxel.generated.json` 一致：
 * 根对象 `Blocks` 数组，字段 PascalCase（Id/Name/DisplayName/Hardness/Solid/Liquid/
 * Replaceable/LightEmission/Tool/ToolTier/Drops[{NodeId,Count}]）。
 *
 * 无静默兜底：根结构非法、字段缺失/类型错、重复 ID、数值越界、掉落悬空引用一律抛错。
 */

export interface BlockRule {
  id: number;
  name: string;
  displayName: string;
  hardness: number;
  solid: boolean;
  liquid: boolean;
  replaceable: boolean;
  lightEmission: number;
  tool: string;
  toolTier: number;
  drops: Array<{ nodeId: number; count: number }>;
}

/** 与 C# `BlockToolKind` 同口径；大小写不敏感读入，统一存规范名。 */
const TOOL_KINDS = ['None', 'Pickaxe', 'Axe', 'Shovel', 'Shears'] as const;

const MAX_NODE_ID = 0xffff;
const MAX_LIGHT_EMISSION = 15;
const MAX_TOOL_TIER = 3;

function fail(message: string): never {
  throw new Error(`BlockRuleTable: ${message}`);
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function readRequired(
  row: Record<string, unknown>,
  key: string,
  where: string,
): unknown {
  if (!Object.prototype.hasOwnProperty.call(row, key)) {
    fail(`${where} 缺少字段 '${key}'`);
  }
  return row[key];
}

function readString(row: Record<string, unknown>, key: string, where: string): string {
  const value = readRequired(row, key, where);
  if (typeof value !== 'string' || value.length === 0) {
    fail(`${where} 字段 '${key}' 必须是非空字符串`);
  }
  return value;
}

function readBoolean(row: Record<string, unknown>, key: string, where: string): boolean {
  const value = readRequired(row, key, where);
  if (typeof value !== 'boolean') {
    fail(`${where} 字段 '${key}' 必须是布尔值`);
  }
  return value;
}

function readInteger(
  row: Record<string, unknown>,
  key: string,
  where: string,
  min: number,
  max: number,
): number {
  const value = readRequired(row, key, where);
  if (typeof value !== 'number' || !Number.isInteger(value)) {
    fail(`${where} 字段 '${key}' 必须是整数`);
  }
  if (value < min || value > max) {
    fail(`${where} 字段 '${key}' 越界（${min}..${max}，实际 ${value}）`);
  }
  return value;
}

function readHardness(row: Record<string, unknown>, where: string): number {
  const value = readRequired(row, 'Hardness', where);
  if (typeof value !== 'number' || !Number.isFinite(value)) {
    fail(`${where} 字段 'Hardness' 必须是有限数`);
  }
  if (value < 0) {
    fail(`${where} 字段 'Hardness' 不能为负（实际 ${value}）`);
  }
  return value;
}

function readTool(row: Record<string, unknown>, where: string): string {
  const raw = readString(row, 'Tool', where);
  const matched = TOOL_KINDS.find((kind) => kind.toLowerCase() === raw.toLowerCase());
  if (matched === undefined) {
    fail(`${where} 字段 'Tool' 取值非法（'${raw}'，允许 ${TOOL_KINDS.join('/')}）`);
  }
  return matched;
}

function readDrops(row: Record<string, unknown>, where: string): Array<{ nodeId: number; count: number }> {
  const value = readRequired(row, 'Drops', where);
  if (!Array.isArray(value)) {
    fail(`${where} 字段 'Drops' 必须是数组`);
  }

  return value.map((item, index) => {
    const dropWhere = `${where}.Drops[${index}]`;
    if (!isRecord(item)) {
      fail(`${dropWhere} 必须是对象`);
    }
    return {
      nodeId: readInteger(item, 'NodeId', dropWhere, 0, MAX_NODE_ID),
      count: readInteger(item, 'Count', dropWhere, 1, Number.MAX_SAFE_INTEGER),
    };
  });
}

function parseRule(value: unknown, index: number): BlockRule {
  const where = `Blocks[${index}]`;
  if (!isRecord(value)) {
    fail(`${where} 必须是对象`);
  }

  return {
    id: readInteger(value, 'Id', where, 0, MAX_NODE_ID),
    name: readString(value, 'Name', where),
    displayName: readString(value, 'DisplayName', where),
    hardness: readHardness(value, where),
    solid: readBoolean(value, 'Solid', where),
    liquid: readBoolean(value, 'Liquid', where),
    replaceable: readBoolean(value, 'Replaceable', where),
    lightEmission: readInteger(value, 'LightEmission', where, 0, MAX_LIGHT_EMISSION),
    tool: readTool(value, where),
    toolTier: readInteger(value, 'ToolTier', where, 0, MAX_TOOL_TIER),
    drops: readDrops(value, where),
  };
}

export class BlockRuleTable {
  private readonly byId: Map<number, BlockRule>;

  private constructor(byId: Map<number, BlockRule>) {
    this.byId = byId;
  }

  /** 从声明 JSON 装配；结构/字段/ID/越界/悬空掉落引用任一非法 ⇒ 抛。 */
  static fromDeclaration(json: unknown): BlockRuleTable {
    if (!isRecord(json)) {
      fail('声明根必须是对象');
    }
    const blocks = readRequired(json, 'Blocks', '声明根');
    if (!Array.isArray(blocks)) {
      fail("声明根字段 'Blocks' 必须是数组");
    }

    const rules = blocks.map((row, index) => parseRule(row, index));

    const byId = new Map<number, BlockRule>();
    for (const rule of rules) {
      if (byId.has(rule.id)) {
        fail(`方块 ID ${rule.id} 重复（'${rule.name}'）`);
      }
      byId.set(rule.id, rule);
    }

    for (const rule of rules) {
      for (const drop of rule.drops) {
        if (!byId.has(drop.nodeId)) {
          fail(`'${rule.name}' 掉落引用未知节点 ${drop.nodeId}`);
        }
      }
    }

    return new BlockRuleTable(byId);
  }

  /** 未知 ID ⇒ 抛（不返回 undefined / 默认方块）。 */
  get(id: number): BlockRule {
    const rule = this.byId.get(id);
    if (rule === undefined) {
      fail(`缺少方块 ID ${id}`);
    }
    return rule;
  }

  has(id: number): boolean {
    return this.byId.has(id);
  }

  get size(): number {
    return this.byId.size;
  }
}
