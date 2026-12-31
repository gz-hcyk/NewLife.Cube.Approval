<template>
  <t-textarea
    v-if="field.type === 'textarea'"
    :model-value="textValue"
    :placeholder="field.placeholder"
    :disabled="disabled || field.access === 'readonly'"
    :maxlength="field.maxLength || undefined"
    :autosize="{ minRows: 2, maxRows: 5 }"
    @update:model-value="emitText"
  />
  <t-input-number
    v-else-if="field.type === 'number' || field.type === 'amount'"
    :model-value="numberValue"
    :placeholder="field.placeholder"
    :disabled="disabled || field.access === 'readonly'"
    :min="field.min ?? undefined"
    :max="field.max ?? undefined"
    :decimal-places="field.type === 'amount' ? 2 : undefined"
    :theme="field.type === 'amount' ? 'normal' : 'row'"
    style="width: 100%"
    @update:model-value="emitNumber"
  />
  <t-date-picker
    v-else-if="field.type === 'date'"
    :model-value="textValue"
    :placeholder="field.placeholder || '选择日期'"
    :disabled="disabled || field.access === 'readonly'"
    clearable
    style="width: 100%"
    @update:model-value="emitText"
  />
  <t-select
    v-else-if="field.type === 'select'"
    :model-value="textValue"
    :options="selectOptions"
    :placeholder="field.placeholder || '请选择'"
    :disabled="disabled || field.access === 'readonly'"
    clearable
    @update:model-value="emitText"
  />
  <t-select
    v-else-if="field.type === 'multiSelect'"
    :model-value="arrayValue"
    :options="selectOptions"
    :placeholder="field.placeholder || '可多选'"
    :disabled="disabled || field.access === 'readonly'"
    multiple
    clearable
    @update:model-value="emitArray"
  />
  <t-select
    v-else-if="field.type === 'user'"
    :model-value="numberValue ?? undefined"
    :options="peopleOptions"
    :placeholder="field.placeholder || '选择用户'"
    :disabled="disabled || field.access === 'readonly'"
    filterable
    clearable
    @update:model-value="emitNumber"
  />
  <t-select
    v-else-if="field.type === 'department'"
    :model-value="numberValue ?? undefined"
    :options="deptOptions"
    :placeholder="field.placeholder || '选择部门'"
    :disabled="disabled || field.access === 'readonly'"
    filterable
    clearable
    @update:model-value="emitNumber"
  />
  <t-switch
    v-else-if="field.type === 'switch'"
    :model-value="boolValue"
    :disabled="disabled || field.access === 'readonly'"
    @update:model-value="emitBool"
  />
  <sub-table-field
    v-else-if="field.type === 'table'"
    :field="field"
    :model-value="tableValue"
    :disabled="disabled || field.access === 'readonly'"
    :people="people"
    :departments="departments"
    @update:model-value="emitTable"
  />
  <t-input
    v-else
    :model-value="textValue"
    :placeholder="field.placeholder"
    :disabled="disabled || field.access === 'readonly'"
    :maxlength="field.maxLength || undefined"
    @update:model-value="emitText"
  />
</template>

<script setup lang="ts">
import { computed } from 'vue';
import type { DesignField } from './formField';
import SubTableField from './SubTableField.vue';

const props = defineProps<{
  field: DesignField;
  modelValue?: unknown;
  disabled?: boolean;
  people?: { id: number; label: string }[];
  departments?: { id: number; label: string }[];
}>();

const emit = defineEmits<{ 'update:modelValue': [value: unknown] }>();

const selectOptions = computed(() => (props.field.options || []).map((option) => ({ label: option.label || option.value, value: option.value })));
const peopleOptions = computed(() => (props.people || []).map((item) => ({ label: item.label, value: item.id })));
const deptOptions = computed(() => (props.departments || []).map((item) => ({ label: item.label, value: item.id })));

const textValue = computed(() => (props.modelValue == null ? '' : String(props.modelValue)));
const numberValue = computed(() => {
  const raw = props.modelValue;
  if (raw == null || raw === '') return undefined;
  const num = Number(raw);
  return Number.isNaN(num) ? undefined : num;
});
const boolValue = computed(() => props.modelValue === true);
const arrayValue = computed(() => (Array.isArray(props.modelValue) ? props.modelValue.map((item) => String(item)) : []));
const tableValue = computed(() => (Array.isArray(props.modelValue) ? props.modelValue : []));

function emitText(value: unknown) {
  emit('update:modelValue', value == null ? '' : String(value));
}
function emitNumber(value: unknown) {
  emit('update:modelValue', value == null || value === '' ? undefined : Number(value));
}
function emitBool(value: unknown) {
  emit('update:modelValue', value === true);
}
function emitArray(value: unknown) {
  emit('update:modelValue', Array.isArray(value) ? value : []);
}
function emitTable(value: unknown) {
  emit('update:modelValue', Array.isArray(value) ? value : []);
}
</script>
