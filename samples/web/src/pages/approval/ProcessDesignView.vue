<template>
  <t-card title="流程设计" :bordered="false">
    <p class="hint">可增删和调整节点、连线、排他条件、办理人规则和字段权限。保存草稿和发布都走服务端校验，错误显示在编辑区。</p>
    <t-table row-key="id" :data="processes" :columns="columns" :loading="loading" hover>
      <template #op="{ row }">
        <t-space>
          <t-link theme="primary" @click="open(row)">设计</t-link>
          <t-link theme="default" @click="openAdmins(row)">流程管理</t-link>
        </t-space>
      </template>
    </t-table>

    <t-drawer v-model:visible="openEditor" :header="currentName" size="1100px" :close-btn="true">
      <t-alert v-if="errorText" theme="error" class="gap" :close="true" @close="errorText = ''">{{ errorText }}</t-alert>
      <p class="hint">拖拽节点调整位置（随草稿保存）。点节点打开属性，点连线改条件。Ctrl+Z 撤销，Ctrl+Shift+Z 重做。</p>
      <div class="toolbar">
        <t-button size="small" variant="outline" @click="addNode('approve')">添加审批</t-button>
        <t-button size="small" variant="outline" @click="addNode('cc')">添加抄送</t-button>
        <t-button size="small" variant="outline" @click="addExclusive">添加排他网关</t-button>
        <t-button size="small" variant="outline" @click="addParallel">添加成对并行</t-button>
        <t-button size="small" variant="outline" @click="addNode('end')">添加结束</t-button>
        <t-button size="small" variant="outline" @click="addNode('start')">添加开始</t-button>
        <t-button size="small" variant="outline" @click="addEdge">添加连线</t-button>
        <t-button size="small" variant="outline" @click="duplicateNode">复制选中节点</t-button>
        <t-button size="small" variant="outline" :disabled="!canUndo" @click="undo">撤销</t-button>
        <t-button size="small" variant="outline" :disabled="!canRedo" @click="redo">重做</t-button>
        <t-button size="small" variant="outline" :loading="checking" @click="checkNow">校验</t-button>
        <t-button size="small" variant="outline" @click="previewOpen = true">预览办理人</t-button>
        <t-button v-if="hasLayout" size="small" variant="text" theme="danger" @click="clearLayout">重置布局</t-button>
      </div>
      <t-alert v-if="checkResult" :theme="checkResult.valid ? 'success' : 'warning'" class="gap" :close="true" @close="checkResult = null">
        <template v-if="checkResult.valid">校验通过，可以保存或发布。</template>
        <ul v-else class="check-list" data-check-errors>
          <li v-for="(item, index) in checkResult.errors" :key="index" class="check-item" @click="jumpToError(item)">
            <t-tag size="small" :theme="item.scope === 'node' ? 'primary' : item.scope === 'edge' ? 'warning' : 'danger'">
              {{ item.scope === 'node' ? `节点 ${item.key || '未命名'}` : item.scope === 'edge' ? `连线 ${item.key}` : '整体' }}
            </t-tag>
            {{ item.message }}
          </li>
        </ul>
      </t-alert>
      <flow-chart
        ref="chartRef"
        :nodes="chartNodes"
        :edges="chartEdges"
        :selected="selectedKey"
        :selected-edge="edgeKey"
        :layout="nodeLayout"
        draggable
        zoomable
        guide
        canvas-max-height="560px"
        @node-move="onNodeMove"
        @quick-add="onQuickAdd"
        @select="select"
        @select-edge="openEdge"
      />
      <div class="compact">
        <t-select v-model="selectedKey" :options="nodeKeyOptions" placeholder="编辑节点" clearable @change="onPickNode" />
        <t-select v-model="edgeKey" :options="edgeKeyOptions" placeholder="编辑连线" clearable @change="onPickEdge" />
      </div>
      <template #footer>
        <div class="actions">
          <t-button theme="primary" :loading="saving" @click="save">保存草稿</t-button>
          <t-button theme="success" :loading="saving" @click="publish">发布</t-button>
        </div>
      </template>
    </t-drawer>

    <t-drawer v-model:visible="nodeEditorOpen" :header="selected ? `节点 ${selected.name}` : '节点'" size="480px" :footer="false" :close-btn="true">
      <template v-if="selected">
        <t-form label-width="108px">
          <t-form-item label="名称"><t-input v-model="selected.name" /></t-form-item>
          <t-form-item label="类型">
            <t-select v-model="selected.type" :options="typeOptions" />
          </t-form-item>
          <t-form-item v-if="selected.type === 'approve'" label="处理方式">
            <t-radio-group v-model="selected.mode">
              <t-radio value="any">或签</t-radio>
              <t-radio value="all">会签</t-radio>
              <t-radio value="sequential">依次审批</t-radio>
            </t-radio-group>
          </t-form-item>
          <template v-if="selected.type === 'approve' || selected.type === 'cc'">
            <t-form-item label="办理人规则">
              <t-select v-model="selected.assignee.type" :options="assigneeOptions" />
            </t-form-item>
            <t-form-item v-if="selected.assignee.type === 'user'" label="指定成员">
              <t-select v-model="selected.assignee.userIds" multiple :options="userOptions" placeholder="选择用户" />
            </t-form-item>
            <t-form-item v-if="selected.assignee.type === 'role' || selected.assignee.type === 'roleDept'" label="角色">
              <t-select v-model="selected.assignee.roleIds" multiple :options="roleOptions" placeholder="选择角色" />
            </t-form-item>
            <t-form-item v-if="selected.assignee.type === 'deptManager'" label="上溯层级">
              <t-input v-model="selected.assignee.level" />
            </t-form-item>
            <t-form-item v-if="selected.assignee.type === 'deptMember' || selected.assignee.type === 'roleDept'" label="部门">
              <t-select v-model="selected.assignee.departmentId" :options="deptOptions" placeholder="选择部门" />
            </t-form-item>
            <t-form-item v-if="selected.assignee.type === 'formContact' || selected.assignee.type === 'subjectCounselor'" label="表单字段">
              <t-select v-model="selected.assignee.field" :options="fieldOptions" placeholder="联系人字段" />
            </t-form-item>
            <t-form-item v-if="selected.assignee.type === 'expression'" label="办理人表达式">
              <t-textarea v-model="selected.assignee.expr" autosize placeholder="表达式返回用户编号，例如 approverId 或 [approverId, deputyId]" />
              <div class="hint">纯表达式，不能查库；数字、编号数组或逗号分隔编号串都认。</div>
            </t-form-item>
          </template>
          <t-form-item v-if="selected.type === 'approve'" label="办理时限">
            <t-input v-model="selected.timeoutMinutes" placeholder="分钟；0 沿用流程默认，-1 不限时" />
            <div class="hint">超时仅做逾期提醒与标记，不自动通过或驳回。</div>
          </t-form-item>
        </t-form>
        <h4 class="block-title">字段权限</h4>
        <t-table row-key="key" :data="selected.fields" :columns="fieldColumns" size="small">
          <template #access="{ row }">
            <t-select v-model="row.access" :options="accessOptions" />
          </template>
        </t-table>
        <div class="row-actions">
          <button type="button" class="text-btn" :data-name="selected.name" data-action="up" @click="move(selected.key, -1)">上移</button>
          <button type="button" class="text-btn" :data-name="selected.name" data-action="down" @click="move(selected.key, 1)">下移</button>
          <button type="button" class="text-btn danger" :data-name="selected.name" data-action="remove" @click="removeNode(selected.key)">移除</button>
        </div>
      </template>
    </t-drawer>

    <t-dialog v-model:visible="edgeEditorOpen" header="连线" :footer="false" width="560px">
      <template v-if="selectedEdge">
        <div data-edge-editor>
        <t-form label-width="96px">
          <t-form-item label="从"><t-select v-model="selectedEdge.from" :options="nodeKeyOptions" /></t-form-item>
          <t-form-item label="到"><t-select v-model="selectedEdge.to" :options="nodeKeyOptions" /></t-form-item>
          <template v-if="edgeFromExclusive">
            <t-form-item label="默认出线"><t-checkbox v-model="selectedEdge.isDefault">其他条件都不成立时走这条</t-checkbox></t-form-item>
            <template v-if="!selectedEdge.isDefault">
              <t-form-item label="条件写法">
                <t-radio-group v-model="selectedEdge.logic" @change="onLogicChange">
                  <t-radio value="single">单条件</t-radio>
                  <t-radio value="and">全部满足（且）</t-radio>
                  <t-radio value="or">任一满足（或）</t-radio>
                  <t-radio value="expr">表达式</t-radio>
                </t-radio-group>
              </t-form-item>
              <template v-if="selectedEdge.logic === 'expr'">
                <t-form-item label="表达式">
                  <t-textarea v-model="selectedEdge.expr" autosize placeholder="例如 days >= 3 && leaveType == 'personal'" />
                  <div class="hint">可引用表单字段与 applicant / initiator / instance；支持 IF、AND、OR、INCLUDES、DAYS、SUM 等函数。</div>
                </t-form-item>
              </template>
              <template v-else-if="selectedEdge.logic === 'single'">
                <t-form-item label="表单字段">
                  <t-select v-model="selectedEdge.field" :options="fieldOptions" placeholder="选择流程表单字段" />
                </t-form-item>
                <t-form-item label="比较"><t-select v-model="selectedEdge.op" :options="opOptions" /></t-form-item>
                <t-form-item label="比较值">
                  <t-input v-model="selectedEdge.value" :placeholder="selectedEdge.op === 'in' ? '多个值用逗号分隔' : '例如 3 或 病假'" />
                </t-form-item>
              </template>
              <template v-else>
                <t-form-item label="子条件">
                  <div class="cond-list">
                    <div v-for="(item, index) in selectedEdge.items" :key="index" class="cond-line">
                      <t-select v-model="item.field" :options="fieldOptions" placeholder="字段" class="cond-field" />
                      <t-select v-model="item.op" :options="opOptions" class="cond-op" />
                      <t-input v-model="item.value" :placeholder="item.op === 'in' ? '逗号分隔' : '比较值'" class="cond-value" />
                      <button type="button" class="text-btn danger" @click="removeItem(index)">移除</button>
                    </div>
                    <t-button size="small" variant="outline" @click="addItem">添加子条件</t-button>
                  </div>
                </t-form-item>
              </template>
              <t-form-item label="优先级"><t-input v-model="selectedEdge.priority" /></t-form-item>
            </template>
            <p class="hint" data-edge-label>连线上显示：{{ edgePreview || '（未写条件）' }}</p>
          </template>
          <p v-else class="hint">条件只写在排他网关的出线上。先把起点改成排他网关，再选表单字段。</p>
        </t-form>
        <div class="actions">
          <t-button theme="primary" @click="edgeEditorOpen = false">完成</t-button>
          <t-button theme="danger" variant="outline" @click="removeEdge(selectedEdge.key)">移除</t-button>
        </div>
        </div>
      </template>
    </t-dialog>

    <t-dialog v-model:visible="previewOpen" header="预览办理人" width="640px" :footer="false">
      <p class="hint">选一名模拟申请人试算各节点办理人。deptManager / roleDept / 部门成员这类规则当场看结果，不用发布后再验证。formContact 和该生辅导员需要表单值。</p>
      <t-form label-width="96px">
        <t-form-item label="模拟申请人">
          <t-select v-model="previewApplicant" :options="userOptions" placeholder="选择用户" filterable />
        </t-form-item>
        <t-form-item label="辅导员编号">
          <t-input v-model="previewCounselor" placeholder="counselorUserId，可留空" />
        </t-form-item>
        <t-form-item label="联系人编号">
          <t-input v-model="previewContact" placeholder="表单内联系人字段值（用户编号），可留空" />
        </t-form-item>
        <t-form-item label="表单值">
          <t-textarea v-model="previewFormJson" autosize placeholder='表达式办理人/条件用到的字段，例如 {"approverId": 2, "days": 5}' />
          <div class="hint">可留空；用于试算表达式办理人与表达式条件里的字段值。</div>
        </t-form-item>
        <div class="actions">
          <t-button theme="primary" :loading="previewing" :disabled="!previewApplicant" @click="runPreview">试算</t-button>
        </div>
      </t-form>
      <div v-if="previewRows.length" class="preview-list" data-assignee-preview>
        <div v-for="row in previewRows" :key="row.nodeKey" class="preview-node" :class="{ 'preview-warn': !!row.warning }">
          <div class="preview-head">
            <span class="preview-name">{{ row.nodeName }}</span>
            <t-tag size="small" variant="light">{{ row.type === 'approve' ? '审批' : '抄送' }}</t-tag>
            <span v-if="row.warning" class="preview-warning">{{ row.warning }}</span>
          </div>
          <div class="preview-users">
            <t-tag v-for="person in row.users" :key="person.id" size="small">{{ person.name }}</t-tag>
            <span v-if="!row.users.length && !row.warning" class="preview-empty">（无人）</span>
          </div>
        </div>
      </div>
    </t-dialog>

    <t-drawer v-model:visible="adminOpen" :header="`流程管理 · ${adminProcessName}`" size="720px" :footer="false" :close-btn="true">
      <t-alert theme="info" :close="false" class="gap">
        配置谁能在流程列表看到本流程的单据。规则按用户 / 角色 / 部门命中后取并集；未配置任何规则时，默认仅本人（发起或参与审批）可见。
      </t-alert>
      <t-form label-width="96px" class="admin-form">
        <t-form-item label="授权主体">
          <t-select v-model="adminForm.subjectType" :options="subjectTypeOptions" style="width: 120px" />
          <t-select
            v-model="adminForm.subjectId"
            :options="subjectOptions"
            filterable
            clearable
            placeholder="选择主体"
            style="width: 220px; margin-left: 8px"
          />
        </t-form-item>
        <t-form-item label="数据范围">
          <t-select v-model="adminForm.dataScope" :options="scopeOptions" style="width: 220px" />
        </t-form-item>
        <t-form-item v-if="adminForm.dataScope === 5" label="指定部门">
          <t-select v-model="adminForm.departmentIds" :options="deptOptions" multiple filterable placeholder="选择部门" style="width: 100%" />
        </t-form-item>
        <t-form-item>
          <t-button theme="primary" :loading="adminSaving" @click="saveAdmin">添加规则</t-button>
        </t-form-item>
      </t-form>
      <t-table row-key="id" :data="adminRules" :columns="adminColumns" size="small">
        <template #subject="{ row }">
          <span>{{ row.subjectTypeName }} · {{ row.subjectName }}</span>
        </template>
        <template #scope="{ row }">
          <span>{{ row.dataScopeName }}<template v-if="row.departmentNames?.length">（{{ row.departmentNames.join('、') }}）</template></span>
        </template>
        <template #op="{ row }">
          <t-link theme="danger" @click="removeAdmin(row)">删除</t-link>
        </template>
        <template #empty><span>尚未配置，默认仅本人可见</span></template>
      </t-table>
    </t-drawer>
  </t-card>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { getApi, postApi, type ApiEnvelope } from '@/api/http';
