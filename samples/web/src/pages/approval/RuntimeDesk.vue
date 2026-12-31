<template>
  <t-card :title="title || '审批办理'" :bordered="false">
    <template #actions>
      <t-button theme="primary" @click="openStart">发起申请</t-button>
    </template>
    <t-tabs v-model="tab" @change="onTabChange">
      <t-tab-panel value="inbox" label="待办" />
      <t-tab-panel value="cc" label="抄送" />
      <t-tab-panel value="done" label="已办" />
      <t-tab-panel value="drafts" label="草稿" />
      <t-tab-panel value="search" label="检索" />
    </t-tabs>
    <div v-if="tab === 'search'" class="search-bar">
      <t-input v-model="keyword" placeholder="按事由检索，例如回家" />
      <t-button theme="primary" @click="runSearch()">检索</t-button>
    </div>
    <!-- 通用查询栏：待办 / 抄送 / 已办 / 草稿 / 检索 五个页签共用；检索页签另有关键字事由栏 -->
    <t-form
      class="query-bar"
      layout="inline"
      :data="query"
      @submit="onQuerySearch"
    >
      <t-form-item label="流程">
        <t-select
          v-model="query.processId"
          :options="processOptions"
          filterable
          clearable
          placeholder="全部流程"
          style="width: 160px"
        />
      </t-form-item>
      <t-form-item label="标题">
        <t-input v-model="query.title" clearable placeholder="按标题查询" style="width: 150px" @enter="onQuerySearch" />
      </t-form-item>
      <t-form-item label="发起人">
        <t-input v-model="query.initiator" clearable placeholder="姓名或登录名" style="width: 130px" @enter="onQuerySearch" />
      </t-form-item>
      <t-form-item label="发起部门">
        <t-select
          v-model="query.departmentId"
          :options="deptSelectOptions"
          filterable
          clearable
          placeholder="全部部门"
          style="width: 150px"
        />
      </t-form-item>
      <t-form-item label="发起时间">
        <t-date-range-picker
          v-model="query.startRange"
          enable-time-picker
          allow-input
          clearable
          placeholder="开始 ~ 结束"
          style="width: 320px"
        />
      </t-form-item>
      <t-form-item label="当前办理人">
        <t-input v-model="query.assignee" clearable placeholder="姓名或登录名" style="width: 130px" @enter="onQuerySearch" />
      </t-form-item>
      <t-form-item label="指定办理人">
        <t-input v-model="query.handler" clearable placeholder="含历史办理，姓名或登录名" style="width: 190px" @enter="onQuerySearch" />
      </t-form-item>
      <t-form-item label="流程状态">
        <t-select v-model="query.status" :options="queryStatusOptions" clearable placeholder="全部状态" style="width: 120px" />
      </t-form-item>
      <t-form-item label="逾期">
        <t-select v-model="query.overdue" :options="overdueOptions" clearable placeholder="全部" style="width: 110px" />
      </t-form-item>
      <t-form-item>
        <t-space>
          <t-button theme="primary" type="submit" :loading="loading">查询</t-button>
          <t-button theme="default" @click="onQueryReset">重置</t-button>
        </t-space>
      </t-form-item>
    </t-form>
    <t-table
      v-if="tab === 'search'"
      row-key="instanceId"
      :data="searchRows"
      :columns="searchColumns"
      :loading="loading"
      :pagination="pagination"
      disable-data-page
      hover
      @page-change="onPageChange"
      @row-click="onSearchRow"
    />
    <t-table
      v-else
      :row-key="tab === 'drafts' ? 'instanceId' : 'id'"
      :data="displayRows"
      :columns="tab === 'drafts' ? draftColumns : columns"
      :loading="loading"
      :pagination="pagination"
      disable-data-page
      hover
      @page-change="onPageChange"
      @row-click="onRow"
    >
      <template #handleStatus="{ row }">
        <span>{{ row.handleStatus || '—' }}</span>
        <t-link
          v-if="tab === 'inbox' && row.handleStatus === '未接收'"
          theme="primary"
          style="margin-left: 6px"
          @click.stop="receiveTask(row)"
        >
          接收
        </t-link>
      </template>
    </t-table>

    <t-drawer v-model:visible="detailOpen" :header="detail?.title || '审批详情'" size="720px" :footer="false" :close-btn="true">
      <template v-if="detail">
        <t-alert
          v-if="activeTask?.agentOf && activeTask.agentOf > 0"
          theme="warning"
          class="agent-banner"
          :close="false"
        >
          您正在代办 {{ activeTask.agentOfName || '委托人' }} 的任务，办理记录会标注代办身份。
        </t-alert>
        <t-alert
          v-if="activeTask?.isOverdue"
          theme="error"
          class="agent-banner"
          :close="false"
        >
          本条待办已逾期{{ activeTask.dueTime ? `（到期时间 ${activeTask.dueTime.slice(0, 16)}）` : '' }}，请尽快处理。
        </t-alert>
        <t-descriptions :column="2" item-layout="horizontal">
          <t-descriptions-item label="状态">{{ instanceStatus(detail.status) }}</t-descriptions-item>
          <t-descriptions-item label="轮次">{{ detail.round }}</t-descriptions-item>
          <t-descriptions-item label="发起人">{{ detail.userName }}</t-descriptions-item>
          <t-descriptions-item label="业务主体">{{ detail.subjectName }}</t-descriptions-item>
          <t-descriptions-item label="代发起人">{{ detail.proxyName || '无' }}</t-descriptions-item>
          <t-descriptions-item v-if="activeTask?.dueTime" label="办理时限">
            {{ activeTask.isOverdue ? '已逾期' : '未逾期' }}（{{ activeTask.dueTime.slice(0, 16) }} 到期）
          </t-descriptions-item>
        </t-descriptions>
        <h4 class="block-title">表单</h4>
        <t-form label-width="96px">
          <t-form-item v-for="field in visibleHandleFields" :key="field.key" :label="field.label">
            <div class="field-cell">
              <form-field-input
                v-if="!handleReadonly(field)"
                :field="field"
                :model-value="handleValue(field.key)"
                :people="peopleOptions"
                :departments="deptOptions"
                @update:model-value="(value) => (editValues[field.key] = value)"
              />
              <form-field-input v-else :field="field" :model-value="handleValue(field.key)" disabled />
              <div v-if="field.hint" class="field-hint">{{ field.hint }}</div>
            </div>
          </t-form-item>
        </t-form>
        <div class="actions">
          <t-button v-if="activeTask" theme="primary" @click="agree">同意</t-button>
          <t-button v-if="activeTask" theme="danger" variant="outline" @click="rejectOpen = true">驳回</t-button>
          <t-button v-if="activeTask" variant="outline" @click="openTransfer">转办</t-button>
          <t-button v-if="activeTask" variant="outline" @click="openAddSign">加签</t-button>
          <t-button v-if="ccTask" theme="primary" @click="markRead">已阅</t-button>
          <t-button v-if="canWithdraw" variant="outline" @click="withdrawOpen = true">撤回</t-button>
          <t-button v-if="canResubmit" theme="primary" @click="openResubmit">重新提交</t-button>
        </div>
        <t-tabs v-model="detailTab" class="detail-tabs">
          <t-tab-panel value="timeline" label="办理过程">
            <ol v-if="timeline.length" class="timeline" data-timeline>
              <li v-for="item in timeline" :key="item.id" class="tl-item" :data-action="item.action">
                <div class="tl-time">{{ item.time || '时间未记录' }}</div>
                <div class="tl-title">{{ item.actor }} · {{ item.actionName }}</div>
                <div v-if="item.node" class="tl-node">{{ item.node }}</div>
                <div v-if="item.comment" class="tl-comment">{{ item.comment }}</div>
              </li>
            </ol>
            <p v-else class="hint">还没有办理记录</p>
          </t-tab-panel>
          <t-tab-panel value="flow" label="流程图">
            <flow-chart v-if="detailTab === 'flow'" :nodes="chart.nodes" :edges="chart.edges" :states="chart.states" legend zoomable guide />
          </t-tab-panel>
        </t-tabs>
      </template>
    </t-drawer>

    <t-dialog v-model:visible="startOpen" header="发起请假" :confirm-btn="{ loading: saving }" @confirm="submitStart">
      <t-form label-width="96px">
        <t-form-item label="流程">
          <t-select v-model="start.processId" :options="processOptions" placeholder="选择已发布流程" @change="onProcessChange" />
        </t-form-item>
        <t-form-item label="发起方式">
          <t-radio-group v-model="start.proxy">
            <t-radio :value="false">本人发起</t-radio>
            <t-radio :value="true">代发起</t-radio>
          </t-radio-group>
        </t-form-item>
        <t-form-item label="学生">
          <t-input v-if="!start.proxy" :value="meLabel" disabled />
          <t-select
            v-else
            v-model="start.subjectUserId"
            :options="studentOptions"
            placeholder="必须选择学生"
            filterable
            :filter="() => true"
            :loading="peopleLoading"
            @search="onPeopleSearch"
          />
        </t-form-item>
        <t-form-item v-if="counselorAccess !== 'hidden'" label="该生辅导员">
          <t-select
            v-model="start.counselorUserId"
            :options="userOptions"
            placeholder="按学生选择辅导员"
            :disabled="counselorAccess === 'readonly'"
            filterable
            :filter="() => true"
            :loading="peopleLoading"
            @search="onPeopleSearch"
          />
        </t-form-item>
        <t-form-item v-for="pick in picks" :key="pick.nodeKey" :label="pick.name || '发起人自选'">
          <t-select
            v-model="pickUsers[pick.nodeKey]"
            :options="userOptions"
            placeholder="选择办理人"
            filterable
            :filter="() => true"
            :loading="peopleLoading"
            @search="onPeopleSearch"
          />
        </t-form-item>
        <t-form-item v-for="field in visibleStartFields" :key="field.key" :label="field.label">
          <div class="field-cell">
            <form-field-input
              :field="field"
              :model-value="startValue(field.key)"
              :people="peopleOptions"
              :departments="deptOptions"
              :disabled="startReadonly(field)"
              @update:model-value="(value) => (fieldValues[field.key] = value)"
            />
            <div v-if="field.hint" class="field-hint">{{ field.hint }}</div>
          </div>
        </t-form-item>
      </t-form>
    </t-dialog>

    <t-dialog v-model:visible="resubmitOpen" header="重新提交" :confirm-btn="{ loading: saving }" @confirm="submitResubmit">
      <t-form label-width="96px">
        <t-form-item v-for="field in visibleStartFields" :key="field.key" :label="field.label">
          <div class="field-cell">
            <form-field-input
              :field="field"
              :model-value="startValue(field.key)"
              :people="peopleOptions"
              :departments="deptOptions"
              :disabled="startReadonly(field)"
              @update:model-value="(value) => (fieldValues[field.key] = value)"
            />
            <div v-if="field.hint" class="field-hint">{{ field.hint }}</div>
          </div>
        </t-form-item>
      </t-form>
    </t-dialog>

    <t-dialog v-model:visible="rejectOpen" header="驳回" @confirm="reject">
      <t-textarea v-model="rejectComment" placeholder="驳回意见必填" />
    </t-dialog>

    <t-dialog v-model:visible="transferOpen" header="转办" @confirm="transfer">
      <t-select
        v-model="transferUserId"
        :options="transferOptions"
        placeholder="选择另一名用户"
        filterable
        :filter="() => true"
        :loading="peopleLoading"
        @search="onPeopleSearch"
      />
      <t-textarea v-model="transferComment" class="gap" placeholder="转办说明" />
    </t-dialog>

    <t-dialog v-model:visible="addSignOpen" header="向后加签" @confirm="addSign">
      <t-select
        v-model="addSignUserId"
        :options="transferOptions"
        placeholder="选择加签人"
        filterable
        :filter="() => true"
        :loading="peopleLoading"
        @search="onPeopleSearch"
      />
      <t-textarea v-model="addSignComment" class="gap" placeholder="加签说明" />
    </t-dialog>

    <t-dialog v-model:visible="withdrawOpen" header="撤回申请" @confirm="withdraw">
      <p>撤回后本轮待办取消，单据回到草稿，可以修改后重新提交。</p>
    </t-dialog>
  </t-card>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRoute } from 'vue-router';
