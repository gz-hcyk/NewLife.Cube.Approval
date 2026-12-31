<template>
  <t-card :title="title || '表单设计'" :bordered="false">
    <p class="hint">字段类型决定运行时控件和校验。不带 type 的旧结构按单行文本处理，历史表单不用改。</p>
    <t-table row-key="id" :data="forms" :columns="columns" :loading="loading" hover>
      <template #op="{ row }">
        <t-link theme="primary" @click="open(row)">设计</t-link>
      </template>
    </t-table>

    <t-drawer v-model:visible="openEditor" :header="`${current?.name || '表单'} · 字段设计`" size="1180px" :close-btn="true">
      <t-alert v-if="errorText" theme="error" class="gap" :close="true" @close="errorText = ''">{{ errorText }}</t-alert>
      <div class="designer">
        <div class="panel">
          <div class="panel-head">
            <span class="panel-title">字段类型</span>
          </div>
          <p class="tip-line">拖拽到画布添加，画布内可拖动排序。</p>
          <ul class="palette">
            <li
              v-for="item in typeOptions"
              :key="item.value"
              class="palette-item"
              :draggable="true"
              :data-drag-kind="'new'"
              :data-drag-type="item.value"
              @dragstart="onPaletteDragStart($event, item.value)"
              @dragend="onDragEnd"
            >
              <span class="palette-label">{{ item.label }}</span>
            </li>
          </ul>
        </div>

        <div class="panel canvas-panel">
          <div class="panel-head">
            <t-tabs v-model="canvasTab" class="canvas-tabs">
              <t-tab-panel value="design" label="设计" />
              <t-tab-panel value="previewPc" label="PC 预览" />
              <t-tab-panel value="previewH5" label="H5 预览" />
            </t-tabs>
          </div>

          <div v-if="canvasTab === 'design'" class="canvas" :data-canvas="true" @dragover="onCanvasDragOver" @drop="onCanvasDrop" @dragleave="onCanvasDragLeave">
            <div
              v-for="(field, index) in fields"
              :key="field.key + '-' + index"
              class="canvas-card"
              :class="{ active: index === activeIndex, error: !!fieldError(field), 'drag-over-before': dropIndex === index, 'drag-over-after': dropIndex === index + 1 }"
              :draggable="true"
              :data-field-key="field.key"
              @click="activeIndex = index"
              @dragstart="onCardDragStart($event, index)"
              @dragend="onDragEnd"
            >
              <div class="field-line">
                <span class="drag-grip" aria-hidden="true">⋮⋮</span>
                <span class="field-label">{{ field.label || field.key || '未命名字段' }}</span>
                <t-tag v-if="field.required" theme="danger" variant="light" size="small">必填</t-tag>
                <t-tag v-if="field.search" theme="warning" variant="light" size="small">可检索</t-tag>
                <t-tag v-if="field.compute?.trim()" theme="primary" variant="light" size="small">计算</t-tag>
                <t-tag v-if="field.visible?.trim()" theme="default" variant="light" size="small">联动</t-tag>
                <span class="field-type">{{ typeLabel(field.type) }}</span>
              </div>
              <div class="field-key">{{ field.key }}</div>
              <div class="field-ops" @click.stop>
                <button type="button" class="text-btn" @click="duplicate(index)">复制</button>
                <button type="button" class="text-btn danger" @click="removeField(index)">移除</button>
              </div>
            </div>
            <p v-if="!fields.length" class="empty">把左侧字段类型拖进来，或点下方按钮添加。</p>
            <div v-if="!fields.length" class="canvas-empty-ops">
              <t-button size="small" theme="primary" variant="outline" @click="addField('text')">添加单行文本</t-button>
            </div>
          </div>

          <template v-else>
            <div class="preview-head">
              <t-radio-group v-model="previewAccess" variant="default-filled" size="small">
                <t-radio-button value="editable">可编辑</t-radio-button>
                <t-radio-button value="readonly">只读</t-radio-button>
                <t-radio-button value="hidden">隐藏</t-radio-button>
              </t-radio-group>
              <span class="tip">预览随属性面板变化即时刷新</span>
            </div>

            <div v-if="canvasTab === 'previewPc'" class="preview-pc">
              <t-form label-width="104px" label-align="right" class="preview">
                <t-form-item v-for="field in previewFields" :key="field.key" :label="field.label">
                  <span v-if="previewAccess === 'readonly'" class="preview-text">{{ previewText(field) }}</span>
                  <form-field-input v-else :field="field" :model-value="previewValues[field.key]" disabled @update:model-value="() => {}" />
                  <div v-if="field.hint" class="tip">{{ field.hint }}</div>
                </t-form-item>
              </t-form>
              <p v-if="!previewFields.length" class="empty">字段全部隐藏或还没有字段。</p>
            </div>

            <div v-else class="preview-h5">
              <div class="phone-shell">
                <div class="phone-bar">
                  <span class="phone-title">{{ current?.name || '表单' }}</span>
                </div>
                <div class="phone-body">
                  <t-form label-width="0" label-align="top" class="preview preview-mobile">
                    <div v-for="field in previewFields" :key="field.key" class="mobile-item">
                      <div class="mobile-label">
                        {{ field.label }}<t-tag v-if="field.required" theme="danger" variant="light" size="small">必填</t-tag>
                      </div>
                      <div class="mobile-control">
                        <span v-if="previewAccess === 'readonly'" class="preview-text">{{ previewText(field) }}</span>
                        <form-field-input v-else :field="field" :model-value="previewValues[field.key]" disabled @update:model-value="() => {}" />
                      </div>
                      <div v-if="field.hint" class="tip mobile-hint">{{ field.hint }}</div>
                    </div>
                  </t-form>
                  <p v-if="!previewFields.length" class="empty">字段全部隐藏或还没有字段。</p>
                </div>
              </div>
            </div>
          </template>

          <t-collapse v-if="schemaJson" class="json-box" :default-expanded="[]">
            <t-collapse-panel header="生成的表单结构" value="json">
              <pre class="json">{{ schemaJson }}</pre>
            </t-collapse-panel>
          </t-collapse>
        </div>

        <div class="panel">
          <div class="panel-head"><span class="panel-title">属性</span></div>
          <template v-if="currentField">
            <t-form label-width="96px" label-align="right">
              <t-form-item label="字段键">
                <t-input v-model="currentField.key" placeholder="表单值里的键名，如 days" />
              </t-form-item>
              <t-form-item label="显示名">
                <t-input v-model="currentField.label" placeholder="如 请假天数" />
              </t-form-item>
              <t-form-item label="类型">
                <t-select v-model="currentField.type" :options="typeOptions" />
              </t-form-item>
              <t-form-item label="必填">
                <t-switch v-model="currentField.required" />
                <span class="tip">只读或隐藏的必填字段不拦提交</span>
              </t-form-item>
              <t-form-item label="可检索">
                <t-switch v-model="currentField.search" />
                <span class="tip">发布会写入字段值索引，办理台可按它检索</span>
              </t-form-item>
              <t-form-item v-if="hasPlaceholder" label="占位提示">
                <t-input v-model="currentField.placeholder" />
              </t-form-item>
              <t-form-item label="字段说明">
                <t-input v-model="currentField.hint" placeholder="显示在控件下方的浅色说明" />
              </t-form-item>
              <t-form-item v-if="isText" label="最大长度">
                <t-input-number v-model="currentField.maxLength" :min="0" :max="2000" theme="normal" placeholder="0 表示不限" />
              </t-form-item>
              <template v-if="isNumber">
                <t-form-item label="最小值">
                  <t-input-number v-model="currentField.min" theme="normal" placeholder="不限" />
                </t-form-item>
                <t-form-item label="最大值">
                  <t-input-number v-model="currentField.max" theme="normal" placeholder="不限" />
                </t-form-item>
              </template>
              <t-form-item v-if="hasOptions" label="选项">
                <div class="options">
                  <div v-for="(option, i) in currentField.options" :key="i" class="option-line">
                    <t-input v-model="option.label" placeholder="显示名" />
                    <t-input v-model="option.value" placeholder="提交值" />
                    <button type="button" class="text-btn danger" @click="currentField.options.splice(i, 1)">移除</button>
                  </div>
                  <t-button size="small" variant="outline" @click="addOption">添加选项</t-button>
                </div>
              </t-form-item>
              <t-form-item v-if="currentField.type === 'table'" label="子表列">
                <div class="columns-editor">
                  <div v-for="(column, ci) in currentField.columns || []" :key="ci" class="column-card">
                    <div class="column-line">
                      <t-input v-model="column.key" placeholder="列键，如 name" style="width: 110px" />
                      <t-input v-model="column.label" placeholder="列名" style="width: 110px" />
                      <t-select v-model="column.type" :options="columnTypeOptions" style="width: 100px" />
                      <t-checkbox v-model="column.required">必填</t-checkbox>
                      <button type="button" class="text-btn danger" @click="removeColumn(ci)">移除</button>
                    </div>
                    <div v-if="column.type === 'select' || column.type === 'multiSelect'" class="column-options">
                      <div v-for="(opt, oi) in column.options" :key="oi" class="option-line">
                        <t-input v-model="opt.label" placeholder="显示名" />
                        <t-input v-model="opt.value" placeholder="提交值" />
                        <button type="button" class="text-btn danger" @click="column.options.splice(oi, 1)">移除</button>
                      </div>
                      <t-button size="small" variant="outline" @click="addColumnOption(column)">添加选项</t-button>
                    </div>
                  </div>
                  <t-button size="small" variant="outline" @click="addColumn">添加列</t-button>
                </div>
              </t-form-item>
              <t-form-item v-if="currentField.type !== 'table'" label="默认值">
                <t-input v-if="isText" v-model="currentField.textDefault" placeholder="留空表示无默认值" />
                <t-input-number v-else-if="isNumber" v-model="currentField.numberDefault" theme="normal" placeholder="留空表示无默认值" />
                <t-date-picker v-else-if="currentField.type === 'date'" v-model="currentField.textDefault" clearable />
                <t-select v-else-if="currentField.type === 'select'" v-model="currentField.textDefault" :options="optionSelect" clearable placeholder="选择默认选项" />
                <t-switch v-else-if="currentField.type === 'switch'" v-model="currentField.boolDefault" />
                <span v-else class="tip">该类型暂不支持默认值</span>
              </t-form-item>
              <t-form-item v-if="computeSupported(currentField)" label="计算表达式">
                <t-textarea v-model="currentField.compute" :autosize="{ minRows: 2, maxRows: 4 }" placeholder="如 days * 2，服务端求值回填；留空表示普通字段" />
              </t-form-item>
              <t-form-item label="显隐表达式">
                <t-textarea v-model="currentField.visible" :autosize="{ minRows: 2, maxRows: 4 }" placeholder="如 days > 7，为 false 时隐藏" />
              </t-form-item>
              <t-form-item label="条件必填">
                <t-textarea v-model="currentField.requiredWhen" :autosize="{ minRows: 2, maxRows: 4 }" placeholder="如 days > 7，为 false 时不拦必填" />
              </t-form-item>
              <div class="expr-help">
                <span class="tip">可用函数：IF/AND/OR/NOT/SUM/MAX/MIN/ROUND/ABS/CEIL/FLOOR/LEN/CONCAT/LEFT/RIGHT/MID/TRIM/UPPER/LOWER/INCLUDES/EMPTY/COALESCE/NUM/STR/NOW/TODAY/DAYS</span>
                <span class="tip">可用对象：applicant.userId / applicant.departmentId / initiator.* / instance.*</span>
                <span class="tip">示例：days * 2、IF(days &gt; 7, '需说明', '')、applicant.departmentId == 2</span>
              </div>
            </t-form>
            <p v-if="fieldError(currentField)" class="field-error">{{ fieldError(currentField) }}</p>
          </template>
          <p v-else class="empty">在画布选择字段后编辑属性。</p>
        </div>
      </div>
      <template #footer>
        <div class="actions">
          <t-button variant="outline" :loading="saving" @click="save">保存草稿</t-button>
          <t-button theme="success" :loading="saving" :disabled="!!firstError" @click="publish">发布</t-button>
          <span v-if="firstError" class="tip danger-text">{{ firstError }}</span>
        </div>
      </template>
    </t-drawer>
  </t-card>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { getApi, postApi, type ApiEnvelope } from '@/api/http';
