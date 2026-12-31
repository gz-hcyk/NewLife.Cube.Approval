<template>
  <t-card :title="title || '委托代理'" :bordered="false">
    <template #actions>
      <t-button theme="primary" @click="openAdd">新增委托</t-button>
    </template>
    <t-alert theme="info" :close="false" class="intro">
      把我的待办委托给他人代办。范围为空表示全部待办；代办人只能同意、驳回和标已阅，不能转办或加签，办理记录会标注代办身份。
    </t-alert>

    <h4 class="block-title">我委托的</h4>
    <t-table
      row-key="id"
      :data="mineRows"
      :columns="mineColumns"
      :loading="loading"
      hover
    >
      <template #op="{ row }">
        <t-popconfirm v-if="row.enable" content="停用后代办立即失效，范围保留，可再次启用。" @confirm="cancelDelegation(row)">
          <t-button size="small" variant="outline" theme="danger">停用</t-button>
        </t-popconfirm>
        <span v-else class="hint">已停用</span>
      </template>
    </t-table>

    <h4 class="block-title">委托给我的</h4>
    <t-table
      row-key="id"
      :data="toMeRows"
      :columns="toMeColumns"
      :loading="loading"
      hover
    />

    <t-dialog v-model:visible="addOpen" header="新增委托" :confirm-btn="{ loading: saving }" @confirm="submitAdd">
      <t-form label-width="96px">
        <t-form-item label="代理人">
          <t-select
            v-model="add.agentUserId"
            :options="userOptions"
            filterable
            :filter="() => true"
            :loading="peopleLoading"
            placeholder="选择代办人"
            @search="onPeopleSearch"
          />
          <p v-if="!people.length" class="hint">选人名单不可用：需要「选人」权限，请联系管理员。</p>
        </t-form-item>
        <t-form-item label="委托次数">
          <t-input-number v-model="add.times" :min="-1" :step="1" theme="column" />
          <span class="hint-inline">-1 表示不限次数</span>
        </t-form-item>
        <t-form-item label="有效期">
          <t-date-picker v-model="add.expire" enable-time-picker clearable placeholder="留空表示长期有效" />
        </t-form-item>
        <t-form-item label="委托范围">
          <t-select
            v-model="add.scopeKeys"
            :options="scopeOptions"
            multiple
            filterable
            placeholder="留空表示全部待办"
          />
        </t-form-item>
        <t-form-item label="备注">
          <t-textarea v-model="add.remark" placeholder="例如：休假一周" />
        </t-form-item>
      </t-form>
    </t-dialog>
  </t-card>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { getApi, postApi, type ApiEnvelope } from '@/api/http';
import { searchCandidates } from './candidates';

defineProps<{ area?: string; controller?: string; title?: string }>();

interface ScopeRow {
  scopeType: number;
  scopeId: number;
  name?: string | null;
}
interface DelegationRow {
  id: number;
  principalId: number;
  principalName: string;
  agentId: number;
  agentName: string;
  enable: boolean;
  times: number;
  expire: string;
  valid: boolean;
  remark?: string | null;
  scopes: ScopeRow[];
}
interface Person {
  id: number;
  name: string;
  displayName: string;
  departmentId?: number;
}
interface ProcessOption { id: number; name: string }
interface CategoryOption { id: number; name: string }

const loading = ref(false);
const saving = ref(false);
const addOpen = ref(false);
const mine = ref<DelegationRow[]>([]);
const toMe = ref<DelegationRow[]>([]);
const people = ref<Person[]>([]);
const peopleLoading = ref(false);
let peopleTimer: ReturnType<typeof setTimeout> | undefined;
async function reloadPeople(keyword: string) {
  peopleLoading.value = true;
  try {
    people.value = (await searchCandidates(keyword)).rows;
  } catch {
    // 选人需要 256 特权位：未授权时保持空名单，由页面提示
    people.value = [];
  } finally {
    peopleLoading.value = false;
  }
}
function onPeopleSearch(keyword: string) {
  if (peopleTimer) clearTimeout(peopleTimer);
  peopleTimer = setTimeout(() => { void reloadPeople(keyword); }, 250);
}
const processes = ref<ProcessOption[]>([]);
const categories = ref<CategoryOption[]>([]);
const add = ref({
  agentUserId: undefined as number | undefined,
  times: -1,
  expire: '',
  scopeKeys: [] as string[],
  remark: '',
});

const scopeText = (row: DelegationRow) =>
  row.scopes?.length ? row.scopes.map((s) => s.name || `#${s.scopeId}`).join('、') : '全部待办';