import FlowChart from './FlowChart.vue';
import { edgeCaption, type ChartEdge, type ChartNode, type NodeLayout } from './flowChart';

defineProps<{ area?: string; controller?: string; title?: string }>();

interface ProcessRow { id: number; code: string; name: string; publishedVersion?: number; categoryName?: string }
interface Named { id: number; name: string }
interface FormField { key: string; label: string }
interface FieldRule { key: string; access: string }
interface AssigneeRow { type: string; userIds: number[]; roleIds: number[]; level: string; departmentId?: number; field: string; expr?: string }
interface NodeRow { key: string; type: string; name: string; mode: string; assignee: AssigneeRow; fields: FieldRule[]; timeoutMinutes: string }
/** 组合条件的一个子项。设计页只做单层 and/or，嵌套由服务端允许但界面不暴露，避免图例过长。 */
interface ConditionItem { field: string; op: string; value: string }
interface EdgeRow {
  key: string; from: string; to: string; sort: number; isDefault: boolean; priority: string;
  /** single：单条件；and/or：多子条件；expr：表达式。 */
  logic: string;
  field: string; op: string; value: string;
  items: ConditionItem[];
  /** 表达式条件文本（logic === 'expr' 时生效），与结构化条件二选一。 */
  expr: string;
}
interface NodeRow { key: string; type: string; name: string; mode: string; assignee: AssigneeRow; fields: FieldRule[]; timeoutMinutes: string }
/** 组合条件的一个子项。设计页只做单层 and/or，嵌套由服务端允许但界面不暴露，避免图例过长。 */
interface ConditionItem { field: string; op: string; value: string }
interface CategoryGroup { name: string; processes?: { code: string }[] }
interface RawNode {
  key: string; type: string; name: string; mode?: string; timeoutMinutes?: number;
  assignee?: { type?: string; userIds?: number[]; roleIds?: number[]; level?: number; departmentId?: number; field?: string; expr?: string };
  fields?: { key: string; access: string }[];
}
interface RawCondition {
  logic?: string; field?: string; var?: string; op?: string; value?: unknown; items?: RawCondition[]; expr?: string;
}
interface RawEdge {
  key?: string; from: string; to: string; sort?: number; default?: boolean; priority?: number;
  condition?: RawCondition;
}
interface DesignBody {
  id: number; name: string; definition?: string; publishedVersion?: number;
  formFields?: FormField[]; users?: Named[]; roles?: Named[]; departments?: Named[];
}
/** 校验接口的错误条目：scope 定位 graph/node/edge。 */
interface CheckError { scope: string; key: string; message: string }
interface CheckResult { valid: boolean; errors: CheckError[] }
/** 试算结果的一行。 */
interface PreviewRow {
  nodeKey: string; nodeName: string; type: string; assigneeType?: string;
  warning?: string | null;
  users: { id: number; name: string }[];
}

