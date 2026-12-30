/**
 * 表单表达式前端预演求值器。
 * 与服务端 FormExpression 使用同一套语法与函数名（IF/ROUND/LEN...），但只在浏览器里做即时预览：
 * 提交前后的最终校验一律由服务端为准。不支持任意语句，只求值单个表达式。
 */

type Scope = Record<string, unknown>;

const FUNC_NAMES = [
  'IF', 'AND', 'OR', 'NOT', 'SUM', 'MAX', 'MIN', 'ROUND', 'ABS', 'CEIL', 'FLOOR',
  'LEN', 'CONCAT', 'LEFT', 'RIGHT', 'MID', 'TRIM', 'UPPER', 'LOWER', 'INCLUDES',
  'EMPTY', 'COALESCE', 'NUM', 'STR', 'NOW', 'TODAY', 'DAYS',
];

function num(value: unknown): number {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : 0;
}

function pad(value: number) {
  return value < 10 ? `0${value}` : String(value);
}

function fmt(date: Date) {
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
}

/** 运行时函数表，名称与后端 FormExpression.Functions 一致。 */
const FUNCS: Record<string, (...args: any[]) => unknown> = {
  IF: (condition, whenTrue, whenFalse) => (condition ? whenTrue : whenFalse),
  AND: (...args) => args.every(Boolean),
  OR: (...args) => args.some(Boolean),
  NOT: (value) => !value,
  SUM: (...args) => args.reduce((total, item) => total + num(item), 0),
  MAX: (...args) => (args.length ? Math.max(...args.map(num)) : 0),
  MIN: (...args) => (args.length ? Math.min(...args.map(num)) : 0),
  ROUND: (value, digits) => {
    const scale = 10 ** num(digits ?? 0);
    return Math.round(num(value) * scale) / scale;
  },
  ABS: (value) => Math.abs(num(value)),
  CEIL: (value) => Math.ceil(num(value)),
  FLOOR: (value) => Math.floor(num(value)),
  LEN: (value) => (value == null ? 0 : typeof value === 'string' || Array.isArray(value) ? value.length : String(value).length),
  CONCAT: (...args) => args.filter((item) => item != null).map((item) => String(item)).join(''),
  LEFT: (value, length) => String(value ?? '').slice(0, num(length)),
  RIGHT: (value, length) => {
    const text = String(value ?? '');
    return text.slice(Math.max(0, text.length - num(length)));
  },
  MID: (value, start, length) => String(value ?? '').substr(num(start), num(length)),
  TRIM: (value) => String(value ?? '').trim(),
  UPPER: (value) => String(value ?? '').toUpperCase(),
  LOWER: (value) => String(value ?? '').toLowerCase(),
  INCLUDES: (value, part) => String(value ?? '').indexOf(String(part ?? '')) >= 0,
  EMPTY: (value) => value == null || value === '' || (Array.isArray(value) && value.length === 0),
  COALESCE: (...args) => args.find((item) => item != null && item !== '') ?? '',
  NUM: (value) => num(value),
  STR: (value) => (value == null ? '' : String(value)),
  NOW: () => fmt(new Date()),
  TODAY: () => fmt(new Date()).slice(0, 10),
  DAYS: (left, right) => {
    const a = Date.parse(String(left));
    const b = Date.parse(String(right));
    if (Number.isNaN(a) || Number.isNaN(b)) return 0;
    return Math.floor((b - a) / 86400000);
  },
};

/** 表达式里可用的全局名（字段键之外）。 */
const GLOBALS = new Set([
  ...FUNC_NAMES, 'applicant', 'initiator', 'instance',
  'Math', 'Number', 'String', 'Boolean', 'Array', 'JSON',
  'parseInt', 'parseFloat', 'isNaN', 'isFinite',
  'true', 'false', 'null', 'undefined', 'NaN', 'Infinity',
]);

/** 引用了哪些表单字段（用于静态校验/依赖提示）。与后端 References 口径一致。 */
export function exprReferences(expr: string, keys: Iterable<string>): string[] {
  const known = new Set(keys);
  const done = new Set<string>();
  const text = (expr || '').trim();
  if (!text) return [];
  // 粗粒度提取标识符：去掉字符串与成员访问后的名字
  const cleaned = text.replace(/'[^']*'|"[^"]*"/g, ' ');
  for (const match of cleaned.matchAll(/[A-Za-z_$][\w$]*/g)) {
    const name = match[0];
    const before = cleaned.slice(0, match.index).trimEnd();
    if (before.endsWith('.')) continue; // 属性访问
    if (GLOBALS.has(name)) continue;
    if (known.has(name)) done.add(name);
  }
  return [...done];
}

