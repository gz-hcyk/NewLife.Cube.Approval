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
            <span class="panel-title">字段（{{ fields.length }}）</span>
            <t-button size="small" theme="primary" variant="outline" @click="addField">添加字段</t-button>
          </div>
          <ul class="field-list" data-field-list>
            <li
              v-for="(field, index) in fields"
              :key="field.key + '-' + index"
              class="field-item"
              :class="{ active: index === activeIndex, error: !!fieldError(field) }"
              :data-field-key="field.key"
              @click="activeIndex = index"
            >
              <div class="field-line">
                <span class="field-label">{{ field.label || field.key || '未命名字段' }}</span>
                <t-tag v-if="field.required" theme="danger" variant="light" size="small">必填</t-tag>
                <t-tag v-if="field.search" theme="warning" variant="light" size="small">可检索</t-tag>
                <span class="field-type">{{ typeLabel(field.type) }}</span>
              </div>
              <div class="field-key">{{ field.key }}</div>
              <div class="field-ops" @click.stop>
                <button type="button" class="text-btn" :disabled="index === 0" @click="move(index, -1)">上移</button>
                <button type="button" class="text-btn" :disabled="index === fields.length - 1" @click="move(index, 1)">下移</button>
                <button type="button" class="text-btn" @click="duplicate(index)">复制</button>
                <button type="button" class="text-btn danger" @click="removeField(index)">移除</button>
              </div>
            </li>
          </ul>
          <p v-if="!fields.length" class="empty">还没有字段。点「添加字段」开始。</p>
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
              <t-form-item label="默认值">
                <t-input v-if="isText" v-model="currentField.textDefault" placeholder="留空表示无默认值" />
                <t-input-number v-else-if="isNumber" v-model="currentField.numberDefault" theme="normal" placeholder="留空表示无默认值" />
                <t-date-picker v-else-if="currentField.type === 'date'" v-model="currentField.textDefault" clearable />
                <t-select v-else-if="currentField.type === 'select'" v-model="currentField.textDefault" :options="optionSelect" clearable placeholder="选择默认选项" />
                <t-switch v-else-if="currentField.type === 'switch'" v-model="currentField.boolDefault" />
                <span v-else class="tip">该类型暂不支持默认值</span>
              </t-form-item>
            </t-form>
            <p v-if="fieldError(currentField)" class="field-error">{{ fieldError(currentField) }}</p>
          </template>
          <p v-else class="empty">在左侧选择字段后编辑属性。</p>
        </div>

        <div class="panel">
          <div class="panel-head">
            <span class="panel-title">预览</span>
            <t-radio-group v-model="previewAccess" variant="default-filled" size="small">
              <t-radio-button value="editable">可编辑</t-radio-button>
              <t-radio-button value="readonly">只读</t-radio-button>
              <t-radio-button value="hidden">隐藏</t-radio-button>
            </t-radio-group>
          </div>
          <t-form label-width="104px" label-align="right" class="preview">
            <t-form-item v-for="field in previewFields" :key="field.key" :label="field.label">
              <span v-if="previewAccess === 'readonly'" class="preview-text">{{ previewText(field) }}</span>
              <form-field-input v-else :field="field" :model-value="previewValues[field.key]" disabled @update:model-value="() => {}" />
              <div v-if="field.hint" class="tip">{{ field.hint }}</div>
            </t-form-item>
          </t-form>
          <p v-if="!previewFields.length" class="empty">字段全部隐藏或还没有字段。</p>
          <t-collapse v-if="schemaJson" class="json-box" :default-expanded="[]">
            <t-collapse-panel header="生成的表单结构" value="json">
              <pre class="json">{{ schemaJson }}</pre>
            </t-collapse-panel>
          </t-collapse>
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
import { computed, onMounted, reactive, ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { getApi, postApi, type ApiEnvelope } from '@/api/http';
import FormFieldInput from './FormFieldInput.vue';
import { FIELD_TYPE_OPTIONS, fieldError, supportsDefault, type DesignField, type FieldType } from './formField';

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
  options?: { label?: string; value?: string }[];
}

