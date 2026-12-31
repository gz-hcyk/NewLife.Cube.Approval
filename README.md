# NewLife.Cube.Approval

> 给任意 NewLife.Cube WebApi 宿主用的通用审批扩展。引用包并注册，即可得到审批菜单、实体、办理接口和设计接口。用户、角色、权限、部门和审计仍用魔方，不另建账号体系。

第 0 轮到第 15 轮的引擎行为都保留；第 16 轮（2026-10-25）是全量审计修复轮——堵住抄送任务可被驳回等越权路径、给同单并发办理加实例版本门（4093）、补齐租户过滤与代办脱敏、上线委托管理页。第 17 轮补上「退回补正」与「发起人终止」：驳回仍是终态，退回把单据放回同一实例的待补充；发布前增加宿主校验钩子。第 21 轮新增办理人规则「发起人」（initiator，派给发起操作人，代发起时为代发起人），并新增 MVC 页面包 `NewLife.Cube.Approval.Mvc`，其流程定义界面用 bpmn-js Modeler 与 FlowGraph JSON 双向转换。请假只是示例业务，不在核心包里。实现记录见 [IMPLEMENTATION.md](IMPLEMENTATION.md)。

## 包

| 包 | 版本 | 作用 |
|----|------|------|
| `NewLife.Cube.Approval` | 1.3.0 | 审批实体、发布和运行时。连接名 `Approval` |
| `NewLife.Cube.Approval.Web` | 1.3.0 | 区域、菜单、办理/设计控制器，以及 `AddApproval` / `UseApproval`。依赖上一行 |
| `NewLife.Cube.Approval.Mvc` | 1.3.0 | MVC 页面包（Razor）：拖拽式表单设计页与基于 bpmn-js 的流程定义界面，静态资源内嵌，调用 WebApi 包既有设计接口 |

当前依赖 `NewLife.Cube` 6.17.2026.1202，核心包另依赖 `NewLife.XCode` 12.4.2026.1201。Cube 6.17 的 `AreaBase` 构造函数为两个参数，引用方必须用 6.17 重新编译，不能只升级宿主。

本地打包（三个 nupkg 都要放进源；Web/Mvc 包依赖引擎包）：

```bash
dotnet pack Approval.sln -c Release -o artifacts
```

三个包共用 `Directory.Build.props` 的 `Version`，发版时用同名 git 标签（如 `1.3.0`）触发 `.github/workflows/release.yml`，自动打包三个 nupkg 并推 GitHub Packages、创建 Release。

## 下游怎么跟进更新

1. **看变更**：升级前读 [CHANGELOG.md](CHANGELOG.md)，重点看「升级注意」——权限位号、删列、唯一索引这类要人工处理的都在里面。
2. **拿包**：从 GitHub Packages 引用，或 `dotnet nuget add source https://nuget.pkg.github.com/gz-hcyk/index.json -n approval -u <用户名> -p <PAT>`；本地试装直接 `dotnet nuget add source <artifacts 目录>`。
3. **改版本**：只改 `<PackageReference>` 的 `Version`，三个包版本一致（统一用同一个版本号）。

```xml
<PackageReference Include="NewLife.Cube.Approval.Web" Version="1.3.0" />
```

```xml
<!-- nuget.config 里登记包源 -->
<add key="approval" value="https://nuget.pkg.github.com/gz-hcyk/index.json" />
```

## 绿色项目怎么接

已有 Cube WebApi 宿主时，加上 Web 包即可，不必复制控制器或实体。

```xml
<PackageReference Include="NewLife.Cube.Approval.Web" Version="1.3.0" />
```

连接名是 `Approval`。可以单独一个库，也可以和宿主库指向同一个文件。用户和角色仍在 `Membership`。

```json
"ConnectionStrings": {
  "Membership": "Data Source=Data/Membership.db;Provider=sqlite;Journal Mode=Wal;BusyTimeout=30000",
  "Cube": "Data Source=Data/Cube.db;Provider=sqlite;Journal Mode=Wal;BusyTimeout=30000",
  "Log": "Data Source=Data/Log.db;Provider=sqlite;Journal Mode=Wal;BusyTimeout=30000",
  "Approval": "Data Source=Data/Membership.db;Provider=sqlite;Journal Mode=Wal;BusyTimeout=30000"
}
```

