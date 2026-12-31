/**
 * 表单字段的类型契约与设计期校验。
 * 与后端 FormSchema.Types 一一对应；三处（设计页、字段渲染组件、办理台）都从这里取，避免各写一套。
 */
import { exprValidSyntax } from './exprEval';

/** 字段类型。旧结构没有 type 时按 text；table 是子表（明细行，第 28 轮）。 */
export type FieldType = 'text' | 'textarea' | 'number' | 'amount' | 'date' | 'select' | 'multiSelect' | 'user' | 'department' | 'switch' | 'table';

/** 子表列可用类型：9 类标量字段，不允许嵌套 table。与后端 FormSchema.ColumnTypes 一致。 */
export const TABLE_COLUMN_TYPES: FieldType[] = ['text', 'textarea', 'number', 'amount', 'date', 'select', 'multiSelect', 'user', 'department', 'switch'];

export interface FieldOption {
  label: string;
  value: string;
}

/** 子表的一列定义。与顶层字段同口径，但不支持嵌套子表与计算表达式。 */
export interface FieldColumn {
  key: string;
  label: string;
  type: FieldType;
  required?: boolean;
  placeholder?: string;
  hint?: string;
  maxLength?: number;
  min?: number;
  max?: number;
  options: FieldOption[];
  default?: unknown;
}

/** 渲染所需的最小字段定义。设计态与运行态共用这个形状。 */
export interface DesignField {
  key: string;
  label: string;
  type: FieldType;
  required?: boolean;
  search?: boolean;
  placeholder?: string;
  hint?: string;
  maxLength?: number;
  min?: number;
  max?: number;
  options: FieldOption[];
  /** 计算表达式（第 22 轮）。服务端求值并回填；前端只做预演。 */
  compute?: string;
  /** 计算结果类型。缺省按字段类型。 */
  computeType?: string;
  /** 显隐表达式，false 时隐藏。 */
  visible?: string;
  /** 条件必填表达式，false 时不拦必填。 */
  requiredWhen?: string;
  /** 运行态才有：该字段由服务端计算得出（只读）。 */
  computed?: boolean;
  /** 运行态才有：editable / readonly / hidden。 */
  access?: string;
  /** 运行态才有：设计期定义的默认值。 */
  default?: unknown;
  /** 子表列（仅 type=table 使用）。 */
  columns?: FieldColumn[];
}

/** 类型中文名。设计页下拉和列表都用它，写一处避免重复。 */
export const FIELD_TYPE_OPTIONS: { label: string; value: FieldType }[] = [
  { label: '单行文本', value: 'text' },
  { label: '多行文本', value: 'textarea' },
  { label: '数字', value: 'number' },
  { label: '金额', value: 'amount' },
  { label: '日期', value: 'date' },
  { label: '下拉单选', value: 'select' },
  { label: '下拉多选', value: 'multiSelect' },
  { label: '用户', value: 'user' },
  { label: '部门', value: 'department' },
  { label: '开关', value: 'switch' },
  { label: '子表', value: 'table' },
];

/** 子表列类型下拉：标量 9 类，不含 table。 */
export const TABLE_COLUMN_TYPE_OPTIONS: { label: string; value: FieldType }[] = (() => {
  const all: { label: string; value: FieldType }[] = [
    { label: '单行文本', value: 'text' },
    { label: '多行文本', value: 'textarea' },
    { label: '数字', value: 'number' },
    { label: '金额', value: 'amount' },
    { label: '日期', value: 'date' },
    { label: '下拉单选', value: 'select' },
    { label: '下拉多选', value: 'multiSelect' },
    { label: '用户', value: 'user' },
    { label: '部门', value: 'department' },
    { label: '开关', value: 'switch' },
  ];
  return all;
})();

export function typeLabel(type?: string) {
  return FIELD_TYPE_OPTIONS.find((item) => item.value === type)?.label || type || '单行文本';
}

/** 字段键规则：字母或下划线开头，后接字母数字下划线。与后端表单值 JSON 的键名要求一致。 */
export const FIELD_KEY_PATTERN = /^[A-Za-z_][A-Za-z0-9_]*$/;

/**
 * 设计期校验。返回空串表示没问题。
 * 只挡设计错误（键非法、下拉没选项、选项值重复、区间颠倒），值类型由服务端按定义兜底。
 */
export function fieldError(field: DesignField): string {
  const name = field.label || field.key || '未命名字段';
  if (!field.key?.trim()) return `${name}：字段键不能为空`;
  if (!FIELD_KEY_PATTERN.test(field.key.trim())) return `${name}：字段键只能用字母、数字和下划线，且不能以数字开头`;
  if (field.maxLength != null && field.maxLength < 0) return `${name}：最大长度不能为负数`;
  if ((field.type === 'number' || field.type === 'amount') && field.min != null && field.max != null && field.min > field.max)
    return `${name}：最小值大于最大值`;
  if (field.type === 'select' || field.type === 'multiSelect') {
    const options = field.options || [];
    if (!options.length) return `${name}：下拉字段至少要有一个选项`;
    const values = options.map((option) => (option.value || '').trim()).filter(Boolean);
    if (values.length !== options.length) return `${name}：选项的提交值不能为空`;
    if (new Set(values).size !== values.length) return `${name}：选项的提交值不能重复`;
  }
  if (field.compute?.trim() && !['number', 'amount', 'text', 'textarea', 'date'].includes(field.type || 'text'))
    return `${name}：该类型不支持计算表达式`;
  if (field.type === 'table') {
    const columns = field.columns || [];
    if (!columns.length) return `${name}：子表至少要有一列`;
    const keys = columns.map((column) => (column.key || '').trim());
    if (keys.some((key) => !key)) return `${name}：子表列键不能为空`;
    if (keys.some((key) => !FIELD_KEY_PATTERN.test(key))) return `${name}：子表列键只能用字母、数字和下划线，且不能以数字开头`;
    if (new Set(keys).size !== keys.length) return `${name}：子表列键不能重复`;
    for (const column of columns) {
      if (column.type === 'table') return `${name}：子表列不支持嵌套子表`;
      if ((column.type === 'select' || column.type === 'multiSelect') && !(column.options || []).length)
        return `${name}：子表下拉列「${column.label || column.key}」至少要有一个选项`;
      if ((column.type === 'select' || column.type === 'multiSelect') && (column.options || []).some((option) => !(option.value || '').trim()))
        return `${name}：子表列「${column.label || column.key}」的选项提交值不能为空`;
      if ((column.type === 'select' || column.type === 'multiSelect') && new Set((column.options || []).map((o) => o.value)).size !== (column.options || []).length)
        return `${name}：子表列「${column.label || column.key}」的选项提交值不能重复`;
    }
  }
  for (const [label, expr] of [['计算表达式', field.compute], ['显隐表达式', field.visible], ['必填表达式', field.requiredWhen]] as const) {
    if (expr?.trim() && !exprValidSyntax(expr)) return `${name}：${label}语法有误`;
  }
  return '';
}

/** 某类字段是否支持「默认值」输入。user/department/multiSelect 暂不做默认值。 */
export function supportsDefault(type?: string) {
  return !!type && !['user', 'department', 'multiSelect', 'table'].includes(type);
}