import { MessagePlugin, type RowEventContext, type TableRowData } from 'tdesign-vue-next';
import { getApi, postApi, type ApiEnvelope } from '@/api/http';
import FlowChart from './FlowChart.vue';
import FormFieldInput from './FormFieldInput.vue';
import type { DesignField } from './formField';
import { evaluateForm } from './exprEval';
import { searchCandidates } from './candidates';
import { edgeCaption, instanceMarks, type ChartEdge, type ChartNode, type NodeMark } from './flowChart';

defineProps<{ area?: string; controller?: string; title?: string }>();

interface TaskRow {
  id: string;
  instanceId: string;
  assigneeId: number;
  assigneeName: string;
  agentOf?: number;
  agentOfName?: string | null;
  nodeName: string;
  nodeKey: string;
  status: number;
  title: string;
  kind: number;
  createTime?: string;
  processId?: number;
  processName?: string;
  initiatorId?: number;
  initiatorName?: string;
  departmentId?: number;
  departmentName?: string;
  startTime?: string;
  instanceStatus?: number;
  instanceStatusName?: string;
  dueTime?: string;
  isOverdue?: boolean;
  overdueRemindTime?: string;
  currentNode?: string;
  currentAssigneeNames?: string[];
  handleStatus?: string;
  isReceived?: boolean;
}
interface HistoryRow {
  action: string;
  actionName: string;
  comment?: string;
  operatorName?: string;
  nodeKey?: string;
  nodeName?: string;
  createTime?: string;
  round?: number;
}
/** 运行态字段：在字段定义上叠加节点权限。旧结构没有 type 时为 text。 */
interface FieldRule extends DesignField {
  key: string;
  label: string;
  access: string;
  computed?: boolean;
  compute?: string;
  visible?: string;
  requiredWhen?: string;
}
interface NodeFields {
  nodeKey: string;
  fields: FieldRule[];
}
interface InstanceView {
  instanceId: string;
  title: string;
  status: number;
  version: number;
  round: number;
  processId: number;
  userId: number;
  userName: string;
  subjectUserId: number;
  subjectName: string;
  proxyName?: string;
  formData?: string;
  definition?: string;
  nodeFields?: NodeFields[];
  tasks: TaskRow[];
  history: HistoryRow[];
}
interface RawFlowNode { key: string; type: string; name: string }
interface RawFlowEdge {
  key?: string;
  from: string;
  to: string;
  default?: boolean;
  condition?: { field?: string; op?: string; value?: string | number };
}
interface DraftRow {
  instanceId: string;
  title: string;
  round: number;
  subjectName: string;
  version: number;
  status?: number;
  processId?: number;
  processName?: string;
  userId?: number;
  userName?: string;
  departmentId?: number;
  departmentName?: string;
  startTime?: string;
  currentNode?: string;
  currentAssigneeNames?: string;
}
interface Person {
  id: number;
  name: string;
  displayName: string;
  departmentId?: number;
}
interface ProcessOption {
  id: number;
  name: string;
}
interface PickNode {
  nodeKey: string;
  name: string;
}
interface SearchHit {
  instanceId: string;
  field: string;
  value: string;
  title: string;
  status: number;
}

