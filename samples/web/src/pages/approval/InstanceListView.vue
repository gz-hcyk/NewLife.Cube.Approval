<template>
  <div class="instance-list">
    <t-card :title="title || '流程列表'" :bordered="false">
      <template #actions>
        <t-space>
          <t-button theme="primary" :loading="loading" @click="load">查询</t-button>
        </t-space>
      </template>

      <!-- 筛选区 -->
      <t-form class="filter-bar" layout="inline" @submit="onSearch">
        <t-form-item label="流程名称">
          <t-input v-model="query.processName" placeholder="按流程名称查询" clearable style="width: 180px" @enter="onSearch" />
        </t-form-item>
        <t-form-item label="发起人">
          <t-input v-model="query.initiator" placeholder="按发起人姓名查询" clearable style="width: 180px" @enter="onSearch" />
        </t-form-item>
        <t-form-item label="当前办理人">
          <t-input v-model="query.assignee" placeholder="按当前办理人姓名查询" clearable style="width: 180px" @enter="onSearch" />
        </t-form-item>
        <t-form-item label="发起时间">
          <t-date-range-picker
            v-model="query.startRange"
            enable-time-picker
            allow-input
            clearable
            placeholder="开始日期 ~ 结束日期"
            style="width: 320px"
          />
        </t-form-item>
        <t-form-item label="状态">
          <t-select v-model="query.status" :options="statusOptions" clearable placeholder="全部状态" style="width: 140px" />
        </t-form-item>
        <t-form-item>
          <t-space>
            <t-button theme="primary" type="submit" :loading="loading">查询</t-button>
            <t-button theme="default" @click="onReset">重置</t-button>
          </t-space>
        </t-form-item>
      </t-form>

      <t-table
        row-key="instanceId"
        :data="rows"
        :columns="columns"
        :loading="loading"
        :pagination="pagination"
        hover
        @page-change="onPageChange"
      >
        <template #currentAssigneeNames="{ row }">
          <span>{{ row.currentAssigneeNames || '-' }}</span>
        </template>
        <template #statusName="{ row }">
          <t-tag size="small" :theme="statusTheme(row.status)" variant="light">{{ row.statusName || statusText(row.status) }}</t-tag>
        </template>
        <template #startTime="{ row }">
          <span>{{ row.startTime || '-' }}</span>
        </template>
        <template #empty>
          <t-empty description="没有符合条件的流程" />
        </template>
      </t-table>
    </t-card>
  </div>
</template>

<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { getApi, type ApiEnvelope } from '@/api/http';

defineProps<{ area?: string; controller?: string; title?: string }>();

interface Row {
  instanceId: string;
  no: string;
  title: string;
  processId: number;
  processName: string;
  initiatorId: number;
  initiatorName: string;
  subjectUserId: number;
  subjectName: string;
  proxyUserId: number;
  proxyName?: string | null;
  currentNode?: string;
  currentAssigneeNames?: string;
  startTime?: string;
  endTime?: string;
  status: number;
  statusName?: string;
  round: number;
  version: number;
}

const loading = ref(false);
const rows = ref<Row[]>([]);

const query = ref({
  processName: '',
  initiator: '',
  assignee: '',
  startRange: [] as string[],
  status: undefined as number | undefined,
});

const pagination = ref({
  current: 1,
  pageSize: 20,
  total: 0,
  showPageSize: true,
  pageSizeOptions: [10, 20, 50, 100],
});

const statusOptions = [
  { label: '草稿', value: 0 },
  { label: '审批中', value: 1 },
  { label: '已通过', value: 2 },
  { label: '已驳回', value: 3 },
  { label: '已取消', value: 4 },
  { label: '已终止', value: 5 },
  { label: '待补充', value: 6 },
];

const columns = [
  { colKey: 'no', title: '实例编号', width: 120 },
  { colKey: 'processName', title: '流程名称', minWidth: 140 },
  { colKey: 'title', title: '标题', minWidth: 180 },
  { colKey: 'initiatorName', title: '发起人', width: 110 },
  { colKey: 'currentNode', title: '当前节点', width: 110 },
  { colKey: 'currentAssigneeNames', title: '当前办理人', minWidth: 120, cell: 'currentAssigneeNames' },
  { colKey: 'startTime', title: '发起时间', width: 170 },
  { colKey: 'statusName', title: '状态', width: 90, cell: 'statusName' },
];

function statusText(status: number) {
  return ['草稿', '审批中', '已通过', '已驳回', '已取消', '已终止', '待补充'][status] || String(status);
}

function statusTheme(status: number): 'default' | 'primary' | 'success' | 'danger' | 'warning' {
  switch (status) {
    case 1: return 'primary';
    case 2: return 'success';
    case 3: return 'danger';
    case 4: return 'default';
    case 5: return 'default';
    case 6: return 'warning';
    default: return 'default';
  }
}

async function unwrap<T>(pending: Promise<ApiEnvelope<T>>) {
  const body = await pending;
  if (body.code !== 0) throw new Error(body.message || '请求失败');
  return body;
}

async function load() {
  loading.value = true;
  try {
    const params: Record<string, unknown> = {
      pageIndex: pagination.value.current,
      pageSize: pagination.value.pageSize,
    };
    if (query.value.processName.trim()) params.processName = query.value.processName.trim();
    if (query.value.initiator.trim()) params.initiator = query.value.initiator.trim();
    if (query.value.assignee.trim()) params.assignee = query.value.assignee.trim();
    if (query.value.status !== undefined && query.value.status !== null) params.status = query.value.status;
    const range = query.value.startRange;
    if (Array.isArray(range) && range.length === 2) {
      if (range[0]) params.start = range[0];
      if (range[1]) params.end = range[1];
    }
    const env = await unwrap(getApi<Row[]>('/ApprovalAdmin/Instance/List', params));
    rows.value = env.data || [];
    const page = (env as any).page;
    if (page) pagination.value.total = Number(page.totalCount ?? rows.value.length);
    else pagination.value.total = rows.value.length;
  } catch (error) {
    MessagePlugin.error(error instanceof Error ? error.message : '加载流程列表失败');
    rows.value = [];
  } finally {
    loading.value = false;
  }
}

function onSearch() {
  pagination.value.current = 1;
  load();
}

function onReset() {
  query.value = {
    processName: '',
    initiator: '',
    assignee: '',
    startRange: [],
    status: undefined,
  };
  pagination.value.current = 1;
  load();
}

function onPageChange(pageInfo: { current: number; pageSize: number }) {
  pagination.value.current = pageInfo.current;
  pagination.value.pageSize = pageInfo.pageSize;
  load();
}

onMounted(load);
</script>

<style scoped>
.instance-list :deep(.filter-bar) {
  margin-bottom: 16px;
  row-gap: 8px;
}
</style>