`Program.cs` 在原来的 `AddCube` / `UseCube` 旁边各加一行：

```csharp
using NewLife.Cube;
using NewLife.Cube.Approval;
using NewLife.Log;
using ILog = NewLife.Log.ILog;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers(options =>
{
    options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
});
builder.Services.AddCube();
builder.Services.AddApproval();

DefaultTracer.Instance ??= new DefaultTracer();
builder.Services.AddSingleton<ITracer>(_ => DefaultTracer.Instance!);
builder.Services.AddSingleton<ILog>(XTrace.Log);

var app = builder.Build();
app.UseCube(app.Environment);
app.UseApproval();
app.Run();
```

`AddApproval` 会加载审批程序集、挂上控制器，并扫描 `Approval.Data.Entities` 里的枚举 LOV。`UseApproval` 会调用 `UseCubeLov`，并把审批菜单上的权限位授给 `admin` 的角色。

授权模型是三层（第 14/15 轮定型，别再给办理动作加回权限位）：办理类端点（发起/同意/驳回/退回补正/转办/撤回/重提/终止/加签/待办/已办/抄送/查看/检索/委托管理）只校验登录，数据边界在实体层由 `ApprovalException` 4031 把守；特权位只有两个——监控 64、选人 256（`Candidates` 返回全量用户目录，按需授予）；设计类端点（表单/流程）仍按菜单位授权（16 发布、32 保存设计）。自定义位全部压缩在 16~256 五档内，128 留空备用。

宿主如果已经为自己的枚举调用过 `AddCubeLov` / `UseCubeLov`，改成 `AddApproval(scanLov: false)` 和 `UseApproval(useLov: false)`，并把 `Approval.Data.Entities` 加进原来的 `ScanNamespace`。

启动后菜单来自 `GET /api/Admin/Index/GetMenuTree`：审批办理、委托代理、表单定义、流程定义。办理接口在 `/api/Approval/Runtime/*`，委托接口在 `/api/Approval/Delegation/*`，设计接口在 `/api/ApprovalAdmin/FormDefinition/*` 和 `/api/ApprovalAdmin/Process/*`。

业务单据不要放进核心包。自己的表订阅状态变化，按实例编号回写：

```csharp
using Approval.Data;

ApprovalHost.InstanceChanged += instanceId =>
{
    var inst = ApprovalInstance.FindById(instanceId);
    if (inst == null) return;
    // 按 inst.Status 回写自己的业务单
};
```

同意、驳回、退回补正、撤回、重新提交、终止（含同一请求号重放）都会触发。重放只还给当初写下这条历史的操作者；别人拿着同一个请求号，包括网关自动生成的 `choose-轮次-节点`，会被拒绝，拿不到单据。引擎里的业务主体仍是魔方用户编号，字段键 `studentUserId`、办理人规则 `subjectCounselor` 是第 0–10 轮的引擎契约，不是请假表。

## 驳回、退回补正与终止

- **驳回**（`Reject`）是终态：实例进入已驳回（3），本轮待办取消，不能在同一张单上重提。
- **退回补正**（`Return`）给「材料不全但可以补」的场景：只有审批待办可以退回，意见必填；实例进入待补充（6），本轮待办取消，历史动作 `return`。发起人随后用 `Resubmit` 在同一实例上提交，轮次加一，仍走发起时绑定的流程版本。
- **终止**（`Cancel`）只允许发起人：审批中、待补充、撤回后的草稿都可终止，实例进入已取消（4，宿主可映射为「已撤销」），不能重提。代发起时只有代发人（发起人）能终止。
- 三个动作都要求请求号并支持同一请求号重放；待补充同时出现在发起人的 `Drafts` 和办理人的 `Done` 里。

宿主可以在发布前挂业务校验，把平台强制节点、必填办理人等规则留在宿主编：

```csharp
ApprovalProcess.Validating += (process, definition) =>
{
    // 返回非空字符串即拒绝发布（4221）
    return definition.Contains("\"platformReview\"") ? null : "缺少平台强制审核节点";
};
```

多个订阅者按注册顺序执行，第一个返回错误的直接拦下发布。

## 多租户

`AddApproval` 默认开启魔方内置多租户（`CubeSetting.EnableTenant`），不需要额外配置。不想用时传 `AddApproval(enableTenant: false)`，此时完全不干预宿主配置，行为与 1.0 相同。