const processes = ref<ProcessRow[]>([]);
const nodes = ref<NodeRow[]>([]);
const edges = ref<EdgeRow[]>([]);
const formFields = ref<FormField[]>([]);
const users = ref<Named[]>([]);
const roles = ref<Named[]>([]);
const departments = ref<Named[]>([]);
const currentId = ref(0);
const currentName = ref('流程');
const selectedKey = ref('');
const edgeKey = ref('');
const nodeEditorOpen = ref(false);
const edgeEditorOpen = ref(false);
const loading = ref(false);
const saving = ref(false);
const openEditor = ref(false);
const errorText = ref('');
/** 手动布局：节点键 → 坐标。保存草稿时写进 definition.layout，运行时忽略。 */
const nodeLayout = ref<NodeLayout>({});
/** 编辑快照栈（撤销/重做）。快照只存 nodes/edges/layout 三元组，loadGraph 时清空。 */
const undoStack: Array<{ nodes: NodeRow[]; edges: EdgeRow[]; layout: NodeLayout }> = [];
const redoStack: Array<{ nodes: NodeRow[]; edges: EdgeRow[]; layout: NodeLayout }> = [];
const UNDO_LIMIT = 30;
/** 即时校验结果。 */
const checkResult = ref<CheckResult | null>(null);
const checking = ref(false);
/** 办理人试算。 */
const previewOpen = ref(false);
const previewApplicant = ref<number | undefined>();
const previewCounselor = ref('');
const previewContact = ref('');
/** 试算时的模拟表单值（JSON），供表达式办理人/条件取字段值；留空按无表单值。 */
const previewFormJson = ref('');
const previewing = ref(false);
const previewRows = ref<PreviewRow[]>([]);
const chartRef = ref<InstanceType<typeof FlowChart> | null>(null);