const timesText = (row: DelegationRow) => (row.times < 0 ? '不限' : String(row.times));
const expireText = (row: DelegationRow) => row.expire || '长期有效';
const statusText = (row: DelegationRow) => (row.valid ? '生效中' : row.enable ? '已失效' : '已停用');

const mineRows = computed(() => mine.value.map((row) => ({
  ...row,
  scope: scopeText(row),
  times2: timesText(row),
  expire2: expireText(row),
  status: statusText(row),
})));
const toMeRows = computed(() => toMe.value.map((row) => ({
  ...row,
  scope: scopeText(row),
  times2: timesText(row),
  expire2: expireText(row),
  status: statusText(row),
})));
const mineColumns = [
  { colKey: 'agentName', title: '代理人' },
  { colKey: 'scope', title: '范围' },
  { colKey: 'times2', title: '剩余次数' },
  { colKey: 'expire2', title: '有效期' },
  { colKey: 'status', title: '状态' },
  { colKey: 'remark', title: '备注' },
  { colKey: 'op', title: '操作' },
];
const toMeColumns = [
  { colKey: 'principalName', title: '委托人' },
  { colKey: 'scope', title: '范围' },
  { colKey: 'times2', title: '剩余次数' },
  { colKey: 'expire2', title: '有效期' },
  { colKey: 'status', title: '状态' },
];
const userOptions = computed(() => people.value.map((p) => ({ label: p.displayName || p.name, value: p.id })));
const scopeOptions = computed(() => [
  ...processes.value.map((p) => ({ label: `流程：${p.name}`, value: `p-${p.id}` })),
  ...categories.value.map((c) => ({ label: `分类：${c.name}`, value: `c-${c.id}` })),
]);

async function unwrap<T>(pending: Promise<ApiEnvelope<T>>) {
  const body = await pending;
  if (body.code !== 0) throw new Error(body.message || '请求失败');
  return body.data;
}
function tell(error: unknown) {
  MessagePlugin.error(error instanceof Error ? error.message : '请求失败');
}

async function loadList() {
  loading.value = true;
  try {
    const data = await unwrap(getApi<{ mine: DelegationRow[]; toMe: DelegationRow[] }>('/Approval/Delegation/List'));
    mine.value = data?.mine || [];
    toMe.value = data?.toMe || [];
  } catch (error) {
    tell(error);
  } finally {
    loading.value = false;
  }
}

async function openAdd() {
  if (!people.value.length || !scopeOptions.value.length) {
    // 委托范围名单只登录即可取；代理人下拉依赖选人特权位（256），缺位时给出可读提示
    try {
      const options = await unwrap(getApi<{ processes: ProcessOption[]; categories: CategoryOption[] }>('/Approval/Delegation/Options'));
      processes.value = options?.processes || [];
      categories.value = options?.categories || [];
    } catch (error) {
      tell(error);
      return;
    }
    // 选人改走服务端关键字检索 + 分页（pageIndex/pageSize），不再一次拉全量用户目录
    try {
      people.value = (await searchCandidates('')).rows;
    } catch {
      people.value = [];
    }
  }
  add.value = { agentUserId: undefined, times: -1, expire: '', scopeKeys: [], remark: '' };
  addOpen.value = true;
}

async function submitAdd() {
  if (!add.value.agentUserId) {
    MessagePlugin.warning('请选择代理人');
    return;
  }
  saving.value = true;
  try {
    const scopes = add.value.scopeKeys.map((key) => {
      const [kind, id] = key.split('-');
      return { scopeType: kind === 'p' ? 1 : 2, scopeId: Number(id) };
    });
    await unwrap(postApi('/Approval/Delegation/Add', {
      agentUserId: add.value.agentUserId,
      times: add.value.times,
      expire: add.value.expire || undefined,
      scopes,
      remark: add.value.remark || undefined,
    }));
    addOpen.value = false;
    MessagePlugin.success('委托已创建');
    await loadList();
  } catch (error) {
    tell(error);
  } finally {
    saving.value = false;
  }
}

async function cancelDelegation(row: { id: number }) {
  try {
    await unwrap(postApi('/Approval/Delegation/Cancel', { id: row.id }));
    MessagePlugin.success('已停用');
    await loadList();
  } catch (error) {
    tell(error);
  }
}

onMounted(loadList);
</script>

<style scoped>
.intro { margin-bottom: 8px; }
.block-title { margin: 16px 0 8px; }
.hint { color: var(--td-text-color-secondary); font-size: 12px; }
.hint-inline { color: var(--td-text-color-secondary); font-size: 12px; margin-left: 8px; }
</style>