隔离模型是**单库共享 + TenantId 列**，即魔方标准做法：审批全部 13 张表（分类、表单定义、表单版本、流程、流程版本、节点、连线、实例、表单值、字段值、任务、历史、委托范围）都带 `TenantId` 列并实现 `ITenantScope`，由 `TenantInterceptor` 统一处理：

- 查询自动附加 `TenantId = 当前租户`，跨租户按主键也查不到（办理、撤回按「不存在」拒绝，不泄露存在性）；
- 写入自动回填当前租户，实例、表单值、字段值、待办、历史在发起那一刻全部带上租户；
- 管理后台（`TenantId = 0`）不加过滤，看全量，用于跨租户审计。

用户、角色、部门仍是魔方的，不按租户拆。谁能进哪个租户由 `TenantUser` 成员关系决定，与审批引擎无关。

租户识别按魔方中间件优先级：`X-Tenant` 请求头（传租户**编码**）> `?tenantId=` 查询串 > Cookie。显式带了租户但不存在或已禁用，请求直接 400「租户不存在或已禁用」。Cube 6.16 认证层对已认证的普通用户 fail-closed：请求未携带租户标识，或用户不是该租户的有效 `TenantUser` 成员时，返回 403「无权限访问当前租户」；系统角色与未开启多租户时不校验。实体层 `TenantInterceptor` 在无租户上下文（`CurrentId <= 0`）时不过滤，便于管理后台与单租户宿主。审批菜单（办理、委托代理、表单定义、流程定义及两个区域共 6 处）声明 `Admin | Tenant` 双可见，租户模式和管理后台都能打开。

注意：XCode 的无参 `FindAll()` 不走租户拦截器（返回全表）。审批侧全部列表查询都改成了带条件的表达式查询（含恒真条件的兜底写法 `_.Id > 0`），新增查询时不要退回无参 `FindAll()`。

1.0 升级注意：租户化后表单/流程的 `Code` 和实例的 `No` 从全局唯一改为 `(TenantId, Code/No)` 联合唯一，否则两个租户不能有同编码表单。`UseApproval` 启动时会自动清理这四个遗留全局唯一索引；清理失败不阻断启动，最坏情况留待手工 `DROP INDEX`。

升级后每个租户的实例编号从 1 开始独立计数（`No` 按租户作用域计数），这是联合唯一索引的对应行为。

多租户相关测试见 `Approval.Tests/Round11Tests.cs`：写入回填、查询隔离、跨租户办理拒绝、管理后台全量、影子兼容、菜单双可见，以及非法租户头的 400 拒绝。

## 办理页通用查询栏

办理台（`samples/web` 的 `RuntimeDesk.vue`，`/Approval/Runtime`）的待办 / 抄送 / 已办 / 草稿 / 检索页签共用一条查询栏，条件由后端过滤（不是前端本地过滤）：

| 条件 | 参数 | 口径 |
|------|------|------|
| 流程 | `processId` / `processName` | 实例 ProcessId 或流程名包含匹配 |
| 标题 | `title` | 实例标题包含匹配 |
| 发起人 | `initiatorId` / `initiator` | 发起人编号，或姓名/登录名关键字 |
| 发起部门 | `departmentId` / `department` | 实例 DepartmentId，或部门名包含匹配 |
| 发起时间 | `start` / `end` | 实例 `StartTime` 范围；只传日期时结束日按当天 23:59:59 |
| 当前办理人 | `assigneeId` / `assignee` | 任务办理人编号，或姓名/登录名关键字 |
| 指定办理人 | `handlerId` / `handler` | 任意历史任务（含已办、转办）的办理人，不要求仍在待处理 |
| 流程状态 | `status` | 0 草稿 / 1 审批中 / 2 已通过 / 3 已驳回 / 4 已取消 / 5 已终止 / 6 待补充 |
| 逾期 | `overdue` | `true` 只看已逾期、`false` 只看未逾期（任务级条件） |

四个列表端点 `GET /api/Approval/Runtime/{Inbox,Done,Cc,Drafts}` 与 `GET /api/Approval/Runtime/Search` 都接受上述查询参数（与分页参数 `pageIndex`/`pageSize` 并用）；不传时行为与旧版一致。条件只过滤，不扩大「本人 + 有效委托」的可见底集：