import FormFieldInput from './FormFieldInput.vue';
import { FIELD_TYPE_OPTIONS, TABLE_COLUMN_TYPE_OPTIONS, fieldError, supportsDefault, type DesignField, type FieldColumn, type FieldType } from './formField';
import { evalExpr, truthy } from './exprEval';

defineProps<{ area?: string; controller?: string; title?: string }>();

interface FormRow {
  id: number;
  code: string;
  name: string;
  publishedVersion?: number;
  categoryName?: string;
}
interface CategoryGroup {
  name: string;
  forms?: { id: number; code: string }[];
}
interface DesignBody {
  id: number;
  name: string;
  schema: string;
  publishedVersion: number;
}
interface RawField {
  key?: string;
  label?: string;
  type?: string;
  required?: boolean;
  search?: boolean;
  placeholder?: string;
  hint?: string;
  maxLength?: number;
  min?: number;
  max?: number;
  default?: unknown;
  compute?: string;
  computeType?: string;
  visible?: string;
  requiredWhen?: string;
  options?: { label?: string; value?: string }[];
  columns?: RawField[];
}

/** 设计态字段：比运行态多存默认值的临时分区（文本/数字/布尔分开绑，避免类型串味）。 */
interface DraftField extends DesignField {
  textDefault: string;
  numberDefault?: number;
  boolDefault: boolean;
  compute?: string;
  visible?: string;
  requiredWhen?: string;
}