// 工作台 KPI 跳转可带 ?tab=done / ?tab=cc 直接落到对应页签
const route = useRoute();
const TABS = ['inbox', 'cc', 'done', 'drafts', 'search'];
const tab = ref(TABS.includes(String(route.query.tab || '')) ? String(route.query.tab) : 'inbox');
const rows = ref<TaskRow[]>([]);
const drafts = ref<DraftRow[]>([]);
const loading = ref(false);
const saving = ref(false);
const detailOpen = ref(false);
const detailTab = ref('timeline');
const detail = ref<InstanceView | null>(null);
const openedTaskId = ref('');
const startOpen = ref(false);
const resubmitOpen = ref(false);
const startFields = ref<FieldRule[]>([]);
const picks = ref<PickNode[]>([]);
const pickUsers = ref<Record<string, number | undefined>>({});
const keyword = ref('');
const hits = ref<SearchHit[]>([]);
// 字段值保住原生类型：数字/布尔/数组要原样提交，否则服务端按字段定义校验会判类型不符
const fieldValues = ref<Record<string, unknown>>({});
const editValues = ref<Record<string, unknown>>({});
const rejectOpen = ref(false);
const transferOpen = ref(false);
const addSignOpen = ref(false);
const withdrawOpen = ref(false);
const rejectComment = ref('');
const transferComment = ref('');
const transferUserId = ref<number | undefined>();
const addSignUserId = ref<number | undefined>();
const addSignComment = ref('');
const me = ref<Person | null>(null);
const people = ref<Person[]>([]);
const peopleLoading = ref(false);
// 候选名单是否真的可用（256 选人特权位决定）。未授位时接口 403，下拉退化为空。
const candidatesReady = ref(false);
const pagination = ref({
  current: 1,
  pageSize: 20,
  total: 0,
  showPageSize: true,
  pageSizeOptions: [10, 20, 50, 100],
});
const departments = ref<{ id: number; name: string }[]>([]);
const processes = ref<ProcessOption[]>([]);