/** 设计态字段：比运行态多存默认值的临时分区（文本/数字/布尔分开绑，避免类型串味）。 */
interface DraftField extends DesignField {
  textDefault: string;
  numberDefault?: number;
  boolDefault: boolean;
}

const forms = ref<FormRow[]>([]);
const fields = ref<DraftField[]>([]);
const current = ref<DesignBody | null>(null);
const loading = ref(false);
const saving = ref(false);
const openEditor = ref(false);
const errorText = ref('');
const activeIndex = ref(0);
const previewAccess = ref<'editable' | 'readonly' | 'hidden'>('editable');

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
const previewFields = computed(() => {
  if (previewAccess.value === 'hidden') return [];
  return fields.value.map((field) => ({ ...field }));
});
/** 预览用的值来自设计期的默认值，随属性面板变化即时刷新。 */
const previewValues = computed<Record<string, unknown>>(() => {
  const map: Record<string, unknown> = {};
  fields.value.forEach((field) => {
    if (field.type === 'switch') map[field.key] = field.boolDefault;
    else if (field.type === 'number' || field.type === 'amount') map[field.key] = field.numberDefault;
    else map[field.key] = field.textDefault;
  });
  return map;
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
        options: (raw.options || []).map((option) => ({ label: option.label || option.value || '', value: option.value || '' })),
        ...defaultOf(raw, type),
      } as DraftField;
    });
  } catch {
    return [];
  }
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
      const fallback = defaultJson(field);
      if (fallback !== undefined) item.default = fallback;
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
function defaultJson(field: DraftField) {
  if (!defaultSupported(field)) return undefined;
  if (field.type === 'switch') return field.boolDefault;
  if (isNumberField(field)) return field.numberDefault == null ? undefined : field.numberDefault;
  return field.textDefault?.trim() ? field.textDefault.trim() : undefined;
}

function previewText(field: DesignField) {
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
    openEditor.value = true;
  } catch (error) {
    tell(error);
  }
}

function addField() {
  fields.value.push({
    key: 'field' + (fields.value.length + 1),
    label: '新字段',
    type: 'text',
    required: false,
    search: false,
    placeholder: '',
    hint: '',
    maxLength: 0,
    options: [],
    textDefault: '',
    numberDefault: undefined,
    boolDefault: false,
  });
  activeIndex.value = fields.value.length - 1;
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
function move(index: number, step: number) {
  const next = index + step;
  if (next < 0 || next >= fields.value.length) return;
  const copy = fields.value.slice();
  const [item] = copy.splice(index, 1);
  copy.splice(next, 0, item);
  fields.value = copy;
  activeIndex.value = next;
}
function addOption() {
  if (!currentField.value) return;
  currentField.value.options.push({ label: '选项' + (currentField.value.options.length + 1), value: 'opt' + (currentField.value.options.length + 1) });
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
.designer { display: grid; grid-template-columns: 300px minmax(0, 1fr) 300px; gap: 16px; align-items: start; }
.panel { border: 1px solid var(--td-component-border); border-radius: 6px; padding: 12px; min-width: 0; }
.panel-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-bottom: 10px; }
.panel-title { font-weight: 600; }
.field-list { list-style: none; margin: 0; padding: 0; max-height: 460px; overflow: auto; }
.field-item { padding: 8px; border: 1px solid transparent; border-radius: 4px; cursor: pointer; }
.field-item:hover { background: var(--td-bg-color-container-hover); }
.field-item.active { border-color: var(--td-brand-color); background: var(--td-brand-color-light); }
.field-item.error .field-key { color: var(--td-error-color); }
.field-line { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.field-label { font-weight: 600; font-size: 13px; }
.field-type { margin-left: auto; color: var(--td-text-color-secondary); font-size: 12px; }
.field-key { color: var(--td-text-color-secondary); font-size: 12px; margin-top: 2px; }
.field-ops { display: flex; gap: 6px; margin-top: 6px; }
.options { display: flex; flex-direction: column; gap: 6px; width: 100%; }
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
@media (max-width: 1200px) {
  .designer { grid-template-columns: 1fr; }
}
</style>