const columns = [
  { colKey: 'categoryName', title: '分类' },
  { colKey: 'name', title: '名称' },
  { colKey: 'code', title: '编码' },
  { colKey: 'publishedVersion', title: '已发布版本' },
  { colKey: 'op', title: '操作', cell: 'op' },
];
const fieldColumns = [
  { colKey: 'key', title: '字段' },
  { colKey: 'access', title: '权限', cell: 'access' },
];
const typeOptions = [
  { label: '开始', value: 'start' },
  { label: '审批', value: 'approve' },
  { label: '抄送', value: 'cc' },
  { label: '排他网关', value: 'exclusive' },
  { label: '并行网关', value: 'parallel' },
  { label: '结束', value: 'end' },
];
const assigneeOptions = [
  { label: '指定成员', value: 'user' },
  { label: '指定角色', value: 'role' },
  { label: '部门负责人', value: 'deptManager' },
  { label: '相对申请人', value: 'applicant' },
  { label: '发起人', value: 'initiator' },
  { label: '指定部门成员', value: 'deptMember' },
  { label: '该生辅导员', value: 'subjectCounselor' },
  { label: '发起人自选', value: 'starterPick' },
  { label: '表单内联系人', value: 'formContact' },
  { label: '角色与部门交集', value: 'roleDept' },
  { label: '表达式办理人', value: 'expression' },
];
const accessOptions = [
  { label: '可编辑', value: 'editable' },
  { label: '只读', value: 'readonly' },
  { label: '隐藏', value: 'hidden' },
];
const opOptions = [
  { label: '等于', value: 'eq' },
  { label: '不等于', value: 'ne' },
  { label: '大于', value: 'gt' },
  { label: '大于等于', value: 'ge' },
  { label: '小于', value: 'lt' },
  { label: '小于等于', value: 'le' },
  { label: '属于', value: 'in' },
];

const selected = computed(() => nodes.value.find((node) => node.key === selectedKey.value));
const userOptions = computed(() => users.value.map((item) => ({ label: item.name, value: item.id })));
const roleOptions = computed(() => roles.value.map((item) => ({ label: item.name, value: item.id })));
const deptOptions = computed(() => departments.value.map((item) => ({ label: item.name, value: item.id })));
const fieldOptions = computed(() => formFields.value.map((item) => ({ label: item.label || item.key, value: item.key })));
const selectedEdge = computed(() => edges.value.find((edge) => edge.key === edgeKey.value));
const edgeFromExclusive = computed(() => nodes.value.find((node) => node.key === selectedEdge.value?.from)?.type === 'exclusive');
const edgePreview = computed(() => (selectedEdge.value ? edgeCaption(selectedEdge.value) : ''));
const nodeKeyOptions = computed(() => nodes.value.map((node) => ({ label: node.name || node.key, value: node.key })));
const edgeKeyOptions = computed(() => edges.value.map((edge) => ({
  label: `${nodeName(edge.from)} → ${nodeName(edge.to)}${edgeCaption(edge) ? `（${edgeCaption(edge)}）` : ''}`,
  value: edge.key,
})));
const chartNodes = computed<ChartNode[]>(() => nodes.value.map((node) => ({ key: node.key, type: node.type, name: node.name || node.key })));
const chartEdges = computed<ChartEdge[]>(() => edges.value.map((edge) => ({
  key: edge.key,
  from: edge.from,
  to: edge.to,
  label: edgeCaption(edge),
})));

function nodeName(key: string) {
  return nodes.value.find((node) => node.key === key)?.name || key;
}
function blankAssignee(): AssigneeRow {
  return { type: 'applicant', userIds: [], roleIds: [], level: '1', departmentId: undefined, field: '', expr: '' };
}
function withFields(existing?: { key: string; access: string }[]): FieldRule[] {
  return formFields.value.map((field) => ({
    key: field.key,
    access: existing?.find((item) => item.key === field.key)?.access || 'editable',
  }));
}
function nextKey(prefix: string) {
  let n = nodes.value.length + edges.value.length + 1;
  let key = prefix + n;
  const used = new Set([...nodes.value.map((node) => node.key), ...edges.value.map((edge) => edge.key)]);
  while (used.has(key)) {
    n += 1;
    key = prefix + n;
  }
  return key;
}
function makeNode(type: string, name: string): NodeRow {
  return { key: nextKey(type === 'start' ? 's' : 'n'), type, name, mode: 'any', assignee: blankAssignee(), fields: withFields(), timeoutMinutes: '0' };
}
function blankEdge(from: string, to: string, extra: Partial<EdgeRow> = {}): EdgeRow {
  return {
    key: nextKey('e'),
    from,
    to,
    sort: edges.value.length + 1,
    isDefault: false,
    priority: '0',
    logic: 'single',
    field: '',
    op: 'eq',
    value: '',
    items: [],
    expr: '',
    ...extra,
  };
}
/** 切换条件写法时补齐默认子项，避免「且/或」下编辑器空着无从入手。 */
function onLogicChange(value: unknown) {
  const edge = selectedEdge.value;
  if (!edge) return;
  const logic = String(value || 'single');
  edge.logic = logic;
  if (logic === 'expr') return;
  if (logic !== 'single' && !edge.items.length) {
    edge.items.push({ field: edge.field || '', op: edge.op || 'eq', value: edge.value || '' });
    edge.items.push({ field: '', op: 'eq', value: '' });
  }
}
function addItem() {
  selectedEdge.value?.items.push({ field: '', op: 'eq', value: '' });
}
function removeItem(index: number) {
  selectedEdge.value?.items.splice(index, 1);
}

