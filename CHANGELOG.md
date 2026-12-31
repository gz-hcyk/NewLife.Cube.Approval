# 更新日志

本文件记录对外可引用的变更。三个可打包包共用一个版本号（`Directory.Build.props` 的 `Version`），发版时在 git tag 上打同名标签（如 `1.3.0`），CI 按标签版本打包。

格式参照 Keep a Changelog。**破坏性**一节列出升级时必须处理的事项。

## 1.3.0（2026-12-30，tag `1.3.0`）

覆盖第 22–23 轮。第 22 轮新增表单表达式引擎（计算字段 / 显隐 / 条件必填联动），第 23 轮新增魔方工作台审批 KPI 部件。

### 新增

- **表单表达式引擎**（第 22 轮）：`FormExpression`（Jint 4.19 沙箱，`Interop.Enabled=false`，2000 语句 / 200ms 上限，无 IO 无 CLR）；27 个白名单函数与 `applicant/initiator/instance` 上下文对象；`FormSchema` 新增 `compute`/`computeType`/`visible`/`requiredWhen` 四个字段属性，旧结构零改动。
- **计算字段**（第 22 轮）：`compute` 由服务端求值回填，客户端提交值不采信（`DropComputed`）；显隐表达式为 false 的字段按隐藏处理（不拦必填、不可提交）；`requiredWhen` 为 false 时释放必填。
- **字段视图契约扩展**（第 22 轮）：`FieldView` 新增 `computed/compute/visible/requiredWhen`，`FieldRules.Views` 增加带 `FormContext` 的重载；发起页与办理页的字段清单带求值结果。
- **前端**（第 22 轮）：`formField.ts` 类型契约与设计期校验覆盖表达式；`exprEval.ts` 做本地预演；表单设计器属性面板新增计算/显隐/条件必填输入与函数提示；办理台按表达式联动并排除计算字段提交。
- **工作台审批 KPI 部件**（第 23 轮）：Web 包内置三张魔方工作台 KPI 小卡（`IWidget`，`Category = "Approval"`），由 Cube `WidgetManager` 自动扫描并出现在 `/api/Admin/Index/Dashboard` 的 `kpis`：
  - `ApprovalTodo`「审批待办」= `ApprovalTask.Inbox`，跳 `/Approval/Runtime`；
  - `ApprovalDone`「审批已办」= `ApprovalTask.Done`，跳 `/Approval/Runtime?tab=done`；
  - `ApprovalCc`「未读抄送」= `ApprovalTask.CcInbox`，跳 `/Approval/Runtime?tab=cc`。
  三卡均为个人数据（不设 `AdminOnly`/`Permission`），未登录按 0 返回；口径与办理台列表同源，含有效委托代办。
- **示例前端接入**（第 23 轮）：`samples/web` 仪表盘顶部展示三张审批 KPI 卡，点击跳办理台对应页签；办理台支持 `?tab=done|cc|drafts|search` 初始页签。

### 升级注意

- 核心包新增依赖 `Jint` 4.19.0（及其 `Acornima`）；宿主还原包即可。
- 第 22 轮无表结构变更：表达式信息全部存在 `ApprovalFormVersion.Schema` JSON 内。
- 第 23 轮无表结构变更、无新增依赖。下游宿主引用 `NewLife.Cube.Approval.Web` 后重启即可在工作台看到三张卡，可在 `/Cube/Widget` 启用/禁用或调整分组。
- 跳转地址为 SPA 路由 `/Approval/Runtime` 形态；非 `samples/web` 的宿主若前端路由不同，可在自己的前端按 `url` 改写或忽略。

## 1.2.0（2026-12-29，tag `1.2.0`）

覆盖第 13–21 轮。第 13 轮起核心包依赖 `NewLife.Cube` 6.16.2026.1030。

### 新增