- 待办/已办/抄送：先取本人与有效委托范围内的任务，再按实例条件与办理人条件过滤；
- 草稿：只查本人发起的草稿/待补充，状态条件未指定时强制收窄为草稿+待补充；草稿没有待处理审批任务，指定「当前办理人」「逾期」返回空；
- 检索：先做可见性与隐藏字段脱敏，再套用通用条件，最后分页；「当前办理人」「逾期」按是否存在命中的待处理审批任务判定。

响应行新增查询栏需要的字段：`processId/processName/initiatorId/initiatorName/departmentId/departmentName/startTime/instanceStatus/instanceStatusName`（任务行），草稿行同样带 `processName/departmentName/startTime/currentNode`。第 30 轮任务行再增加 `handleStatus/isReceived/currentNode/currentAssigneeNames`（见下节）。新建查询条件模型为 `ApprovalQuery`（核心包），任务分页方法 `InboxPage/DonePage/CcInboxPage` 增加带 `ApprovalQuery` 的重载。

## 流程列表与流程管理设置

审批管理下新增「流程列表」菜单（控制器 `InstanceController`，接口 `GET /api/ApprovalAdmin/Instance/List`）。它列出所有状态的审批流程实例，支持以下筛选：

| 筛选 | 参数 | 口径 |
|------|------|------|
| 流程名称 | `processName` | 实例流程名包含匹配 |
| 发起人 | `initiator`（姓名关键字）/ `initiatorId` | 实例发起人（UserId，代发起时为代发人） |
| 当前办理人 | `assignee`（姓名关键字）/ `assigneeId` | 实例上还有待处理审批任务、且办理人命中该用户 |
| 发起时间 | `start` / `end` | 实例 `StartTime` 范围；只传日期时结束日按当天 23:59:59 |
| 状态 | `status` | 0 草稿 / 1 审批中 / 2 已通过 / 3 已驳回 / 4 已取消 / 5 已终止 / 6 待补充 |

列表行返回实例编号、流程名称、标题、发起人、当前节点、当前办理人姓名、发起时间、状态；按编号倒序分页（`pageIndex` / `pageSize`，返回 `page.totalCount`）。

### 数据范围：流程管理设置

流程定义上增加「流程管理设置」（新表 `ApprovalProcessAdmin`），每行 = 流程 + 授权主体（用户 / 角色 / 部门）+ 数据范围。流程设计页列表的「流程管理」入口可增删规则，接口：

- `GET /api/ApprovalAdmin/Process/Admins?processId=` —— 读取该流程的规则
- `POST /api/ApprovalAdmin/Process/SaveAdmin` —— 新增规则（`subjectType` 1 用户 2 角色 3 部门，`dataScope` 1 全部 2 本部门及下属部门 3 本部门 4 仅本人 5 指定部门）
- `POST /api/ApprovalAdmin/Process/DeleteAdmin` —— 删除规则

规则语义：系统角色看全部；用户 / 角色 / 部门命中多条规则取并集；**流程未配置任何规则时默认仅本人**（发起人、代发人或业务主体，以及名下有待办任务或曾办理过的参与人，含有效委托范围内的代办人）。部门范围按实例的发起部门匹配：本部门 / 本部门及下属部门 / 指定部门（指定部门本身，不含下级）。

前端：`samples/web/src/pages/approval/InstanceListView.vue` 已登记为专用页 `ApprovalAdmin/Instance`；MVC 包提供 `/ApprovalAdmin/InstanceList/Index` 页面（调同一 JSON 接口）。菜单权限沿用菜单查看位（Detail）。

## 工作台 KPI 部件

Web 包内置三个魔方工作台 KPI 小卡（`NewLife.Cube.Widgets.IWidget`，`Category = "Approval"`），由 Cube 的 `WidgetManager` 自动扫描，出现在 `/api/Admin/Index/Dashboard` 的 `kpis` 与 `/Cube/Widget` 部件管理页中，无需额外注册。数字按当前登录用户统计，口径与办理台列表一致（含有效委托范围内的代办任务）：

| 部件名 | 标题 | 口径 | 点击跳转 |
|--------|------|------|----------|
| `ApprovalTodo` | 审批待办 | `ApprovalTask.Inbox`（待我处理） | `/Approval/Runtime` |
| `ApprovalDone` | 审批已办 | `ApprovalTask.Done`（已同意/已驳回/已退回/已转办） | `/Approval/Runtime?tab=done` |
| `ApprovalCc` | 未读抄送 | `ApprovalTask.CcInbox`（待已阅抄送） | `/Approval/Runtime?tab=cc` |