async function unwrap<T>(pending: Promise<ApiEnvelope<T>>) {
  const body = await pending;
  if (body.code !== 0) throw new Error(body.message || '请求失败');
  return body.data;
}
function fail(error: unknown) {
  errorText.value = error instanceof Error ? error.message : '请求失败';
  MessagePlugin.error(errorText.value);
}
async function load() {
  loading.value = true;
  try {
    const data = await unwrap(getApi<ProcessRow[]>('/ApprovalAdmin/Process', { pageIndex: 1, pageSize: 50 }));
    const grouped = (await unwrap(getApi<CategoryGroup[]>('/ApprovalAdmin/FormDefinition/ByCategory'))) || [];
    const names = new Map<string, string>();
    grouped.forEach((group) => (group.processes || []).forEach((process) => names.set(process.code, group.name)));
    processes.value = (data || []).map((process) => ({ ...process, categoryName: names.get(process.code) || '' }));
  } catch (error) {
    fail(error);
  } finally {
    loading.value = false;
  }
}
function loadGraph(definition: string) {
  const parsed = JSON.parse(definition || '{}') as { nodes?: RawNode[]; edges?: RawEdge[]; layout?: NodeLayout };
  nodes.value = (parsed.nodes || []).map((node) => ({
    key: node.key,
    type: node.type,
    name: node.name,
    mode: node.mode || 'any',
    timeoutMinutes: String(node.timeoutMinutes || 0),
    assignee: {
      type: node.assignee?.type || 'applicant',
      userIds: node.assignee?.userIds || [],
      roleIds: node.assignee?.roleIds || [],
      level: String(node.assignee?.level || 1),
      departmentId: node.assignee?.departmentId || undefined,
      field: node.assignee?.field || '',
      expr: node.assignee?.expr || '',
    },
    fields: withFields(node.fields),
  }));
  edges.value = (parsed.edges || []).map((edge, index) => {
    const condition = edge.condition;
    const logic = (condition?.logic || '').toLowerCase();
    const combined = logic === 'and' || logic === 'or';
    const isExpr = !!(condition?.expr && String(condition.expr).trim());
    return {
      key: edge.key || `e${index + 1}`,
      from: edge.from,
      to: edge.to,
      sort: edge.sort || index + 1,
      isDefault: !!edge.default,
      priority: String(edge.priority || 0),
      logic: isExpr ? 'expr' : combined ? logic : 'single',
      field: isExpr || combined ? '' : condition?.field || '',
      op: normalizeOp(condition?.op),
      value: isExpr || combined ? '' : storedValue(condition?.value),
      items: !isExpr && combined
        ? (condition?.items || []).map((item) => ({
            field: item.field || '',
            op: normalizeOp(item.op),
            value: storedValue(item.value),
          }))
        : [],
      expr: isExpr ? String(condition!.expr) : '',
    };
  });
  nodeLayout.value = parsed.layout && typeof parsed.layout === 'object' ? { ...parsed.layout } : {};
  selectedKey.value = '';
  edgeKey.value = '';
  nodeEditorOpen.value = false;
  edgeEditorOpen.value = false;
  checkResult.value = null;
  previewRows.value = [];
  undoStack.length = 0;
  redoStack.length = 0;
}
async function open(row: ProcessRow) {
  errorText.value = '';
  try {
    const design = await unwrap(getApi<DesignBody>('/ApprovalAdmin/Process/Design', { id: row.id }));
    currentId.value = design.id;
    currentName.value = design.name || row.name;
    formFields.value = design.formFields || [];
    users.value = design.users || [];
    roles.value = design.roles || [];
    departments.value = design.departments || [];
    loadGraph(design.definition || '{"nodes":[],"edges":[]}');
    openEditor.value = true;
  } catch (error) {
    fail(error);
  }
}
function select(key: string) {
  if (!key) return;
  selectedKey.value = key;
  nodeEditorOpen.value = true;
  edgeEditorOpen.value = false;
}
function onPickNode(value: unknown) {
  const key = String(value || '');
  if (!key) {
    selectedKey.value = '';
    nodeEditorOpen.value = false;
    return;
  }
  select(key);
}
function openEdge(key: string) {
  if (!key) return;
  edgeKey.value = key;
  edgeEditorOpen.value = true;
  nodeEditorOpen.value = false;
}
function onPickEdge(value: unknown) {
  const key = String(value || '');
  if (!key) {
    edgeKey.value = '';
    edgeEditorOpen.value = false;
    return;
  }
  openEdge(key);
}
function addNode(type: string) {
  if (type === 'start' && nodes.value.some((node) => node.type === 'start')) {
    errorText.value = '流程只能有一个开始节点';
    return;
  }
  pushUndo();
  const names: Record<string, string> = { start: '开始', approve: '审批', cc: '抄送', end: '结束' };
  const node = makeNode(type, names[type] || type);
  if (type === 'cc') node.assignee.type = 'user';
  nodes.value.push(node);
  select(node.key);
}
function addExclusive() {
  pushUndo();
  const node = makeNode('exclusive', '排他');
  const end = nodes.value.find((item) => item.type === 'end');
  nodes.value.push(node);
  const target = end?.key || node.key;
  edges.value.push(blankEdge(node.key, target, { sort: 1, priority: '1', field: 'days', op: 'ge', value: '3' }));
  edges.value.push(blankEdge(node.key, target, { sort: 2, priority: '9', isDefault: true }));
  select(node.key);
}
function addParallel() {
  pushUndo();
  const split = makeNode('parallel', '并行分支');
  const join = makeNode('parallel', '并行汇聚');
  nodes.value.push(split, join);
  edges.value.push(blankEdge(split.key, join.key, { sort: 1 }));
  edges.value.push(blankEdge(split.key, join.key, { sort: 2 }));
  select(split.key);
}
function move(key: string, step: number) {
  const index = nodes.value.findIndex((node) => node.key === key);
  const next = index + step;
  if (index < 0 || next < 0 || next >= nodes.value.length) return;
  const copy = nodes.value.slice();
  const [item] = copy.splice(index, 1);
  copy.splice(next, 0, item);
  nodes.value = copy;
}
function removeNode(key: string) {
  pushUndo();
  const node = nodes.value.find((item) => item.key === key);
  const upstream = edges.value.filter((edge) => edge.to === key);
  const downstream = edges.value.filter((edge) => edge.from === key);
  nodes.value = nodes.value.filter((item) => item.key !== key);

  const typeOf = (nodeKey?: string) => nodes.value.find((item) => item.key === nodeKey)?.type || '';
  const gatewayNode = node?.type === 'exclusive' || node?.type === 'parallel';

  // 情形一：链中节点（一进一出）删除后前驱直连后继，流程不断链。
  // 情形二：汇合点（M 进 1 出）删除后 M 个前驱全部直连唯一后继——每个分支都流向后继，
  //   与排他分支汇合的合法形态一致，无歧义。
  // 网关相关出线不自动接——排他出线带条件、并行必须配对，直连会破坏校验。
  const chain = upstream.length === 1 && downstream.length === 1;
  const merge = upstream.length > 1 && downstream.length === 1;
  if (chain || merge) {
    // 出线那边涉及网关就不自动接（含被删节点本身是网关——排他/并行删掉后 M 条进线怎么走说不清）
    const gatewayOut = gatewayNode
      || ['exclusive', 'parallel'].includes(typeOf(downstream[0].to));
    // 一进一出时还要看入线那侧：前驱是网关的出线同样不能自动接
    const gatewayIn = chain && ['exclusive', 'parallel'].includes(typeOf(upstream[0].from));
    if (gatewayOut || gatewayIn) {
      MessagePlugin.info('涉及网关的连线不自动续接，请用连线编辑器手动补线');
    } else {
      const to = downstream[0].to;
      const relinked = upstream
        .map((edge) => edge.from)
        .filter((from) => from !== to)
        .map((from) => blankEdge(from, to));
      edges.value.push(...relinked);
      MessagePlugin.success(`已删除「${node?.name || key}」，${relinked.length} 条前后连线已自动续接`);
    }
  }

  edges.value = edges.value.filter((edge) => edge.from !== key && edge.to !== key);
  if (nodeLayout.value[key]) {
    const next = { ...nodeLayout.value };
    delete next[key];
    nodeLayout.value = next;
  }
  if (selectedKey.value === key) {
    selectedKey.value = '';
    nodeEditorOpen.value = false;
  }
}
function addEdge() {
  pushUndo();
  const from = nodes.value[0]?.key || '';
  const to = nodes.value[1]?.key || from;
  const edge = blankEdge(from, to);
  edges.value.push(edge);
  openEdge(edge.key);
}
function removeEdge(key: string) {
  pushUndo();
  edges.value = edges.value.filter((edge) => edge.key !== key);
  if (edgeKey.value === key) {
    edgeKey.value = '';
    edgeEditorOpen.value = false;
  }
}
function normalizeOp(op?: string) {
  if (op === 'gte') return 'ge';
  if (op === 'lte') return 'le';
  return op || 'eq';
}
function storedValue(value: unknown) {
  if (Array.isArray(value)) return value.map((item) => (item == null ? '' : String(item))).join(',');
  return value == null ? '' : String(value);
}
/** 把输入框里的文本转成运行时认的值：数字保持数字，「属于」拆成数组。 */
function conditionValue(op: string, text: string) {
  const trimmed = text.trim();
  if (op === 'in') {
    if (text.startsWith('[')) {
      try {
        const parsed = JSON.parse(text) as unknown;
        if (Array.isArray(parsed)) return parsed;
      } catch {
        /* 按逗号拆 */
      }
    }
    return text.split(/[,，]/).map((part) => part.trim()).filter(Boolean).map((part) => {
      const number = Number(part);
      return !Number.isNaN(number) && String(number) === part ? number : part;
    });
  }
  if (trimmed === '') return '';
  const number = Number(trimmed);
  return !Number.isNaN(number) && String(number) === trimmed ? number : trimmed;
}