/** 通用查询栏条件。四个页签共用，切页签时不重置；点「查询」后生效，重置清空。 */
const query = ref({
  processId: undefined as number | undefined,
  title: '',
  initiator: '',
  departmentId: undefined as number | undefined,
  startRange: [] as string[],
  assignee: '',
  handler: '',
  status: undefined as number | undefined,
  overdue: undefined as boolean | undefined,
});
/** 查询栏用到的流程与部门选项，首次进入时加载；部门接口失败不影响查询。 */
async function ensureQueryLookups() {
  if (!processes.value.length) {
    try {
      processes.value = (await unwrap(getApi<ProcessOption[]>('/Approval/Runtime/Processes'))) || [];
    } catch {
      processes.value = [];
    }
  }
  if (!departments.value.length) {
    try {
      departments.value = (await unwrap(getApi<{ id: number; name: string }[]>('/Approval/Runtime/Departments'))) || [];
    } catch {
      departments.value = [];
    }
  }
}
const deptSelectOptions = computed(() => departments.value.map((d) => ({ label: d.name, value: d.id })));
const queryStatusOptions = computed(() => {
  const base = [
    { label: '审批中', value: 1 },
    { label: '已通过', value: 2 },
    { label: '已驳回', value: 3 },
    { label: '已取消', value: 4 },
    { label: '已终止', value: 5 },
    { label: '待补充', value: 6 },
  ];
  if (tab.value === 'drafts') return [{ label: '草稿', value: 0 }, ...base];
  return base;
});
/** 把查询栏条件转成接口参数（空值不传）。 */
function queryParams(): Record<string, unknown> {
  const q = query.value;
  const params: Record<string, unknown> = {};
  if (q.processId) params.processId = q.processId;
  if (q.title.trim()) params.title = q.title.trim();
  if (q.initiator.trim()) params.initiator = q.initiator.trim();
  if (q.departmentId) params.departmentId = q.departmentId;
  if (q.assignee.trim()) params.assignee = q.assignee.trim();
  if (q.handler.trim()) params.handler = q.handler.trim();
  if (q.status !== undefined && q.status !== null) params.status = q.status;
  if (q.overdue !== undefined && q.overdue !== null) params.overdue = q.overdue;
  const range = q.startRange;
  if (Array.isArray(range) && range.length === 2) {
    if (range[0]) params.start = range[0];
    if (range[1]) params.end = range[1];
  }
  return params;
}
const start = ref({
  processId: undefined as number | undefined,
  proxy: false,
  subjectUserId: undefined as number | undefined,
  counselorUserId: undefined as number | undefined,
  reason: '',
});

const columns = [
  { colKey: 'title', title: '标题' },
  { colKey: 'processName', title: '流程' },
  { colKey: 'initiatorName', title: '发起人' },
  { colKey: 'startTime', title: '发起时间' },
  { colKey: 'currentNode', title: '当前节点' },
  { colKey: 'currentAssigneeText', title: '当前办理人' },
  { colKey: 'handleStatus', title: '办理状态' },
  { colKey: 'agentText', title: '归属' },
  { colKey: 'statusText', title: '任务状态' },
  { colKey: 'dueText', title: '时限' },
];
const draftColumns = [
  { colKey: 'title', title: '标题' },
  { colKey: 'processName', title: '流程' },
  { colKey: 'subjectName', title: '业务主体' },
  { colKey: 'round', title: '轮次' },
  { colKey: 'startTime', title: '发起时间' },
  { colKey: 'statusText', title: '状态' },
];
const searchColumns = [
  { colKey: 'title', title: '标题' },
  { colKey: 'value', title: '事由' },
  { colKey: 'statusText', title: '状态' },
];
const overdueOptions = [
  { label: '已逾期', value: true },
  { label: '未逾期', value: false },
];
/** 待办时限文本：逾期显示红标，到期时间只显示到分钟；无期限显示短横线。 */
function dueText(row: TaskRow) {
  if (row.isOverdue) return row.dueTime ? `已逾期（${row.dueTime.slice(0, 16)}）` : '已逾期';
  return row.kind === 1 && row.dueTime ? row.dueTime.slice(0, 16) : '-';
}
const displayRows = computed(() => (tab.value === 'drafts'
  ? drafts.value.map((row) => ({ ...row, statusText: row.status === 6 ? '待补充' : instanceStatus(row.status ?? 0), dueText: '-' }))
  : rows.value.map((row) => ({
      ...row,
      // 代办的任务归属人仍是原办理人，用「代 X 办」标出来，避免误当成自己的单
      agentText: row.agentOf && row.agentOf > 0 ? `代${row.agentOfName || row.agentOf}办` : '本人',
      statusText: taskStatus(row.status),
      dueText: dueText(row),
      startTime: row.startTime ? row.startTime.slice(0, 16) : '',
      currentNode: row.currentNode || '—',
      currentAssigneeText: row.currentAssigneeNames?.length ? row.currentAssigneeNames.join('、') : '—',
    }))));