- **委托代理**（第 13 轮）：复用框架 `PrincipalAgent`（Membership 库），范围存 `ApprovalAgentScope`（1=流程 2=分类，无行=全部）；任务归属不变、待办查询时展开，代办只放行同意/驳回/已阅，历史标「（代X办理）」。接口 `/api/Approval/Delegation/{List,Options,Add,Cancel}`；前端委托管理页 `DelegationDesk.vue`。
- **退回补正与发起人终止**（第 17 轮）：新增 `Return`（实例进 `InstanceStatus.Supplement = 6`，任务 `TaskStatus.Returned = 6`）、`Cancel`（仅发起人）、`Resubmit` 放宽到待补充；发布前宿主校验钩子 `ApprovalProcess.Validating`（返回非空即 4221）。
- **表单字段类型化**（第 18 轮）：schema 10 类字段（text/textarea/number/amount/date/select/multiSelect/user/department/switch），无 `type` 的旧结构按 text 兼容；排他出线支持 and/or 组合条件。
- **设计器增强**（第 19–20 轮）：流程设计器即时校验、办理人试算、拖拽布局、撤销重做；`SaveDraft`/`Publish` 写 Cube 内置审计日志（分类「流程设计」）。
- **发起人办理规则 `initiator`**（第 21 轮）：节点可显式设置「发起人办理」，与 `applicant` 同口径（`inst.UserId`，代发起时为代发人）。
- **MVC 页面包 `NewLife.Cube.Approval.Mvc`**（第 21 轮）：Razor 包，含拖拽表单设计页与基于 bpmn-js 18.33.1 Modeler 的流程定义界面，静态资源以程序集内嵌输出，不依赖宿主 wwwroot。可选引用，与 WebApi 包分立。

### 变更

- **授权模型三层化**（第 14–15 轮）：办理类端点只校验登录（数据边界仍在实体层，越权 4031）；特权位只剩 **监控 64**、**选人 256**；设计类 16 发布 / 32 保存设计不变。128 留空备用。
- `RuntimeController.DescribeTask` 与实例 `Describe` 的任务列表带 `agentOf`/`agentOfName`（viewer 感知）；JSON 既有键不变。
- 第 16 轮全量审计修复：任务 Kind 校验（4091）、实例版本门（4093）、条件取消任务、`choose-` 请求号前缀保留（4001）、办理人须启用（4221）、代办脱敏口径、跨库动作（委托次数扣减、宿主通知）移至事务提交后、表单/流程发布事务化。
- 示例宿主 `samples/Approval.Host` 增加生产防线：检测演示 JwtSecret 拒绝启动、`CorsOrigins=*` 告警、演示数据只在非生产环境播种。
- `samples/web` 前端：HTTP 错误统一解析、`randomUUID` 降级、发起对话框不再被 403 连坐。

### 升级注意（破坏性 / 需要人工处理）

1. **权限位号变更**（第 15 轮）：`Role.Permission` 是数据库快照。旧库角色持有的旧位号（监控 16384 / 选人 32768）升级后失效，需把审批菜单权限重授；`GrantAdmin` 对 `admin` 自动兜底，重启宿主后菜单权限串按特性重生。
2. **委托功能依赖 `NewLife.Cube` ≥ 6.16.2026.1030**（核心包已改 PackageReference，宿主原样还原即可）。`PrincipalAgent` 在 `Membership` 库，与 `Approval` 库不能同事务。
3. **新增两张表/两个枚举值**：`ApprovalAgentScope`、`ApprovalInstance.Supplement=6`、`ApprovalTask.Returned=6`。XCode 自动建表；宿主若对状态做映射，需处理 6。
4. **引用 Mvc 包时**：宿主须 `AddControllersWithViews()`（在 `AddCube()` 之前），并在 `UseApproval()` 之后注册区域与 MVC 路由（见 README「MVC 页面」）。不引用则完全无影响。
5. **驳回仍是终态**：`Reject` 不进入待补充，退不退回由审批人显式调用 `Return`。

## 1.1.0（2026-10-13，tag `1.1.0`）

覆盖第 11–12 轮。

### 新增

- **多租户支持**（第 11 轮）：单库共享 + `TenantId` 列隔离，13 张表实现 `ITenantScope`（第 11 轮为 12 张，第 13 轮加 `ApprovalAgentScope`）；`AddApproval()` 默认 `EnableTenant=true`，传 `AddApproval(enableTenant: false)` 可退回 1.0 行为。菜单 6 处 `Admin | Tenant` 双可见。
- **实体关联用户一律 `UserId`**（第 12 轮）：新增 `UserDisplay` 按 UserId 现查姓名；Web 层 JSON 键不变（`userName`/`assigneeName` 等仍返回）。

### 升级注意（破坏性）