/** 单条件、组合条件与表达式条件统一出口。组合里丢掉没选字段的空子项。 */
function conditionPayload(edge: EdgeRow): Record<string, unknown> | undefined {
  if (edge.logic === 'expr') {
    const text = (edge.expr || '').trim();
    return text ? { expr: text } : undefined;
  }
  if (edge.logic === 'and' || edge.logic === 'or') {
    const items = edge.items
      .filter((item) => item.field)
      .map((item) => ({ field: item.field, op: item.op || 'eq', value: conditionValue(item.op || 'eq', item.value) }));
    if (!items.length) return undefined;
    return items.length === 1 ? items[0] : { logic: edge.logic, items };
  }
  if (!edge.field) return undefined;
  return { field: edge.field, op: edge.op || 'eq', value: conditionValue(edge.op || 'eq', edge.value) };
}

function payload() {
  const body: Record<string, unknown> = {
    nodes: nodes.value.map((node) => ({
      key: node.key,
      type: node.type,
      name: node.name || node.key,
      mode: node.type === 'approve' ? node.mode || 'any' : undefined,
      assignee: node.type === 'approve' || node.type === 'cc' ? {
        type: node.assignee.type,
        userIds: node.assignee.userIds,
        roleIds: node.assignee.roleIds,
        level: Number(node.assignee.level || 1),
        departmentId: node.assignee.departmentId || 0,
        field: node.assignee.field || undefined,
        expr: node.assignee.type === 'expression' ? (node.assignee.expr || undefined) : undefined,
      } : undefined,
      fields: node.fields.filter((field) => field.key),
      timeoutMinutes: node.type === 'approve' ? Number(node.timeoutMinutes || 0) : 0,
    })),
    edges: edges.value.map((edge, index) => ({
      key: edge.key,
      from: edge.from,
      to: edge.to,
      sort: Number(edge.sort || index + 1),
      default: edge.isDefault,
      priority: Number(edge.priority || 0),
      condition: edge.isDefault ? undefined : conditionPayload(edge),
    })),
  };
  // 手动布局只在有坐标时写入；运行时与校验都忽略 layout 段
  if (Object.keys(nodeLayout.value).length) body.layout = nodeLayout.value;
  return JSON.stringify(body);
}