/** 画布 Tab：设计 / PC 预览 / H5 预览。 */
type CanvasTab = 'design' | 'previewPc' | 'previewH5';

const forms = ref<FormRow[]>([]);
const fields = ref<DraftField[]>([]);
const current = ref<DesignBody | null>(null);
const loading = ref(false);
const saving = ref(false);
const openEditor = ref(false);
const errorText = ref('');
const activeIndex = ref(0);
const canvasTab = ref<CanvasTab>('design');
const previewAccess = ref<'editable' | 'readonly' | 'hidden'>('editable');

/** 拖拽状态。kind=new 表示从左侧磁贴拖入新字段；kind=move 表示画布内卡片换位。 */
const drag = ref<{ kind: 'new' | 'move'; type?: FieldType; index?: number } | null>(null);
/** 插入指示线的落点：插入到该下标之前。 */
const dropIndex = ref(-1);

const columns = [
  { colKey: 'categoryName', title: '分类' },
  { colKey: 'name', title: '名称' },
  { colKey: 'code', title: '编码' },
  { colKey: 'publishedVersion', title: '已发布版本' },
  { colKey: 'op', title: '操作', cell: 'op' },
];

const typeOptions = FIELD_TYPE_OPTIONS;

const currentField = computed<DraftField | undefined>(() => fields.value[activeIndex.value]);
const isText = computed(() => currentField.value?.type === 'text' || currentField.value?.type === 'textarea');
const isNumber = computed(() => currentField.value?.type === 'number' || currentField.value?.type === 'amount');
const hasOptions = computed(() => currentField.value?.type === 'select' || currentField.value?.type === 'multiSelect');
const hasPlaceholder = computed(() => !['switch', 'user', 'department'].includes(currentField.value?.type || ''));
const optionSelect = computed(() => (currentField.value?.options || []).map((option) => ({ label: option.label || option.value, value: option.value })));
const previewPerson = { userId: 1, departmentId: 1 };
const previewInstance = { id: 0, no: '', status: 0, round: 1, userId: 1, subjectUserId: 0 };
const previewFields = computed(() => {
  if (previewAccess.value === 'hidden') return [];
  const hidden = previewHidden.value;
  return fields.value.filter((field) => !hidden.has(field.key)).map((field) => ({ ...field }));
});
/** 预览用的值来自设计期的默认值，随属性面板变化即时刷新；计算字段按表达式预演。 */
const previewValues = computed<Record<string, unknown>>(() => {
  const map: Record<string, unknown> = {};
  fields.value.forEach((field) => {
    if (field.type === 'table') map[field.key] = [];
    else if (field.type === 'switch') map[field.key] = field.boolDefault;
    else if (field.type === 'number' || field.type === 'amount') map[field.key] = field.numberDefault;
    else map[field.key] = field.textDefault;
  });
  const scope: Record<string, unknown> = {
    ...map,
    applicant: previewPerson,
    initiator: previewPerson,
    instance: previewInstance,
  };
  fields.value.forEach((field) => {
    if (!field.compute?.trim() || !field.key.trim()) return;
    const value = evalExpr(field.compute, scope);
    if (value !== undefined) {
      map[field.key] = value;
      scope[field.key] = value;
    }
  });
  return map;
});
/** 设计期预览的显隐判定：与后端同口径，表达式求值为 false 时隐藏。 */
const previewHidden = computed(() => {
  const hidden = new Set<string>();
  const scope = {
    ...previewValues.value,
    applicant: previewPerson,
    initiator: previewPerson,
    instance: previewInstance,
  };
  fields.value.forEach((field) => {
    if (!field.visible?.trim() || !field.key.trim()) return;
    const value = evalExpr(field.visible, scope);
    if (value !== undefined && !truthy(value)) hidden.add(field.key);
  });
  return hidden;
});
const firstError = computed(() => {
  for (const field of fields.value) {
    const message = fieldError(field);
    if (message) return message;
  }
  if (!fields.value.length) return '至少要有一个字段';
  return '';
});
const schemaJson = computed(() => (fields.value.length ? schemaText(true) : ''));

