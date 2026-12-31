using System.ComponentModel;
using Approval.Data;
using Approval.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using NewLife;
using NewLife.Cube;
using NewLife.Data;
using NewLife.Web;
using XCode;
using XCode.Membership;
using TaskStatus = Approval.Data.Entities.TaskStatus;
using User = XCode.Membership.User;

namespace Approval.Web.Areas.Approval.Controllers;

/// <summary>审批运行。发起、同意、驳回都调用实例上的业务方法。</summary>
/// <remarks>
/// 授权模型（三层，别再给办理动作加回权限位）：
/// 1. 办理类（发起/草稿/撤回/同意/驳回/转办/加签/待办/已办/抄送/查看/检索）只校验登录，
///    真实边界在实体层——办理人、发起人、参与人、委托关系，越权由 ApprovalException 4031 把守；
/// 2. 「选人」256 是特权位：Candidates 返回全量用户目录，数据面不限，按需授予；
/// 3. 「监控」64 是特权位：可见范围超出参与关系，按需授予。
///    两个特权位已从 16384/32768 收缩到低位（第 15 轮）：系统位占 1/2/4/8，
///    自定义位压缩在 16~256 五档内——16 发布、32 保存设计、64 监控、256 选人，
///    128 留空（历史「查看单据」位，办理类放行后回收备用）。
/// 设计类端点（ApprovalAdmin 表单/流程）不在此列，仍按菜单位授权。
/// </remarks>
[DisplayName("审批办理")]
[Menu(10, true, Icon = "task", Mode = MenuModes.Admin | MenuModes.Tenant)]
[ApprovalArea]
public class RuntimeController : ControllerBaseX
{
    /// <summary>当前登录人。发起页用它锁定本人发起的学生。</summary>
    [DisplayName("当前用户")]
    [HttpGet]
    public ActionResult Me()
    {
        try
        {
            var user = Current();
            var dept = Department.FindByID(user.DepartmentID);
            var display = UserDisplay.Name(user);
            return Json(0, "ok", new
            {
                id = user.ID,
                name = user.Name,
                displayName = display,
                departmentId = user.DepartmentID,
                departmentName = dept?.Name,
            }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>
    /// 可选用户。本人锁定、代发起选学生、转办选接任人都用这份名单。
    /// 支持 <c>keyword</c>（按登录名/昵称/手机/邮箱包含匹配）与魔方内置分页参数 <c>pageIndex</c>/<c>pageSize</c>；
    /// 两者都不传时保持旧行为，返回全量启用用户，已有调用方零改动。
    /// </summary>
    /// <remarks>
    /// 唯一数据面不限办理人的端点（返回启用用户目录），因此独立特权位 256「选人」按需授权，
    /// 不随办理类动作默认放行；与历史「查看单据」128 脱钩（该位已回收留空）。监控（64）同为特权位。
    /// </remarks>
    /// <param name="keyword">姓名/登录名/昵称/手机/邮箱关键字，空表示不过滤。</param>
    [EntityAuthorize((PermissionFlags)256)]
    [DisplayName("选人")]
    [HttpGet]
    public ActionResult Candidates(String? keyword = null)
    {
        try
        {
            _ = Current();
            var exp = XCode.Membership.User.@_.Enable == true;
            if (!keyword.IsNullOrEmpty())
            {
                var key = keyword!.Trim();
                exp &= new WhereExpression(XCode.Membership.User.@_.Name.Contains(key), Operator.Or, XCode.Membership.User.@_.DisplayName.Contains(key))
                    | XCode.Membership.User.@_.Mobile.Contains(key)
                    | XCode.Membership.User.@_.Mail.Contains(key);
            }
            var paged = wantPage();
            if (!paged)
            {
                var list = XCode.Membership.User.FindAll(exp)
                    .Select(DescribeUser);
                return Json(0, "ok", list, null);
            }

            var page = BuildPage(null);
            var rows = XCode.Membership.User.FindAll(exp, page);
            return Json(0, "ok", rows.Select(DescribeUser), new { page = page.ToModel() });
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }

        // 显式带分页参数才分页：pageIndex/pageSize 任一出现即进入分页
        Boolean wantPage() => !String.IsNullOrEmpty(Request.Query["pageIndex"]) || !String.IsNullOrEmpty(Request.Query["pageSize"]);
    }

    private static Object DescribeUser(User user) => new
    {
        id = user.ID,
        name = user.Name,
        displayName = user.DisplayName.IsNullOrEmpty() ? user.Name : user.DisplayName,
        departmentId = user.DepartmentID,
    };

    /// <summary>按当前请求的魔方内置分页参数构造 <see cref="Pager"/>，未传时取默认值。</summary>
    private Pager BuildPage(String? sort)
    {
        var pager = new Pager(WebHelper.Params);
        pager.RetrieveTotalCount = true;
        if (pager.PageIndex < 1) pager.PageIndex = 1;
        if (pager.PageSize <= 0) pager.PageSize = 20;
        if (!sort.IsNullOrEmpty() && pager.Sort.IsNullOrEmpty()) pager.Sort = sort;
        return pager;
    }

    /// <summary>可选部门。只给"部门"类型字段和组织结构展示用，返回启用部门的编号与名称。</summary>
    [DisplayName("可选部门")]
    [HttpGet]
    public ActionResult Departments()
    {
        try
        {
            _ = Current();
            var list = Department.FindAll()
                .Where(dept => dept != null && dept.Enable)
                .OrderBy(dept => dept.Sort)
                .ThenBy(dept => dept.ID)
                .Select(dept => new { id = dept.ID, name = dept.Name });
            return Json(0, "ok", list, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>可以发起的已发布流程。</summary>
    [DisplayName("可发起流程")]
    [HttpGet]
    public ActionResult Processes()
    {
        try
        {
            _ = Current();
            // 无参 FindAll() 不经过租户拦截器（跨租户全表）；带恒真条件的表达式查询才会附加当前租户
            var list = ApprovalProcess.FindAll(ApprovalProcess._.Id > 0)
                .Where(process => process.Enable && process.PublishedVersionId > 0)
                .Select(process => new
                {
                    id = process.Id,
                    code = process.Code,
                    name = process.Name,
                    formId = process.FormId,
                });
            return Json(0, "ok", list, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>发起页要的开始节点字段权限。</summary>
    [DisplayName("发起表单")]
    [HttpGet]
    public ActionResult StartForm(Int32 processId)
    {
        try
        {
            var user = Current();
            var process = ApprovalProcess.FindById(processId)
                ?? throw new ApprovalException(4041, "流程不存在");
            if (process.PublishedVersionId <= 0)
                throw new ApprovalException(4091, "流程尚未发布");
            var version = ApprovalProcessVersion.FindById(process.PublishedVersionId)
                ?? throw new ApprovalException(4041, "已发布的流程版本不存在");
            var graph = FlowGraph.Parse(version.Definition);
            var start = graph.Nodes.FirstOrDefault(e => e.Type == "start");
            var schema = version.FormVersionId > 0 ? ApprovalFormVersion.FindById(version.FormVersionId)?.Schema : null;
            // 字段视图带表达式元数据与初始求值（空表单），前端据此做联动的本地预演
            return Json(0, "ok", new
            {
                processId = process.Id,
                name = process.Name,
                fields = FieldRules.Views(schema, start, null, FormContext.ForStart(user)),
                picks = graph.Nodes
                    .Where(node => node.Assignee?.Type == "starterPick")
                    .Select(node => new { nodeKey = node.Key, name = node.Name }),
            }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>
    /// 按可检索字段的值查找实例。关键字按原文包含匹配，例如「回家」能命中「回家一天」。
    /// 支持魔方内置分页参数 pageIndex/pageSize：先按可见性过滤（参与人或监控范围、隐藏字段脱敏），再对可见结果分页。
    /// 也接受办理台通用查询条件（流程 / 标题 / 发起人 / 部门 / 发起时间 / 状态 / 当前办理人 / 指定办理人 / 逾期），
    /// 使「检索」页签与待办 / 已办 / 抄送 / 草稿保持同一筛选口径。
    /// </summary>
    [DisplayName("检索")]
    [HttpGet]
    public ActionResult Search(String? field, String? keyword, [FromQuery] RuntimeQueryInput? query = null)
    {
        try
        {
            var user = Current();
            var monitorIds = MonitorIds(user);
            var rows = ApprovalFieldValue.FindMatches(field ?? "", keyword ?? "");
            var matched = QueryInstanceIds(query?.ToQuery());
            var list = new List<Object>();
            foreach (var row in rows)
            {
                var inst = ApprovalInstance.FindById(row.InstanceId);
                if (inst == null || !ApprovalAccess.CanView(user, inst, monitorIds)) continue;
                if (matched != null && !matched.Contains(inst.Id)) continue;
                var full = monitorIds.Contains(inst.Id);
                if (!full && ApprovalAccess.HiddenFrom(user, inst).Contains(row.FieldKey)) continue;
                list.Add(new
                {
                    instanceId = row.InstanceId.ToString(),
                    field = row.FieldKey,
                    value = row.FieldValue,
                    title = inst.Title,
                    status = (Int32)inst.Status,
                });
            }

            var page = BuildPage(null);
            page.TotalCount = list.Count;
            var start = (page.PageIndex - 1) * page.PageSize;
            var slice = start >= list.Count ? [] : list.Skip(start).Take(page.PageSize).ToList();
            return Json(0, "ok", slice, new { page = page.ToModel() });
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>
    /// 把通用查询条件解析成实例编号集合，供只按实例维度返回的检索页过滤：
    /// 当前办理人按「存在其待处理审批任务」判定，逾期按「存在逾期的待处理审批任务」判定；
    /// 指定办理人（任意历史任务）与实例级条件由 <see cref="ApprovalQuery.MatchInstanceIds"/> 处理。
    /// 没有任何条件时返回 null（不过滤）。
    /// </summary>
    private static HashSet<Int64>? QueryInstanceIds(ApprovalQuery? query)
    {
        if (query == null || !query.HasAny) return null;
        var ids = query.MatchInstanceIds();

        var assigneeIds = query.ResolveAssigneeIds();
        if (assigneeIds != null)
        {
            var matched = assigneeIds.Count == 0
                ? []
                : ApprovalTask.FindAll(ApprovalTask._.AssigneeId.In(assigneeIds)
                    & ApprovalTask._.Kind == TaskKind.Approve
                    & ApprovalTask._.Status == TaskStatus.Pending)
                    .Select(task => task.InstanceId)
                    .ToHashSet();
            ids = ids == null ? matched : ids.Intersect(matched).ToHashSet();
        }

        if (query.HasTaskFilter)
        {
            var overdue = query.Overdue!.Value;
            var matched = ApprovalTask.FindAll(ApprovalTask._.Kind == TaskKind.Approve
                & ApprovalTask._.Status == TaskStatus.Pending
                & ApprovalTask._.IsOverdue == overdue)
                .Select(task => task.InstanceId)
                .ToHashSet();
            ids = ids == null ? matched : ids.Intersect(matched).ToHashSet();
        }
        return ids;
    }

    /// <summary>发起。本人发起与代发起进入同一条已发布流程。</summary>
    [DisplayName("发起")]
    [HttpPost]
    public ActionResult Start([FromBody] StartInput input)
    {
        try
        {
            var user = Current();
            var inst = ApprovalInstance.Start(new ApprovalInstance.StartArgs
            {
                ProcessId = input?.ProcessId ?? 0,
                OperatorUserId = user.ID,
                Proxy = input?.Proxy ?? false,
                SubjectUserId = input?.SubjectUserId ?? 0,
                Data = input?.Data,
                RequestId = input?.RequestId,
                ClientIp = UserHost,
                AssigneePicks = input?.AssigneePicks,
            });
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>同意。</summary>
    [DisplayName("同意")]
    [HttpPost]
    public ActionResult Agree([FromBody] HandleInput input) => Handle(input, true);

    /// <summary>驳回给发起人。终态，免学费等需要补正的业务应使用退回补正。</summary>
    [DisplayName("驳回")]
    [HttpPost]
    public ActionResult Reject([FromBody] HandleInput input) => Handle(input, false);

    /// <summary>退回补正。发起人可在原单上补正后重新提交。</summary>
    [DisplayName("退回补正")]
    [HttpPost]
    public ActionResult Return([FromBody] HandleInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.TaskId, out var taskId) || taskId <= 0)
                throw new ApprovalException(4001, "缺少任务编号");
            var inst = ApprovalInstance.Return(taskId, user.ID, input.Comment, input.RequestId ?? "", input.InstanceVersion, UserHost, input.Data);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>转办给另一名魔方用户。</summary>
    [DisplayName("转办")]
    [HttpPost]
    public ActionResult Transfer([FromBody] TransferInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.TaskId, out var taskId) || taskId <= 0)
                throw new ApprovalException(4001, "缺少任务编号");
            var inst = ApprovalInstance.Transfer(taskId, user.ID, input.TargetUserId, input.Comment, input.RequestId ?? "", input.InstanceVersion, UserHost);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>当前用户撤回后的草稿，用来重新提交。支持通用查询条件与 pageIndex/pageSize 分页。</summary>
    [DisplayName("我的草稿")]
    [HttpGet]
    public ActionResult Drafts([FromQuery] RuntimeQueryInput? query = null)
    {
        try
        {
            var user = Current();
            var exp = ApprovalInstance._.UserId == user.ID;
            var q = query?.ToQuery();
            // 草稿页只展示草稿与待补充；未显式指定状态时强制收窄，指定了其他状态则无结果
            if (q == null || q.Status == null)
                exp &= ApprovalInstance._.Status == InstanceStatus.Draft | ApprovalInstance._.Status == InstanceStatus.Supplement;
            var all = ApprovalInstance.FindAll(exp, null, null, 0, 0)
                .OrderByDescending(inst => inst.UpdateTime)
                .ThenByDescending(inst => inst.Id)
                .ToList();

            // 通用查询条件（实例级 + 当前办理人 / 指定办理人 / 逾期）统一按实例编号集合过滤。
            // 草稿 / 待补充通常没有待处理审批任务，「当前办理人」「逾期」会自然命中 0 条。
            var matched = QueryInstanceIds(q);
            if (matched != null) all = all.Where(inst => matched.Contains(inst.Id)).ToList();

            var page = BuildPage(null);
            page.TotalCount = all.Count;
            var start = (page.PageIndex - 1) * page.PageSize;
            var slice = start >= all.Count ? [] : all.Skip(start).Take(page.PageSize).ToList();
            return Json(0, "ok", slice.Select(inst => new
            {
                instanceId = inst.Id.ToString(),
                title = inst.Title,
                round = inst.Round,
                status = (Int32)inst.Status,
                version = inst.Version,
                processId = inst.ProcessId,
                processName = inst.ProcessName,
                subjectUserId = inst.SubjectUserId,
                subjectName = UserDisplay.Name(inst.SubjectUserId),
                proxyUserId = inst.ProxyUserId,
                proxyName = inst.ProxyUserId > 0 ? UserDisplay.Name(inst.ProxyUserId) : null,
                userId = inst.UserId,
                userName = UserDisplay.Name(inst.UserId),
                departmentId = inst.DepartmentId,
                departmentName = inst.DepartmentName,
                startTime = inst.StartTime.Year < 1900 ? "" : inst.StartTime.ToString("yyyy-MM-dd HH:mm:ss"),
                currentNode = inst.CurrentNodes,
                currentAssigneeNames = "",
            }), new { page = page.ToModel() });
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>撤回后重新提交，轮次加一，流程版本不变。</summary>
    [DisplayName("重新提交")]
    [HttpPost]
    public ActionResult Resubmit([FromBody] ResubmitInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.InstanceId, out var instanceId) || instanceId <= 0)
                throw new ApprovalException(4001, "缺少实例编号");
            var inst = ApprovalInstance.Resubmit(instanceId, user.ID, input.Data, input.RequestId ?? "", input.InstanceVersion, UserHost, input.AssigneePicks);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>发起人撤回。代发起时发起人是代发人。</summary>
    [DisplayName("撤回")]
    [HttpPost]
    public ActionResult Withdraw([FromBody] WithdrawInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.InstanceId, out var instanceId) || instanceId <= 0)
                throw new ApprovalException(4001, "缺少实例编号");
            var inst = ApprovalInstance.Withdraw(instanceId, user.ID, input.Reason, input.RequestId ?? "", input.InstanceVersion, UserHost);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>发起人终止。审批中、待补充或撤回后的草稿都可以终止。</summary>
    [DisplayName("终止")]
    [HttpPost]
    public ActionResult Cancel([FromBody] CancelInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.InstanceId, out var instanceId) || instanceId <= 0)
                throw new ApprovalException(4001, "缺少实例编号");
            var inst = ApprovalInstance.Cancel(instanceId, user.ID, input.Reason, input.RequestId ?? "", input.InstanceVersion, UserHost);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>向后加签一级。</summary>
    [DisplayName("加签")]
    [HttpPost]
    public ActionResult AddSign([FromBody] AddSignInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.TaskId, out var taskId) || taskId <= 0)
                throw new ApprovalException(4001, "缺少任务编号");
            var inst = ApprovalInstance.AddSign(taskId, user.ID, input.TargetUserId, input.Comment, input.RequestId ?? "", input.InstanceVersion, UserHost);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>抄送标为已阅。</summary>
    [DisplayName("已阅")]
    [HttpPost]
    public ActionResult Read([FromBody] ReadInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.TaskId, out var taskId) || taskId <= 0)
                throw new ApprovalException(4001, "缺少任务编号");
            var inst = ApprovalInstance.Read(taskId, user.ID, input.RequestId ?? "", UserHost);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>
    /// 办理人接收待办：只写一条「接收」历史，不推进流程、不改变任务状态；
    /// 办理状态由「未接收」变为「办理中」。同一任务重复接收幂等。
    /// </summary>
    [DisplayName("接收待办")]
    [HttpPost]
    public ActionResult Receive([FromBody] ReceiveInput input)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.TaskId, out var taskId) || taskId <= 0)
                throw new ApprovalException(4001, "缺少任务编号");
            var inst = ApprovalInstance.Receive(taskId, user.ID, input.RequestId ?? "", UserHost);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>流程监控。按当前用户的数据范围过滤，不改变待办的办理人过滤。</summary>
    [EntityAuthorize((PermissionFlags)64)]
    [DisplayName("监控")]
    [HttpGet]
    public ActionResult Monitor()
    {
        try
        {
            var user = Current();
            return Json(0, "ok", ApprovalInstance.Monitor(user).Select(inst => new
            {
                instanceId = inst.Id.ToString(),
                no = inst.No,
                title = inst.Title,
                status = (Int32)inst.Status,
                userId = inst.UserId,
                departmentId = inst.DepartmentId,
            }), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>当前用户的待办。支持魔方内置分页参数 pageIndex/pageSize，未传时取默认第一页。</summary>
    [DisplayName("待办")]
    [HttpGet]
    public ActionResult Inbox([FromQuery] RuntimeQueryInput? query = null)
    {
        try
        {
            var user = Current();
            var page = BuildPage(null);
            var list = ApprovalTask.InboxPage(user.ID, page, query?.ToQuery());
            return Json(0, "ok", DescribeTasks(list, user.ID), new { page = page.ToModel() });
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>当前用户的已办。支持魔方内置分页参数 pageIndex/pageSize。</summary>
    [DisplayName("已办")]
    [HttpGet]
    public ActionResult Done([FromQuery] RuntimeQueryInput? query = null)
    {
        try
        {
            var user = Current();
            var page = BuildPage(null);
            var list = ApprovalTask.DonePage(user.ID, page, query?.ToQuery());
            return Json(0, "ok", DescribeTasks(list, user.ID), new { page = page.ToModel() });
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>当前用户尚未阅读的抄送。支持魔方内置分页参数 pageIndex/pageSize。</summary>
    [DisplayName("抄送")]
    [HttpGet]
    public ActionResult Cc([FromQuery] RuntimeQueryInput? query = null)
    {
        try
        {
            var user = Current();
            var page = BuildPage(null);
            var list = ApprovalTask.CcInboxPage(user.ID, page, query?.ToQuery());
            return Json(0, "ok", DescribeTasks(list, user.ID), new { page = page.ToModel() });
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>查看实例、待办和轨迹。不是参与人、也不在本人监控范围内时拒绝。</summary>
    [DisplayName("查看单据")]
    [HttpGet]
    public ActionResult View(Int64 instanceId)
    {
        try
        {
            var user = Current();
            var inst = ApprovalInstance.FindById(instanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            var monitorIds = MonitorIds(user);
            if (!ApprovalAccess.CanView(user, inst, monitorIds))
                throw new ApprovalException(4031, "无权查看该审批单");
            var raw = ApprovalFormData.FindById(inst.Id)?.Data;
            var form = ApprovalAccess.RedactForm(user, inst, raw, monitorIds);
            return Json(0, "ok", Describe(inst, form, user.ID), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>有监控权限时返回数据范围内的实例编号，否则为空集。</summary>
    private static HashSet<Int64> MonitorIds(User user)
    {
        if (!HasMonitor(user)) return [];
        return ApprovalInstance.Monitor(user).Select(inst => inst.Id).ToHashSet();
    }

    private static Boolean HasMonitor(User user)
    {
        var menu = XCode.Membership.Menu.FindAll().FirstOrDefault(item =>
            (item.FullName ?? "").Contains("Runtime", StringComparison.OrdinalIgnoreCase)
            || (item.Url ?? "").Contains("Runtime", StringComparison.OrdinalIgnoreCase));
        return menu != null && user.Has(menu, (PermissionFlags)64);
    }

    private ActionResult Handle(HandleInput? input, Boolean agree)
    {
        try
        {
            var user = Current();
            if (input == null || !Int64.TryParse(input.TaskId, out var taskId) || taskId <= 0)
                throw new ApprovalException(4001, "缺少任务编号");
            var inst = agree
                ? ApprovalInstance.Agree(taskId, user.ID, input.Comment, input.RequestId ?? "", input.InstanceVersion, UserHost, input.Data)
                : ApprovalInstance.Reject(taskId, user.ID, input.Comment, input.RequestId ?? "", input.InstanceVersion, UserHost, input.Data);
            return Json(0, "ok", Describe(inst), null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    private User Current()
    {
        var id = CurrentUser?.ID ?? 0;
        if (id <= 0) throw new ApprovalException(401, "没有登录或登录超时！");
        return XCode.Membership.User.FindByID(id) ?? throw new ApprovalException(401, "没有登录或登录超时！");
    }

    private Object Describe(ApprovalInstance inst)
    {
        var user = Current();
        var monitorIds = MonitorIds(user);
        var raw = ApprovalFormData.FindById(inst.Id)?.Data;
        return Describe(inst, ApprovalAccess.RedactForm(user, inst, raw, monitorIds), user.ID);
    }

    private static Object Describe(ApprovalInstance inst, String? formData, Int32 viewerUserId)
    {
        var tasks = ApprovalTask.FindAll(ApprovalTask._.InstanceId == inst.Id);
        var history = ApprovalHistory.FindAllByInstanceId(inst.Id);
        var version = ApprovalProcessVersion.FindById(inst.ProcessVersionId);
        var received = ReceivedTaskIds([inst.Id]);
        return new
        {
            instanceId = inst.Id.ToString(),
            no = inst.No,
            title = inst.Title,
            status = (Int32)inst.Status,
            version = inst.Version,
            userId = inst.UserId,
            userName = UserDisplay.Name(inst.UserId),
            subjectUserId = inst.SubjectUserId,
            subjectName = UserDisplay.Name(inst.SubjectUserId),
            proxyUserId = inst.ProxyUserId,
            proxyName = inst.ProxyUserId > 0 ? UserDisplay.Name(inst.ProxyUserId) : null,
            counselorUserId = inst.CounselorUserId,
            departmentId = inst.DepartmentId,
            round = inst.Round,
            processId = inst.ProcessId,
            processVersionId = inst.ProcessVersionId,
            formData,
            definition = version?.Definition ?? "",
            nodeFields = NodeFields(inst, version),
            tasks = tasks.Select(t => DescribeTask(t, viewerUserId, inst, tasks, received)),
            history = history.Select(h => new
            {
                action = h.Action,
                actionName = h.ActionName,
                comment = h.Comment,
                operatorId = h.OperatorId,
                operatorName = UserDisplay.Name(h.OperatorId),
                fromStatus = h.FromStatus,
                toStatus = h.ToStatus,
                round = h.Round,
                nodeKey = h.NodeKey ?? "",
                nodeName = h.NodeName ?? "",
                createTime = h.CreateTime.Year < 1900 ? "" : h.CreateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            }),
        };
    }

    private static Object NodeFields(ApprovalInstance inst, ApprovalProcessVersion? version = null)
    {
        version ??= ApprovalProcessVersion.FindById(inst.ProcessVersionId);
        var graph = version == null || version.Definition.IsNullOrEmpty() ? new FlowGraph() : FlowGraph.Parse(version.Definition);
        var schema = inst.FormVersionId > 0 ? ApprovalFormVersion.FindById(inst.FormVersionId)?.Schema : null;
        var data = ApprovalFormData.FindById(inst.Id)?.Data;
        var context = FormContext.ForInstance(inst);
        return graph.Nodes.Select(node => new
        {
            nodeKey = node.Key,
            fields = FieldRules.Views(schema, node, data, context),
        });
    }

    private static Object DescribeTask(ApprovalTask t, Int32 viewerUserId)
        => DescribeTask(t, viewerUserId, null);

    private static Object DescribeTask(ApprovalTask t, Int32 viewerUserId, ApprovalInstance? inst,
        IList<ApprovalTask>? instanceTasks = null, ISet<Int64>? receivedTaskIds = null)
    {
        var agentOf = ApprovalAgent.AgentOf(viewerUserId, t);
        return new
        {
            id = t.Id.ToString(),
            instanceId = t.InstanceId.ToString(),
            assigneeId = t.AssigneeId,
            assigneeName = UserDisplay.Name(t.AssigneeId),
            // 代办视图：大于 0 表示这是委托人转交代办的待办
            agentOf,
            agentOfName = agentOf > 0 ? UserDisplay.Name(agentOf) : null,
            nodeKey = t.NodeKey,
            nodeName = t.NodeName,
            status = (Int32)t.Status,
            mode = (Int32)t.Mode,
            title = t.Title,
            kind = (Int32)t.Kind,
            seq = t.Seq,
            source = (Int32)t.Source,
            createTime = t.CreateTime.Year < 1900 ? "" : t.CreateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            // 通用查询栏展示与筛选需要：
            processId = inst?.ProcessId ?? t.ProcessId,
            processName = inst?.ProcessName,
            initiatorId = inst?.UserId,
            initiatorName = inst == null ? null : UserDisplay.Name(inst.UserId),
            departmentId = inst?.DepartmentId,
            departmentName = inst?.DepartmentName,
            startTime = inst == null || inst.StartTime.Year < 1900 ? "" : inst.StartTime.ToString("yyyy-MM-dd HH:mm:ss"),
            instanceStatus = inst == null ? (Int32?)null : (Int32)inst.Status,
            instanceStatusName = inst == null ? null : InstanceStatusName(inst.Status),
            // 时限与逾期：DueTime 小于 1900 表示不设时限；IsOverdue 在扫描置位后为 true
            dueTime = t.DueTime.Year < 1900 ? "" : t.DueTime.ToString("yyyy-MM-dd HH:mm:ss"),
            isOverdue = t.IsOverdue,
            overdueRemindTime = t.OverdueRemindTime.Year < 1900 ? "" : t.OverdueRemindTime.ToString("yyyy-MM-dd HH:mm:ss"),
            // 流程列表展示：当前节点 / 当前办理人 取实例当前待处理审批任务，与任务行自己的节点、办理人区分
            currentNode = inst?.CurrentNodes ?? "",
            currentAssigneeNames = CurrentAssigneeNames(instanceTasks),
            // 办理状态：审批中按有没有人接收待办显示「未接收 / 办理中」，终态显示实例状态名
            handleStatus = HandleStatus(inst, instanceTasks, receivedTaskIds),
            isReceived = receivedTaskIds != null && receivedTaskIds.Contains(t.Id),
        };
    }

    /// <summary>批量描述任务：一次查出实例，避免逐行查询。</summary>
    private static IList<Object> DescribeTasks(IList<ApprovalTask> tasks, Int32 viewerUserId)
    {
        if (tasks.Count == 0) return [];
        var ids = tasks.Select(t => t.InstanceId).Distinct().ToList();
        var map = ApprovalInstance.FindAll(ApprovalInstance._.Id.In(ids)).ToDictionary(inst => inst.Id);
        var instanceTasks = ApprovalTask.FindAll(ApprovalTask._.InstanceId.In(ids))
            .GroupBy(task => task.InstanceId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var received = ReceivedTaskIds(ids);
        return tasks.Select(t =>
        {
            map.TryGetValue(t.InstanceId, out var inst);
            instanceTasks.TryGetValue(t.InstanceId, out var list);
            return DescribeTask(t, viewerUserId, inst, list, received);
        }).ToList();
    }

    /// <summary>本页实例中已接收的待办任务编号集合（一次查询）。</summary>
    private static HashSet<Int64> ReceivedTaskIds(IEnumerable<Int64> instanceIds)
    {
        var ids = instanceIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        return ApprovalHistory.FindAll(ApprovalHistory._.Action == ApprovalHistory.ReceiveAction & ApprovalHistory._.InstanceId.In(ids))
            .Where(history => history.TaskId > 0)
            .Select(history => history.TaskId)
            .ToHashSet();
    }

    /// <summary>实例当前待处理审批任务的办理人显示名（去重、保序）。</summary>
    private static String[] CurrentAssigneeNames(IList<ApprovalTask>? instanceTasks)
    {
        if (instanceTasks == null) return [];
        return instanceTasks
            .Where(task => task.Kind == TaskKind.Approve && task.Status == TaskStatus.Pending)
            .Select(task => UserDisplay.Name(task.AssigneeId))
            .Where(name => !name.IsNullOrEmpty())
            .Distinct()
            .ToArray();
    }

    /// <summary>办理状态：审批中按是否有人接收待办显示「未接收 / 办理中」，终态返回实例状态名。</summary>
    private static String HandleStatus(ApprovalInstance? inst, IList<ApprovalTask>? instanceTasks, ISet<Int64>? receivedTaskIds)
    {
        if (inst == null) return "";
        if (inst.Status != InstanceStatus.Running) return InstanceStatusName(inst.Status);
        var pending = instanceTasks?.Where(task => task.Kind == TaskKind.Approve && task.Status == TaskStatus.Pending).ToList() ?? [];
        if (pending.Count == 0) return "办理中";
        return receivedTaskIds != null && pending.Any(task => receivedTaskIds.Contains(task.Id)) ? "办理中" : "未接收";
    }

    private static String InstanceStatusName(InstanceStatus status) => status switch
    {
        InstanceStatus.Draft => "草稿",
        InstanceStatus.Running => "审批中",
        InstanceStatus.Approved => "已通过",
        InstanceStatus.Rejected => "已驳回",
        InstanceStatus.Canceled => "已取消",
        InstanceStatus.Terminated => "已终止",
        InstanceStatus.Supplement => "待补充",
        _ => status.ToString(),
    };
}