// ── 撤销 / 重做 ───────────────────────────────────────────────
/** 深拷贝快照。ref 数组直接展开即可（值对象都是平的或数组）。 */
function snapshot() {
  return {
    nodes: nodes.value.map((node) => ({
      ...node,
      assignee: { ...node.assignee, userIds: [...node.assignee.userIds], roleIds: [...node.assignee.roleIds] },
      fields: node.fields.map((field) => ({ ...field })),
    })),
    edges: edges.value.map((edge) => ({ ...edge, items: edge.items.map((item) => ({ ...item })) })),
    layout: { ...nodeLayout.value },
  };
}
type Snapshot = ReturnType<typeof snapshot>;
/** 结构性改动（增删节点/连线/复制/重排）前调用；拖拽结束也调用。 */
function pushUndo() {
  undoStack.push(snapshot());
  if (undoStack.length > UNDO_LIMIT) undoStack.shift();
  redoStack.length = 0;
}
const canUndo = computed(() => undoStack.length > 0);
const canRedo = computed(() => redoStack.length > 0);
function applySnapshot(state: Snapshot) {
  nodes.value = state.nodes;
  edges.value = state.edges;
  nodeLayout.value = state.layout;
  // 当前选中对象可能已被撤销掉，失效时关抽屉
  if (selectedKey.value && !nodes.value.some((node) => node.key === selectedKey.value)) {
    selectedKey.value = '';
    nodeEditorOpen.value = false;
  }
  if (edgeKey.value && !edges.value.some((edge) => edge.key === edgeKey.value)) {
    edgeKey.value = '';
    edgeEditorOpen.value = false;
  }
}
function undo() {
  const previous = undoStack.pop();
  if (!previous) return;
  redoStack.push(snapshot());
  applySnapshot(previous);
}
function redo() {
  const next = redoStack.pop();
  if (!next) return;
  undoStack.push(snapshot());
  applySnapshot(next);
}
function onKeydown(event: KeyboardEvent) {
  // 抽屉打开时才接管快捷键；输入框里打字不触发
  if (!openEditor.value) return;
  const target = event.target as HTMLElement | null;
  if (target && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName)) return;
  if ((event.ctrlKey || event.metaKey) && !event.shiftKey && event.key.toLowerCase() === 'z') {
    event.preventDefault();
    undo();
  } else if ((event.ctrlKey || event.metaKey) && event.shiftKey && event.key.toLowerCase() === 'z') {
    event.preventDefault();
    redo();
  }
}
onMounted(() => window.addEventListener('keydown', onKeydown));
onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown));

// ── 拖拽布局 ───────────────────────────────────────────────────
const hasLayout = computed(() => Object.keys(nodeLayout.value).length > 0);
/** 拖动结束才推快照：拖动过程中的连续上报不产生历史（起点快照在 pointerdown 时拿不到，改为拖前记录一次）。 */
let dragSnapshotTaken = false;
function onNodeMove(key: string, x: number, y: number) {
  if (!dragSnapshotTaken) {
    pushUndo();
    dragSnapshotTaken = true;
    // 拖完松手后复位标记（下一个 pointerdown 重新记录）
    window.setTimeout(() => { dragSnapshotTaken = false; }, 0);
  }
  nodeLayout.value = { ...nodeLayout.value, [key]: { x, y } };
}
function clearLayout() {
  pushUndo();
  nodeLayout.value = {};
}

// ── 快捷创建后继节点 ─────────────────────────────────────────────
/**
 * 画布节点右侧 + 按钮：从该节点派生一个审批节点。
 * 接线规则——入口恰有一条出线时新节点插入中间（接管出线保持连通）；
 * 零条或多条出线（网关分支、并行）只建节点不接线，网关的出线有条件/配对约束，自动接会破坏校验。
 */
function onQuickAdd(sourceKey: string) {
  const source = nodes.value.find((node) => node.key === sourceKey);
  if (!source) return;
  if (source.type === 'end') {
    MessagePlugin.warning('结束节点后不能再加节点');
    return;
  }

  pushUndo();
  const node = makeNode('approve', '审批');
  const outs = edges.value.filter((edge) => edge.from === sourceKey);
  nodes.value.push(node);
  if (outs.length === 1) {
    // 插入中间：新节点接管原出线（from 改成新节点），入口指向新节点
    const taken = outs[0];
    taken.from = node.key;
    edges.value.push(blankEdge(sourceKey, node.key));
  } else if (outs.length === 0) {
    // 没有出线：直接接一条（新节点成为链尾，常见于从结束前的最后一个节点往后加）
    edges.value.push(blankEdge(sourceKey, node.key));
  } else {
    MessagePlugin.info('该节点有多条出线（网关分支），新节点已创建，请用连线编辑器手动接线');
  }
  select(node.key);
}

// ── 即时校验 ───────────────────────────────────────────────────
async function checkNow() {
  if (!currentId.value) return;
  checking.value = true;
  try {
    checkResult.value = await unwrap(postApi<CheckResult>('/ApprovalAdmin/Process/ValidateDesign', { id: currentId.value, content: payload() }));
  } catch (error) {
    fail(error);
  } finally {
    checking.value = false;
  }
}
/** 点错误条目跳到对应节点抽屉或连线对话框。 */
function jumpToError(item: CheckError) {
  if (item.scope === 'node' && item.key) select(item.key);
  else if (item.scope === 'edge' && item.key) openEdge(item.key);
}

// ── 办理人试算 ───────────────────────────────────────────────
async function runPreview() {
  if (!currentId.value || !previewApplicant.value) return;
  previewing.value = true;
  previewRows.value = [];
  try {
    // 模拟表单值：辅导员 + 表单内联系人（formContact 字段名从节点规则里猜，通常是 field 配置）
    const formData: Record<string, unknown> = {};
    // 表达式办理人/条件用到的字段值：先并入手动填的 JSON 表单值，再由下面两个数字输入覆盖
    const raw = previewFormJson.value.trim();
    if (raw) {
      try {
        const parsed = JSON.parse(raw) as Record<string, unknown>;
        if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
          Object.entries(parsed).forEach(([key, value]) => { formData[key] = value; });
        }
      } catch {
        MessagePlugin.warning('表单值不是合法 JSON，本次试算忽略该值');
      }
    }
    const counselor = Number(previewCounselor.value.trim());
    if (counselor > 0) formData.counselorUserId = counselor;
    const contact = Number(previewContact.value.trim());
    if (contact > 0) {
      // 找 formContact 规则的字段名，找不到就两个常见键都塞
      const contactFields = nodes.value
        .filter((node) => node.assignee.type === 'formContact' && node.assignee.field)
        .map((node) => node.assignee.field);
      (contactFields.length ? contactFields : ['contactUserId']).forEach((field) => { formData[field] = contact; });
    }
    const result = await unwrap(postApi<{ nodes: PreviewRow[] }>('/ApprovalAdmin/Process/PreviewAssignees', {
      id: currentId.value,
      content: payload(),
      applicantUserId: previewApplicant.value,
      formData: JSON.stringify(formData),
    }));
    previewRows.value = result?.nodes || [];
  } catch (error) {
    fail(error);
  } finally {
    previewing.value = false;
  }
}