1. **唯一索引变化**：表单/流程 `Code` 与实例 `No` 从全局唯一改为 `(TenantId, Code/No)` 联合唯一；`UseApproval` 启动时自动清理遗留的 4 个全局唯一索引（失败不阻断，最坏手工 `DROP INDEX`）。
2. **实例编号语义**：升级后每个租户从 1 独立计数。
3. **删除 7 个用户姓名快照列**：`ApprovalInstance.UserName/SubjectName/ProxyName`、`ApprovalTask.AssigneeName/ApplicantName`、`ApprovalHistory.OperatorName`、`ApprovalFormVersion/ApprovalProcessVersion.PublishUser`、`ApprovalFormData.UpdateUser`。XCode 迁移只加不删，旧库遗留列无害但不再读写。依赖这些列直查 SQL 的宿主需改为按 UserId 经 `UserDisplay` 查。
4. **认证层 fail-closed**：Cube 6.16 下已认证普通用户未携带租户标识或非该租户 `TenantUser` 成员时返回 403；系统角色与未开启多租户不受影响。

## 1.0.0（2026-10-10，tag `1.0`）

首个可用版本：表单/流程发布、发起与代发起、或签/会签/依次审批、转办、撤回、重提、排他网关、成对并行、抄送已阅、加签、监控、字段权限、分类、10 类办理人规则中的 9 类（`initiator` 于 1.2.0 加入）、业务宿主事件 `ApprovalHost.InstanceChanged`。引擎拆为 `NewLife.Cube.Approval` 与 `NewLife.Cube.Approval.Web` 两个包。

## 未发布（第 30 轮，2026-12-31，下游 Assets 回灌）

从下游固定资产与低值易耗品系统（Assets）回灌的通用审批能力：接收待办、办理状态、历史办理人筛选、检索页通用查询，以及 Cube 6.17 兼容。

### 新增

- **接收待办**（`POST /api/Approval/Runtime/Receive`，请求体 `{ "taskId": "...", "requestId": "..." }`；引擎入口 `ApprovalInstance.Receive(taskId, operatorUserId, requestId, clientIp)`）：办理人对自己（或有效委托范围内）的待处理审批任务打「已接收」标记；只追加一条 `Action=receive`、`ActionName=接收` 的审批历史，不改变任务状态、不推进流程、不增加实例版本。同一任务重复接收幂等；非办理人 4031、任务已处理 4092。
- **办理状态与当前节点 / 当前办理人**：`Runtime/{Inbox,Done,Cc}` 任务行新增 `handleStatus`（审批中为 `未接收` / `办理中`，终态为实例状态名）、`isReceived`、`currentNode`、`currentAssigneeNames`（实例当前待处理审批任务的办理人）。`samples/web` 办理台列表新增「发起人 / 发起时间 / 当前节点 / 当前办理人 / 办理状态」列，未接收待办可直接点「接收」。
- **指定办理人筛选**：`ApprovalQuery` 与 `RuntimeQueryInput` 新增 `HandlerId` / `Handler`（姓名或登录名关键字），匹配任意历史任务（含已办、转办）的办理人；与只匹配当前待处理任务的 `AssigneeId` / `Assignee` 口径不同。待办 / 已办 / 抄送 / 草稿 / 检索均适用。
- **检索页通用查询**：`GET /api/Approval/Runtime/Search` 新增可选 `RuntimeQueryInput` 查询参数（流程 / 标题 / 发起人 / 部门 / 发起时间 / 状态 / 当前办理人 / 指定办理人 / 逾期），在原有可见性过滤与隐藏字段脱敏之后过滤、再分页；旧的 `field` + `keyword` 调用不受影响。示例办理台在「检索」页签也显示通用查询栏。

### 变更

- **依赖升级 / Cube 6.17 兼容**：`NewLife.Cube` 6.16.2026.1030 → 6.17.2026.1202，`NewLife.XCode` 12.3.2026.1024 → 12.4.2026.1201；适配 `IUser.Id`（原 `ID`，KPI 部件 3 处）与 `Department._.Id`（原 `.ID`）。这解决了 6.17 宿主加载 `ApprovalArea` 时 `AreaBase(String)` 构造函数缺失的 `MissingMethodException`（6.17 的 `AreaBase` 为两个参数，必须重新编译引用方）。

### 升级注意