const searchRows = computed(() => hits.value.map((hit) => ({ ...hit, statusText: instanceStatus(hit.status) })));
const meLabel = computed(() => me.value?.displayName || me.value?.name || '');
const userOptions = computed(() => people.value.map((p) => ({ label: p.displayName || p.name, value: p.id })));
/** 字段渲染组件吃的是 {id,label} 形状，和选人下拉的 {label,value} 分开维护。 */
const peopleOptions = computed(() => people.value.map((p) => ({ id: p.id, label: p.displayName || p.name })));
const deptOptions = computed(() => departments.value.map((d) => ({ id: d.id, label: d.name })));
const studentOptions = computed(() => userOptions.value.filter((p) => p.value !== me.value?.id));
const processOptions = computed(() => processes.value.map((p) => ({ label: p.name, value: p.id })));
const transferOptions = computed(() => userOptions.value.filter((p) => p.value !== activeTask.value?.assigneeId));
const openedPending = computed(() => detail.value?.tasks.find((t) => t.id === openedTaskId.value && t.status === 0));
const activeTask = computed(() => (openedPending.value?.kind === 1 ? openedPending.value : undefined));
const ccTask = computed(() => (openedPending.value?.kind === 2 ? openedPending.value : undefined));
/** 后端字段定义兜底归一化：type 缺失按 text，options 缺失按空数组。旧结构数据不会崩渲染器。 */
function normalizeField(field: Partial<FieldRule>): FieldRule {
  return {
    key: field.key || '',
    label: field.label || field.key || '',
    type: field.type || 'text',
    required: !!field.required,
    search: !!field.search,
    placeholder: field.placeholder || '',
    hint: field.hint || '',
    maxLength: field.maxLength || 0,
    min: field.min,
    max: field.max,
    options: field.options || [],
    access: field.access || 'editable',
    computed: !!field.computed,
    compute: field.compute,
    visible: field.visible,
    requiredWhen: field.requiredWhen,
    default: field.default,
    columns: field.columns || [],
  };
}
const handleFields = computed(() => {
  const nodeKey = activeTask.value?.nodeName ? activeTask.value.nodeKey : '';
  const nodes = detail.value?.nodeFields || [];
  const node = nodes.find((item) => item.nodeKey === (activeTask.value?.nodeKey || nodeKey));
  return (node?.fields || []).map(normalizeField);
});
const visibleHandleFields = computed(() => {
  const evaluated = handleRule.value;
  return handleFields.value.filter((field) => field.access !== 'hidden' && !evaluated.hidden.has(field.key));
});
const visibleStartFields = computed(() => {
  const evaluated = startRule.value;
  return startFields.value.filter(
    (field) => field.access !== 'hidden' && !evaluated.hidden.has(field.key) && field.key !== 'studentUserId' && field.key !== 'counselorUserId',
  );
});
const counselorAccess = computed(() => startFields.value.find((field) => field.key === 'counselorUserId')?.access || 'editable');

/** 发起/提交前的表达式本地预演：回填计算字段、判定显隐与条件必填（最终以服务端为准）。 */
const startRule = computed(() =>
  evaluateForm(startFields.value, fieldValues.value, {
    userId: me.value?.id ?? 0,
    subjectUserId: start.value.proxy ? start.value.subjectUserId ?? 0 : me.value?.id ?? 0,
  }),
);
const handleRule = computed(() =>
  evaluateForm(handleFields.value, editValues.value, {
    userId: detail.value?.userId ?? 0,
    subjectUserId: detail.value?.subjectUserId ?? 0,
    instanceId: Number(detail.value?.instanceId || 0),
    round: detail.value?.round ?? 0,
  }),
);
/** 计算字段在界面上的值：以本地预演结果为准（提交仍由服务端重新求值）。 */
function startValue(key: string) {
  return startRule.value.computed.has(key) ? startRule.value.values[key] : fieldValues.value[key];
}
function handleValue(key: string) {
  return handleRule.value.computed.has(key) ? handleRule.value.values[key] : editValues.value[key];
}
function startReadonly(field: FieldRule) {
  return field.access === 'readonly' || startRule.value.computed.has(field.key);
}
function handleReadonly(field: FieldRule) {
  return field.access !== 'editable' || handleRule.value.computed.has(field.key);
}
const canWithdraw = computed(() => !!detail.value && detail.value.status === 1 && detail.value.userId === me.value?.id);
const canResubmit = computed(() => !!detail.value && detail.value.status === 0 && detail.value.userId === me.value?.id);
const chart = computed(() => {
  const empty = { nodes: [] as ChartNode[], edges: [] as ChartEdge[], states: {} as Record<string, NodeMark> };
  const view = detail.value;
  if (!view?.definition) return empty;
  try {
    const parsed = JSON.parse(view.definition) as { nodes?: RawFlowNode[]; edges?: RawFlowEdge[] };
    const nodes = (parsed.nodes || []).map((node) => ({ key: node.key, type: node.type, name: node.name || node.key }));
    const edges = (parsed.edges || []).map((edge, index) => ({
      key: edge.key || `e${index + 1}`,
      from: edge.from,
      to: edge.to,
      label: edgeCaption(edge),
    }));
    return {
      nodes,
      edges,
      states: instanceMarks({
        status: view.status,
        tasks: view.tasks || [],
        history: (view.history || []).map((item) => ({ action: item.action, nodeKey: item.nodeKey })),
      }, nodes, edges),
    };
  } catch {
    return empty;
  }
});
const timeline = computed(() => {
  const view = detail.value;
  if (!view) return [];
  const names = new Map(chart.value.nodes.map((node) => [node.key, node.name]));
  const items = (view.history || []).map((item, index) => {
    let comment = item.comment || '';
    if (item.action === 'choose' && comment) comment = `走向${names.get(comment) || comment}`;
    return {
      id: `h-${index}-${item.action}`,
      time: item.createTime || '',
      actor: item.operatorName || '系统',
      action: item.action,
      actionName: item.actionName || item.action,
      node: item.nodeName || names.get(item.nodeKey || '') || '',
      comment,
      order: index,
    };
  });
  (view.tasks || []).filter((task) => task.status === 0).forEach((task, index) => {
    items.push({
      id: `t-${task.id}`,
      time: task.createTime || '',
      actor: task.assigneeName || '待定',
      action: task.kind === 2 ? 'cc-pending' : 'pending',
      actionName: task.kind === 2 ? '待阅' : '待处理',
      node: task.nodeName || names.get(task.nodeKey) || '',
      comment: '',
      order: 1000 + index,
    });
  });
  return items.sort((left, right) => {
    if (left.time && right.time && left.time !== right.time) return left.time.localeCompare(right.time);
    if (left.time && !right.time) return -1;
    if (!left.time && right.time) return 1;
    return left.order - right.order;
  });
});

function instanceStatus(status: number) {
  return ['草稿', '审批中', '已通过', '已驳回', '已取消', '已终止'][status] || String(status);
}
function taskStatus(status: number) {
  return ['待处理', '已同意', '已驳回', '已转办', '已取消', '已阅'][status] || String(status);
}
function requestId() {
  // crypto.randomUUID 只在安全上下文（HTTPS / localhost）存在；内网 http://IP 部署下必须兜底
  const c = globalThis.crypto as Crypto | undefined
  if (typeof c?.randomUUID === 'function') return c.randomUUID()
  return `r-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`
}
async function unwrap<T>(pending: Promise<ApiEnvelope<T>>) {
  const body = await pending;
  if (body.code !== 0) throw new Error(body.message || '请求失败');
  return body.data;
}
function tell(error: unknown) {
  MessagePlugin.error(error instanceof Error ? error.message : '请求失败');
}

