# 审批运行时切片实现记录

> 本文件随通用审批产品迁入 [NewLife.Cube.Approval](https://github.com/gz-hcyk/NewLife.Cube.Approval) 仓库根目录。源是 [cube-webapi-skills](https://github.com/gz-hcyk/cube-webapi-skills) 分支 `cursor/approval-runtime-slice-ea37` 的 `examples/approval`。下文里的 `examples/approval` 指当时的示例根；现在的布局见下一节。怎么跑以根目录 README 为准。

## 包与示例拆分

日期：2026-10-05。第 0–10 轮行为不改。变的是谁可以引用。

| 工程 | 包 | 放什么 |
|------|----|--------|
| `NewLife.Cube.Approval` | `NewLife.Cube.Approval` 1.1.0 | 实体、发布、运行时、`ApprovalHost.InstanceChanged` |
| `NewLife.Cube.Approval.Web` | `NewLife.Cube.Approval.Web` 1.1.0 | `Approval` / `ApprovalAdmin` 区域、办理和设计控制器、`AddApproval` / `UseApproval` |
| `samples/Approval.Leave` | 不打包 | `LeaveRequest`、`LeaveHost`、`LeaveSample` |
| `samples/Approval.Host` | 不打包 | 只引用 Web 包，注册一行，并播种请假 |
| `samples/web` | 不打包 | 可选 TDesign。办理台和两个设计页在 `src/pages/approval` |

核心程序集不再引用 `LeaveHost`。同意、驳回、撤回、重新提交（含同一请求号重放）改为 `ApprovalHost.Notify`。请假示例在 `LeaveHost.Attach` 里订阅，把状态抄回 `LeaveRequest`。没有订阅时引擎照常跑。

`studentUserId` 和办理人规则 `subjectCounselor` 留在引擎里。它们是业务主体契约，不是请假表。请假表只在示例程序集。

连接名仍是 `Approval`。宿主把这条连接串指到自己的库文件，审批表就和宿主落在同一个数据库；用户、角色、部门、权限、审计继续走魔方的 `Membership`。

绿色项目只加 `PackageReference`，调用 `AddApproval()` 和 `UseApproval()`。不复制控制器、实体或示例里的请假代码。TDesign 页面不在 nupkg 里，要办理台时再拷 `samples/web/src/pages/approval`。

打包：`dotnet pack Approval.sln -c Release -o artifacts`。测试：`dotnet test`。示例宿主：`dotnet run --project samples/Approval.Host`。

日期：2026-10-05。范围是 `examples/approval`。第 3 轮增加 `examples/approval/web` 的 TDesign 管理端。不重建魔方的用户、角色、部门、菜单和登录。

技能以 main 上的 `cube-webapi-backend/SKILL.md` 为准。PR #2（`cursor/skill-fix-from-ledger-validation-7836`）当时仍是草稿，冲突处采用该分支：`net8.0`、`NewLife.Cube 6.15.2026.901`、`NewLife.XCode 12.2.2026.901`、`Swashbuckle.AspNetCore 6.9.0`，SQLite 连接串使用 `Data Source=...;Provider=sqlite`。

## 结论

在技能仓库里 `dotnet build examples/approval/Approval.sln` 成功（本仓库在根目录执行 `dotnet build`）。第 0 轮 4 个测试通过。第 1 轮补上待办、已办、转办、撤回、会签和依次审批。第 2 轮补上排他网关、成对并行、抄送已阅、向后加签一级和监控数据范围后，`dotnet test` 为 12 个测试、0 失败。Web 项目仍能通过 `WebApplicationFactory` 启动。

第 1 轮到第 9 轮验收已通过。第 10 轮把办理详情默认改成时间线，流程设计页以流程图为主、节点属性放进抽屉，排他出线可以按表单字段选路。`dotnet test` 为 36 个测试、0 失败。`npm run build` 通过。

## 已通过

实体方法（不经 HTTP）：

- 表单草稿发布为不可变版本。已发布结构再改、已发布节点再改，都返回 4091。
- 会签、依次审批写入节点（`ApproveMode` 分别为 All、Sequential）。第 0 轮只保存不执行；第 1 轮起按规则执行。
- 办理人为空时返回 4223，实例和表单数据回滚。
- 本人发起：学生字段与当前用户不一致时返回 4221；成功后业务主体和发起人是当前用户，`ProxyUserId = 0`，标题为「学生乙的请假」。
- 代发起：必须选择学生。标题为「辅导员丙代学生乙发起的请假」。历史动作名是「代发起」，意见里有代发人和业务主体。待办标题与实例标题相同。
- 同一请求号再次发起返回原实例。
- 或签：一人同意后，同节点另一待办变为已取消；后者再同意返回 4092。
- 指定成员、指定角色、部门负责人、该生辅导员四段都能走到。部门负责人取发起人部门，代发起时是代发人的部门负责人，不是学生部门的负责人。辅导员取实例上的 `CounselorUserId`（来自表单 `counselorUserId`），不是代发人，也不是代发人的部门负责人。
- 驳回意见必填。驳回后状态为已驳回，历史含「已退回发起人：学生乙」。代发起时发起人是代发人。
- 表单数据主键等于实例主键。
- 历史 `Update` / `Delete` 返回 4091。

第 1 轮实体测试：

- 待办只含当前办理人的待处理审批任务；已办含已同意、已驳回、已转办。转办后原办理人进入已办，接任人进入待办。
- 会签两人：一人同意后流程仍在审批中，另一人仍有待办；另一人再同意才通过。其中一人驳回则实例驳回，意见含退回发起人，其余待办不再挂起。
- 依次审批按用户编号顺序一次只产生下一位；未轮到的人不在待办里。三人都同意后通过。
- 代发起后，业务主体不能撤回，发起人（代发人）在无人同意、驳回、转办、加签前可以撤回，实例回到草稿，待办取消。转办之后再撤回返回 4091。

第 2 轮实体测试：

- 排他网关：`days >= 3` 走长假审批；天数更小、字段缺失、或天数不是数字时走默认出线。默认出线写在连线的 `IsDefault` 上，条件仍在已发布版本的 `Definition` JSON 里。
- 成对并行：分支和汇聚各用一个并行节点。两边都有待办时，一边同意后实例仍在审批中；两边都同意才通过。一边驳回则实例驳回，另一边待办取消。
- 抄送不挡住审批。审批人同意后实例可以通过，抄送仍是待处理，且不出现在审批待办里。接收人标已阅后状态为已阅；别人标已阅返回 4031，重复标已阅返回 4092。已阅不增加实例版本。撤回会把尚未阅读的抄送一并取消。
- 向后加签只允许一级。加签后原任务变为已同意，同节点出现来源为加签的待办，实例仍在审批中。或签的另一人先同意也不会往下走，要等加签人同意。加签任务再加签返回 4091。加签之后不能撤回。
- 监控角色的数据范围是本部门，且不是系统角色。外部门发起的单据不出现在监控列表里，但办理人自己的待办仍能看到这张单。本部门发起的单据出现在监控列表里。单条 `FindById` 不受这层过滤影响。

第 3 轮 HTTP（页面实际调用的接口）：

- `GET /api/Admin/Index/GetMenuTree` 含审批办理、表单定义、流程定义。前端不手写业务菜单，侧栏只渲染这棵树。
- `GET /api/Approval/Runtime/Me`、`Candidates`、`Processes`、`Inbox`、`Done`、`View`。
- 本人发起把学生改成别人返回 4221。代发起标题、业务主体和辅导员仍按该生解析，辅导员不是代发人。
- 转办后原办理人进入已办，接任人待办里可以同意并通过。
- `GET /api/ApprovalAdmin/FormDefinition` 能列出请假表单；`Design` 读出字段；`SaveDesign` 后再次读取能看到新字段。
- `GET /api/ApprovalAdmin/Process/Design` 返回只读节点，审批节点的办理人规则文案是「该生辅导员」，处理方式是「或签」。节点上带字段权限文案（可编辑、只读、隐藏），设计页仍不能改连线。

第 4 轮：

- 撤回后只有发起人可以 `Resubmit`。代发起时业务主体重提返回 4031。状态必须是草稿，运行中重提返回 4091。轮次加一，`ProcessVersionId` 仍是发起时那一版，即使后来又发布了新版本也不换。历史动作是 `resubmit` / 「重新提交」。新一轮在无人同意、驳回、转办、加签前仍可撤回。
- 本人发起和代发起的身份在重提时冻结：不能改业务主体，也不能把代发起改成本人发起。开始节点上可编辑的辅导员会写回实例，新一轮待办按新的 `CounselorUserId` 解析。
- 字段规则写在已发布流程 `Definition` 的节点 `fields` 上，键是节点 key（开始节点样例是 `s`，不是 `start`）。没列出的字段按可编辑。发起时隐藏字段或未知字段返回 4221；除 `studentUserId` 外的只读字段不能由客户端提交。同意和驳回时，隐藏字段返回 4221，只读字段必须等于当前值，可编辑字段覆盖当前表单。`studentUserId` 即使标成可编辑，也不能改成另一个人。不带表单的同意、驳回不改表单。非法字段在认领任务之前拒绝，事务回滚，任务仍是待处理。
- 请假样例：开始节点学生只读、辅导员和事由可编辑、天数隐藏；审批节点学生、辅导员、事由只读，天数可编辑。事由在表单结构上标了 `search: true`。
- `GET /api/ApprovalAdmin/FormDefinition/ByCategory` 按启用的分类列出表单和流程。请假样例挂在编码 `student-affairs`、名称「学工」下。没有单独的分类菜单。
- `GET /api/Approval/Runtime/StartForm` 返回开始节点字段权限。`Drafts` 列出当前用户撤回后的草稿。`View` 带 `round`、`processVersionId` 和各节点 `nodeFields`。

第 5 轮：

- 办理人 `applicant`（相对申请人）是发起人 `UserId`。代发起时待办在代发人身上，不在学生身上。
- 办理人 `deptMember`（指定部门成员）取 `departmentId` 或 `departmentIds` 里启用的用户。部门写在办理人 JSON 里，节点表没有单独的部门列。没写部门时发布返回 4222。停用用户和其他部门的人不进待办。
- 发起人自选、表单内联系人、角色与部门交集在第 6 轮补上，规则名是 `starterPick`、`formContact`、`roleDept`。
- 并行分支里的排他网关，每一条出线都要汇入同一个汇聚。有一条通向结束节点，或两条通向不同汇聚，发布返回 4222。运行时把选中的出线记在历史动作 `choose` 上，汇聚不再等待没走进去的审批节点。
- `LeaveHost.Submit` 写入 `LeaveRequest`（`StudentId`、`ApprovalInstanceId`、状态、事由）并调用现有发起。同意、驳回、撤回、重新提交后把实例状态抄回请假单。学生编号就是魔方用户编号。发起人自选经 `AssigneePicks` 交给同一条发起。

第 6 轮：

- `starterPick`（发起人自选）发布时不要求用户编号。发起或重新提交时用 `AssigneePicks` 传入 JSON 对象，键是节点 key，值是用户编号或编号数组。这份名单写在表单值的 `_starterPicks` 上，不进表单结构，发起时的未知字段校验不会拒绝它。代发起时由代发人选择，待办落在被选中的启用用户上，不会自动落到学生或代发人。没选或选中的人都停用时返回 4223，实例回滚。
- `formContact`（表单内联系人）是通用规则，不限于辅导员。发布时必须写 `field`，否则 4222。运行时读当前表单该字段的用户编号（或编号数组），只取启用用户。`subjectCounselor` 仍只读实例上的 `CounselorUserId`（发起时从 `counselorUserId` 抄来），代发人不会变成辅导员。
- `roleDept`（角色与部门交集）发布时角色和部门都要有，缺一返回 4222。待办只包含同时具备该角色且属于这些部门的启用用户。只有角色、只有部门、或已停用的人都不进待办。
- 字段值索引表是 `ApprovalFieldValue`（实例、字段键、字段值，实例加字段唯一）。第一次访问会在审批事务外同步建表：这张表的第一次操作是查询，而进程里其它实体已经做过模型检查时，XCode 不会再为后加载的实体建表。发起、同意、驳回、重新提交保存表单后，按该版本 `SearchableKeys` 重建。字符串按原文写入，不用带引号的 JSON。`FindMatches` 和 `GET /api/Approval/Runtime/Search?field=reason&keyword=` 做包含匹配，关键字为空返回 4001。请假样例的可检索字段仍是 `reason`，「回家」能命中「回家一天」。
- 令牌表仍然不做。并行和排他的正确性仍靠任务状态和历史动作 `choose`。

HTTP（`WebApplicationFactory` 启动示例宿主，关闭 Cookie，只带 Bearer）：

- `POST /Auth/Login` 可用测试用户登录。
- 同一条已发布请假流程：本人发起学生字段被改掉返回 4221；本人发起成功后待办人是表单里的辅导员；辅导员驳回，历史含退回发起人。
- 代发起标题、历史、`proxyUserId`、`subjectUserId` 正确。待办人是学生的辅导员，不是代发人。辅导员同意后实例状态为已通过。

## 本轮失败与修复

编译：

- `EntityCache.Clear` 和 `ISingleEntityCache.Clear` 必须带原因。运行时清理缓存已补上 `"runtime"`。
- 控制器里的 `User` 指向 `ClaimsPrincipal`。取当前魔方用户改为 `XCode.Membership.User.FindByID`。

测试过程中看到、但不是引擎缺陷的现象：

- 自定义权限位不会因为角色 `IsSystem` 自动放行。宿主扫完菜单后，测试把「发起 / 同意 / 驳回 / 查看单据」授给测试角色并 `Update`，之后 HTTP 才返回 200。菜单上的权限串是 `16#发起,32#同意,64#驳回,128#查看单据`。
- `HttpClient` 默认保存登录 Cookie。后一次请求同时带旧 Cookie 和新 Bearer 时，当前用户仍是上一个登录人，同意接口返回 4031。测试关闭了 Cookie。

实体测试第一次就通过，其中包括回滚、表单主键和辅导员解析。修复测试夹具后再跑，全量通过；又完整跑了一轮，仍是 4 通过、0 失败。没有进入第三轮产品修复。

## 与设计文档的差异

- 流程草稿仍把图放在版本 `Definition` JSON 里。发布时另外写成 `ApprovalNode`、`ApprovalTransition` 行。DBDD 只要求 JSON；本切片按任务把节点和连线也做成了实体。运行时读的是这两张表。
- 领域方法在 `Approval.Data` 的 Biz 上，Web 只做薄控制器。SDD 里的独立引擎程序集没有单独建，Data 也不引用 Cube。
- 审计拦截器 `AllowEmpty = true`。这样无登录的实体测试可以写定义和实例；有登录时仍会填充用户和 IP。DBDD 对定义要求不允许空。
- 分类表是 `ApprovalCategory`（编码唯一、名称、排序、启用、备注）。表单和流程用已有的 `CategoryId` 挂上去。手写实体的列必须带 `DataObjectField`，否则 XCode 不会映射 `Sort`、`Enable`、`Remark`，启用标记读回来一直是关的，按分类列表会是空的。
- 可检索字段先记在表单版本的 `SearchableKeys`（结构里 `search: true` 的键，逗号分隔）。第 6 轮按这些键维护 `ApprovalFieldValue`，并用 `GET /api/Approval/Runtime/Search` 做包含检索。请假样例的可检索字段是 `reason`。没有按其它字段做全文索引。
- 没有令牌表。本仓库的模型里没有这张表。并行汇聚仍看各分支任务是否办完；排他网关选了哪条出线，记在审批历史的 `choose` 上，用来跳过没进入的分支。
- 业务主体仍不建学生信息表。`SubjectLink.UserId` 只返回实例的 `SubjectUserId`。请假宿主 `LeaveRequest` 也只保存这个用户编号和审批实例编号。
- 部门负责人和相对申请人按发起人。指定部门成员按规则里的部门，不按发起人部门自动填充。发起人自选按代发人（本人发起时就是发起人）提交的名单。表单内联系人按规则点名的表单字段。角色与部门取交集。只有「该生辅导员」按业务主体。辅导员不是新的用户表，而是发起时从表单 `counselorUserId` 抄到实例的用户编号。
- 会签、依次审批从第 1 轮起会执行，不再返回 4222。
- 待办和已办做在隐藏的运行控制器上（`Inbox` / `Done`），没有按 SDD 拆成单独的只读实体控制器。查询只按办理人过滤，不套数据范围。已阅、加签、监控、选人、委托管理也在这个控制器族上。第 14/15 轮之后办理类端点不再挂权限位（只校验登录，越权由实体层 4031 把守），仅监控 64 与选人 256 两个特权位按需授予——现行位表见「怎样运行」一节。
- 撤回回到草稿，表单保留。重新提交在第 4 轮接上：轮次加一，流程版本不变。
- 节点没有单独的 `allowTransfer` 开关，待处理任务默认可转办。模型里没有 `FromTaskId`，接任任务用相同 `Seq` 和来源「转办」接上原任务。
- 排他网关按已发布 `Definition` 里的条件 JSON 选择出线，优先级小的先判断，都不成立走 `default`。连线表同时记下 `IsDefault` 和 `Priority`，没有单独的条件列。条件变量 `applicant.userId`、`applicant.departmentId` 指发起人（代发起时是代发人），不是业务主体。
- 并行网关不成对、同时分支又汇聚、分支里出现结束节点或嵌套分支，发布时返回 4222。汇聚要等每条已经进入的审批分支都没有待处理任务。排他网关在并行分支里时，全部出线都要汇入同一个汇聚；没选中的出线不阻塞汇聚。非排他节点若有多条出线，发布校验和运行时仍只沿 `Priority`、`Sort` 最小的一条。
- 或签在同节点还有待处理的加签任务时不取消其他人、也不前进。驳回和撤回会取消该实例上全部待处理任务，包括其他并行分支和抄送。或签同意仍只取消同一节点的其余审批待办。
- 实例实现了 `IDataScope`，但没有注册 `DataScopeInterceptor`。只有 `Monitor` 调用 `ApplyScope`。待办和已办仍只按办理人过滤。
- 没有学生信息系统。请假实例用 `SubjectUserId` 和可选的 `ProxyUserId`。宿主只有 `LeaveRequest` 这一张表。
- 第 7 轮起流程设计页可编辑。`GET /api/ApprovalAdmin/Process/Design` 返回草稿（没有草稿时返回已发布定义）以及表单字段、用户、角色、部门，`readOnly` 为 false。保存草稿和发布仍走原来的接口，校验失败的文案显示在编辑区。表单设计页可以改字段并发布，保存时保留 `search: true`，避免下次发布把可检索键清掉。
- 已有请假样例如果已发布结构里没有天数，或流程定义里没有字段权限，启动时会再发布一版，旧版本归档。不改已经发出去的版本行。
- 审批菜单上的自定义权限位超出 `PermissionFlags.All`。Web 启动后把这些位授给名为 `admin` 的用户所属角色，否则管理员打开待办、转办会 403。其他角色仍要在菜单上单独勾选。
- 前端 `specialControllers.ts` 登记了四张审批页（办理台、委托代理、表单设计、流程设计），因此和技能资产不完全一致。这是页面注册，不是另写一套 HTTP。登录页只改了左栏文案。
- 本次 `tdesign-starter-cli@0.5.3` 没有生成 `.husky/` 和 `.vscode/`。对齐校验对此是提醒，不是失败。

## 怎样运行

```bash
dotnet build
dotnet test
dotnet run --project samples/Approval.Host
```

开发环境监听 `http://127.0.0.1:5052`，Swagger 在 `/Swagger`。`Config/Cube.config` 里的 `JwtSecret` 只给示例，不能用于生产——第 16 轮起宿主在生产环境（`ASPNETCORE_ENVIRONMENT=Production`）检测到该演示密钥会拒绝启动，`CorsOrigins=*` 会打告警。魔方初始化后的管理员仍是框架种子的 `admin` / `admin`。进程启动时会把审批菜单上声明的全部权限位授给该管理员的角色。

管理端和 API 一起开：

```bash
cd samples/web
npm install --no-audit --no-fund
npm run dev
```

前端开发服务器是 `http://127.0.0.1:3002`。`/api`、`/Auth` 等请求代理到 `http://127.0.0.1:5052`（不要写成 localhost）。迁出时的 Node 是 22.14，脚手架里的 `lint-staged` 要求 22.22.1 以上；本仓库 `samples/web/.npmrc` 已把 `engine-strict` 设为 false，因此 `npm install` 不必再加 `--engine-strict=false`。生产构建是 `npm run build`。

登录后侧栏来自 `GetMenuTree`：审批办理（待办、抄送、已办、草稿、检索、同意、驳回、转办、加签、已阅、撤回、重新提交、本人发起或代发起）、委托代理（我委托的/委托我的，新增与停用；待办列表以「代 X 办」标注代办任务）、表单定义、流程定义。流程定义可以增删节点、调整顺序、改连线和排他条件、设置或签/会签/依次，以及全部办理人规则和字段权限。本人发起时学生锁定为当前用户；代发起必须选择学生；辅导员按该生选择，不会自动填成代发人。流程里有发起人自选节点时，发起对话框按节点选择办理人。检索页按事由包含匹配。发起对话框不展示隐藏字段，只读字段不可改；选人接口（特权位 256）不可用时不再连坐发起对话框，只是代发起/选辅导员/自选办理人给提示。同意和驳回只提交当前节点可编辑的字段。撤回后到草稿页打开单据，可以重新提交；天数在开始节点是隐藏的，审批节点才可填。

非生产环境下，进程启动时如果还没有编码 `leave` 的表单和流程，会写入一条已发布的请假样例，并挂到分类「学工」（`student-affairs`）。字段是学生、该生辅导员、事由（可检索）、天数；节点是开始、或签审批（办理人规则「该生辅导员」）、结束。同时补两个示例账号，都挂在管理员角色上（第 14 轮后办理只需登录，挂管理员角色是为了演示选人 256 与监控 64 两个特权位）：`student` / `pass1234`（学生乙）、`counselor` / `pass1234`（该生辅导员）。已有同名用户则跳过；生产环境不播种任何演示数据。表单或流程已存在但结构还是旧样例时，会再发布一版。表单页不能从空白新建定义。表单列表带分类列，数据来自 `ByCategory`。

审批权限位（第 15 轮收缩后的现行模型，旧位号 64 驳回/128 查看/512–8192 已全部回收）：系统位 1/2/4/8；自定义位 16 发布、32 保存设计（均在 ApprovalAdmin 菜单）、64 监控（RuntimeController.Monitor）、256 选人（RuntimeController.Candidates）、128 留空备用。办理类端点只校验登录，数据边界在实体层（4031）。拉候选人用的是 256。表单和流程的「读取设计」用各自菜单上的查看位（Detail=1），保存设计是 32，发布是 16。

业务错误码全集：4001 参数缺失/非法（含请求号占用系统保留前缀 `choose-`）、4031 越权（非办理人/跨租户/无权重放）、4041 数据不存在（含跨租户按不存在处理）、4091 状态或冲突（非法状态迁移、不可变版本、重复委托、非审批任务办理）、4092 重复处理（任务已被办理、重复已阅）、4093 乐观并发（单据已变化，请刷新后重试；第 16 轮起每次办理都会原子递增实例版本，并发办理同一单据只有一个能成功）、4221 身份/字段校验（学生字段不符、隐藏或只读字段、停用用户）、4222 发布校验不通过、4223 办理人为空或不可用。

生成实体里的可空警告来自 xcode 输出，本轮没有手改 `*.cs`。

## 第 7 轮

- 流程设计页可以添加、移除、上移、下移开始、审批、抄送、排他网关、成对并行网关和结束节点，编辑连线与排他条件，设置或签、会签、依次审批，并配置指定成员、指定角色、部门负责人、相对申请人、指定部门成员、该生辅导员、发起人自选、表单内联系人、角色与部门交集，以及每个节点的字段权限。
- 保存草稿调用 `POST /api/ApprovalAdmin/Process/SaveDesign`，发布先保存再调用 `POST /api/ApprovalAdmin/Process/Publish`。服务端 4222 等文案显示在编辑区的错误提示里。
- 发起对话框在 `StartForm.picks` 非空时为每个发起人自选节点提供办理人下拉，本人发起和代发起都提交 `assigneePicks`。
- 审批办理增加「检索」页，调用 `GET /api/Approval/Runtime/Search?field=reason&keyword=`，列表带标题和状态，点开可看轨迹。

## 最终状态

已完成：表单与流程发布、本人发起和代发起、或签、会签、依次审批、转办、撤回、重新提交、排他网关、成对并行、抄送已阅、向后加签、监控数据范围、节点字段权限、分类、相对申请人、指定部门成员、发起人自选、表单内联系人、角色与部门交集、事由字段值检索、请假宿主、可编辑流程设计器和对应的办理界面。后续轮次补齐：多租户隔离（第 11 轮）、实体关联用户一律 UserId（第 12 轮）、委托代理含范围与前端管理页（第 13 轮 + 第 16 轮）、三层授权模型与位收缩（第 14/15 轮）、审计加固——任务类型校验、实例版本门、条件取消、租户过滤补齐、代办脱敏、生产配置防线（第 16 轮）。设计页和办理详情可以只读查看同一套节点和连线。

有意不做：

- 学生信息系统。不建学籍、班级和辅导员档案。业务主体仍是魔方用户编号，宿主只有 `LeaveRequest`。
- 令牌表。并行汇聚看任务状态，排他选择记在历史动作 `choose` 上。

浏览器走查见下方记录。走查结束时请假流程已发布版本是第 17 版：审批节点名称是「辅导员审批」，办理人规则仍是该生辅导员。第 8 轮修过的问题和仍缓做的项见该节。

## 浏览器走查

对照 `http://127.0.0.1:3002`，接口代理到 `http://127.0.0.1:5052`。

- 管理员打开请假流程。删掉结束节点后点发布，编辑区出现服务端文案「流程至少要有一个结束节点」。重新打开后，审批节点改名为「辅导员审批」，办理人改成发起人自选并发布。学生打开发起框，除该生辅导员外还有「辅导员审批」这一项。随后把办理人改回该生辅导员，字段仍是 `counselorUserId`，再次发布。
- 学生乙本人发起，事由「回家一天」，辅导员选该生辅导员。辅导员打开待办，同意后详情状态是已通过，轨迹里有同意。
- 管理员代学生乙发起，标题是「管理员代学生乙发起的请假」，进入辅导员待办。
- 办理页「检索」用关键字「回家」列出事由「回家一天」的请假，其中包含已通过的那一张；点开能看到审批轨迹。

## 第 8 轮

`dotnet test` 34 个，0 失败。`npm run build` 通过。业务回归能用现有测试覆盖的都标通过；本轮新增 `Round8Tests` 和 `Anonymous_and_stranger_cannot_read_another_instance`。

### 业务

| 项 | 结果 | 依据 |
|---|---|---|
| 发布校验：缺结束、并行未成对、排他无默认出线 | 通过 | `Round8Tests.Publish_rejects_missing_end_unpaired_parallel_and_exclusive_without_default`；页面删掉结束节点后出现「流程至少要有一个结束节点」 |
| 本人发起 / 代发起 | 通过 | `HttpRuntimeTests.Same_process_supports_self_and_proxy_over_http`；第 7 轮浏览器走查 |
| 发起人自选 | 通过 | `Round6Tests`；发起框在规则为 starterPick 时出现节点名下拉 |
| 同意 / 驳回；或签 / 会签 / 依次 | 通过 | `EntityRuntimeTests`、`Round1Tests` |
| 转办、撤回、撤回后重新提交（轮次 +1） | 通过 | `Round1Tests`、`Round4Tests`；本轮页面撤回前有确认 |
| 向后加签；抄送与已阅 | 通过 | `Round2Tests`。页面原先没有抄送列表和已阅、加签按钮，本轮已补 |
| 排他网关、成对并行 | 通过 | `Round2Tests`、`Round5Tests` |
| 指定成员、角色、部门负责人、相对申请人、部门成员、该生辅导员、发起人自选、表单联系人、角色与部门交集 | 通过 | `EntityRuntimeTests`、`Round5Tests`、`Round6Tests` |
| 节点字段权限由服务端强制 | 通过 | `Round4Tests`；本轮查看接口对非监控人去掉对其隐藏的字段 |
| 分类、SearchableKeys、事由检索 | 通过 | `Round4Tests`、`Round6Tests` |
| 监控列表按数据范围 | 通过 | `Round2Tests.Monitor_uses_department_scope_without_hiding_the_assignee_inbox` |
| 请假宿主写入学生编号和实例编号 | 通过 | `Round5Tests`、`Round6Tests` |

### 安全

| 级别 | 问题 | 处理 |
|---|---|---|
| High | `View` 和 `Search` 只要有查看位就能读到别人的单据和事由 | 已修。不是参与人（发起人、代发人、业务主体、任务办理人），且没有监控权限或单据不在数据范围内，返回 4031，检索结果里也不出现。未登录访问查看接口返回 401/403 |
| Medium | 查看接口把隐藏字段一并返回。发起人能从 `formData` 读到开始节点隐藏的天数 | 已修。监控范围内仍看全文；其他人只保留相关节点里没有全部标成隐藏的字段 |
| Low | 候选人接口向有查看位的用户返回全部启用用户 | 缓做。选办理人、转办和加签都要用这份名单，本切片不另做通讯录权限 |
| Info | 表单内联系人在字段可编辑时可以由发起人指定任意用户 | 按规则接受。字段若是隐藏或只读，`GuardStart` 会拒绝 |
| Info | 客户端把 `_starterPicks` 塞进表单 JSON | 已有拦截，本轮加了测试，返回 4221 |
| Info | 检索字段名带引号 | `FindMatches` 按字段键等值查询后再在内存里做包含匹配，不会变成额外命中 |
| Info | 同意、驳回、转办、撤回、加签、已阅 | 本来就核对办理人或发起人。本轮又测了旁观者同意返回 4031 |
| Info | 发起和同意的请求体是显式模型，状态和版本不能从正文改写 | 未改 |

### 界面

| 级别 | 问题 | 处理 |
|---|---|---|
| P1 | 抄送不在待办里，页面不能标已阅；审批详情没有加签 | 已修。办理页增加「抄送」，详情里待阅任务有「已阅」，审批任务有「加签」 |
| P1 | 撤回一点就生效 | 已修。先弹出说明，确认后才撤回 |
| P2 | 排他条件没有「属于」运算 | 已修。第 10 轮设计器可以选「属于」，比较值按逗号拆开存成数组，运行时用 `in` |
| P2 | 删节点没有二次确认 | 缓做。未发布前只改草稿，发布仍走服务端校验 |
| P2 | 顶栏在读不到用户名时显示「管理员」 | 缓做。这是布局的兜底文案，登录后仪表盘仍显示真实用户名 |

浏览器又核对了三件事：抄送列表打开后可以点已阅；删掉结束节点发布时错误出现在编辑区；学生检索「待撤回」后，撤回确认文案出现，确认后提示已撤回。

有意不做仍是学籍系统和令牌表。没有未关闭的 P0 或 High。

## 第 9 轮

流程设计页和办理详情都加了只读流程图。编辑仍用原来的节点表、属性区和连线表，图上不能拖拽改线。

没有引入 vue-flow、mermaid 或其他图库。现有前端依赖里没有图组件，发布门禁是 `vue-tsc` 加 Vite 8。请假和网关样例都是短有向图，只读展示用最长路径分层的 SVG 就够，避免再钉一套和 Vite 大版本绑在一起的依赖。组件是 `samples/web/src/pages/approval/FlowChart.vue`，分层在 `flowChart.ts`。

设计页读的仍是 `GET /ApprovalAdmin/Process/Design` 的 `definition`。办理详情原来的 `View` 不带流程 JSON，本轮在原字段之外增加 `definition`（该实例 `ProcessVersionId` 上的定义）以及历史的 `nodeKey`、`nodeName`。原有字段没有改名或删除。参与人不能调设计接口，所以查看接口需要这份定义才能画同一张图。

图上能区分开始、审批、抄送、排他、并行、结束。排他的默认出线标「默认」，带条件的出线标「字段 比较符 值」（等于到属于：`=` `≠` `>` `≥` `<` `≤` `∈`）。设计页点节点会打开原来的属性面板。

办理详情的颜色：

| 标记 | 条件 |
|---|---|
| 当前 | 该节点有待处理任务（状态 0）。开始节点在实例仍是草稿时也算当前 |
| 已完成 | 有已同意、已转办或已阅（1、3、5），且没有待处理。开始节点在离开草稿后算已完成。结束节点只在实例已通过（状态 2）时算已完成。排他或并行没有任务时，历史动作为 `choose` 且 `nodeKey` 是该网关，或任一出边邻居已是当前、已完成、已驳回，也算已完成 |
| 已驳回 | 有驳回任务（2），且没有待处理，也没有同意、转办、已阅 |
| 未到 | 其余情况，包括只有已取消任务（4）的节点。没走进去的排他分支没有任务，保持未到 |

同一节点先被驳回、后来又同意时，按已完成显示，不再标红。已取消单独出现不会把节点算成已完成，避免或签落选、撤回或并行另一侧被取消时把没办完的节点涂绿。网关多数没有任务，所以上面用邻居和 `choose` 推断；推断不出时保持未到。实例已通过时，定义里的每个结束节点都标已完成，不区分实际走到哪一个结束节点。并行汇聚在全部入边已完成或已驳回、实例仍在审批中、且汇聚本身还没有任务时，标为当前。

浏览器对照 `http://127.0.0.1:3002`，请假流程仍是已发布第 17 版（开始、辅导员审批、结束）。设计页画出这三个节点；点「辅导员审批」后属性区仍是该生辅导员，编辑按钮没有改到图上。在编辑区添加排他网关且不保存时，连线上出现 `days ≥ 3` 和「默认」。审批中的「学生乙的请假」：开始已完成，辅导员审批为当前，结束未到。已通过的同一事由里三个节点都是已完成。`dotnet test` 34 个通过，`npm run build` 通过。

图上不能拖节点或改连线。学籍系统和令牌表仍然不做。

## 第 10 轮

节点一多，第 9 轮把整张流程图和节点表、连线表叠在同一屏里不好看。这一轮拆开两处界面，接口仍是原来的 Design 和 View，只在历史和任务上增加 `createTime`（`yyyy-MM-dd HH:mm:ss`），原有字段不动。

办理详情默认是「办理过程」竖向时间线，不把整张流程图放在第一屏。时间线按时间从早到晚排列历史：提交、代发起、同意、驳回、转办、撤回、重新提交、已阅、加签、选择分支。每一条有操作人、动作、节点、意见和时间。还没写入历史的待处理任务（以及待阅抄送）补在对应时间上，动作为「待处理」或「待阅」。排他的 `choose` 意见原来是目标节点 key，时间线上改成「走向」加节点名。已取消的任务没有单独的历史时不另起一条，避免或签落选把时间线刷屏。另一页签「流程图」才画出第 9 轮那张只读图，颜色规则不变。图可以放大、缩小、还原，在空白处按住拖动来平移。

流程设计页打开后主区域就是这张只读流程图，工具栏负责添加审批、抄送、排他、成对并行、结束、开始和连线，改完图立刻刷新。点节点打开右侧抽屉，里面仍是名称、类型、或签/会签/依次、办理人规则和字段权限，并保留上移、下移、移除。点连线打开对话框，编辑起点、终点、默认出线、优先级和条件。节点表和连线表不再铺在主界面；需要时用图下方的两个下拉跳到同一个抽屉或对话框。保存草稿和发布在设计抽屉底部，校验错误仍显示在编辑区顶部。图上仍然不能拖拽改线。放大缩小和拖动平移也加在设计页的图上，方便节点变多以后查看。

排他网关的出线可以按当前表单值选路，JSON 形状与第 2 轮相同：非默认出线带 `condition`（`field`、`op`、`value`），默认出线 `default: true`。设计页点开这类连线后，从表单字段里选字段，比较符是等于、不等于、大于、大于等于、小于、小于等于、属于。大于等于和小于等于写入 `ge`、`le`；运行时也认 `gte`、`lte`。属于的比较值用逗号分隔，保存成数组。数字会按数字比较，办理页把天数存成字符串时同样能比。字段缺失、不是数字、或都不成立时走默认出线。图上非默认出线显示 `days ≥ 3` 这种文字，默认出线显示「默认」。`Round10Tests` 覆盖数字、字符串天数、字符串等于、属于，以及字段缺失时走默认；发起后网关读的是当前实例表单。

浏览器对照 `http://127.0.0.1:3002`。审批中的「学生乙的请假」当时还是第 17 版直线（开始、辅导员审批、结束）。办理详情默认是办理过程：学生乙于 2026-10-05 12:25:46 提交，该生辅导员待处理，第一屏没有流程图。切到流程图后，开始已完成，辅导员审批为当前，结束未到。设计页主区域是这张图。点「辅导员审批」打开抽屉，办理人规则仍是该生辅导员，抽屉里可以上移、下移、移除。添加排他网关后，出线对话框里表单字段是天数，比较是大于等于，比较值是 3，预览为 `days ≥ 3`；另一条出线标「默认」。把开始改连到排他，把天数条件出线改到辅导员审批，并把开始节点的天数从隐藏改成可编辑（网关紧挨开始时，隐藏字段不会进入表单），然后发布。请假流程成为第 18 版：开始到排他，`days` `ge` `3` 到辅导员审批，默认出线到结束。学生乙发起「分支长假」、天数 5：时间线有选择分支、走向辅导员审批，图上排他已完成，辅导员审批为当前，结束未到。发起「分支短假」、天数 1：时间线走向结束，图上结束已完成，辅导员审批未到。

## 第 11 轮

日期：2026-10-12。按魔方内置多租户最佳实践给审批加租户隔离。第 0–10 轮行为不改，未开启多租户时与 1.0 完全一致。

隔离模型经确认选**单库共享 + TenantId 列**（魔方标准：`ITenantScope` 实体 + `TenantInterceptor` + `Tenant/TenantUser` 成员关系），不拆库、不加 `tenantId` 前缀表。覆盖全部 12 张表（设计态 + 运行态；第 13 轮新增 ApprovalAgentScope 后为 13 张）。开关由 `AddApproval` 默认打开（`enableTenant` 参数可关），强制模式默认 Shadow 兼容期。菜单按 `Admin | Tenant` 双可见。

链路全部落在框架上，引擎和控制器不手写过滤：

1. `DataScopeMiddleware`（`UseCube` 内置）按 `X-Tenant`（租户编码）> `X-Tenant-Id`（废弃）> `?tenantId=` > Cookie 解析租户，写入 `TenantContext.Current`（AsyncLocal，请求结束还原）。显式但无效 → 400；无标识 + Shadow → 放行并记影子日志。`EnableTenant=false` 时中间件不设上下文，`CurrentId` 恒为 0，拦截器全部空转。
2. 12 个实体静态构造器统一注册 `Meta.Interceptors.Add<TenantInterceptor>()`。查询经 `OnQuery` 自动附加 `TenantId = CurrentId`（`CurrentId <= 0` 时原样返回）；写入经 `OnValid` 在 `TenantId = 0` 时回填当前租户。`Find`/`FindAll`/`FindById`/`FindCount` 全走这条链。
3. 引擎办理入口（Start/Agree/Reject/Transfer/Withdraw/Resubmit/AddSign/Read）在载入任务和实例后加 `EnsureTenant` 纵深防御：租户模式下归属不符抛 4031。正常情况下查询过滤已先拦（返回 4041），这里是第二道闸。
4. 设计控制器（`EntityController`）由 `ReadOnlyEntityController2` 自动处理：`CreateWhere` 附加租户条件，写路径新增强制归属、修改/删除校验归属。
5. `TenantUser` 成员关系 + 认证层 `ValidateTenant`（fail-closed）管谁能进哪个租户；`ChooseTenant` 让已绑定用户回落到第一个租户，未绑定用户不设上下文（防止看全量）。

过程中发现并修掉两个真问题：

- **实例编号唯一索引**：`No` 原是全局唯一，而 `NextNo` 的计数已被租户过滤，两个租户会生成相同单据号撞唯一索引。按三张 `Code` 表的同一模式改为 `(TenantId, No)` 联合唯一，实例编号按租户独立计数。1.0 遗留的四个全局唯一索引（`IU_ApprovalCategory_Code`、`IU_ApprovalFormDefinition_Code`、`IU_ApprovalProcess_Code`、`IU_ApprovalInstance_No`）由 `UseApproval` 启动时用 `GetSchemaSQL(DDLSchema.DropIndex)` 自动清理——XCode 迁移（`Migration.On`）只登记不执行删索引，不清理会挡住跨租户同编码写入。
- **生成式实体的缓存快路漏租户**：xcodetool 生成的 `FindById`/`FindByCode`/`FindAllByXxx` 在表行数小于 1000 时走 `Meta.Cache.Find`（行数足够时走 `Meta.SingleCache`），这两条都不过 `TenantInterceptor` 的查询过滤，多租户下跨租户按主键能读到数据。6 个实体 21 处缓存快路全部改走 `Find`/`FindAll` 数据库查询（与手写风格的 `ApprovalInstance` 一致），代价是设计态小表每次查询多一次数据库往返。

`Round11Tests`（6 个）覆盖：写入回填（实例/表单值/待办/历史四张表）、查询隔离（主键与编码双通道）、跨租户办理与撤回按 4041 拒绝且本租户仍可办理、设计态按租户隔离、管理后台全量、无上下文影子兼容、五个菜单的 `Admin | Tenant` 双可见反射校验、非法 `X-Tenant` 头 400 拒绝。全量 `dotnet test` 47 个测试，5 个 `HttpRuntimeTests` 失败为存量抖动（干净树上同样复现，SQLite `database is locked` 与验证码竞争，与本次改动无关）。

## 第 12 轮

日期：2026-10-13。落实「实体关联用户一律 UserId」约定：删掉冗余的用户姓名快照列，姓名改为读取时按 UserId 现查。第 0–11 轮行为不改，接口 JSON 契约不变（前端零改动）。

约定原文：实体类中需要关联用户的，不使用 Code 或 displayName，一律使用 UserId。学籍、部门等宿主信息由接入方按 UserId 回自己的表查，与 `SubjectLink`（业务主体只记用户编号）同一思路。

删除的列均已有对应的 UserId 关联列，属冗余快照：`ApprovalInstance` 的 `UserName`/`SubjectName`/`ProxyName`、`ApprovalTask` 的 `AssigneeName`/`ApplicantName`、`ApprovalHistory` 的 `OperatorName`、`ApprovalFormVersion` 与 `ApprovalProcessVersion` 的 `PublishUser`、`ApprovalFormData` 的 `UpdateUser`。框架审计字段（`CreateUser`/`UpdateUser` 等，Model=False 扩展类）由基类自动维护，不动；部门名快照（`DepartmentName`、`OperatorDept`）不是用户关联，保留。

配套改动：

1. 新增 `UserDisplay`（`Approval.Data`）：`Name(User?)` 与 `Name(Int32 userId)`，显示名为空退登录名，用户不存在返回空串。实体不存姓名，需要姓名的地方读取时现查。
2. 引擎 `WriteHistory`/`CreateTask`/`SaveForm` 与表单值插入不再写姓名；`Reject` 的退回备注由 `inst.UserName` 改为 `UserDisplay.Name(inst.UserId)` 现查；标题、历史意见等自由文本仍在生成时取显示名——那是文案，不是关联。
3. Web 层 `Describe`/`Drafts`/`DescribeTask` 的 `userName`/`subjectName`/`proxyName`/`assigneeName`/`operatorName` 改为按 UserId 经 `UserDisplay` 现查，JSON 键不变，`samples/web` 前端不用改；`Me()` 的显示名逻辑一并收敛。
4. 两个 `Publish`（表单、流程）不再写 `PublishUser`，只留 `PublishUserId`。
5. `Approval.htm`（xcodetool 生成的模型文档）同步删除对应字段行。

遗留列不做迁移删除：XCode `Migration.On` 只加不删，存量库上的旧列静默保留，无读写影响。

测试：全量 `dotnet test` 47 个测试，41 通过；6 个失败（5 个 `HttpRuntimeTests` + `Round1Tests.Sequential_runs_in_order`）在干净树 d1a6352 上逐一复现同样失败（SQLite `database is locked` 环境争用，与本次改动无关）。`Round11Tests` 6/6 通过。

## 第 13 轮：委托代理

日期：2026-10-14。把魔方框架内置的「委托代理」集成进审批引擎：委托人可以把待办委托给他人办理。

开工前三项决策（可平确认）：① 委托关系复用框架实体 `NewLife.Cube.Entity.PrincipalAgent`（Membership 库，Cube 启动自动建表），不另建表；② 待办分发采用「查询时展开」——任务归属（`AssigneeId`）不变，代理人查待办时额外展开委托人转交的部分，撤回、会签、依次审批、监控范围等既有逻辑零改动；③ 委托范围按流程或分类选择，不做的「全部待办」作为无范围行的默认行为保留。

实现清单：

1. **范围载体**：新增 `ApprovalAgentScope`（Approval 库，`AgentId` 指向框架 `PrincipalAgent.Id`，`ScopeType` 1=流程 2=分类，`ScopeId` 为对应编号，`(AgentId,ScopeType,ScopeId)` 联合唯一）。框架实体没有范围字段，范围挂在审批侧；无范围行即全部待办。枚举 `AgentScope` 落在 `ApprovalEnums`。
2. **核心解析** `ApprovalAgent`（`Approval.Data`）：`ValidAgents`/`MyDelegations`/`DelegationsToMe`、范围命中 `InScope`、办理鉴权 `CanHandle`、待办归属 `AgentOf`、成功后扣减 `Consume`、新增 `Add` 与停用 `Cancel`。新增时校验：不能委托自己、双方须为启用用户、同一对委托人代理人只允许一条还有效的委托（过期与用完的自动让位）、范围须存在且属当前租户；跨库补偿删除（PrincipalAgent 在 Membership、Scope 在 Approval，不能同事务）。
3. **待办展开**（`ApprovalTask.Biz.cs`）：`Inbox`/`Done`/`CcInbox` 在本人任务之外，附加有效委托人且落在委托范围内的任务。抄送与审批任务一视同仁。
4. **办理放行与留痕**（`ApprovalInstance.Runtime.cs`）：`EnsureHandle` 在办理人不是任务归属人时按委托放行（否则仍 4031）；`Agree`/`Reject` 成功后 `Consume` 扣减一次可用次数（`Times` 为 -1 无限制不扣，扣到 0 后自然失效），历史意见经 `MarkAgent` 追加「（代XXX办理）」，`OperatorId` 仍记实际办理人。撤回、转办、加签不变（这些动作的办理人必须原本就是任务归属人）。
5. **Web 接口**：新增 `DelegationController`（Area=Approval，菜单 15）：`List`（我委托的 + 委托我的，含范围明细与是否生效）、`Options`（流程与分类名单）、`Add`、`Cancel`（仅委托人可停用）。`RuntimeController.DescribeTask` 增加 `agentOf`/`agentOfName`，前端可区分「我的待办」与「代办的待办」，既有键不变。
6. **核心包新增对 `NewLife.Cube` 的 PackageReference**：委托实体在框架侧，宿主本就依赖 Cube，无新增负担。

框架行为坑（实证）：`PrincipalAgent.GetAllValidByAgentId` **只按 `Enable` 过滤，不过滤 `Times` 与 `Expire`**（实体源码不在 Cube 仓库 master，字段语义以 XML 注释为准）。审批侧 `ValidAgents` 自行补判：`Enable && Times != 0 && (Expire 无限制 || Expire >= now)`；「无限制」用 `Expire.Year < 1900` 的哨兵值（`DateTime.MinValue`）表达。

测试：`Round12Tests`（6 个）覆盖按流程范围展开与办理（含历史代办痕迹、陌生人 4031、范围外 4031）、按分类范围覆盖全部流程、一次委托一次办理（扣减后失效、委托人仍可办）、过期与停用失效（仅委托人可停用、范围行保留）、抄送与无范围全委、新增校验（重复/自委托/停用用户）。全量 `dotnet test` 53 个，非 HTTP 48/48 通过；5 个 `HttpRuntimeTests` 失败为存量抖动——干净树（stash 全部改动）上同样 5/5 复现 `SQLite database is locked`，与本次改动无关。

## 第 14 轮：办理权限默认放行

日期：2026-10-14。审计审批系统的权限位模型，发现「必备权限全部单独授权」的现状与业务实质相反，按用户确认的两项决策改造。

**问题**：办理类端点（发起 16/撤回 512/待办 1024/已办 2048/抄送 4096/查看 128 等）全部挂着 `[EntityAuthorize]` 位，而 `GrantAdmin` 只把位授给管理员角色——普通用户调自己的 `/Inbox` 直接 403；数据边界其实都在实体层（办理人、发起人、参与人、委托关系，越权抛 `ApprovalException` 4031），位校验纯属重复且有害。样例工程被迫把演示账号挂在管理员角色上，注释原话「只为示例里能登录办理」。另一处错位：`Candidates`（选人）与查看单据共用 128 位，但选人返回的是全量用户目录，数据面远超「查看一张单据」。

**决策（用户确认）**：① 办理端点去掉位校验，只校验登录（`Current()` 已保证未登录 401）；② `Candidates` 拆独立高位 32768「选人」，按需授予，与查看单据（128）脱钩。

实现清单：

1. **三层授权模型**（`RuntimeController` 类头 remarks 固化，防回退）：
   - 办理类（发起/草稿/重提/撤回/同意/驳回/转办/加签/待办/已办/抄送/查看/检索）只校验登录，真实边界在实体层，越权由 `ApprovalException` 4031 把守；
   - 「选人」32768 是特权位：`Candidates` 返回全量用户目录，数据面不限，按需授予；
   - 「监控」16384 是特权位：可见范围超出参与关系，按需授予。
   - 设计类端点（`ApprovalAdmin` 表单/流程，Detail/32/16）不在此列，仍按菜单位授权。
2. **`RuntimeController`**：删掉全部办理类 `[EntityAuthorize]`（12+ 处），仅保留 `Candidates` 的 32768 与 `Monitor` 的 16384。
3. **`DelegationController`**：删掉 4 个 `[EntityAuthorize((PermissionFlags)16)]`（委托的 List/Options/Add/Cancel 全部限定在本人关系内，`ApprovalAgent` 层把守）。
4. **`ApprovalExtensions.GrantAdmin` 零改动**：按位或运算授予，新位自动覆盖。
5. **匿名与缺位行为区分**（测试固话）：匿名请求由 `ControllerBaseX.OnActionExecuting` 抛 `ApiException(403)`——HTTP 200 + body `code:403`；已登录但缺特权位由 `EntityAuthorizeAttribute` 直接返 HTTP 403。两者语义不同，测试分别用 body 码与状态码断言。
6. **存量角色迁移提示**：原先靠 128 位选人的角色，需改授 32768；`GrantAdmin`（管理员）两条都已覆盖，无需手动迁移。样例工程演示账号挂管理员角色的理由从「能登录办理」收窄为「能选人与看监控」，注释已更新。

测试：`Handle_endpoints_need_no_bits_but_monitor_and_candidates_do`（HTTP）——零授权角色/用户走完 Me/Inbox/Start/Agree 全 Ok，Candidates/Monitor 均为 403；再用反射断言授权声明收敛：`RuntimeController` 只剩 `{16384, 32768}`、`DelegationController` 一个不挂（菜单权限由这些特性生成，查特性比查菜单行确定——UseCube 菜单扫描是异步的，中途查会撞扫描写锁）。

**环境坑修复（本轮最大收获，根因级）**：`HttpRuntimeTests` 长期「偶发 5 个失败 `SQLite database is locked`」（第 13 轮记为存量抖动）的真因是**连接字符串关键字拼写**——`ApprovalWorld.Conn()` 写的是 `Busy Timeout=30000`（带空格），System.Data.SQLite 对带空格的关键字**静默忽略**，退化成约 3 秒默认忙等；宿主启动期（建表/扫菜单）持写锁超过 3 秒，首条写请求（登录）立刻失败。实测对照：带空格持锁 8 秒 → 3.2 秒即 `database is locked`；`BusyTimeout=30000`（无空格）→ 等满 8.5 秒锁释放后写入成功。已修正 `ApprovalWorld.cs`、`samples/Approval.Host/appsettings.json`、`README.md` 三处。

**干净树对照（项目既定判定法）**：stash 全部改动后原样跑全量，53 个测试仍有 2 个 `HttpRuntimeTests` 失败，错误正是 `database is locked`（SQLite Busy）——证明全量并发下的 SQLite 抖动是存量环境问题，与本次改动无关。修复后本机判定：非 HTTP 48/48 通过、`HttpRuntimeTests` 6/6 通过（含本轮新增用例）；全量一把跑仍可能被另一种存量抖动（`attempt to write a readonly database` 瞬时窗口 + 验证码风险自适应级联）击中，第 13 轮之前即有记录，根因未定位，表现为受害者不固定（两次全量分别击中 Round12 与 ReleaseGate 各 1 个）。

## 第 15 轮：自定义权限位收缩

日期：2026-10-14。第 14 轮把办理类位全部摘除后，自定义位实际在用的只剩 4 个，其中两个特权位还占着 15/16 档高位——本轮做位宽收缩。

**动机**：系统位 `PermissionFlags` 占 1/2/4/8（Detail/Insert/Update/Delete），自定义位从 16 起。第 14 轮之后办理类位（64/128/256/512/1024/2048/4096/8192）全部回收，监控与选人却仍挂在 16384/32768——位图稀疏、可读性差，授权配置时也容易看错档位。

**位映射**（16/32 设计类不动，运行类两个特权位下沉）：

| 位 | 语义 | 位置 | 变化 |
|---|---|---|---|
| 16 | 发布 | ApprovalAdmin 流程/表单 Publish | 不动 |
| 32 | 保存设计 | ApprovalAdmin SaveDesign | 不动 |
| 64 | 监控 | RuntimeController.Monitor + `HasMonitor` 内联判断 | 16384 → 64 |
| 256 | 选人 | RuntimeController.Candidates | 32768 → 256 |
| 128 | （留空） | 历史「查看单据」位，办理类放行后回收备用 | — |

收缩后全部自定义位压缩在 16~256 五档内。**跳过 128 是刻意留位**：第 14 轮把选人与「查看单据」拆开才有的独立位，若选人回占 128，「脱钩」的叙事就模糊了；128 留给未来若恢复查看语义时启用。

**影响面（全部自动适配，零逻辑改动）**：

- `GrantAdmin` 按菜单权限串逐段 `Int32.TryParse` 后 OR，位号怎么编都能覆盖；
- 测试助手 `Grant`/`GrantFull` 用 `PermissionFlags.All` 或菜单派生掩码，同样与位号无关；
- 菜单权限串由 UseCube 菜单扫描按控制器特性重新生成，重启宿主即刷新，无手工迁移菜单；
- 前端（samples/web）无任何位号引用；唯一硬编码是测试里的反射断言，已同步为 `{64, 256}`。

**存量提示**：`Role.Permission` 是数据库快照，旧库升级后角色仍持旧位号授予——开发期项目删库重建即可，生产场景需把角色的审批菜单权限重新授一遍（`GrantAdmin` 对 admin 自动兜底）。

实现：`RuntimeController` 两处特性 + `HasMonitor` 一处内联判断 + 类头/动作 remarks 同步；`HttpRuntimeTests` 反射断言改 `{64, 256}`；样例注释改 256。测试判定同上轮：非 HTTP 48/48、`HttpRuntimeTests` 6/6。

## 第 16 轮：全量审计修复

日期：2026-10-25。四个独立审计流（安全/业务逻辑/设计落地差异/UX）后的集中修复。测试基线 54/54 全绿起步，修复后全量 60 个测试（54 存量 + 6 个新增 `Round16Tests`）通过。

### 引擎（High）

1. **任务类型校验（审计 B-H1）**：`Agree`/`Reject`/`Transfer` 补 `task.Kind != Approve → 4091`。此前抄送接收人拿自己的 Kind=Cc 任务调驳回可以把整单驳回，调同意会重复推进节点——54 个存量测试无一覆盖该路径，属审计新发现。
2. **实例版本门（B-H2）**：新增 `ClaimInstance`——每次办理（同意/驳回/转办/加签/撤回/重提）先对实例行做条件更新 `Version = Version + 1 WHERE Id = @id AND Version = @seen`，失败抛 4093 回滚。同一单据上的并发办理（或签双同意、同意对撤回）只有一个事务能赢，多写库下不再重复推进；原先各方法里手写的 `inst.Version++` 全部移除，版本变化统一走这道门。表单合并（会签两人同时带 data 同意）也随之串行化，不再丢失更新。
3. **条件取消（B-H3）**：`CancelOthers`/`CancelPending` 由无条件 `item.Update()` 改为 `WHERE Id AND Status=Pending` 的条件更新，不再把并发期间已被处理的任务覆盖回「已取消」。

### 引擎（Medium）

4. **代办收紧到同意/驳回**：`Transfer`/`AddSign` 补「必须任务归属人本人」（4031），对齐第 13 轮文档声明；代办标已阅（`Read`）改为按 `CanHandle` 放行，与 CcInbox 的委托展开一致，历史意见带「（代X办理）」。
5. **choose- 保留前缀**：全部办理入口拒绝 `choose-` 开头的请求号（4001）。排他选择记录以 `choose-轮次-节点` 为唯一键，客户端抢占同号会让含排他的并行流程在汇聚处永久卡死；`ReleaseGateTests` 两处期望从 4031 改为 4001（更早拦截，单据同样不外泄）。
6. **加签来源穿透转办**：转办新任务的 Source 继承 `AddSign`，加签任务转办后不能再嵌套加签，或签的加签等待判定也不会漏。
7. **Advance 按 Priority**：非排他节点多出线时按 `Priority` 再 `Sort` 取第一条（对齐发布校验口径；此前只看 Sort）。
8. **办理人须启用**：新增 `Operator()` 助手，停用用户的存活会话不能同意/驳回/转办/加签/已阅/撤回/重提（4221）；顺带消除 `User.FindByID(...)!` 的空引用面。
9. **Start 幂等复查进事务**：同请求号并发发起在外层查重都查空时，事务内再拦一道。
10. **Consume 原子化 + 提交后扣**：委托次数扣减改为 `UPDATE ... SET Times=Times-1 WHERE Id AND Times=@旧值`（并发不双花），并移到审批事务提交之后执行（PrincipalAgent 在 Membership 库不可回滚；失败仅记日志，极端崩溃窗口接受少扣的宽松方向）。
11. **Notify 隔离**：`ApprovalHost.Notify` 逐订阅者 try/catch，单个宿主回调异常不再回滚/阻断主流程；通知统一移到事务提交后（重放也通知，语义不变）。
12. **跨库补偿补全**：`ApprovalAgent.Add` 范围行插到一半失败时连同已插入的一起删除，不再把「限定流程」半截成「全部待办」。
13. **Publish 事务化**：表单/流程发布的「归档旧版→（流程）重写节点连线→草稿升版→改指针」包进事务，中途失败不再留下指向已归档版本的坏状态（该状态会让流程从此不能发起）。

### Web 与多租户（审计 S-M1/S-M2）

14. **无参 `FindAll()` 绕租户**：XCode 无参 `FindAll()` 不走 `TenantInterceptor` 查询过滤（返回全表）。第 11 轮只修了主键/编码快路，本轮补齐 5 处：`RuntimeController.Processes`、`DelegationController.Options`、`FormDefinitionController.ByCategory`、`ApprovalCategory.FindByCode/FindById`、`ApprovalAgentScope.FindById`，全部改带条件表达式查询（列表用恒真条件 `_.Id > 0` 兜底以触发拦截器）；`ApprovalFieldValue.Rebuild/FindMatches` 顺带从全表扫描改为按实例/字段键的数据库侧等值查询。
15. **代办脱敏（S-M2）**：`ApprovalAccess.IsParticipant` 把有效委托的代理人纳入参与人（代办人能打开详情，此前只能盲办）；`HiddenFrom` 按「本人任务 + 有效委托代办的任务」取节点并集计算隐藏字段，代办人看到的脱敏口径与被代理办理人一致，不再因为恰好没有归属任务拿到全量 formData。
16. **详情任务带视角**：`Describe` 的任务列表改用 viewer 感知的 `DescribeTask`（带 `agentOf`），前端可区分代办。

### 配置防线（S-H1/S-M3/S-M4）

17. 示例宿主生产防线：`ASPNETCORE_ENVIRONMENT=Production` 时检测到演示 `JwtSecret`（含 not-for-production 字样）直接拒绝启动；`CorsOrigins=*` 打告警；演示数据与 student/counselor 账号只在非生产环境播种（HTTP 测试宿主显式 `UseEnvironment("Development")`，不受影响）。
18. 示例 `Cube.config` 的 `CorsOrigins` 从 `*` 改为 `http://127.0.0.1:3002,http://localhost:3002` 白名单（dev 走 vite 代理本就同源）。

### 前端（审计 UX P0/P1）

19. **发起对话框不再被选人接口连坐（P0）**：`openStart` 里 Candidates 改为非致命（缺 256 位只影响代发起/选辅导员/自选办理人，给出可读提示）；此前任一 403 整个对话框打不开，普通用户无法发起任何申请。
20. **HTTP 层错误统一解析（P1）**：`http.ts` 错误分支解析响应体信封透出 `message`/`code`，断网给「网络异常」——不再出现 "Request failed with status code 403" 原文。
21. **randomUUID 兜底（P1）**：`crypto.randomUUID` 仅安全上下文可用，内网 `http://IP` 部署下全部办理按钮会 TypeError；补降级生成器。
22. **委托管理页（P1，第 13 轮欠账）**：新增 `DelegationDesk.vue`（我委托的/委托我的、新增/停用、范围按流程或分类多选、次数与有效期），登记 `Approval/Delegation` 消灭菜单死链；待办列表加「归属」列标注「代 X 办」，详情顶栏代办横幅提示，消费后端的 `agentOf/agentOfName`。

### 文档

README 与本文同步：现行权限位模型、13 张表/6 处双可见菜单、四张前端页、演示账号挂管理员角色的真实原因（选人与监控）、4093 等业务码全集、「怎样运行」一节第 13 轮前的旧位号叙述（16 发起/32 同意/16384 监控等）修正为现行模型。

### 已知未修（审计项，按风险排序）

- 列表零分页（Inbox/Done/Search 裸数组）、Candidates 全量目录无关键字检索——规模化前需要补。
- 委托关系本身无租户维度（共享用户池下跨租户可建委托），需产品确认是否接受。
- SQLite 并发下第二个写事务仍可能吃 BUSY_SNAPSHOT 裸 500（BusyTimeout 已缓解，属环境特性；多写库下表现为干净的 4093）。
- `NextNo` 计数式编号并发同号时靠唯一索引兜底，输家收到 500 而非可重试业务码。
- 审批模块前端 i18n 覆盖率 0、暗色主题下流程图硬编码亮色。

## 第 17 轮：退回补正与发起人终止

日期：2026-11-15。免学费接入前的引擎切片。宿主业务基线要求「审批驳回 → 补正 → 待补充（沿用原单）」与「审批驳回 → 终止 → 已撤销」，而引擎原有 `Reject` 是终态、`Resubmit` 只接受撤回后的草稿。本轮不改驳回语义，另加两个动作，并给宿主留发布校验入口。版本升到 1.2.0。

### 状态与任务

1. `InstanceStatus.Supplement = 6`（待补充）：退回补正后的中间态，可重提也可终止。`Terminated = 5` 是既有枚举，本轮未改语义、未使用。
2. `TaskStatus.Returned = 6`（已退回）：被退回的那条审批任务，进 `Done`，不再进 `Inbox`。
3. `ApprovalTask.Done` 的终态集合加入 `Returned`；`RuntimeController.Drafts` 的筛选从 `Draft` 扩展为 `Draft or Supplement`，发起人能在草稿列表看到待补充单据。

### 运行时

4. **`ApprovalInstance.Return`**：请求号/意见必填（4001），只有 `TaskKind.Approve` 可以退回（4001/4091），租户、任务归属、实例状态与乐观锁沿用 `EnsureHandle`（4031/4091/4092/4093）。事务内先认领实例、按当前节点字段权限合并表单，再条件更新任务为 `Returned`，取消本轮其余待办，实例置 `Supplement`、清空 `CurrentNodes`、清空 `EndTime`，历史动作 `return` / 「退回补正」。代办办理时提交后扣减委托次数；提交后统一 `ApprovalHost.Notify`。
5. **`ApprovalInstance.Cancel`**：只有发起人（`inst.UserId`）可以终止（4031）；`Draft`、`Running`、`Supplement` 可终止，其余状态 4091；版本过期 4093。事务内取消待办、实例置 `Canceled`、写 `EndTime`，历史动作 `cancel` / 「终止」。提交后通知宿主。
6. **`Resubmit` 放宽**：状态从只允许 `Draft` 改为 `Draft or Supplement`。仍是同一实例、轮次加一、`ProcessVersionId` 不变；历史 `resubmit` 的 `FromStatus` 现在可能是 0 或 6。
7. **Web 接口**：`POST /api/Approval/Runtime/Return`（复用 `HandleInput`，任务编号字符串）与 `POST /api/Approval/Runtime/Cancel`（新增 `CancelInput`，实例编号字符串）。两者都在办理类端点里，只校验登录，数据边界仍在实体层。

### 发布校验钩子

8. `ApprovalProcess.Validating`（`Func<ApprovalProcess, String, String?>?`）在 `graph.Validate()` 之后、绑定表单版本之前执行；任一订阅者返回非空字符串即抛 4221，发布事务不开始，`PublishedVersionId` 保持不变。多个订阅者按注册顺序执行，第一个失败即停。宿主用它校验平台强制节点、必填办理人等业务约束，不必改引擎。

### 测试

`Round17Tests` 5 个：会签退回进待补充并取消另一待办（含历史、宿主通知、重放不重复通知、`Done` 可见、同一实例重提轮次加一）；退回的办理人/意见/抄送任务/版本四类拒绝；终止覆盖审批中、待补充、撤回草稿，非发起人 4031、已通过 4091、终态不能重提；已驳回不能重提而撤回草稿可以；发布钩子拦截 4221 且取消订阅后正常发布。`HttpRuntimeTests` 新增 1 个全链路用例：Start → Return → `Drafts`/`Done` → 同一实例 `Resubmit` → 陌生人 `Return` 4031 → `Cancel`。全量 `dotnet test` 66 个，0 失败。

### 边界与未做

- 驳回仍是终态，不自动进入待补充；退不退回由审批人显式选择。
- 退回不新建实例，也不切换流程版本；补正内容的字段权限按开始节点计算。
- `ResolveAssignees` 对用户/角色/部门仍不做租户过滤（第 16 轮已知项），留给宿主接入阶段统一收口。
- 本轮只动引擎与测试，未接宿主：Approval.db、学生→魔方用户桥、组织模型、业务状态映射和平台模板校验在后续切片。

## 第 21 轮：发起人办理规则与 MVC 版 bpmn-js 流程设计界面

日期：2026-12-29。两项需求：① 流程节点允许设置「发起人」办理；② MVC 版结合 bpmn-js 实现流程定义界面。

### 引擎：新增办理人规则 initiator（发起人）

1. `FlowGraph`（`Validate` 与 `CollectErrors` 两处白名单）新增 `initiator`，顺序与前后规则一致：`user / role / deptManager / subjectCounselor / applicant / initiator / deptMember / starterPick / formContact / roleDept`。
2. `ApprovalInstance.ResolveAssignees` 新增 `case "initiator"`：**与 applicant 同口径**——取 `inst.UserId`（发起操作人，代发起时是代发起人，不读业务主体），用户须存在且启用。按需求方确认的口径实现（选项「发起操作人（代发人）」）。
3. `ProcessController.AssigneeLabel` 新增 `"initiator" => "发起人"`（设计接口 `Design` 的节点标签与 `PreviewAssignees` 试算均复用该方法）。
4. Vue 设计器 `ProcessDesignView.vue` 的 `assigneeOptions` 增加 `{ label: '发起人', value: 'initiator' }`；MVC BPMN 设计器的办理人下拉同步包含该项。

语义边界：`applicant`（相对申请人）与 `initiator`（发起人）目前解析结果一致，是两个并列的显式选项；`initiator` 作为独立规则代码落库，便于将来若两者的语义分化（例如申请人 → 业务主体本人）时无需迁移已有流程。

### MVC 版 bpmn-js 流程定义界面（新项目 NewLife.Cube.Approval.Mvc）

5. **新项目** `NewLife.Cube.Approval.Mvc`（Razor SDK，`AddRazorSupportForMvc=true`，`NewLife.Cube` 6.16.2026.1030）：与 WebApi 包（`NewLife.Cube.Approval.Web`）分立，互不引入对方 SDK；`ApprovalDesignArea : AreaBase("ApprovalAdmin")` 与 WebApi 包共用区域名，菜单同挂「审批管理」。
6. **页面与控制器**：
   - `ProcessDesignController`（`/ApprovalAdmin/ProcessDesign/*`）：`Index` 流程列表、`Design?id=` BPMN 设计页、`Asset?name=` 内嵌静态资源（`[AllowAnonymous]`，只放 bpmn-js 脚本与样式）。
   - `ProcessDesign/Index.cshtml`：流程列表（名称/编码/版本/启用/入口链接）。
   - `ProcessDesign/Design.cshtml`：自包含页（`Layout=null`），工具栏（撤销/重做/适应/校验/试算/保存/发布）+ bpmn-js 画布 + 右侧属性面板。
7. **bpmn-js 18.33.1 Modeler 资源内嵌**：`Assets/bpmn/` 下放置 `bpmn-modeler.production.min.js`、`diagram-js.css`、`bpmn-js.css`、`bpmn-embedded.css`（字体 base64 内嵌，清理了指向缺失文件的第一段 `@font-face` 相对引用）、`approval-bpmn.css`、`approval-bpmn-core.js`、`approval-bpmn-ui.js`、`LICENSE.txt`。csproj 用 `<EmbeddedResource Include="Assets\bpmn\*" LogicalName="NewLife.Cube.Approval.Mvc.Assets.bpmn.%(Filename)%(Extension)" />`，控制器从程序集资源流输出，**不依赖宿主 wwwroot**。
8. **BPMN ↔ FlowGraph 双向转换**（`approval-bpmn-core.js`，无 DOM 依赖，Node 下可测）：
   - FlowGraph → BPMN XML：节点映射 `start→startEvent`、`approve→userTask`、`cc→sendTask`、`exclusive→exclusiveGateway`、`parallel→parallelGateway`、`end→endEvent`；办理人/mode/字段权限/连线条件/排序/优先级写为 `approval:*` 扩展属性（命名空间 `http://newlife.cube/approval`）；网关默认出线用 BPMN 原生 `default` 引用；布局优先 `graph.layout` 手动坐标，缺省按最长路径分层；键被清洗（非法字符/重名）时原键存 `approval:key`。
   - BPMN 元素 → FlowGraph：`fromElements(items)` 读回节点/连线/属性，非法元素与非法 JSON 返回 problems（页面上提示）。字段权限数组、办理人 JSON 与 Vue 版 payload 同构，保存/发布/试算全部复用既有 `/api/ApprovalAdmin/Process/{Design,SaveDesign,Publish,ValidateDesign,PreviewAssignees}` 接口。
9. **页面交互**（`approval-bpmn-ui.js`）：
   - 自定义调色板 `ApprovalPaletteProvider`：只暴露 6 类审批节点 + 平移/套索/连线工具；自定义上下文菜单 `ApprovalContextPadProvider`：追加审批/抄送（非网关）/结束/排他/并行（非网关）+ 连线 + 删除，隐藏 bpmn-js 原生不支持的元素。
   - 属性面板：节点（名称 / 审批处理方式 any|all|sequential / 办理人规则 10 项的完整编辑：指定成员复选、角色复选、部门下拉、上溯层级、表单字段下拉 / 字段权限可编辑·只读·隐藏表）；连线（默认出线、单条件与 and/or 组合条件编辑、优先级）。
   - 工具栏：撤销/重做（commandStack）、适应画布、校验（错误列表点击跳转元素）、试算办理人（弹窗选模拟申请人，服务端算结果逐节点显示）、保存草稿、发布。
   - 令牌：页面 `data-token` 从 `HttpContext.LoadToken()` 读取，请求带 `Authorization: Bearer`，同时 `credentials: 'same-origin'` 兼容 Cookie 登录态。
10. **宿主接线**（`samples/Approval.Host`）：csproj 引用 Mvc 包；`AddControllersWithViews()` 放在 `AddCube()` 前；`app.UseApproval()` 后 `AreaBase.RegisterArea<ApprovalDesignArea>("ApprovalAdmin")` 并 `MapControllerRoute("ApprovalAreas", "{area:exists}/{controller=FormDesign}/{action=Index}/{id?}")`，与 Cube 的 `/api/{area}/...` 路由并存。`Approval.sln` 加入新项目。
11. **前端并修复**：`samples/web/src/pages/approval/FormDesignView.vue`（并行会话的拖拽设计器改造）存在两处阻断构建的问题——`<t-tabs size="small">` 类型报错与 `<t-button ...>添加选项</button>` 标签闭合错误，本轮一并修正，`vue-tsc + vite build` 恢复通过。

### 测试与验证

- 新增 `Approval.Tests/Round21Tests.cs` 5 个用例：`initiator` 发布校验并落节点表、本人发起待办落在发起人并同意通过、代发起待办派给代发人（学生同意 4031）、校验收集器接受 `initiator` 并拒绝未知规则、MVC 设计页 HTML 与静态资源（JS 200 + `toBpmnXml`/`fromElements` 文本）及设计接口 `assigneeLabel=发起人`。
- 全量 `dotnet test` **86/86 通过**（第 18 轮后基线 81 个 + Round21 5 个）。`samples/web` 的 `npm run build`（vue-tsc + vite build release）通过。
- 真实浏览器（headless Chromium + CDP）端到端：设计页渲染 5 个节点 2 条连线、无报错；选中节点打开属性面板、办理人规则切换为「发起人」、校验通过、保存草稿成功；回读 `/api/ApprovalAdmin/Process/Design` 草稿确认 `assignee.type=initiator`。

### 边界与未做

- `approval:*` 扩展属性只走 `$attrs`（moddle 的 `target.$attrs['approval:xxx']`），往返不丢；不使用 bpmn-js 属性面板 ffp 插件。
- `/api` 侧仍由 WebApi 包提供；MVC 包单独立项，不改变 6.16 WebApi 宿主已有能力。
- bpmn-js 的 bpmndi 布局只保留节点坐标，不保留连线折点的手工调整（保存时按节点位置重算折点）。
- 转换核心的 Node 冒烟脚本未入库为测试项目，只在浏览器端到端与 Round21 HTTP 用例中验证。

## 第 22 轮：表达式引擎 + 计算字段 + 显隐必填联动

日期：2026-12-30。本轮起表单定义具备「表达式」能力：纯表达式在服务端用 Jint 沙箱求值（无 IO、无 CLR、语句数与时长硬上限），用于**计算字段**、**显隐**、**条件必填**，为后续第 25/26 轮的流程条件与事件钩子共用同一引擎。

### 引擎与数据结构

1. **新增 `FormExpression`**（核心包）：`Eval(expr, scope, label)` 返回 JsonNode；`Check(expr, fieldKeys, label)` 做语法 + 白名单静态校验；`References(expr, fieldKeys)` 解析字段依赖。函数白名单 27 个（IF/AND/OR/NOT/SUM/MAX/MIN/ROUND/ABS/CEIL/FLOOR/LEN/CONCAT/LEFT/RIGHT/MID/TRIM/UPPER/LOWER/INCLUDES/EMPTY/COALESCE/NUM/STR/NOW/TODAY/DAYS）；用途上 `Math/Number/String/Boolean/Array/JSON` 与 `parseInt/parseFloat/isNaN/isFinite` 可用，**宿主对象（fetch/process/require 等）不在白名单，静态与运行期均拒**。
   - Jint 4.19.0（`Interop.Enabled = false`，`MaxStatements(2000)`，200ms 超时），表达式用 `with (scope)` 求值，作用域是 JSON 序列化的纯数据。
   - 数字结果整数保持整型、小数用 decimal；NaN/Infinity 转 null。
2. **`FormFields` 新增 4 个可选属性**（无这些键的历史结构零改动）：`compute`、`computeType`、`visible`、`requiredWhen`。`FormSchema.compute` 类型白名单 number/amount/text/textarea/date；结构校验阶段检查表达式语法、白名单、字段引用存在、**计算依赖无环**（4222）。
3. **新增 `FormRuntime`**：`FormContext`（ApplicantId / ApplicantDepartmentId / SubjectUserId / InstanceId / InstanceNo / InstanceStatus / Round）、`FormEvaluation`（Data / Hidden / NotRequired / Computed）、`Apply(schema, data, context)` 按依赖顺序回填计算字段后判定显隐与条件必填。**表单没有表达式时直接返回，不启动 Jint**，历史表单零开销。
4. **`FieldRules` 接入**：`Views(...)` 增加带上下文的重载，返回的 `FieldView` 带 `compute/visible/requiredWhen/computed` 元数据与求值结果（隐藏字段 `access=hidden`，被条件必填释放的 `required=false`）；`ValidateStart` / `ValidateHandle` 先求值再收窄必填范围；`GuardStart` 把被显隐表达式判为隐藏的字段按「隐藏字段不可提交」拒绝；`DropComputed` 丢弃客户端提交的计算字段值——**计算字段一律服务端求值**。
5. **运行时接线**（`ApprovalInstance`）：`Start` / `Resubmit` / `ApplyHandleData` 在归一化与合并前后两次求值（归一化会改变学生/辅导员值），计算值落库、隐藏字段拒绝提交；`StartForm` 与 `NodeFields` 传上下文，发起页与办理页拿到的是带求值结果的字段视图。
6. **前端同口径预演**：新增 `samples/web/src/pages/approval/exprEval.ts`（函数表与后端同名单，`evaluateForm` 回填计算值并算 hidden/required）；`FormDesignView.vue` 属性面板增加「计算表达式 / 显隐表达式 / 条件必填」三个输入与函数提示，画布卡片展示「计算 / 联动」标签，预览按表达式即时演化；`RuntimeDesk.vue` 发起/办理/重提三处改为 `startValue/handleValue + startReadonly/handleReadonly + startRule/handleRule`，提交 payload 排除计算字段，必填拦截按求值后的 required 集合收窄。**最终校验仍以服务端为准。**

### 测试与验证

- 新增 `Approval.Tests/Round22Tests.cs` 7 个用例：表达式求值与函数/上下文、静态校验（未定义名/未白名单函数/语法错/循环依赖/不支持类型/显隐引用未定义名）、`typeof fetch` 等宿主对象被拒、死循环被语句数上限拦、计算/显隐/条件必填运行时、字段视图元数据与求值、发起端到端（计算服务端覆盖伪造值、隐藏字段拒绝提交、条件必填生效）。
- 全量 `dotnet test` **93/93 通过**（上轮基线 86 + Round22 7）。
- `samples/web` 的 `vue-tsc --noEmit` 与 `npm run build` 通过。

### 边界与未做

- 本轮只做纯表达式；HTTP/SQL 数据源、table 字段、流程条件表达式与事件钩子按方案排在 23–26 轮。
- 前端预演只用于即时反馈，不承担安全边界；超时/递归上限只在服务端生效。
- `NOW()/TODAY()` 在两端各自取本地时间，预演结果可能跨天漂移；落库值以服务端为准。

## 第 23 轮：魔方工作台审批 KPI 部件

日期：2026-12-30。在魔方工作台（`/api/Admin/Index/Dashboard`）增加审批待办、已办、未读抄送三张 KPI 小卡，并让示例前端仪表盘接入展示。

### 部件实现（NewLife.Cube.Approval.Web）

1. 新增 `Widgets/ApprovalKpiWidgets.cs`：
   - `ApprovalTodoWidget`（`ApprovalTodo`，标题「审批待办」，`fa-tasks`，蓝色）——`ApprovalTask.Inbox(userId).Count`，跳 `/Approval/Runtime`；
   - `ApprovalDoneWidget`（`ApprovalDone`，标题「审批已办」，`fa-check-square-o`，绿色）——`ApprovalTask.Done(userId).Count`，跳 `/Approval/Runtime?tab=done`；
   - `ApprovalCcWidget`（`ApprovalCc`，标题「未读抄送」，`fa-envelope-o`，橙色）——`ApprovalTask.CcInbox(userId).Count`，跳 `/Approval/Runtime?tab=cc`。
2. 三个部件均 `WidgetType = WidgetTypes.Kpi`、`Cols = 2`、`Sort = 10/20/30`、`Category = "Approval"`；不设 `AdminOnly`/`Permission`（个人数据，全员可见）；返回 `KpiModel { Value, Trend, Url }`。未登录或取不到 `ManageProvider.User` 时按 0 返回，不抛异常。
3. 部件由 Cube `WidgetManager` 通过 `AssemblyX.FindAllPlugins(typeof(IWidget))` 自动发现（Web 包引用 NewLife.Cube 满足引用过滤），实例由 `Activator.CreateInstance` 创建、不经 DI，因此当前用户取 `ManageProvider.User`（`TryLogin` 从 Bearer/Cookie 解析并写入 `HttpContext.Items["CurrentUser"]`，`DataScopeMiddleware` 等已就绪）。
4. 数字口径直接复用 `ApprovalTask.Inbox/Done/CcInbox`，与办理台列表同源，含有效委托范围内委托人的任务；租户过滤沿用实体层 `TenantInterceptor`。

### 前端（samples/web）

5. `DashboardView.vue`：顶部新增「审批 KPI」行，调用 `GET /api/Admin/Index/Dashboard`（`getRaw`）取 `kpis` 中 `name` 以 `Approval` 开头的三项，按部件 `color` 映射主题令牌做左侧强调色；点击经 `router.push('/entity/Approval/Runtime')` 并按 `url` 查询串传递 `tab`；接口失败静默降级不显示该行。
6. `RuntimeDesk.vue`：支持 `?tab=done|cc|drafts|search` 初始页签，KPI 可直达对应页签；非法值回落 `inbox`。

### 测试与验证

- 新增 `Approval.Tests/Round23Tests.cs` 4 个用例：部件声明（三卡均为 KPI、无 AdminOnly/Permission、Category=Approval、合法配色）、`WidgetManager.Scan()` 发现三部件且未登录数据为 0、HTTP 全链路（Dashboard 三数字与 Inbox/CcInbox/Done 列表一致：发起 → 审批人待办 1 → 同意后待办 0/已办 1/抄送人未读抄送 1）、未登录 Dashboard 被拒。
- 新测试 4/4 通过；全量 `dotnet test` 见本轮验证记录；`samples/web` 的 `npm run build`（vue-tsc + vite build）通过。

### 边界与未做

- 指标只覆盖待办/已办/未读抄送三项，不含超时、按流程分布等统计；`ApprovalTask` 无到期字段，不做逾期统计。
- KPI 为实时查询（每人最多 3 条列表查询），未加缓存；数据量增大后可改 `FindCount` 并注意不要丢掉委托展开与租户过滤。
- 跳转地址按需求方确认使用 `/Approval/Runtime` 系列（samples/web 会补 `/entity/` 前缀；其他 SPA 宿主若路由形态不同可自行调整）。

## 第 24 轮：流程列表 + 流程管理设置（数据范围）

日期：2026-12-30。需求：审批管理增加流程列表，显示所有状态流程，支持按流程名称、发起人、当前办理人、发起时间范围、状态查询；权限按需求方补充为「流程定义增加流程管理设置，可按用户 / 角色 / 部门设置数据范围（本人、本部门、本部门及下属部门、全部、指定部门）」。

### 数据模型

1. 新表 `ApprovalProcessAdmin`（手写实体，`ITenantScope`，带 TenantId + 框架审计列）：`ProcessId`、`SubjectType`（`ProcessAdminSubject` 1 用户 2 角色 3 部门）、`SubjectId`、`DataScope`（`ProcessDataScope` 1 全部 2 本部门及下属部门 3 本部门 4 仅本人 5 指定部门）、`DepartmentIds`（逗号分隔，仅指定部门生效）。枚举追加在 `ApprovalEnums.cs`，表定义补进 `Model.xml`。
2. 数据范围解析 `ApprovalProcessAdminScope`：`BuildListFilter(user)` 汇总当前用户可见的所有实例条件；`BuildFilter(user, processId)` 单流程版本；`Matches(user, rule)`（用户编号 / 角色编号 ∈ `GetRoleIDs()` / 部门编号）；`ScopeExpression` 按范围展开；`SelfExpression` 含实例 `UserId` / `ProxyUserId` / `SubjectUserId` 与任务参与（含有效委托代办）。系统角色（`role.IsSystem`）返回 null 表示不受限。规则语义：命中规则的流程按规则范围并集，未命中任何规则的流程默认仅本人。
3. 部门范围按实例 `DepartmentId`（发起部门）匹配：本部门 = `DepartmentId == 用户部门`；本部门及下属 = 用户部门及全部下级（`DepartmentAndChildren` 一次读部门表在内存展开，避免递归查询）；指定部门 = 规则 `DepartmentIds` 列表（不含下级）。

### Web 接口

4. `InstanceController`（`/api/ApprovalAdmin/Instance`，`[Menu(15, true, Icon="list", Mode=Admin|Tenant)]`，`[ApprovalAdminArea]`）：`GET List` 参数 `processName`（流程名包含）、`initiator`（姓名关键字，匹配登录名或显示名）/ `initiatorId`、`assignee` / `assigneeId`（当前办理人：存在 `Kind=Approve & Status=Pending` 任务且办理人命中）、`start` / `end`（`StartTime`，只传日期时 end 补到 23:59:59.999）、`status`（0–6）、`pageIndex` / `pageSize`；返回行含 `instanceId/no/title/processId/processName/initiatorId/initiatorName/subjectUserId/subjectName/proxyUserId/proxyName/currentNode/currentAssignees/currentAssigneeNames/startTime/endTime/status/statusName/round/version`，扩展字段 `page{pageIndex,pageSize,totalCount,pageCount}`。查询必须带恒真条件 `_.Id > 0` 以经过表达式路径并附加租户过滤。
5. `ProcessController` 新增 `Admins(processId)`、`SaveAdmin`、`DeleteAdmin` 三个接口（读用 Detail 位，写用 32 位），读写 `ApprovalProcessAdmin`。
6. 菜单权限沿用菜单查看位（Detail）；测试里需先登录触发 `UseCube` 扫描再授 `PermissionFlags.All` 给测试角色。

### 前端

7. `samples/web/src/pages/approval/InstanceListView.vue`：五个筛选（流程名称输入、发起人姓名输入、当前办理人姓名输入、发起时间范围 `t-date-range-picker`、状态下拉）+ 表格列（实例编号/流程名称/标题/发起人/当前节点/当前办理人/发起时间/状态）+ 分页；登记 `specialControllers.ts` 的 `ApprovalAdmin/Instance`。发起人 / 当前办理人用姓名关键字而不是选人下拉，避免依赖 256 特权位与 `Candidates` 全量目录。
8. `ProcessDesignView.vue` 列表操作列增加「流程管理」入口：抽屉内维护当前流程的规则（授权主体类型切换 用户/角色/部门、主体下拉、数据范围、指定部门多选、规则列表与删除）。
9. MVC 包新增 `InstanceListController`（`/ApprovalAdmin/InstanceList/Index`，`[Menu(16, true, Icon="list", Mode=Admin|Tenant)]`，`[ApprovalDesignArea]`）与自包含 Razor 视图，页面 JS 带 token 调 `/api/ApprovalAdmin/Instance/List`，无外部依赖（沿用 ProcessDesign 的自包含风格）。

### 测试与验证

- 新增 `Approval.Tests/Round24Tests.cs` 6 个用例：默认范围（非系统仅本人 / 系统全部）、五档范围展开、角色与部门主体规则命中、HTTP 全链路五项筛选与范围约束（含路人配置全部后可见、未登录 401）、流程管理设置 CRUD、MVC 页面渲染与菜单 Admin|Tenant 双可见。
- 全量 `dotnet test` **103/103 通过**（97 存量 + 6 新增）；`samples/web` 的 `vue-tsc --noEmit` 与 `vite build --mode release`（临时 outDir）通过。

### 待注意

- 新建 `ApprovalProcessAdmin` 为新增表：宿主升级后 XCode 自动建表；若宿主对审批表清单或数据权限拦截器有额外注册，需补上这张表。
- `BuildListFilter` 中规则命中流程的规则条件会带 `ProcessId == rule.ProcessId`，未命中规则的流程用 `ProcessId.NotIn(已覆盖流程)` 限定默认仅本人。
- `InstanceController` 在 Web 包中新增 `using TaskStatus/TaskKind` 别名，避免与 `System.Threading.Tasks.TaskStatus` 冲突。
- 本轮启动演示后端曾占用 DLL 导致 `dotnet test` 编译锁文件；测试前需先停掉运行中的宿主进程。

## 第 26 轮：审批办理页通用查询栏

日期：2026-12-31。需求：办理台增加通用查询栏，支持按流程、标题、发起人、发起部门、发起时间范围、当前办理人、流程状态查询。经确认：覆盖待办/抄送/已办/草稿四个页签，由后端统一过滤，当前办理人可查任意人（不扩大可见性底集）。

### 查询模型（核心包）

1. 新增 `ApprovalQuery`（`NewLife.Cube.Approval/ApprovalInstanceQuery.cs`）：`ProcessId/ProcessName/Title/InitiatorId/Initiator/DepartmentId/Department/Start/End/Status/AssigneeId/Assignee`。`BuildInstanceExpression()` 构造实例级条件（流程/标题/发起人/部门/时间范围/状态），`MatchInstanceIds()` 取匹配实例编号集合，`ResolveAssigneeIds()` 解析办理人编号集合，`HasInstanceFilter` / `HasAny` 判断有无条件。用户解析：有编号用编号，只给姓名时按登录名或显示名包含匹配。
2. `ApprovalTask.InboxPage/DonePage/CcInboxPage` 增加带 `ApprovalQuery` 的重载（`Page(userId, exp, page, query)`）：先按原口径取「本人 + 有效委托」底集，再按条件过滤（实例条件转匹配编号、办理人条件按 AssigneeId），排序分页口径不变。旧重载保持不变。
3. 无参 `FindAll()` 不过租户拦截器：`MatchInstanceIds()` 用带恒真条件的表达式查询 `ApprovalInstance.FindAll(exp, null, "Id", 0, 0)`；空结果用 `1 = 0` 恒假表达式。

### Web 接口（Web 包）

4. 新增 `RuntimeQueryInput`（`RuntimeModels.cs`，`ToQuery()` 转 `ApprovalQuery`）；`GET /api/Approval/Runtime/{Inbox,Done,Cc,Drafts}` 增加 `[FromQuery] RuntimeQueryInput? query = null`，与 `pageIndex`/`pageSize` 并用，不传时行为与旧版一致。
5. `Drafts` 改造：支持条件过滤与 `page` 块（默认 20 条/页）；状态条件未指定时强制收窄为草稿+待补充（指定其他状态自然无结果）；草稿没有待处理审批任务，指定当前办理人返回空；行新增 `processName/departmentName/startTime/currentNode/currentAssigneeNames`。
6. `DescribeTask` 增加实例信息：`processId/processName/initiatorId/initiatorName/departmentId/departmentName/startTime/instanceStatus/instanceStatusName`；新增 `DescribeTasks` 批量描述（一次查出实例，避免 N+1）。三个列表端点改用批量描述。

### 前端（samples/web）

7. `RuntimeDesk.vue`：待办/抄送/已办/草稿四个页签共用 `.query-bar`（流程下拉、标题、发起人、发起部门下拉、发起时间范围、当前办理人、流程状态下拉 + 查询/重置）；`queryStatusOptions` 在草稿页签多一个「草稿(0)」。查询条件 `queryParams()` 空值不传；切页签不重置、点查询回到第 1 页；`onQueryReset` 清空后重载。
8. 表格列：待办/抄送/已办增加「流程」列；草稿列增加「流程 / 发起时间 / 状态」并按草稿/待补充显示状态文案；草稿表格改走服务端分页（`pagination` + `disable-data-page`）。`ensureQueryLookups()` 首次进入时加载流程与部门选项（失败不阻断）。「检索」页签保留原有事由检索栏。

### 测试与验证

- 新增 `Approval.Tests/Round26Tests.cs` 3 个用例：`Query_expression_builds_only_when_conditions_present`（条件构造与空条件返回 null）、`Inbox_and_done_filter_by_query_conditions`（流程/名称/标题/发起人姓名与编号/部门编号与名称/时间范围/状态/当前办理人，且不相干人查不到）、`Runtime_lists_accept_query_over_http`（HTTP 五端点带查询参数与不带参数对照，含撤回成草稿后的草稿查询与草稿指定办理人返回空）。
- 全量 `dotnet test` **112/112 通过**（上轮 109 + 3）；`samples/web` 的 `vue-tsc --noEmit` 与 `vite build --mode release`（临时 outDir）通过。

### 待注意

- 查询栏条件只做收窄过滤，不扩大可见性底集：待办/已办/抄送仍以「本人 + 有效委托」为底，草稿仍以本人发起的草稿/待补充为底。
- 测试环境偶发 SQLite `attempt to write a readonly database`（第 16 轮已知瞬时窗口），单跑即过，非本轮代码问题。
- 并行会话（第 25 轮）对 `RuntimeController` 的 `BuildPage`/`BuildPage.ToModel` 与 `ApprovalTask.Biz` 分页实现已合入，本轮在其上扩展，未改动既有分页方法签名。

## 第 27 轮：时限与逾期（节点时限 + 逾期扫描提醒）

日期：2026-12-31。调研结论（`docs/research-2026-12-workflow-form-engines.md`）把「无逾期/时限」列为生产门槛缺口；本轮补齐，超时动作取**仅提醒/逾期标记**（不改审批结果），配置取**节点级 + 流程级默认**，调度用**魔方 CronJob**（用户已确认）。

### 数据模型

1. `ApprovalTask` 新增 3 列：`DueTime`（到期时间；`< 1900` 的哨兵值表示无期限，与 `PrincipalAgent.Expire` 同一约定）、`IsOverdue`（是否已逾期）、`OverdueRemindTime`（最近一次提醒时间）；新增索引 `IX_ApprovalTask_Status_DueTime`。
2. `ApprovalNode` 新增 `TimeoutMinutes`（办理时限，分钟）：`>0` 按本节点、`0` 回退流程级默认、`-1` 本节点不限时。流程级默认时限 `defaultTimeoutMinutes` 存版本 `Definition` JSON（新增 `FlowGraph.DefaultTimeoutMinutes`），不单列。
3. `FlowNode.TimeoutMinutes` 写进 FlowGraph JSON；`FlowGraph.CollectErrors/Validate` 校验：审批节点只接受正数或 -1，非审批节点不允许配时限（4222）。

### 引擎（NewLife.Cube.Approval）

4. `ApprovalInstance.ResolveDueTime(inst, node, kind, now)`：抄送不设时限；`node.TimeoutMinutes>0` 用它；`=0` 回退版本定义里的 `defaultTimeoutMinutes`；`-1` 或都无返回 `DateTime.MinValue`。`CreateTask` 落 `DueTime`。
5. 新增 `ApprovalOverdue`：`Scan(now, max)` 查 `Status=Pending & Kind=Approve & IsOverdue=false & DueTime>=1900-01-01 & DueTime<=now`，`DueTime` 升序，逐条 `MarkOverdue`；`MarkOverdue` 用条件更新 `WHERE Id AND Status=Pending AND IsOverdue=false` 保证并发只成功一次，成功后追加一条历史（`action=overdue` / `actionName=逾期提醒` / `OperatorId=0` / `RequestId=overdue-{taskId}`，`TenantId` 从任务带入，`CreateTime=now`）并触发 `ApprovalHost.TaskOverdue`。
6. `ApprovalHost` 新增 `TaskOverdue` 事件（参数任务编号），逐订阅者隔离异常，与 `InstanceChanged` 同约定。
7. `ApprovalQuery` 新增 `Overdue`（bool?）与 `HasTaskFilter`；`ApprovalTask.FilterByQuery` 增加按 `IsOverdue` 过滤。

### Web（NewLife.Cube.Approval.Web）

8. `RuntimeController.DescribeTask` 输出 `dueTime`（空串表示无期限）、`isOverdue`、`overdueRemindTime`；`RuntimeQueryInput` 新增 `Overdue`。
9. `ProcessController.Design` 节点输出新增 `timeoutMinutes`。
10. 新增 `ApprovalOverdueJob`（`NewLife.Cube.Jobs.ICubeJob`，`[CronJob("ApprovalOverdue", "0 */5 * * * *", Enable = false)]`）：随 `AddCube` 的 `AddCubeJob` + `JobService.ScanJobs` 自动注册到魔方 `CronJob` 表；**默认不启用**（与 Cube 自带 `AttachmentCleanJob` 一致），由管理员在「定时作业」页开启或改表达式。`Execute` 支持参数传单次上限。

### 前端

11. `ProcessDesignView.vue`：审批节点属性新增「办理时限」输入（分钟，0 沿用默认 / -1 不限）；`NodeRow/RawNode/loadGraph/payload/snapshot/duplicateNode` 全链路处理 `timeoutMinutes`。
12. `mvc` bpmn-js：`approval-bpmn-core.js` 双向读写 `approval:timeout`（approve 节点且非 0 时才写属性），`approval-bpmn-ui.js` 属性面板新增「办理时限（分钟）」。
13. `RuntimeDesk.vue`：查询栏新增「逾期」下拉（已逾期/未逾期），表格新增「时限」列（逾期显示「已逾期（到期时间）」，否则显示到期时间，抄送/草稿显示 `-`），详情抽屉在 `activeTask.isOverdue` 时展示错误提示条与「办理时限」项。

### 测试与验证

- 新增 `Approval.Tests/Round27Tests.cs` 6 个用例：`FlowGraph_validates_node_timeout_minutes`、`Task_due_time_uses_node_timeout_then_process_default`、`Overdue_scan_marks_overdue_once_and_writes_history`、`Overdue_scan_skips_future_and_unlimited_tasks`、`Runtime_list_exposes_overdue_fields_and_filter`、`Overdue_job_is_declared_and_executable`。
- 全量 `dotnet test` **118/118 通过**（112 存量 + 6 新增）；`samples/web` 的 `vue-tsc --noEmit` 与 `vite build --mode release` 通过；bpmn 转换核心 `toBpmnXml`/`fromElements` 的 `timeoutMinutes` 往返用 Node 冒烟验证。

### 边界与未做

- 超时动作只有「提醒/逾期标记」一档：不自动通过、不自动驳回、不转交管理员（按需求方确认）。逾期后办理人仍可正常同意/驳回/退回/转办/加签。
- 逾期扫描按全局跨租户运行（CronJob 上下文 `TenantId=0`）；若宿主在租户上下文内手动调用 `Scan`，会被 `TenantInterceptor` 自动收窄到当前租户——这是预期行为，不是缺陷。
- 待办列表排序仍以 `ReceiveTime desc, Id desc` 为准，未把逾期置顶（P2 可选优化）。
- 流程级默认时限只存 `Definition` JSON，没有独立列/UI 字段；设计器暂只暴露节点级时限。
- 本轮未动 `ApprovalTask.Inbox/InboxPage` 既有排序与委托合并口径。

## 第 28 轮：表单子表 table 字段（明细行）

日期：2026-12-31。调研（`docs/research-2026-12-workflow-form-engines.md`）把「表单缺子表（明细行）」列为表单表达力天花板缺口，本轮补齐。需求确认（用户三问）：列类型=9 类标量 + user/department；表达式=仅外层显隐/条件必填；两套设计页（Vue + MVC Razor）同步支持。

### 引擎（NewLife.Cube.Approval）

1. `FormSchema.Types` 新增 `table`（11 类字段）；新增 `FormSchema.ColumnTypes`（9 类标量：text/textarea/number/amount/date/select/multiSelect/user/department/switch，不含 table）。
2. `FormField` 新增 `Columns`。`ReadField` 在 `type=table` 时读 `columns`：列缺 key、列 key 重复、列类型不在 `ColumnTypes`（含嵌套 table）、下拉列无选项、列默认值不合法、columns 为空、非子表声明 columns、子表配 `compute` 全部 4222 拒绝。`ReadColumn` 按列校验必填/选项/长度/范围/默认值，复用顶层 `ValidateValue`。
3. `ValidateValue` 新增 table 分支：值必须是数组（最多 200 行）；每行必须是对象；逐列判必填（null / 空串 / 空数组）、逐列走 `ValidateValue`（错误消息前缀「子表名第N行：」，未知列报「包含未知列」）。
4. `FieldRules.Views` 把 `field.Columns` 映射为 `FieldView.Columns`（列定义子集：key/label/type/required/placeholder/hint/maxLength/min/max/options/default）。
5. `FormSchema.Keys` 只取顶层键，子表列不进入表达式引用作用域（子表 `visible` 可引用顶层字段，外部字段不能引用列）；`SearchableKeys` 只收顶层 key（子表标 search 时 `TextOf` 返回 null，不写字段值索引）。
6. 运行时链路未改：`GuardStart`/`Merge`/`ValidateStart`/`ValidateHandle` 对 table 值按顶层字段处理（可编辑则整体替换行数组，只读/隐藏走既有判断），`FormRuntime.Apply` 不去 scope 写子表列（仅按顶层键取值）。

### 前端（samples/web）

7. `formField.ts`：`FieldType` 新增 `table`；新增 `FieldColumn` 接口与 `TABLE_COLUMN_TYPE_OPTIONS`（列类型下拉，9 类标量）；`FIELD_TYPE_OPTIONS` 新增「子表」；`DesignField` 新增 `columns?`；`fieldError` 覆盖子表列校验（至少一列、列键规则/重复、嵌套、下拉列选项）；`supportsDefault` 对 table 返回 false。
8. 新增 `SubTableField.vue`：按列定义渲染行内控件（文本/数字/金额/日期/下拉/多选/用户/部门/开关），支持添加行、删除行、只读文本态；值为对象数组。
9. `FormFieldInput.vue`：新增 `table` 分支转发 `SubTableField`。
10. `FormDesignView.vue`：属性面板新增「子表列」编辑（列键/列名/类型/必填/下拉选项增删），`readFields`/`schemaText`/`columnsJson`/`newField`/`previewValues`/`previewText` 全链路支持 columns。
11. `RuntimeDesk.vue`：`normalizeField` 透传 `columns`；`missingRequired` 对空数组已按必填拦截（第 25 轮既有逻辑）。

### MVC 表单设计页（NewLife.Cube.Approval.Mvc）

12. `FormDesign/Index.cshtml`：palette 新增「子表」；`TYPE_LABELS` 加 table，新增 `COLUMN_TYPE_LABELS`；`fieldError` 同步子表列校验；`schemaText` 输出 `columns`；属性面板新增子表列编辑（键/名/类型/必填/选项增删）；预览显示「子表（N 列）」。

### 测试与验证

- 新增 `Approval.Tests/Round28Tests.cs` 5 个用例：`Table_schema_check_rejects_bad_columns`、`Table_columns_are_exposed_in_views_and_excluded_from_keys`、`Table_values_validate_row_by_row`、`Table_field_round_trips_through_start`、`Table_outer_visible_and_required_when_expressions`。
- 全量 `dotnet test` **123/123 通过**（118 存量 + 5 新增）；`samples/web` 的 `vue-tsc --noEmit` 与 `vite build --mode release` 通过；MVC Razor inline JS 用 Node 做语法检查通过。

### 边界与未做

- 子表不支持计算表达式与列级聚合（`SUM(明细.amount)` 这类语法未做，按需求方确认仅外层显隐/必填）。
- 子表不参与关键字检索（`SearchableKeys` 只认顶层键）；子表行不单独建表，值存 `ApprovalFormData.Data` JSON。
- 子表列不支持 user/department 之外的复杂类型、不支持文件/图片等未在 `FormSchema.Types` 的类型；最大 200 行（超限 4221）。
- 子表外层显隐/必填表达式里引用顶层字段可用，但引用子表列会因列不在 `Keys` 中而报 4222（设计期提示按引用不存在处理）。
- MVC 设计页的子表列编辑为原生 DOM 实现，仅支持基础编辑（列键/列名/类型/必填/下拉选项）；列级 placeholder/hint/maxLength/min/max 在 Vue 设计页与 schema 中支持、MVC 设计页未暴露输入框。

## 第 29 轮：流程条件表达式（出线条件 + 办理人表达式）

日期：2026-12-31。调研（`docs/research-2026-12-workflow-form-engines.md`）把「流程条件表达式 / 办理人动态表达式」列为与 Flowable `${approverList}` 对位的缺口，本轮复用第 22 轮的 Jint 沙箱补齐。需求确认（用户三问）：出线条件=结构化条件旁新增表达式二选一；办理人表达式=纯表达式返回用户编号（沙箱不查库）；范围=Vue 设计器 + MVC bpmn 设计器 + 试算。

### 引擎（NewLife.Cube.Approval）

1. `FlowCondition` 新增 `Expr`：与结构化条件（`field/var/op/value/logic/items`）二选一；`CheckCondition` 拒绝混填、校验语法与白名单（`FormExpression.Check(..., allowUnknownFields: true)`，字段存在性由宿主按表单 schema 另查）。
2. `FlowGraph.ConditionMatch` 新增表达式分支：`FormRuntime.BuildScope` 构造作用域后 `FormExpression.Eval(..., fillMissing: true)`，`FormRuntime.Truthy` 判真；求值失败按不命中处理（走默认出线），不把单据卡死。
3. `FlowGraph.CheckExpressionFields(schema)` 新增：按已发布表单的 key 集合核对表达式条件/表达式办理人引用的字段，返回 (scope, key, message) 清单；`ApprovalProcess.Publish` 在绑定表单版本后调用，未命中字段直接 4222 拒绝发布（设计页 `ValidateDesign` 复用同一方法）。
4. `FlowAssignee` 新增 `Expr`，`Type` 白名单加 `expression`：`Validate`/`CollectErrors` 校验非表达式规则不得带 `expr`、表达式规则必须填表达式并过白名单；`Validation` 里表达式为空/语法错报 4222。
4. `ApprovalInstance.ResolveAssignees` 新增 `case "expression"`：读表单值 + 发起人构造作用域求值，结果接受单个数字、数组、逗号分隔串（`ParseUserIds`），按编号取启用用户；新增公开 `ResolveExpressionAssignees(inst, expr, nodeName)` 与 `ResolveExpressionIds(expr, formJson, applicantUserId, applicantDepartmentId, nodeName)`（试算不读库）。解析不出用户由调用方按既有 4223 报错。
5. `FormExpression.Check` 新增 `allowUnknownFields` 参数（流程定义校验用）：只查语法、函数白名单与禁用调用，不核对自由标识符是否在字段集合；新增 `FreeIdentifiers` 供宿主对照表单 schema 找未知字段。
6. `FormExpression.Visit` 新增调用位置检查：`CallExpression` 的 callee 必须是白名单函数，`eval`/`Function`/`require`/`import`/`process`/`globalThis`/`window`/`document` 一律禁用（含成员访问链），堵住「自己声明同名函数绕过白名单」的路。
7. `FormExpression.Eval` 新增可选参数 `fillMissing`（默认 false，第 22 轮「未知名字报 4221」的约定保持不变）：为 true 时把自由标识符里缺失的字段预置为 null，使 `with(scope)` 不抛 ReferenceError，缺失字段按不命中走默认出线。

### Web（NewLife.Cube.Approval.Web）

8. `ProcessController.ValidateDesign`：表达式条件/表达式办理人引用不存在的字段报 `edge`/`node` 定位错误（`FormExpression.FreeIdentifiers` 对照表单 schema）。
9. `ProcessController.PreviewAssignees`：新增 `expression` 分支，按模拟表单值求值 `ResolveExpressionIds` 并解析用户，无编号或用户不存在给出可读警告（不抛异常）。
10. `ProcessController.AssigneeLabel` 加 `expression` → 「表达式办理人」。

### 前端（samples/web）

11. `ProcessDesignView.vue`：连线条件新增「表达式」写法（`t-textarea`，`conditionPayload` 输出 `{expr}`）；节点办理人下拉新增「表达式办理人」与表达式输入；`loadGraph`/`payload`/`blankAssignee` 全链路处理 `expr`；试算弹窗新增「表单值」JSON 输入（并入手动值，再由辅导员/联系人编号覆盖）；`flowChart.ts` 的 `conditionCaption`/`edgeCaption` 增加表达式分支（超 24 字符截断）。
12. `flowChart.ts` 的 `ConditionNode`/`EdgeLike` 增加 `expr` 字段，图例支持表达式条件。

### MVC 设计页（NewLife.Cube.Approval.Mvc）

13. `approval-bpmn-core.js`：`normalizeAssignee` 保留 `expr`；`conditionCaption` 增加表达式分支。
14. `approval-bpmn-ui.js`：连线条件写法下拉加「表达式」并渲染 textarea，`readCondition`/`buildPayload`/`logicSel` 切换支持 `expr`；办理人规则加「表达式办理人」及表达式 textarea；切换规则时清理不相关的 `expr`。

### 测试与验证

- 新增 `Approval.Tests/Round29Tests.cs` 7 个用例（含发布前校验）：`Choose_evaluates_expression_conditions_and_falls_back_to_default`、`FlowGraph_validates_expression_conditions`、`Expression_assignee_resolves_users_from_form`、`FlowGraph_validates_expression_assignee`、`Validate_design_reports_unknown_fields_in_expressions`、`Preview_assignees_evaluates_expression_assignee`、`Publish_rejects_expression_referencing_unknown_field`。
- 全量 `dotnet test` **130/130 通过**（123 存量 + 7 新增）；`samples/web` 的 `vue-tsc --noEmit` 与 `vite build --mode release` 通过；bpmn 核心 `toBpmnXml`/`fromElements` 的表达式条件与表达式办理人往返用 Node 冒烟验证。

### 边界与未做

- 表达式办理人只返回用户编号，不支持 `ROLE()`/`DEPT_MANAGER()` 之类查库函数（按用户确认的「纯表达式」边界）；需要按角色取人仍用结构化规则。
- 表达式条件在 `CheckCondition` 阶段不校验字段是否存在（流程定义不随图带表单 schema）；由 `ValidateDesign` 与发布前校验按表单 schema 核对，未命中字段报 4222 或落到校验清单。
- 表达式求值失败（运行期）不抛错，按不命中处理走默认出线；设计期语法错误在保存草稿/发布时即被 4222 拒绝。
- MVC 设计页的 `playground`/试算未加表单值 JSON 输入（Vue 设计页已加，MVC 原本就没有试算面板）。
## 第 30 轮：下游 Assets 回灌（接收待办 / 查询增强 / Cube 6.17）

日期：2026-12-31。下游固定资产与低值易耗品系统（Assets）早前在本地实现了审批办理页的通用查询栏、列表富化、待办接收与办理状态，并打了 Cube 6.17 兼容补丁。上游第 24–28 轮已经实现了查询栏、分页、当前办理人、KPI 计数、时限与子表等；本轮只把**上游仍然缺少且与业务无关**的部分回灌，不照搬 Assets 的临时控制器与业务页面。

### 引擎（NewLife.Cube.Approval）

1. `ApprovalQuery` 新增 `HandlerId` / `Handler`（姓名关键字）与 `HasHandlerFilter`、`ResolveHandlerIds()`、`MatchHandlerInstanceIds()`：指定办理人匹配**任意历史任务**（含待办 / 已办 / 转办）的办理人，不要求任务仍待处理，与「当前办理人」`AssigneeId` / `Assignee` 区分。`MatchInstanceIds()` 现在合并实例级条件与指定办理人条件；无指定办理人时返回与原逻辑一致。
2. 新增 `ApprovalInstance.Receive(taskId, operatorUserId, requestId, clientIp)`：只给本人（或有效委托范围内）的待处理审批任务追加一条 `Action=receive`、`ActionName=接收` 的 `ApprovalHistory`，不改变任务状态、不推进流程、不增加实例版本；同一任务重复接收（即使换请求号）不重复写历史。非办理人 4031、缺请求号 4001、任务已处理 4092。动作码集中在 `ApprovalHistory.ReceiveAction`。

### Web 接口（NewLife.Cube.Approval.Web）

3. `RuntimeModels`：`RuntimeQueryInput` 增加 `HandlerId` / `Handler`（映射到 `ApprovalQuery`）；新增 `ReceiveInput`（taskId / requestId）。
4. `RuntimeController`：
   - 新增 `POST /api/Approval/Runtime/Receive`，调用 `ApprovalInstance.Receive` 并返回 `Describe(inst)`。
   - 新增私有 `QueryInstanceIds(ApprovalQuery)`：把实例条件、指定办理人（任意任务）、当前办理人（待处理审批任务）、逾期（逾期待处理审批任务）解析成实例编号集合；`Search` 与 `Drafts` 复用它，保证「检索」「草稿」与待办 / 已办 / 抄送同一筛选口径。
   - `Search(field, keyword, query)` 增加可选 `query` 参数；在原有可见性过滤、隐藏字段脱敏之后再按 `QueryInstanceIds` 过滤，再分页。旧的两参数调用不受影响。
   - `DescribeTask` / `DescribeTasks` / `Describe` 增加 `currentNode`、`currentAssigneeNames`（实例当前待处理审批任务）、`handleStatus`（审批中：未接收 / 办理中；终态：实例状态名）、`isReceived`；任务列表页按页批量查实例与接收历史，避免逐行查询。
   - `Drafts` 不再单独用 `BuildInstanceExpression` + `ResolveAssigneeIds`，改用 `QueryInstanceIds` 统一过滤。
5. `ApprovalKpiWidgets.cs`：`ManageProvider.User?.ID` → `?.Id`（3 处，Cube 6.17 的 `IUser` 改名）。

### 示例前端（samples/web）

6. `RuntimeDesk.vue`：查询栏加「指定办理人（含历史办理，姓名或登录名）」并放进「检索」页签；任务列表显示发起人 / 发起时间 / 当前节点 / 当前办理人 / 办理状态，未接收待办行提供「接收」按钮（调用 `Runtime/Receive` 后刷新）；`Search` 调用带上已生效的查询条件。

### Cube 6.17 兼容

7. 全部工程 `NewLife.Cube` 6.16.2026.1030 → 6.17.2026.1202，核心包 `NewLife.XCode` 12.3.2026.1024 → 12.4.2026.1201。除下游补丁里的 KPI 用户 Id 外，上游代码还适配了 `Department._.ID` → `Department._.Id`；`HttpRuntimeTests` 的匿名访问断言随 6.17 认证层改为 body 401（原 6.16 为 403）。

### 测试与验证

- 新增 `Approval.Tests/Round30Tests.cs` 4 个用例：`Receive_writes_single_history_and_does_not_advance_flow`、`Handler_filter_matches_history_not_just_current_assignee`、`Runtime_inbox_shows_current_state_and_receive_is_idempotent_over_http`、`Runtime_search_applies_runtime_query_filters_over_http`。
- `dotnet build Approval.sln`：0 错误；`dotnet test Approval.Tests`：**134/134 通过**（123 存量 + 第 29 轮 7 个 + 本轮 4 个）；`samples/web` 的 `npm run build`（vue-tsc + vite build）通过。

### 边界与未做

- 不照搬下游 `ApprovalQueryController` 的旧接口（`/api/Approval/ApprovalQuery/*`）与 Options / Instances 等临时端点：上游 Round25–26 已有更完整的 `Runtime` 接口与 `ApprovalQuery`。
- 不迁移下游业务专用的 `RuntimeDesk.vue` 改动：申请中心按钮、业务单据页签、`detailLines` 明细展示及 `metaApplicantName` 等业务字段回退。
- 「接收」只做标记，不改待办归属、不限制办理动作、不发宿主通知；不引入任务 Receipt 列，因此无表结构变更（接收状态由 `ApprovalHistory.Action=receive` 推导）。
- 指定办理人按任务表存在性过滤，不是索引优先后仍可能扫描历史任务；如宿主任务量大，可后续在 `ApprovalHistory` / `ApprovalTask` 增加覆盖索引或冗余字段。