function typeLabel(type: string) {
  return typeOptions.find((item) => item.value === type)?.label || type || '单行文本';
}

async function unwrap<T>(pending: Promise<ApiEnvelope<T>>) {
  const body = await pending;
  if (body.code !== 0) throw new Error(body.message || '请求失败');
  return body.data;
}
function tell(error: unknown) {
  const message = error instanceof Error ? error.message : '请求失败';
  errorText.value = message;
  MessagePlugin.error(message);
}

/** 把 schema 里的 default 拆回设计态的三种输入框。 */
function defaultOf(raw: RawField, type: string): Pick<DraftField, 'textDefault' | 'numberDefault' | 'boolDefault'> {
  const value = raw.default;
  if (type === 'switch') return { textDefault: '', numberDefault: undefined, boolDefault: value === true };
  if (type === 'number' || type === 'amount')
    return { textDefault: '', numberDefault: typeof value === 'number' ? value : value == null || value === '' ? undefined : Number(value), boolDefault: false };
  return { textDefault: value == null ? '' : String(value), numberDefault: undefined, boolDefault: false };
}

function readFields(schema: string): DraftField[] {
  try {
    const parsed = JSON.parse(schema) as { fields?: RawField[] };
    return (parsed.fields || []).map((raw) => {
      const type = (raw.type || 'text') as FieldType;
      return {
        key: raw.key || '',
        label: raw.label || raw.key || '',
        type,
        required: !!raw.required,
        search: !!raw.search,
        placeholder: raw.placeholder || '',
        hint: raw.hint || '',
        maxLength: raw.maxLength || 0,
        min: raw.min,
        max: raw.max,
        compute: raw.compute || '',
        visible: raw.visible || '',
        requiredWhen: raw.requiredWhen || '',
        options: (raw.options || []).map((option) => ({ label: option.label || option.value || '', value: option.value || '' })),
        columns: (raw.columns || []).map((column) => ({
          key: column.key || '',
          label: column.label || column.key || '',
          type: (column.type || 'text') as FieldType,
          required: !!column.required,
          placeholder: column.placeholder || '',
          hint: column.hint || '',
          maxLength: column.maxLength || 0,
          min: column.min,
          max: column.max,
          options: (column.options || []).map((option) => ({ label: option.label || option.value || '', value: option.value || '' })),
          default: column.default,
        })),
        ...defaultOf(raw, type),
      } as DraftField;
    });
  } catch {
    return [];
  }
}