async function loadList() {
  if (tab.value === 'search') return;
  loading.value = true;
  try {
    if (!me.value) me.value = await unwrap(getApi<Person>('/Approval/Runtime/Me'));
    const params: Record<string, unknown> = {
      pageIndex: pagination.value.current,
      pageSize: pagination.value.pageSize,
      ...queryParams(),
    };
    const path = tab.value === 'drafts'
      ? '/Approval/Runtime/Drafts'
      : tab.value === 'done'
        ? '/Approval/Runtime/Done'
        : tab.value === 'cc' ? '/Approval/Runtime/Cc' : '/Approval/Runtime/Inbox';
    const env = await getApi<(TaskRow | DraftRow)[]>(path, params);
    if (env.code !== 0) throw new Error(env.message || '请求失败');
    const list = env.data || [];
    const page = (env as unknown as { page?: { totalCount?: number } }).page;
    pagination.value.total = Number(page?.totalCount ?? list.length);
    if (tab.value === 'drafts') drafts.value = list as DraftRow[];
    else rows.value = list as TaskRow[];
  } catch (error) {
    tell(error);
  } finally {
    loading.value = false;
  }
}

/** 办理人接收待办：只写接收标记，不推进流程；成功后刷新列表的办理状态。 */
async function receiveTask(row: TaskRow) {
  if (!row.id) return;
  try {
    await unwrap(postApi('/Approval/Runtime/Receive', { taskId: row.id, requestId: requestId() }));
    MessagePlugin.success('已接收');
    await loadList();
  } catch (error) {
    tell(error);
  }
}

function onQuerySearch() {
  pagination.value.current = 1;
  if (tab.value === 'search') void runSearch();
  else void loadList();
}

function onQueryReset() {
  query.value = {
    processId: undefined,
    title: '',
    initiator: '',
    departmentId: undefined,
    startRange: [],
    assignee: '',
    handler: '',
    status: undefined,
    overdue: undefined,
  };
  pagination.value.current = 1;
  if (tab.value === 'search') {
    if (keyword.value.trim()) void runSearch();
  } else {
    void loadList();
  }
}

function onTabChange() {
  pagination.value.current = 1;
  void loadList();
}

async function reloadPeople(keyword: string) {
  peopleLoading.value = true;
  try {
    const result = await searchCandidates(keyword);
    people.value = result.rows;
    candidatesReady.value = true;
  } catch {
    // 选人需要 256 特权位：未授权时退化为空名单，由页面给出可读提示，不打断当前操作
    if (!candidatesReady.value) people.value = [];
  } finally {
    peopleLoading.value = false;
  }
}

let peopleTimer: ReturnType<typeof setTimeout> | undefined;
function onPeopleSearch(keyword: string) {
  if (peopleTimer) clearTimeout(peopleTimer);
  // 输入防抖：每敲一个字不发一次请求
  peopleTimer = setTimeout(() => { void reloadPeople(keyword); }, 250);
}

async function openTransfer() {
  await reloadPeople('');
  transferOpen.value = true;
}

async function openAddSign() {
  await reloadPeople('');
  addSignOpen.value = true;
}

function onPageChange(pageInfo: { current: number; pageSize: number }) {
  pagination.value.current = pageInfo.current;
  pagination.value.pageSize = pageInfo.pageSize;
  if (tab.value === 'search') void runSearch(true);
  else void loadList();
}

function fillEdits(view: InstanceView) {
  const current: Record<string, unknown> = {};
  try {
    const parsed = JSON.parse(view.formData || '{}') as Record<string, unknown>;
    Object.keys(parsed).forEach((key) => {
      current[key] = parsed[key] ?? '';
    });
  } catch {
    /* 表单值保持空白 */
  }
  // 缺失的字段用默认值补上，发起页和办理页都能看到设计期定义的初值
  handleFields.value.forEach((field) => {
    if (current[field.key] === undefined && field.default != null) current[field.key] = field.default;
  });
  editValues.value = current;
}
function openInstance(instanceId: string, taskId: string) {
  openedTaskId.value = taskId;
  detailTab.value = 'timeline';
  void unwrap(getApi<InstanceView>('/Approval/Runtime/View', { instanceId }))
    .then((view) => {
      detail.value = view;
      fillEdits(view);
      detailOpen.value = true;
    })
    .catch(tell);
}
function onRow(context: RowEventContext<TableRowData>) {
  const row = context.row as TaskRow;
  openInstance(row.instanceId, row.id || '');
}
function onSearchRow(context: RowEventContext<TableRowData>) {
  const row = context.row as SearchHit;
  openInstance(row.instanceId, '');
}
async function runSearch(keepPage = false) {
  if (!keyword.value.trim()) {
    MessagePlugin.warning('请填写事由关键字');
    return;
  }
  if (!keepPage) pagination.value.current = 1;
  loading.value = true;
  try {
    const env = await getApi<SearchHit[]>('/Approval/Runtime/Search', {
      field: 'reason',
      keyword: keyword.value.trim(),
      pageIndex: pagination.value.current,
      pageSize: pagination.value.pageSize,
      ...queryParams(),
    });
    if (env.code !== 0) throw new Error(env.message || '请求失败');
    hits.value = env.data || [];
    const page = (env as unknown as { page?: { totalCount?: number } }).page;
    pagination.value.total = Number(page?.totalCount ?? hits.value.length);
  } catch (error) {
    tell(error);
  } finally {
    loading.value = false;
  }
}
function editablePayload() {
  const data: Record<string, unknown> = {};
  visibleHandleFields.value
    .filter((field) => field.access === 'editable' && !handleRule.value.computed.has(field.key))
    .forEach((field) => {
      data[field.key] = editValues.value[field.key] ?? '';
    });
  return JSON.stringify(data);
}