三个部件都不设 `AdminOnly` 与 `Permission`（个人数据，所有登录用户可见），未登录时按 0 返回。三者分别走 `ApprovalTask.InboxCount` / `DoneCount` / `CcInboxCount` 计数，不加载整张任务列表。宿主可用 Cube 自带的 `/Cube/Widget` 页启用/禁用或调整分组顺序（`Parameter` 表 `Widget.Enable` / `Widget.Group`）。`samples/web` 的仪表盘已接入并在顶部展示这三张卡，办理台支持 `?tab=done|cc` 直达对应页签。

## 办理时限与逾期

第 27 轮新增节点级办理时限与逾期提醒。超时动作只有**提醒/逾期标记**一档：不改审批结果、不自动通过或驳回，逾期后办理人仍可正常办理。

- **节点时限**：审批节点可配 `timeoutMinutes`（分钟）。`0` 沿用流程级默认 `defaultTimeoutMinutes`（存在流程版本 `Definition` JSON），`-1` 表示本节点不限时。两个设计器（Vue 流程设计页、MVC bpmn-js 页）都可配置；发布后落 `ApprovalNode.TimeoutMinutes`。
- **任务到期**：到达节点生成待办时算 `ApprovalTask.DueTime`（`< 1900` 的哨兵值表示无期限，抄送不设时限）。
- **逾期扫描**：`ApprovalOverdue.Scan(now, max)` 把 `DueTime<=now` 且仍待处理的任务置 `IsOverdue=true`、写一条「逾期提醒」历史（`action=overdue`，系统操作人 0），并发由条件更新保证只成功一次；同时触发 `ApprovalHost.TaskOverdue`（参数任务编号），宿主可订阅发提醒。
- **定时作业**：Web 包内置 `ApprovalOverdueJob`（`ICubeJob`，`[CronJob("ApprovalOverdue", "0 */5 * * * *", Enable = false)]`），随魔方 `CronJob` 自动注册但**默认不启用**，到「定时作业」页开启或调整表达式。
- **列表与筛选**：`Runtime/{Inbox,Done,Cc}` 的任务行带 `dueTime` / `isOverdue` / `overdueRemindTime`；查询条件加 `overdue`（`true` 只看已逾期、`false` 只看未逾期）。办理台展示「时限」列与详情提示条。

## 接收待办与办理状态（第 30 轮，下游回灌）

本节的通用能力由下游固定资产与低值易耗品系统（Assets）回灌，不依赖任何业务表：

- **接收待办**：`POST /api/Approval/Runtime/Receive`，请求体 `{ "taskId": "...", "requestId": "..." }`；引擎入口 `ApprovalInstance.Receive(taskId, operatorUserId, requestId, clientIp)`。办理人对自己（或有效委托范围内）的待处理审批任务打「已接收」标记，只写一条 `action=receive`、`actionName=接收` 的 `ApprovalHistory`，不改变任务状态、不推进流程、不增加实例版本。同一任务重复接收幂等（即使换了请求号也只留一条）；非办理人 4031、任务已处理 4092、缺请求号 4001。
- **办理状态**：`Runtime/{Inbox,Done,Cc}` 任务行（以及详情里的 `tasks`）新增 `handleStatus`、`isReceived`、`currentNode`、`currentAssigneeNames`。`handleStatus` 在审批中按「是否有人接收待办」显示 `未接收` / `办理中`，终态直接显示实例状态名；`currentNode` / `currentAssigneeNames` 取实例当前待处理审批任务（实例级），与任务行自己的 `nodeName` / `assigneeName`（任务级）区分。
- **指定办理人筛选**：`ApprovalQuery` / `RuntimeQueryInput` 新增 `HandlerId` / `Handler`（编号或姓名关键字），匹配任意历史任务（含已办、转办）的办理人；只匹配当前待处理任务的是 `AssigneeId` / `Assignee`。
- **示例办理台**：`RuntimeDesk.vue` 的待办 / 抄送 / 已办 / 草稿 / 检索页签共用查询栏；任务列表显示「发起人 / 发起时间 / 当前节点 / 当前办理人 / 办理状态」，未接收的待办行可直接点「接收」。

## 可选的 TDesign 页面