/** 子表列转 schema：只写有意义的键，与顶层字段同口径（不含 compute/visible/requiredWhen）。 */
function columnsJson(columns: FieldColumn[]) {
  return columns
    .filter((column) => column.key.trim())
    .map((column) => {
      const item: Record<string, unknown> = { key: column.key.trim(), label: (column.label || column.key).trim(), type: column.type || 'text' };
      if (column.required) item.required = true;
      if (column.placeholder?.trim()) item.placeholder = column.placeholder.trim();
      if (column.hint?.trim()) item.hint = column.hint.trim();
      if ((column.type === 'text' || column.type === 'textarea') && (column.maxLength ?? 0) > 0) item.maxLength = column.maxLength;
      if (column.type === 'number' || column.type === 'amount') {
        if (column.min != null) item.min = column.min;
        if (column.max != null) item.max = column.max;
      }
      if ((column.type === 'select' || column.type === 'multiSelect') && column.options.length) {
        item.options = column.options.filter((option) => option.value.trim()).map((option) => ({ label: (option.label || option.value).trim(), value: option.value.trim() }));
      }
      if (column.default !== undefined && column.default !== null && column.default !== '') item.default = column.default;
      return item;
    });
}

/** 设计态转 schema。只写有意义的键，保持结构紧凑、diff 可读。 */
function schemaText(pretty = false) {
  const list = fields.value
    .filter((field) => field.key.trim())
    .map((field) => {
      const item: Record<string, unknown> = { key: field.key.trim(), label: (field.label || field.key).trim(), type: field.type || 'text' };
      if (field.required) item.required = true;
      if (field.search) item.search = true;
      if (field.placeholder?.trim()) item.placeholder = field.placeholder.trim();
      if (field.hint?.trim()) item.hint = field.hint.trim();
      if (isTextField(field) && (field.maxLength ?? 0) > 0) item.maxLength = field.maxLength;
      if (isNumberField(field)) {
        if (field.min != null) item.min = field.min;
        if (field.max != null) item.max = field.max;
      }
      if (hasOptionField(field) && field.options.length) {
        item.options = field.options.filter((option) => option.value.trim()).map((option) => ({ label: (option.label || option.value).trim(), value: option.value.trim() }));
      }
      if (field.type === 'table') item.columns = columnsJson(field.columns || []);
      const fallback = defaultJson(field);
      if (fallback !== undefined) item.default = fallback;
      if (field.compute?.trim() && computeSupported(field)) item.compute = field.compute.trim();
      if (field.visible?.trim()) item.visible = field.visible.trim();
      if (field.requiredWhen?.trim()) item.requiredWhen = field.requiredWhen.trim();
      return item;
    });
  return JSON.stringify({ fields: list }, null, pretty ? 2 : 0);
}

function isTextField(field: DraftField) {
  return field.type === 'text' || field.type === 'textarea';
}
/** 该字段是否写默认值。与后端 support 范围保持一致，避免存了不认的键。 */
function defaultSupported(field: DraftField) {
  return supportsDefault(field.type);
}
function isNumberField(field: DraftField) {
  return field.type === 'number' || field.type === 'amount';
}
function hasOptionField(field: DraftField) {
  return field.type === 'select' || field.type === 'multiSelect';
}
function computeSupported(field: DraftField) {
  return ['number', 'amount', 'text', 'textarea', 'date'].includes(field.type);
}
function defaultJson(field: DraftField) {
  if (!defaultSupported(field)) return undefined;
  if (field.type === 'switch') return field.boolDefault;
  if (isNumberField(field)) return field.numberDefault == null ? undefined : field.numberDefault;
  return field.textDefault?.trim() ? field.textDefault.trim() : undefined;
}

