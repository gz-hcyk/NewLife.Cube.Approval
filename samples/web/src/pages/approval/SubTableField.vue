<template>
  <div class="subtable" :class="{ disabled }">
    <div class="subtable-scroll">
      <table class="subtable-grid">
        <thead>
          <tr>
            <th class="idx">#</th>
            <th v-for="column in columns" :key="column.key">
              {{ column.label || column.key }}
              <span v-if="column.required" class="req">*</span>
            </th>
            <th v-if="!disabled" class="op">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="(row, rowIndex) in rows" :key="rowIndex">
            <td class="idx">{{ rowIndex + 1 }}</td>
            <td v-for="column in columns" :key="column.key">
              <template v-if="disabled || column.type === 'switch'">
                <t-switch
                  v-if="column.type === 'switch'"
                  :model-value="row[column.key] === true"
                  :disabled="disabled"
                  size="small"
                  @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value === true)"
                />
                <span v-else class="cell-text">{{ displayText(column, row[column.key]) }}</span>
              </template>
              <t-input
                v-else-if="column.type === 'text' || column.type === 'textarea'"
                size="small"
                :model-value="row[column.key] == null ? '' : String(row[column.key])"
                :placeholder="column.placeholder || ''"
                :maxlength="column.maxLength || undefined"
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value == null ? '' : String(value))"
              />
              <t-input-number
                v-else-if="column.type === 'number' || column.type === 'amount'"
                size="small"
                :model-value="asNumber(row[column.key])"
                :min="column.min ?? undefined"
                :max="column.max ?? undefined"
                :decimal-places="column.type === 'amount' ? 2 : undefined"
                style="width: 100%"
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value == null || value === '' ? undefined : Number(value))"
              />
              <t-date-picker
                v-else-if="column.type === 'date'"
                size="small"
                :model-value="row[column.key] == null ? '' : String(row[column.key])"
                clearable
                style="width: 100%"
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value == null ? '' : String(value))"
              />
              <t-select
                v-else-if="column.type === 'select'"
                size="small"
                :model-value="row[column.key] == null ? '' : String(row[column.key])"
                :options="optionsOf(column)"
                clearable
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value == null ? '' : String(value))"
              />
              <t-select
                v-else-if="column.type === 'multiSelect'"
                size="small"
                :model-value="asArray(row[column.key])"
                :options="optionsOf(column)"
                multiple
                clearable
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, Array.isArray(value) ? value : [])"
              />
              <t-select
                v-else-if="column.type === 'user'"
                size="small"
                :model-value="asNumber(row[column.key])"
                :options="peopleOptions"
                filterable
                clearable
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value == null || value === '' ? undefined : Number(value))"
              />
              <t-select
                v-else-if="column.type === 'department'"
                size="small"
                :model-value="asNumber(row[column.key])"
                :options="deptOptions"
                filterable
                clearable
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value == null || value === '' ? undefined : Number(value))"
              />
              <t-input
                v-else
                size="small"
                :model-value="row[column.key] == null ? '' : String(row[column.key])"
                @update:model-value="(value: unknown) => setCell(rowIndex, column.key, value == null ? '' : String(value))"
              />
            </td>
            <td v-if="!disabled" class="op">
              <t-button size="small" variant="text" theme="danger" @click="removeRow(rowIndex)">删除</t-button>
            </td>
          </tr>
          <tr v-if="!rows.length">
            <td :colspan="columns.length + (disabled ? 1 : 2)" class="empty">暂无明细</td>
          </tr>
        </tbody>
      </table>
    </div>
    <t-button v-if="!disabled" size="small" variant="outline" class="add" @click="addRow">添加一行</t-button>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue';
import type { FieldColumn, FieldOption } from './formField';

const props = defineProps<{
  field: { columns?: FieldColumn[] };
  modelValue?: unknown;
  disabled?: boolean;
  people?: { id: number; label: string }[];
  departments?: { id: number; label: string }[];
}>();

const emit = defineEmits<{ 'update:modelValue': [value: unknown] }>();

const columns = computed(() => props.field.columns || []);
const rows = computed<Record<string, unknown>[]>(() => (Array.isArray(props.modelValue) ? (props.modelValue as Record<string, unknown>[]) : []));
const peopleOptions = computed(() => (props.people || []).map((item) => ({ label: item.label, value: item.id })));
const deptOptions = computed(() => (props.departments || []).map((item) => ({ label: item.label, value: item.id })));

function optionsOf(column: FieldColumn) {
  return (column.options || []).map((option: FieldOption) => ({ label: option.label || option.value, value: option.value }));
}
function asNumber(value: unknown) {
  if (value == null || value === '') return undefined;
  const num = Number(value);
  return Number.isNaN(num) ? undefined : num;
}
function asArray(value: unknown) {
  return Array.isArray(value) ? value.map((item) => String(item)) : [];
}
function displayText(column: FieldColumn, value: unknown) {
  if (value == null || value === '') return '';
  if (column.type === 'select') return column.options.find((option) => option.value === String(value))?.label || String(value);
  if (column.type === 'multiSelect') return asArray(value).map((item) => column.options.find((option) => option.value === item)?.label || item).join('、');
  if (column.type === 'switch') return value === true ? '是' : '否';
  return String(value);
}

/** 复制行数组后写回整表，避免直接改 props 数组。 */
function commit(next: Record<string, unknown>[]) {
  emit('update:modelValue', next);
}
function setCell(rowIndex: number, key: string, value: unknown) {
  const next = rows.value.map((row, index) => (index === rowIndex ? { ...row, [key]: value } : { ...row }));
  commit(next);
}
function addRow() {
  const row: Record<string, unknown> = {};
  columns.value.forEach((column) => {
    if (column.type === 'switch') row[column.key] = false;
    else if (column.type === 'multiSelect') row[column.key] = [];
    else row[column.key] = column.default != null ? column.default : '';
  });
  commit([...rows.value.map((item) => ({ ...item })), row]);
}
function removeRow(rowIndex: number) {
  commit(rows.value.filter((_, index) => index !== rowIndex).map((item) => ({ ...item })));
}
</script>

<style scoped>
.subtable { width: 100%; }
.subtable-scroll { overflow-x: auto; border: 1px solid var(--td-component-border); border-radius: 4px; }
.subtable-grid { width: 100%; border-collapse: collapse; font-size: 12px; }
.subtable-grid th, .subtable-grid td { padding: 4px 6px; border-bottom: 1px solid var(--td-component-border); vertical-align: top; }
.subtable-grid th { background: var(--td-bg-color-secondarycontainer); font-weight: 600; white-space: nowrap; text-align: left; }
.subtable-grid tr:last-child td { border-bottom: none; }
.subtable-grid .idx { width: 32px; color: var(--td-text-color-placeholder); text-align: center; }
.subtable-grid .op { width: 56px; white-space: nowrap; }
.subtable-grid .req { color: var(--td-error-color); margin-left: 2px; }
.subtable-grid .cell-text { display: inline-block; min-height: 20px; line-height: 20px; color: var(--td-text-color-primary); }
.subtable-grid .empty { color: var(--td-text-color-placeholder); text-align: center; padding: 10px 0; }
.add { margin-top: 6px; }
</style>