NuGet 包不带前端。`samples/web` 是一份完整的魔方 TDesign 壳，用来演示本仓库的宿主。只要办理台、委托页和两个设计页时，把 `samples/web/src/pages/approval/` 拷进自己的前端，并在专用控制器表登记这四行（菜单仍由后端下发，这里只做页面映射）：

- `Approval/Runtime` → 办理台（待办列表会标注「代 X 办」的代办任务）
- `Approval/Delegation` → 委托代理（我委托的/委托我的，新增与停用）
- `ApprovalAdmin/FormDefinition` → 表单设计
- `ApprovalAdmin/Process` → 流程设计

没有这些页时，接口仍然可用。办理和委托控制器没有 `GetPage`，通用实体列表打不开它们。

办理台列表（`/api/Approval/Runtime/{Inbox,Done,Cc,Search}`）接受魔方内置分页参数 `pageIndex` / `pageSize`，无参取第 1 页 20 条；响应 `data` 仍是数组，分页块在顶层 `page`（`PageModel`，含 `totalCount`）。`Candidates` 只有显式带 `pageIndex` 或 `pageSize` 时才分页，并支持 `keyword` 按登录名 / 昵称 / 手机 / 邮箱包含匹配。

### MVC 页面（Razor + bpmn-js）

`NewLife.Cube.Approval.Mvc` 是独立的 MVC 页面包，不依赖 Vue 前端：引用它并调用 `AddControllersWithViews()`（放在 `AddCube()` 之前），宿主即可打开：

- `/ApprovalAdmin/ProcessDesign/Index` —— 流程定义列表
- `/ApprovalAdmin/ProcessDesign/Design?id=` —— 基于 bpmn-js 18 Modeler 的流程设计界面（工具栏：撤销/重做/适应/校验/试算/保存/发布；右侧属性面板：节点名称、处理方式、办理人规则十项、字段权限、连线条件与默认出线）
- `/ApprovalAdmin/FormDesign/Index?id=` —— 拖拽式表单设计页（PC/H5 预览）

两个页面都直接调用 WebApi 包的 `/api/ApprovalAdmin/*` 接口，数据结构仍是 FlowGraph JSON / 表单 schema；bpmn-js 的运行时文件以程序集内嵌资源输出（`/ApprovalAdmin/ProcessDesign/Asset?name=`），无需宿主配置 wwwroot。

## 本仓库的示例

`samples/Approval.Host` 只引用扩展包，并挂上请假示例 `samples/Approval.Leave`（`LeaveRequest`、`LeaveHost`、启动时写入的请假流程）。核心程序集里没有这些类型。

需要 .NET 8 SDK。API 监听 `http://127.0.0.1:5052`。要看页面再加 Node.js 22，管理端是 `http://127.0.0.1:3002`。请写 IP，不要写 `localhost`。

```bash
dotnet build
dotnet test
dotnet run --project samples/Approval.Host
```

另开一个终端：

```bash
cd samples/web
npm install --no-audit --no-fund
npm run dev
```

`samples/web/.npmrc` 里 `engine-strict` 为 false。开发环境 Swagger 在 `http://127.0.0.1:5052/Swagger`。`Config/Cube.config` 里的 `JwtSecret` 只给示例，不能用于生产——宿主在生产环境（`ASPNETCORE_ENVIRONMENT=Production`）检测到该演示密钥会拒绝启动；演示账号也只在非生产环境播种。

| 账号 | 密码 | 说明 |
|------|------|------|
| `admin` | `admin` | 魔方种子管理员。`UseApproval` 会把审批菜单上的权限位授给该管理员所属角色 |
| `student` | `pass1234` | 学生乙，用于本人发起 |
| `counselor` | `pass1234` | 该生辅导员，用于办理待办 |

三个账号在示例里都挂在管理员角色上——第 14 轮之后办理只需登录，挂管理员角色是为了「选人」（256）和「监控」（64）两个特权位的演示。

## 目录

| 路径 | 作用 |
|------|------|
| `NewLife.Cube.Approval` | 可打包的引擎 |
| `NewLife.Cube.Approval.Web` | 可打包的 WebApi 扩展 |
| `NewLife.Cube.Approval.Mvc` | 可打包的 MVC 页面包（模板页 + bpmn-js 流程设计） |
| `samples/Approval.Host` | 薄宿主，只注册扩展并播种请假 |
| `samples/Approval.Leave` | 请假单和状态回写，不进核心包 |
| `samples/web` | 可选 TDesign 页面 |
| `Approval.Tests` | 全量回归用例（86 个） |