- 无表结构变更；`ApprovalHistory.Action` 新增动作码 `receive`（列类型不变，无须迁移）。
- 「接收」是轻量标记，不是办理动作：不改变待办归属，不限制同意 / 驳回，不触发 `ApprovalHost.InstanceChanged`。
- 依赖升级是破坏性的：仍引用 Cube 6.16 的宿主必须先升级到 6.17.2026.1202（XCode 12.4.2026.1201）再引用本版本。
- `ApprovalQuery.MatchInstanceIds()` 现在会合并 `HandlerId` / `Handler` 条件；无该条件时行为不变。

## 未发布（第 29 轮，2026-12-31）

### 新增

- **出线条件表达式**：排他网关出线条件新增 `condition.expr`，与结构化条件（`field/op/value/logic`）二选一；表达式在 Jint 沙箱里求值，可引用表单字段与 `applicant` / `initiator` / `instance`，支持 `IF`、`AND`、`OR`、`INCLUDES`、`DAYS`、`SUM` 等白名单函数。字段缺失或运行期求值失败按不命中处理，走默认出线。
- **动态办理人表达式**：办理人规则新增 `expression` 类型，`assignee.expr` 返回用户编号（单个、数组或逗号分隔编号串），纯表达式不查库；未解析出用户时发起/推进报 4223。
- **校验增强**：`FormExpression.Check` 增加 `allowUnknownFields`（流程定义不随图带表单 schema），新增 `FreeIdentifiers` 供宿主按表单核对；`FlowGraph.CheckExpressionFields(schema)` 供发布前与设计页共用，`ValidateDesign` 对表达式条件/表达式办理人引用不存在的字段给出 `edge`/`node` 定位错误；`Publish` 对引用不存在字段的表达式直接 4222 拒绝；`PreviewAssignees` 支持按模拟表单值试算表达式办理人。
- **设计器**：Vue 流程设计页连线条件新增「表达式」写法、节点办理人新增「表达式办理人」、试算弹窗新增「表单值」JSON 输入；MVC bpmn-js 属性面板同步支持（`approval:condition` 写 `{expr}`、`approval:assignee` 带 `expr`）。

### 改进

- `FormExpression.Eval` 新增可选参数 `fillMissing`（默认 false，第 22 轮「未知名字报 4221」约定不变）；出线条件与办理人表达式传 true，把缺失字段预置为 null，避免旧表单删字段后流程条件抛 ReferenceError 卡住单据。
- 表达式校验堵住绕过白名单的路径：调用位置（`CallExpression`）必须命中白名单，`eval`/`Function`/`process`/`globalThis` 等名字无论上下文一律禁用。

### 升级注意

- 无表结构变更、无新增依赖。流程定义 JSON 新增可选键 `condition.expr` 与 `assignee.expr`，旧定义不受影响。

## 未发布（第 28 轮，2026-12-31）

### 新增

- **表单子表 `table` 字段**：表单字段类型新增 `table`（明细行），字段 schema 新增 `columns` 列定义。列只允许 9 类标量字段（text/textarea/number/amount/date/select/multiSelect/user/department/switch），不允许嵌套子表；列本身可配必填、选项、最大长度、数值范围与默认值。
- **值校验**：子表值必须是对象数组（最多 200 行）；逐行校验列必填、列类型/范围/选项，未知列按 4221 拒绝并定位到「子表名第N行」。
- **字段视图契约**：`FieldView` 新增 `columns`（列定义，含类型、选项、默认值）；`FieldView` 与前端 `DesignField` 同步支持 `columns`。
- **表达式边界**：子表字段只支持外层 `visible`/`requiredWhen`，不支持 `compute`（结构校验 4222 拒绝）；子表列不进入 `FormSchema.Keys`，不参与表达式引用作用域。
- **前端运行态**：新增 `SubTableField.vue`（行内增删、按列类型渲染控件：文本/数字/金额/日期/下拉/多选/用户/部门/开关、只读态文本展示）；`FormFieldInput` 新增 `table` 分支；`RuntimeDesk` 的字段归一化透传 `columns`，必填拦截按空数组判定。
- **前端设计器（Vue）**：`FormDesignView` 字段类型新增「子表」；属性面板新增子表列编辑（列键/列名/类型/必填/下拉选项增删）；`readFields`/`schemaText`/预览支持 columns 往返与展示。
- **MVC 表单设计页（Razor）**：`FormDesign/Index.cshtml` 新增「子表」磁贴；属性面板新增子表列编辑（列键/列名/类型/必填/选项）；`schemaText` 写 columns；预览显示「子表（N 列）」。