function previewText(field: DesignField) {
  if (field.type === 'table') return `子表（${field.columns?.length || 0} 列）`;
  const value = previewValues.value[field.key];
  if (field.type === 'switch') return value === true ? '是' : '否';
  if (field.type === 'select') return field.options.find((option) => option.value === value)?.label || '—';
  if (value == null || value === '') return '—';
  return String(value);
}

async function load() {
  loading.value = true;
  try {
    const data = await unwrap(getApi<FormRow[]>('/ApprovalAdmin/FormDefinition', { pageIndex: 1, pageSize: 50 }));
    const grouped = (await unwrap(getApi<CategoryGroup[]>('/ApprovalAdmin/FormDefinition/ByCategory'))) || [];
    const names = new Map<string, string>();
    grouped.forEach((group) => (group.forms || []).forEach((form) => names.set(form.code, group.name)));
    forms.value = (data || []).map((form) => ({ ...form, categoryName: names.get(form.code) || '' }));
  } catch (error) {
    tell(error);
  } finally {
    loading.value = false;
  }
}

async function open(row: FormRow) {
  errorText.value = '';
  try {
    current.value = await unwrap(getApi<DesignBody>('/ApprovalAdmin/FormDefinition/Design', { id: row.id }));
    fields.value = readFields(current.value.schema || '{"fields":[]}');
    activeIndex.value = 0;
    canvasTab.value = 'design';
    openEditor.value = true;
  } catch (error) {
    tell(error);
  }
}

/** 生成不重复的字段键：以现有键集合为界递增后缀。 */
function nextKey(type: FieldType) {
  const used = new Set(fields.value.map((field) => field.key));
  const prefix = 'field';
  let index = fields.value.length + 1;
  let key = `${prefix}${index}`;
  while (used.has(key)) key = `${prefix}${++index}`;
  void type;
  return key;
}

function newField(type: FieldType): DraftField {
  return {
    key: nextKey(type),
    label: '新字段',
    type,
    required: false,
    search: false,
    placeholder: '',
    hint: '',
    maxLength: 0,
    options: [],
    textDefault: '',
    numberDefault: undefined,
    boolDefault: false,
    compute: '',
    visible: '',
    requiredWhen: '',
    columns: [],
  };
}

function addField(type: FieldType = 'text', index?: number) {
  const field = newField(type);
  if (index == null || index < 0 || index > fields.value.length) {
    fields.value.push(field);
    activeIndex.value = fields.value.length - 1;
  } else {
    fields.value.splice(index, 0, field);
    activeIndex.value = index;
  }
}
function removeField(index: number) {
  fields.value.splice(index, 1);
  if (activeIndex.value >= fields.value.length) activeIndex.value = Math.max(0, fields.value.length - 1);
}
function duplicate(index: number) {
  const source = fields.value[index];
  let suffix = 2;
  let key = source.key + suffix;
  const used = new Set(fields.value.map((field) => field.key));
  while (used.has(key)) key = source.key + ++suffix;
  fields.value.splice(index + 1, 0, { ...source, key, label: source.label + ' 副本', options: source.options.map((option) => ({ ...option })) });
  activeIndex.value = index + 1;
}
function addOption() {
  if (!currentField.value) return;
  currentField.value.options.push({ label: '选项' + (currentField.value.options.length + 1), value: 'opt' + (currentField.value.options.length + 1) });
}

/** 子表列类型下拉（标量 9 类，不含 table）。 */
const columnTypeOptions = TABLE_COLUMN_TYPE_OPTIONS;
function addColumn() {
  const field = currentField.value;
  if (!field) return;
  if (!field.columns) field.columns = [];
  const used = new Set(field.columns.map((column) => column.key));
  let n = field.columns.length + 1;
  let key = `col${n}`;
  while (used.has(key)) key = `col${++n}`;
  field.columns.push({ key, label: '列' + field.columns.length, type: 'text', required: false, options: [] });
}
function removeColumn(index: number) {
  currentField.value?.columns?.splice(index, 1);
}
function addColumnOption(column: FieldColumn) {
  if (!column.options) column.options = [];
  column.options.push({ label: '选项' + (column.options.length + 1), value: 'opt' + (column.options.length + 1) });
}

// ---------- 拖拽（原生 HTML5 DnD，仅设计画布使用） ----------