/** 只做语法是否明显的兜底判断：交给 Function 构造一次即可发现大多数语法错误。 */
export function exprValidSyntax(expr: string): boolean {
  const text = (expr || '').trim();
  if (!text) return true;
  try {
    // 仅编译不执行，避免副作用；沙箱限制由后端承担
    // eslint-disable-next-line no-new-func
    new Function('scope', `with (scope) { return (${text}); }`);
    return true;
  } catch {
    return false;
  }
}

/**
 * 求值单个表达式。失败返回 undefined，由调用方决定忽略还是提示。
 * scope 里已经塞好字段值与 applicant/initiator/instance。
 */
export function evalExpr(expr: string, scope: Scope): unknown {
  const text = (expr || '').trim();
  if (!text) return undefined;
  try {
    const names = Object.keys(FUNCS);
    const values = names.map((name) => FUNCS[name]);
    // eslint-disable-next-line no-new-func
    const fn = new Function(...names, 'scope', `with (scope) { return (${text}); }`);
    const result = fn(...values, scope);
    return result === undefined || result === null || (typeof result === 'number' && !Number.isFinite(result)) ? undefined : result;
  } catch {
    return undefined;
  }
}

/** 真值判定，与后端 FormRuntime.Truthy 一致。 */
export function truthy(value: unknown): boolean {
  if (value == null) return false;
  if (typeof value === 'boolean') return value;
  if (typeof value === 'string') return value.length > 0;
  if (typeof value === 'number') return value !== 0;
  return true;
}

/** 表达式求值上下文，与后端 FormContext 对齐。 */
export interface FormRuleContext {
  userId?: number;
  departmentId?: number;
  subjectUserId?: number;
  instanceId?: number;
  instanceNo?: string;
  instanceStatus?: number;
  round?: number;
}

export interface FieldRuleLike {
  key: string;
  label?: string;
  type?: string;
  required?: boolean;
  compute?: string;
  visible?: string;
  requiredWhen?: string;
  computed?: boolean;
  access?: string;
}

export interface FormRuleResult {
  /** 含计算字段回填后的值。 */
  values: Scope;
  /** 被显隐表达式判为隐藏的字段键。 */
  hidden: Set<string>;
  /** 仍需要填写（必填且未被条件必填释放）的字段键。 */
  required: Set<string>;
  /** 计算字段键。 */
  computed: Set<string>;
}

/**
 * 前端本地预演表单规则：回填计算字段、判定显隐与条件必填。
 * 与后端 FormRuntime.Apply 同口径；最终仍以服务端校验为准。
 */
export function evaluateForm(fields: FieldRuleLike[], base: Record<string, unknown>, context: FormRuleContext = {}): FormRuleResult {
  const values: Scope = { ...base };
  const person = { userId: context.userId ?? 0, departmentId: context.departmentId ?? 0 };
  const scope: Scope = {
    ...values,
    applicant: person,
    initiator: person,
    instance: {
      id: context.instanceId ?? 0,
      no: context.instanceNo ?? '',
      status: context.instanceStatus ?? 0,
      round: context.round ?? 0,
      userId: person.userId,
      subjectUserId: context.subjectUserId ?? 0,
    },
  };

  const computedFields = fields.filter((field) => field.compute?.trim() && field.key?.trim());
  const computed = new Set(computedFields.map((field) => field.key));
  const pending = [...computedFields];
  let guard = 0;
  while (pending.length && guard++ <= computedFields.length) {
    let progressed = false;
    for (const field of [...pending]) {
      const refs = exprReferences(field.compute || '', computed);
      if (refs.some((key) => pending.some((other) => other.key === key && other !== field))) continue;
      const result = evalExpr(field.compute || '', scope);
      if (result !== undefined) {
        values[field.key] = result;
        scope[field.key] = result;
      }
      pending.splice(pending.indexOf(field), 1);
      progressed = true;
    }
    if (!progressed) break;
  }

  const hidden = new Set<string>();
  const required = new Set<string>();
  for (const field of fields) {
    if (field.visible?.trim()) {
      const result = evalExpr(field.visible, scope);
      if (result !== undefined && !truthy(result)) hidden.add(field.key);
    }
    if (!field.required) continue;
    if (field.access === 'hidden' || field.access === 'readonly' || hidden.has(field.key)) continue;
    if (field.requiredWhen?.trim()) {
      const result = evalExpr(field.requiredWhen, scope);
      if (result !== undefined && !truthy(result)) continue;
    }
    required.add(field.key);
  }

  return { values, hidden, required, computed };
}