/** 前端必填拦截。服务端仍会再校验一遍，这里只是让用户少跑一趟；required 按表达式求值后的结果收窄。 */
function missingRequired(fields: FieldRule[], values: Record<string, unknown>, requiredKeys?: Set<string>) {
  return fields.find((field) => {
    if (!field.required || field.access === 'readonly') return false;
    if (requiredKeys && !requiredKeys.has(field.key)) return false;
    const value = values[field.key];
    if (value == null || value === '') return true;
    if (Array.isArray(value)) return value.length === 0;
    return false;
  });
}

async function refreshDetail() {
  if (!detail.value) return;
  detail.value = await unwrap(getApi<InstanceView>('/Approval/Runtime/View', { instanceId: detail.value.instanceId }));
  fillEdits(detail.value);
  await loadList();
}
function onProcessChange() {
  void loadStartFields(start.value.processId).catch(tell);
}

async function agree() {
  if (!detail.value || !activeTask.value) return;
  const missing = missingRequired(visibleHandleFields.value, editValues.value, handleRule.value.required);
  if (missing) {
    MessagePlugin.warning(`请填写${missing.label}`);
    return;
  }
  try {
    await unwrap(postApi('/Approval/Runtime/Agree', {
      taskId: activeTask.value.id,
      comment: '同意',
      data: editablePayload(),
      requestId: requestId(),
      instanceVersion: detail.value.version,
    }));
    MessagePlugin.success('已同意');
    await refreshDetail();
  } catch (error) {
    tell(error);
  }
}

async function reject() {
  if (!detail.value || !activeTask.value) return;
  if (!rejectComment.value.trim()) {
    MessagePlugin.warning('驳回意见必填');
    return;
  }
  try {
    await unwrap(postApi('/Approval/Runtime/Reject', {
      taskId: activeTask.value.id,
      comment: rejectComment.value,
      data: editablePayload(),
      requestId: requestId(),
      instanceVersion: detail.value.version,
    }));
    rejectOpen.value = false;
    rejectComment.value = '';
    MessagePlugin.success('已驳回');
    await refreshDetail();
  } catch (error) {
    tell(error);
  }
}

async function transfer() {
  if (!detail.value || !activeTask.value || !transferUserId.value) {
    MessagePlugin.warning('请选择转办对象');
    return;
  }
  try {
    await unwrap(postApi('/Approval/Runtime/Transfer', {
      taskId: activeTask.value.id,
      targetUserId: transferUserId.value,
      comment: transferComment.value,
      requestId: requestId(),
      instanceVersion: detail.value.version,
    }));
    transferOpen.value = false;
    MessagePlugin.success('已转办');
    await refreshDetail();
  } catch (error) {
    tell(error);
  }
}

async function loadStartFields(processId?: number) {
  if (!processId) {
    startFields.value = [];
    return;
  }
  const form = await unwrap(getApi<{ fields: Partial<FieldRule>[]; picks?: PickNode[] }>('/Approval/Runtime/StartForm', { processId }));
  startFields.value = (form?.fields || []).map(normalizeField);
  picks.value = form?.picks || [];
  const nextPicks: Record<string, number | undefined> = {};
  picks.value.forEach((pick) => {
    nextPicks[pick.nodeKey] = pickUsers.value[pick.nodeKey];
  });
  pickUsers.value = nextPicks;
  const next: Record<string, unknown> = {};
  startFields.value.forEach((field) => {
    const kept = fieldValues.value[field.key];
    // 换流程时保留同名同类型的旧值，其余用字段默认值起手
    if (kept !== undefined && kept !== '') next[field.key] = kept;
    else if (field.default != null) next[field.key] = field.default;
    else next[field.key] = '';
  });
  fieldValues.value = next;
}
async function openStart() {
  try {
    me.value = await unwrap(getApi<Person>('/Approval/Runtime/Me'));
    processes.value = (await unwrap(getApi<ProcessOption[]>('/Approval/Runtime/Processes'))) || [];
  } catch (error) {
    tell(error);
    return;
  }
  // 选人是特权位（256）：没授位的普通用户只是不能代发起/选辅导员/自选办理人，本人发起不受影响，不能连坐
  // 名单改走服务端关键字检索 + 分页（pageIndex/pageSize），不再一次拉全量用户目录
  try {
    const result = await searchCandidates('');
    people.value = result.rows;
    candidatesReady.value = true;
  } catch {
    people.value = [];
    candidatesReady.value = false;
  }
  // 部门只给「部门」类型字段的选项用，权限失配时退化为空列表，不拦发起
  try {
    departments.value = (await unwrap(getApi<{ id: number; name: string }[]>('/Approval/Runtime/Departments'))) || [];
  } catch {
    departments.value = [];
  }
  start.value = {
    processId: processes.value[0]?.id,
    proxy: false,
    subjectUserId: undefined,
    counselorUserId: undefined,
    reason: '',
  };
  fieldValues.value = {};
  pickUsers.value = {};
  picks.value = [];
  await loadStartFields(start.value.processId);
  startOpen.value = true;
}
function startPayload(studentId: number) {
  const data: Record<string, unknown> = { studentUserId: studentId };
  if (counselorAccess.value !== 'hidden' && start.value.counselorUserId) data.counselorUserId = start.value.counselorUserId;
  visibleStartFields.value.forEach((field) => {
    if (field.access === 'readonly' || startRule.value.computed.has(field.key)) return;
    data[field.key] = fieldValues.value[field.key] ?? '';
  });
  return JSON.stringify(data);
}