function onPaletteDragStart(event: DragEvent, type: FieldType) {
  drag.value = { kind: 'new', type };
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'copy';
    event.dataTransfer.setData('text/plain', `new:${type}`);
  }
}

function onCardDragStart(event: DragEvent, index: number) {
  drag.value = { kind: 'move', index };
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'move';
    event.dataTransfer.setData('text/plain', `move:${index}`);
  }
}

function onDragEnd() {
  drag.value = null;
  dropIndex.value = -1;
}

function onCanvasDragLeave() {
  dropIndex.value = -1;
}

/** 根据鼠标相对各卡片中线的位置计算插入下标。 */
function onCanvasDragOver(event: DragEvent) {
  if (!drag.value) return;
  event.preventDefault();
  if (event.dataTransfer) event.dataTransfer.dropEffect = drag.value.kind === 'new' ? 'copy' : 'move';
  const cards = Array.from((event.currentTarget as HTMLElement).querySelectorAll<HTMLElement>('.canvas-card'));
  let index = cards.length;
  for (let i = 0; i < cards.length; i++) {
    const rect = cards[i].getBoundingClientRect();
    if (event.clientY < rect.top + rect.height / 2) {
      index = i;
      break;
    }
  }
  // move 时落点等于自身或自身+1 视为原地，不显示指示线
  if (drag.value.kind === 'move' && (index === drag.value.index || index === (drag.value.index ?? -1) + 1)) {
    dropIndex.value = -1;
    return;
  }
  dropIndex.value = index;
}

function onCanvasDrop(event: DragEvent) {
  if (!drag.value) return;
  event.preventDefault();
  const kind = drag.value.kind;
  const targetIndex = dropIndex.value >= 0 ? dropIndex.value : fields.value.length;
  onDragEnd();
  if (kind === 'new') {
    const type = (drag.value as { kind: 'new'; type?: FieldType }).type;
    if (!type) return;
    addField(type, targetIndex);
    MessagePlugin.success({ content: '已添加字段', duration: 1200 });
    return;
  }
  const sourceIndex = (drag.value as { kind: 'move'; index?: number }).index;
  if (sourceIndex == null || sourceIndex < 0 || sourceIndex >= fields.value.length) return;
  // drop 前指示线已在 dragover 中排除了原地重排，这里再做一次防御
  if (targetIndex === sourceIndex || targetIndex === sourceIndex + 1) return;
  const copy = fields.value.slice();
  const [item] = copy.splice(sourceIndex, 1);
  copy.splice(targetIndex > sourceIndex ? targetIndex - 1 : targetIndex, 0, item);
  fields.value = copy;
  activeIndex.value = targetIndex > sourceIndex ? targetIndex - 1 : targetIndex;
}

async function save() {
  if (!current.value) return;
  if (firstError.value) {
    errorText.value = firstError.value;
    MessagePlugin.warning(firstError.value);
    return;
  }
  saving.value = true;
  errorText.value = '';
  try {
    await unwrap(postApi('/ApprovalAdmin/FormDefinition/SaveDesign', { id: current.value.id, content: schemaText() }));
    MessagePlugin.success('草稿已保存');
    await load();
  } catch (error) {
    tell(error);
  } finally {
    saving.value = false;
  }
}

async function publish() {
  if (!current.value) return;
  if (firstError.value) {
    errorText.value = firstError.value;
    MessagePlugin.warning(firstError.value);
    return;
  }
  saving.value = true;
  errorText.value = '';
  try {
    await unwrap(postApi('/ApprovalAdmin/FormDefinition/SaveDesign', { id: current.value.id, content: schemaText() }));
    await unwrap(postApi('/ApprovalAdmin/FormDefinition/Publish', { id: current.value.id }));
    MessagePlugin.success('已发布');
    openEditor.value = false;
    await load();
  } catch (error) {
    tell(error);
  } finally {
    saving.value = false;
  }
}

onMounted(load);
</script>

<style scoped>
.hint { margin: 0 0 12px; color: var(--td-text-color-secondary); }
.designer { display: grid; grid-template-columns: 180px minmax(0, 1fr) 320px; gap: 16px; align-items: start; }
.panel { border: 1px solid var(--td-component-border); border-radius: 6px; padding: 12px; min-width: 0; }
.panel-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-bottom: 10px; }
.panel-title { font-weight: 600; }
.tip-line { margin: 0 0 8px; color: var(--td-text-color-placeholder); font-size: 12px; }

.palette { list-style: none; margin: 0; padding: 0; display: flex; flex-wrap: wrap; gap: 6px; }
.palette-item {
  width: 100%;
  padding: 6px 8px;
  border: 1px dashed var(--td-component-border);
  border-radius: 4px;
  cursor: grab;
  user-select: none;
  font-size: 13px;
  text-align: center;
  transition: border-color 0.15s, background 0.15s;
}
.palette-item:hover { border-color: var(--td-brand-color); background: var(--td-brand-color-light); }
.palette-item:active { cursor: grabbing; }
.palette-label { color: var(--td-text-color-primary); }