// ── 节点复制 ───────────────────────────────────────────────────
function duplicateNode() {
  const source = selected.value;
  if (!source) {
    MessagePlugin.warning('先选中一个节点再复制');
    return;
  }
  pushUndo();
  let suffix = 2;
  let key = source.key + suffix;
  const used = new Set(nodes.value.map((node) => node.key));
  while (used.has(key)) key = source.key + ++suffix;
  const copy: NodeRow = {
    key,
    type: source.type,
    name: source.name + ' 副本',
    mode: source.mode,
    timeoutMinutes: source.timeoutMinutes,
    assignee: { ...source.assignee, userIds: [...source.assignee.userIds], roleIds: [...source.assignee.roleIds] },
    fields: source.fields.map((field) => ({ ...field })),
  };
  nodes.value.push(copy);
  select(copy.key);
}
async function save() {
  errorText.value = '';
  saving.value = true;
  try {
    await unwrap(postApi('/ApprovalAdmin/Process/SaveDesign', { id: currentId.value, content: payload() }));
    MessagePlugin.success('草稿已保存');
    await load();
  } catch (error) {
    fail(error);
  } finally {
    saving.value = false;
  }
}
async function publish() {
  errorText.value = '';
  saving.value = true;
  try {
    await unwrap(postApi('/ApprovalAdmin/Process/SaveDesign', { id: currentId.value, content: payload() }));
    await unwrap(postApi('/ApprovalAdmin/Process/Publish', { id: currentId.value }));
    MessagePlugin.success('已发布');
    await load();
  } catch (error) {
    fail(error);
  } finally {
    saving.value = false;
  }
}

/* ---------------- 流程管理设置（数据范围） ---------------- */
interface AdminRule {
  id: number;
  subjectType: number;
  subjectTypeName: string;
  subjectId: number;
  subjectName: string;
  dataScope: number;
  dataScopeName: string;
  departmentIds: number[];
  departmentNames: string[];
}

const adminOpen = ref(false);
const adminProcessId = ref(0);
const adminProcessName = ref('');
const adminRules = ref<AdminRule[]>([]);
const adminSaving = ref(false);
const adminForm = ref({
  subjectType: 1,
  subjectId: undefined as number | undefined,
  dataScope: 4,
  departmentIds: [] as number[],
});
const subjectTypeOptions = [
  { label: '用户', value: 1 },
  { label: '角色', value: 2 },
  { label: '部门', value: 3 },
];
const scopeOptions = [
  { label: '全部', value: 1 },
  { label: '本部门及下属部门', value: 2 },
  { label: '本部门', value: 3 },
  { label: '仅本人', value: 4 },
  { label: '指定部门', value: 5 },
];
const adminColumns = [
  { colKey: 'subject', title: '授权主体', cell: 'subject' },
  { colKey: 'scope', title: '数据范围', cell: 'scope' },
  { colKey: 'op', title: '操作', width: 80, cell: 'op' },
];
const subjectOptions = computed(() => {
  if (adminForm.value.subjectType === 1) return userOptions.value;
  if (adminForm.value.subjectType === 2) return roleOptions.value;
  return deptOptions.value;
});
async function openAdmins(row: ProcessRow) {
  adminProcessId.value = row.id;
  adminProcessName.value = row.name;
  adminOpen.value = true;
  adminForm.value = { subjectType: 1, subjectId: undefined, dataScope: 4, departmentIds: [] };
  await loadAdmins();
}
async function loadAdmins() {
  try {
    const data = await unwrap(getApi<{ rules: AdminRule[] }>('/ApprovalAdmin/Process/Admins', { processId: adminProcessId.value }));
    adminRules.value = data.rules || [];
  } catch (error) {
    MessagePlugin.error(error instanceof Error ? error.message : '加载流程管理设置失败');
    adminRules.value = [];
  }
}
async function saveAdmin() {
  if (!adminForm.value.subjectId) {
    MessagePlugin.warning('请选择授权主体');
    return;
  }
  if (adminForm.value.dataScope === 5 && !adminForm.value.departmentIds.length) {
    MessagePlugin.warning('请选择指定部门');
    return;
  }
  adminSaving.value = true;
  try {
    await unwrap(postApi('/ApprovalAdmin/Process/SaveAdmin', {
      processId: adminProcessId.value,
      subjectType: adminForm.value.subjectType,
      subjectId: adminForm.value.subjectId,
      dataScope: adminForm.value.dataScope,
      departmentIds: adminForm.value.dataScope === 5 ? adminForm.value.departmentIds : [],
    }));
    MessagePlugin.success('已添加规则');
    adminForm.value.subjectId = undefined;
    adminForm.value.departmentIds = [];
    await loadAdmins();
  } catch (error) {
    MessagePlugin.error(error instanceof Error ? error.message : '保存失败');
  } finally {
    adminSaving.value = false;
  }
}
async function removeAdmin(row: AdminRule) {
  try {
    await unwrap(postApi('/ApprovalAdmin/Process/DeleteAdmin', { id: row.id }));
    MessagePlugin.success('已删除');
    await loadAdmins();
  } catch (error) {
    MessagePlugin.error(error instanceof Error ? error.message : '删除失败');
  }
}

load();
</script>

<style scoped>
.hint { margin: 0 0 12px; color: var(--td-text-color-secondary); }
.toolbar { display: flex; flex-wrap: wrap; gap: 8px; margin: 12px 0; }
.compact { display: flex; gap: 8px; margin-top: 12px; max-width: 640px; }
.block-title { margin: 16px 0 8px; }
.actions { display: flex; gap: 8px; }
.row-actions { display: flex; gap: 8px; margin-top: 16px; }
.gap { margin-bottom: 12px; }
.text-btn { border: 0; background: transparent; color: var(--td-brand-color); cursor: pointer; padding: 0 4px; }
.text-btn.danger { color: var(--td-error-color); }
.check-list { margin: 0; padding-left: 0; list-style: none; max-height: 220px; overflow: auto; }
.check-item { display: flex; align-items: center; gap: 8px; padding: 3px 0; cursor: pointer; }
.check-item:hover { background: var(--td-bg-color-container-hover); }
.preview-list { margin-top: 12px; display: flex; flex-direction: column; gap: 8px; }
.preview-node { border: 1px solid var(--td-component-border); border-radius: 4px; padding: 8px; }
.preview-node.preview-warn { border-color: var(--td-warning-color); }
.preview-head { display: flex; align-items: center; gap: 8px; }
.preview-name { font-weight: 600; }
.preview-warning { color: var(--td-warning-color); font-size: 12px; }
.preview-users { margin-top: 6px; display: flex; flex-wrap: wrap; gap: 4px; }
.preview-empty { color: var(--td-text-color-placeholder); font-size: 12px; }
.cond-list { display: flex; flex-direction: column; gap: 6px; width: 100%; }
.cond-line { display: grid; grid-template-columns: minmax(0, 1.2fr) minmax(0, .8fr) minmax(0, 1fr) auto; gap: 6px; align-items: center; }
</style>