async function submitStart() {
  const studentId = start.value.proxy ? start.value.subjectUserId : me.value?.id;
  const needCounselor = startFields.value.some((field) => field.key === 'counselorUserId' && field.access !== 'hidden');
  if (!start.value.processId || !studentId || (needCounselor && !start.value.counselorUserId)) {
    MessagePlugin.warning(start.value.proxy ? '代发起必须选择学生和该生辅导员' : '请选择该生辅导员');
    return;
  }
  const missingPick = picks.value.find((pick) => !pickUsers.value[pick.nodeKey]);
  if (missingPick) {
    MessagePlugin.warning(`请为「${missingPick.name || '发起人自选'}」选择办理人`);
    return;
  }
  if (start.value.proxy && studentId === me.value?.id) {
    MessagePlugin.warning('代发起不能选择自己');
    return;
  }
  // 需要选人（代发起 / 辅导员 / 自选办理人）但选人接口不可用（缺 256 特权位）时给出可读提示
  if ((start.value.proxy || needCounselor || picks.value.length > 0) && !people.value.length) {
    MessagePlugin.warning('选人名单不可用：办理人选择需要「选人」权限，请联系管理员');
    return;
  }
  const missingField = missingRequired(visibleStartFields.value, startRule.value.values, startRule.value.required);
  if (missingField) {
    MessagePlugin.warning(`请填写${missingField.label}`);
    return;
  }
  saving.value = true;
  try {
    const assigneePicks = picks.value.length
      ? JSON.stringify(Object.fromEntries(picks.value.map((pick) => [pick.nodeKey, pickUsers.value[pick.nodeKey]])))
      : undefined;
    await unwrap(postApi('/Approval/Runtime/Start', {
      processId: start.value.processId,
      proxy: start.value.proxy,
      subjectUserId: start.value.proxy ? studentId : 0,
      data: startPayload(studentId),
      assigneePicks,
      requestId: requestId(),
    }));
    startOpen.value = false;
    MessagePlugin.success('已提交');
    tab.value = 'inbox';
    await loadList();
  } catch (error) {
    tell(error);
  } finally {
    saving.value = false;
  }
}

async function markRead() {
  if (!detail.value || !ccTask.value) return;
  try {
    await unwrap(postApi('/Approval/Runtime/Read', {
      taskId: ccTask.value.id,
      requestId: requestId(),
    }));
    MessagePlugin.success('已阅');
    await refreshDetail();
  } catch (error) {
    tell(error);
  }
}

async function addSign() {
  if (!detail.value || !activeTask.value || !addSignUserId.value) {
    MessagePlugin.warning('请选择加签人');
    return;
  }
  try {
    await unwrap(postApi('/Approval/Runtime/AddSign', {
      taskId: activeTask.value.id,
      targetUserId: addSignUserId.value,
      comment: addSignComment.value,
      requestId: requestId(),
      instanceVersion: detail.value.version,
    }));
    addSignOpen.value = false;
    MessagePlugin.success('已加签');
    await refreshDetail();
  } catch (error) {
    tell(error);
  }
}

async function withdraw() {
  if (!detail.value) return;
  try {
    await unwrap(postApi('/Approval/Runtime/Withdraw', {
      instanceId: detail.value.instanceId,
      reason: '撤回',
      requestId: requestId(),
      instanceVersion: detail.value.version,
    }));
    withdrawOpen.value = false;
    MessagePlugin.success('已撤回');
    detailOpen.value = false;
    tab.value = 'drafts';
    await loadList();
  } catch (error) {
    tell(error);
  }
}
async function openResubmit() {
  if (!detail.value) return;
  try {
    fieldValues.value = { ...editValues.value };
    await loadStartFields(detail.value.processId);
    visibleStartFields.value.forEach((field) => {
      if (editValues.value[field.key] != null) fieldValues.value[field.key] = editValues.value[field.key];
    });
    resubmitOpen.value = true;
  } catch (error) {
    tell(error);
  }
}
async function submitResubmit() {
  if (!detail.value) return;
  const missingField = missingRequired(visibleStartFields.value, startRule.value.values, startRule.value.required);
  if (missingField) {
    MessagePlugin.warning(`请填写${missingField.label}`);
    return;
  }
  saving.value = true;
  try {
    const data: Record<string, unknown> = {};
    visibleStartFields.value.forEach((field) => {
      if (field.access === 'readonly' || startRule.value.computed.has(field.key)) return;
      data[field.key] = fieldValues.value[field.key] ?? '';
    });
    await unwrap(postApi('/Approval/Runtime/Resubmit', {
      instanceId: detail.value.instanceId,
      data: JSON.stringify(data),
      requestId: requestId(),
      instanceVersion: detail.value.version,
    }));
    resubmitOpen.value = false;
    detailOpen.value = false;
    MessagePlugin.success('已重新提交');
    tab.value = 'inbox';
    await loadList();
  } catch (error) {
    tell(error);
  } finally {
    saving.value = false;
  }
}

onMounted(async () => {
  await ensureQueryLookups();
  await loadList();
});
</script>

<style scoped>
.block-title { margin: 16px 0 8px; }
.agent-banner { margin-bottom: 12px; }
.actions { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 16px; }
.gap { margin-top: 12px; }
.search-bar { display: flex; gap: 8px; margin: 12px 0; max-width: 480px; }
.query-bar { margin: 12px 0 4px; row-gap: 8px; }
.detail-tabs { margin-top: 16px; }
.hint { margin: 8px 0; color: var(--td-text-color-secondary); }
.timeline { list-style: none; margin: 8px 0 0; padding: 0 0 0 4px; }
.tl-item { position: relative; margin: 0; padding: 0 0 16px 18px; border-left: 2px solid #dcdcdc; }
.tl-item::before { content: ''; position: absolute; left: -5px; top: 4px; width: 8px; height: 8px; border-radius: 50%; background: #0052d9; }
.tl-time { color: #8a8a8a; font-size: 12px; }
.tl-title { font-weight: 600; margin-top: 2px; }
.tl-node, .tl-comment { color: #5e6670; margin-top: 2px; }
.field-cell { width: 100%; }
.field-hint { color: var(--td-text-color-placeholder); font-size: 12px; margin-top: 2px; line-height: 1.5; }
</style>