.canvas-tabs { flex: 1; }
.canvas { position: relative; min-height: 320px; padding: 4px; }
.canvas-card {
  position: relative;
  padding: 8px;
  border: 1px solid var(--td-component-border);
  border-radius: 4px;
  cursor: grab;
  margin: 4px 0;
  background: var(--td-bg-color-container);
  transition: border-color 0.1s;
}
.canvas-card:hover { border-color: var(--td-brand-color); }
.canvas-card:active { cursor: grabbing; }
.canvas-card.active { border-color: var(--td-brand-color); background: var(--td-brand-color-light); }
.canvas-card.error .field-key { color: var(--td-error-color); }
.canvas-card.drag-over-before { box-shadow: 0 -2px 0 0 var(--td-brand-color); }
.canvas-card.drag-over-after { box-shadow: 0 2px 0 0 var(--td-brand-color); }
.drag-grip { color: var(--td-text-color-placeholder); cursor: grab; letter-spacing: -1px; margin-right: 2px; }
.field-line { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.field-label { font-weight: 600; font-size: 13px; }
.field-type { margin-left: auto; color: var(--td-text-color-secondary); font-size: 12px; }
.field-key { color: var(--td-text-color-secondary); font-size: 12px; margin-top: 2px; }
.field-ops { display: flex; gap: 6px; margin-top: 6px; }
.canvas-empty-ops { margin-top: 8px; }

.options { display: flex; flex-direction: column; gap: 6px; width: 100%; }
.columns-editor { display: flex; flex-direction: column; gap: 6px; width: 100%; }
.column-card { border: 1px solid var(--td-component-border); border-radius: 4px; padding: 6px; display: flex; flex-direction: column; gap: 6px; }
.column-line { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; }
.column-options { display: flex; flex-direction: column; gap: 4px; padding-left: 8px; }
.option-line { display: grid; grid-template-columns: 1fr 1fr auto; gap: 6px; align-items: center; }
.preview { pointer-events: none; }
.preview-text { color: var(--td-text-color-primary); }
.tip { color: var(--td-text-color-placeholder); font-size: 12px; margin-left: 8px; }
.danger-text { color: var(--td-error-color); margin-left: 0; }
.empty { color: var(--td-text-color-secondary); font-size: 13px; margin: 8px 0; }
.field-error { color: var(--td-error-color); font-size: 12px; margin: 8px 0 0; }
.actions { display: flex; align-items: center; gap: 8px; }
.gap { margin-bottom: 12px; }
.text-btn { border: 0; background: transparent; color: var(--td-brand-color); cursor: pointer; padding: 0 2px; font-size: 12px; }
.text-btn:disabled { color: var(--td-text-color-disabled); cursor: not-allowed; }
.text-btn.danger { color: var(--td-error-color); }
.json-box { margin-top: 12px; }
.json { margin: 0; font-size: 12px; max-height: 240px; overflow: auto; white-space: pre-wrap; word-break: break-all; }

.preview-head { display: flex; align-items: center; gap: 12px; margin-bottom: 10px; }
.expr-help { display: flex; flex-direction: column; gap: 4px; padding-left: 96px; }
.expr-help .tip { margin-left: 0; line-height: 1.5; }
.preview-pc { border: 1px dashed var(--td-component-border); border-radius: 6px; padding: 12px; }

.preview-h5 { display: flex; justify-content: center; padding: 8px 0; }
.phone-shell {
  width: 390px;
  max-width: 100%;
  border: 8px solid var(--td-gray-color-10, #d4d4d4);
  border-radius: 24px;
  overflow: hidden;
  background: var(--td-bg-color-container);
  box-shadow: 0 4px 16px rgba(0, 0, 0, 0.08);
}
.phone-bar {
  padding: 8px 12px;
  background: var(--td-brand-color-light);
  border-bottom: 1px solid var(--td-component-border);
  display: flex;
  justify-content: center;
}
.phone-title { font-weight: 600; font-size: 14px; color: var(--td-text-color-primary); }
.phone-body { padding: 12px; max-height: 480px; overflow: auto; }
.preview-mobile { display: block; }
.mobile-item { margin-bottom: 14px; }
.mobile-label { font-size: 13px; color: var(--td-text-color-primary); margin-bottom: 4px; display: flex; align-items: center; gap: 4px; }
.mobile-control { width: 100%; }
.mobile-hint { margin-left: 0; margin-top: 2px; }

@media (max-width: 1200px) {
  .designer { grid-template-columns: 1fr; }
}
</style>