### 升级注意

- 无表结构变更、无新增依赖；`FormSchema.Types` 新增 `table`，旧表单结构零改动。
- 历史「10 类字段」的说法更新为「11 类（含子表）」；子表列限定 9 类标量字段。
- 宿主前端若自己渲染 `FormFieldInput`/字段类型下拉，需同步 `table` 与 `columns` 契约；不渲染则子表值仍可经 API 正常读写。

## 未发布（第 27 轮，2026-12-31）

### 新增

- **节点级办理时限**：流程定义审批节点新增 `timeoutMinutes`（分钟）；`0` 沿用流程级默认、`-1` 表示本节点不限时；`approval:timeout` 随 bpmn-js 设计器双向保存；`ApprovalNode` 新增 `TimeoutMinutes` 列。流程级默认时限 `defaultTimeoutMinutes` 存在版本 `Definition` JSON，不落列。
- **任务到期与逾期标记**：`ApprovalTask` 新增 `DueTime`（到期时间，`< 1900` 为无期限哨兵）、`IsOverdue`、`OverdueRemindTime`；到达节点生成待办时按节点时限、回退流程默认时限计算 `DueTime`。
- **逾期扫描（仅提醒）**：`ApprovalOverdue.Scan(now, max)` 把到期未处理的待办置为逾期并写一次「逾期提醒」历史（`action=overdue`，系统操作人 0，历史 `TenantId` 取任务自身），不改审批结果、不推进流程；`ApprovalOverdue.MarkOverdue` 条件更新保证并发只成功一次。新增 `ApprovalHost.TaskOverdue` 事件，宿主可据此发提醒。
- **魔方定时作业**：Web 包新增 `ApprovalOverdueJob`（`ICubeJob` + `[CronJob("ApprovalOverdue","0 */5 * * * *", Enable=false)]`），默认不启用，由管理员在「定时作业」页开启或调整表达式。
- **运行接口**：任务行新增 `dueTime` / `isOverdue` / `overdueRemindTime`；`Runtime/{Inbox,Done,Cc}` 的通用查询新增 `overdue` 过滤（`true` 只看已逾期、`false` 只看未逾期）。
- **流程设计器**：Vue 设计页审批节点属性新增「办理时限」输入；MVC bpmn-js 设计器同步支持 `approval:timeout` 属性；`Process/Design` 的节点输出新增 `timeoutMinutes`。
- **前端**：`RuntimeDesk.vue` 新增「逾期」筛选与「时限」列（逾期标出到期时间），详情抽屉在待办逾期时给出提示并在基本信息里展示办理时限。

### 升级注意

- 新增 3 列（`ApprovalTask.DueTime/IsOverdue/OverdueRemindTime`）+ 1 列（`ApprovalNode.TimeoutMinutes`），XCode 自动加列；新增索引 `IX_ApprovalTask_Status_DueTime`。
- 逾期扫描是全局跨租户的，须在无租户上下文（`TenantContext.CurrentId=0`）下运行，CronJob 默认满足；启用作业前请确认库中已有到期待办不会被一次性大量标记。
- 第 25 轮后既有 `Runtime` 列表返回 `page` 块；本轮仅在任务行上增量加字段，未改既有键。

## 未发布（第 26 轮，2026-12-31）

### 新增

- **办理页通用查询栏**：`/api/Approval/Runtime/{Inbox,Done,Cc,Drafts}` 接受统一查询条件——流程（`processId`/`processName`）、标题（`title`）、发起人（`initiatorId`/`initiator`）、发起部门（`departmentId`/`department`）、发起时间范围（`start`/`end`）、当前办理人（`assigneeId`/`assignee`）、流程状态（`status`）；与 `pageIndex`/`pageSize` 并用，不传时行为与旧版一致。条件只过滤，不扩大本人与有效委托的可见底集。
- **查询模型与分页重载**：核心包新增 `ApprovalQuery`；`ApprovalTask.InboxPage/DonePage/CcInboxPage` 增加带 `ApprovalQuery` 的重载，`Drafts` 端点支持条件过滤与 `page` 块。
- **行数据扩充**：任务行新增 `processId/processName/initiatorId/initiatorName/departmentId/departmentName/startTime/instanceStatus/instanceStatusName`；草稿行新增 `processName/departmentName/startTime/currentNode` 并分页返回。
- **前端**：`samples/web` 的 `RuntimeDesk.vue` 四个页签（待办/抄送/已办/草稿）共用查询栏（流程、标题、发起人、发起部门、发起时间范围、当前办理人、流程状态 + 查询/重置）；待办/草稿列表增加「流程 / 发起时间 / 状态」列；「检索」页签保留自己的事由检索栏。