## 有意不做

- 用户姓名快照列。实体关联用户一律存 `UserId`，不存 Code 或 displayName；姓名在读取时按 `UserId` 现查（`UserDisplay`）。学籍、部门等宿主信息由接入方按 `UserId` 回自己的表查。
- 完整学籍系统。不建学籍、班级和辅导员档案。
- 令牌表。并行汇聚看任务状态，排他选择记在审批历史的 `choose` 上。
- 流程图上拖拽改线。设计页和办理详情里的图只读。

## 表单子表（table 字段，第 28 轮）

表单字段类型在原有 10 类之外新增第 11 类 **子表 `table`**（明细行）：报销多行、会议多参会人这类单据用它。

```json
{"key":"items","label":"费用明细","type":"table","required":true,"columns":[
  {"key":"name","label":"项目","type":"text","required":true},
  {"key":"amount","label":"金额","type":"amount","required":true},
  {"key":"kind","label":"类型","type":"select","options":[{"label":"交通","value":"traffic"}]}
]}
```

- **列类型**：只允许 9 类标量字段（text / textarea / number / amount / date / select / multiSelect / user / department / switch），**不允许嵌套子表**；列可配必填、选项、最大长度、数值范围与默认值。
- **值校验**：子表值是对象数组（最多 200 行），逐行校验列必填、列类型/范围/选项；未知列报 4221 并定位到「子表名第N行」。
- **表达式边界**：子表字段只支持外层 `visible` / `requiredWhen`，**不支持 `compute`**；子表列不进入表达式作用域。
- **渲染**：`FormFieldInput`/`SubTableField` 按列定义渲染行内控件（只读态显示文本）；Vue 表单设计页与 MVC 表单设计页都已支持子表列配置。
- **检索**：子表不参与关键字检索（`SearchableKeys` 只认顶层键）；行数据存 `ApprovalFormData.Data` JSON，不单独建表。

## 流程条件表达式（第 29 轮）

排他网关上两种条件写法**二选一**，办理人规则新增 `expression` 类型：

```json
// 出线条件：表达式写法（与 field/op/value/logic 互斥）
{"key":"e2","from":"x","to":"a","priority":1,
 "condition":{"expr":"days >= 3 && leaveType == 'personal' && applicant.departmentId > 0"}}

// 办理人：表达式返回用户编号（单个、数组或逗号分隔）
{"key":"a","type":"approve","name":"审批","mode":"any",
 "assignee":{"type":"expression","expr":"days <= 1 ? approverId : [approverId, deputyId]"}}
```

- **表达式能力**：复用第 22 轮的 `FormExpression` 沙箱（Jint，2000 语句 / 200ms / Interop 关闭）。可引用表单字段与 `applicant` / `initiator` / `instance`；可用 `IF`、`AND`、`OR`、`NOT`、`SUM`、`MAX`、`MIN`、`ROUND`、`ABS`、`CEIL`、`FLOOR`、`LEN`、`CONCAT`、`LEFT`、`RIGHT`、`MID`、`TRIM`、`UPPER`、`LOWER`、`INCLUDES`、`EMPTY`、`COALESCE`、`NUM`、`STR`、`NOW`、`TODAY`、`DAYS`。禁 `eval`/`Function` 等绕过白名单的调用。
- **缺失字段**：出线条件与办理人表达式求值时，缺失的字段按 `null` 参与，条件不成立走默认出线，不会把单据卡死（表单联动仍按第 22 轮约定对未定义名字报 4221）。
- **校验**：保存草稿/发布时校验语法与白名单（4222）；设计页的 `ValidateDesign` 还会按绑定的表单 schema 核对表达式引用的字段是否存在，错误落到 `edge`/`node` 定位。
- **办理人表达式边界**：纯表达式只返回用户编号，沙箱里不查库（不支持 `ROLE()`/`DEPT()` 之类）；要按角色/部门找人仍用结构化规则。
- **设计器**：Vue 流程设计页连线条件可选「表达式」写法、节点办理人可选「表达式办理人」、试算弹窗可填模拟表单值；MVC bpmn-js 设计页属性面板同步支持。