### 升级注意

- 无表结构变更、无新增依赖。
- `Drafts` 端点改为返回 `page` 块且默认每页 20 条（旧版全量返回）；`data` 仍是数组。
- 查询条件只收窄结果，不改变待办/已办/抄送/草稿的可见性边界。

## 未发布（第 25 轮，2026-12-30）

### 新增

- **列表分页**：`/api/Approval/Runtime/{Inbox,Done,Cc,Search}` 接入魔方内置分页（`pageIndex`/`pageSize`），响应 `data` 仍为数组，`page` 块为 `PageModel`（`pageIndex/pageSize/totalCount/longTotalCount`）；无参取默认第 1 页。`Search` 先按可见性过滤再分页，`totalCount` 为可见命中数。
- **选人关键字检索与分页**：`/api/Approval/Runtime/Candidates` 新增 `keyword`（登录名/昵称/手机/邮箱包含）与 `pageIndex`/`pageSize`；不传分页参数时保持旧行为返回全量数组。
- **引擎分页方法**：`ApprovalTask.InboxPage/CcInboxPage/DonePage` 与 `InboxCount/CcInboxCount/DoneCount`，合并口径与 `Inbox/CcInbox/Done` 一致（本人 + 有效委托）。
- **KPI 轻量计数**：工作台三张审批 KPI 卡改走计数方法，不再加载整张任务列表。
- **前端**：`RuntimeDesk.vue` 四个列表页签服务端分页；选人下拉改服务端关键字检索（`candidates.ts` 复用）；`DelegationDesk.vue` 同步。

### 升级注意

- 无表结构变更、无新增依赖。
- `Inbox/Done/Cc` 未传 `pageIndex`/`pageSize` 时默认只返回第 1 页 20 条（旧版返回全量），长列表调用方需补分页参数。
- `Candidates` 仅在显式带分页参数时返回 `page` 块；无参调用行为与 1.3.0 相同。

## 未发布（第 24 轮，2026-12-30）

### 新增

- **流程列表（审批管理）**：`InstanceController`（`/api/ApprovalAdmin/Instance/List`），列出所有状态的流程实例，支持按流程名称、发起人（姓名或编号）、当前办理人（姓名或编号）、发起时间范围、状态筛选并分页；行含实例编号、流程名称、标题、发起人、当前节点、当前办理人、发起时间、状态。
- **流程管理设置（数据范围）**：新表 `ApprovalProcessAdmin`（流程 + 主体类型 用户/角色/部门 + 主体编号 + 数据范围 + 指定部门）；`ApprovalProcessAdminScope` 按规则解析可见范围，系统角色看全部，命中多条规则取并集，未配置规则的流程默认仅本人（发起人/代发人/业务主体/任务参与人含委托代办）。五档范围：全部、本部门及下属部门、本部门、仅本人、指定部门（指定部门本身不含下级）。
- **流程管理设置接口**：`/api/ApprovalAdmin/Process/{Admins,SaveAdmin,DeleteAdmin}`；流程设计页列表增加「流程管理」入口。
- **前端**：`samples/web` 新增流程列表页 `InstanceListView.vue`（登记 `ApprovalAdmin/Instance`）；MVC 包新增 `/ApprovalAdmin/InstanceList/Index` 页面，均调同一 JSON 接口，菜单 Admin|Tenant 双可见。

### 升级注意

- 新增表 `ApprovalProcessAdmin`（XCode 自动建表，带 TenantId 列，实现 `ITenantScope`）。
- 非系统用户访问流程列表时受数据范围约束：未给流程配置规则时默认只看本人相关实例（发起/参与/委托代办）。
- 无新增依赖。
