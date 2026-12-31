using Approval.Data.Entities;
using NewLife;
using XCode;
using XCode.Membership;

namespace Approval.Data;

/// <summary>审批查询条件。办理台通用查询栏与流程列表共用同一组筛选口径。</summary>
/// <remarks>
/// 支持：流程（编号或名称）、标题、发起人（编号或姓名关键字）、发起部门（编号或名称关键字）、
/// 发起时间范围、当前办理人（编号或姓名关键字）、流程状态。
/// 另支持指定办理人（编号或姓名关键字，匹配任意历史任务）与逾期任务筛选。
/// 查询只构造条件，不改变可见性边界——调用方仍以本人待办/已办/抄送/草稿为底集。
/// </remarks>
public sealed class ApprovalQuery
{
    /// <summary>流程编号。</summary>
    public Int32? ProcessId { get; set; }

    /// <summary>流程名称关键字，包含匹配。</summary>
    public String? ProcessName { get; set; }

    /// <summary>标题关键字，包含匹配。</summary>
    public String? Title { get; set; }

    /// <summary>发起人编号。</summary>
    public Int32? InitiatorId { get; set; }

    /// <summary>发起人姓名关键字（登录名或显示名包含）。</summary>
    public String? Initiator { get; set; }

    /// <summary>发起部门编号。</summary>
    public Int32? DepartmentId { get; set; }

    /// <summary>发起部门名称关键字，包含匹配。</summary>
    public String? Department { get; set; }

    /// <summary>发起时间起（含）。</summary>
    public DateTime? Start { get; set; }

    /// <summary>发起时间止（含）。只给日期时按当天结束处理。</summary>
    public DateTime? End { get; set; }

    /// <summary>流程状态，对应 <see cref="InstanceStatus"/>。</summary>
    public Int32? Status { get; set; }

    /// <summary>当前办理人编号。</summary>
    public Int32? AssigneeId { get; set; }

    /// <summary>当前办理人姓名关键字。</summary>
    public String? Assignee { get; set; }

    /// <summary>
    /// 指定办理人编号：匹配任意历史任务（含待办、已办、转办）的办理人，不要求任务仍在待处理。
    /// 与 <see cref="AssigneeId"/>（当前待办办理人）不同。
    /// </summary>
    public Int32? HandlerId { get; set; }

    /// <summary>指定办理人姓名关键字（登录名或显示名包含）。</summary>
    public String? Handler { get; set; }

    /// <summary>是否只看逾期 / 只看未逾期。null 表示不过滤。</summary>
    public Boolean? Overdue { get; set; }

    /// <summary>任务级条件（逾期）是否存在。不属于实例级过滤。</summary>
    public Boolean HasTaskFilter => Overdue != null;

    /// <summary>是否指定了历史办理人（任意任务）。</summary>
    public Boolean HasHandlerFilter => (HandlerId != null && HandlerId > 0) || !Handler.IsNullOrWhiteSpace();

    /// <summary>是否存在实例级筛选条件（不含当前办理人）。</summary>
    public Boolean HasInstanceFilter =>
        (ProcessId != null && ProcessId > 0)
        || !ProcessName.IsNullOrWhiteSpace()
        || !Title.IsNullOrWhiteSpace()
        || (InitiatorId != null && InitiatorId > 0)
        || !Initiator.IsNullOrWhiteSpace()
        || (DepartmentId != null && DepartmentId > 0)
        || !Department.IsNullOrWhiteSpace()
        || Start != null || End != null
        || (Status != null && Status >= 0);

    /// <summary>是否存在任意筛选条件。</summary>
    public Boolean HasAny => HasInstanceFilter || HasTaskFilter || HasHandlerFilter || AssigneeId != null || !Assignee.IsNullOrWhiteSpace();

    /// <summary>构造实例条件表达式。无实例级条件时返回 null。</summary>
    public Expression? BuildInstanceExpression()
    {
        if (!HasInstanceFilter) return null;
        var exp = new WhereExpression();
        exp &= ApprovalInstance._.Id > 0;

        if (ProcessId != null && ProcessId > 0) exp &= ApprovalInstance._.ProcessId == ProcessId.Value;
        if (!ProcessName.IsNullOrWhiteSpace()) exp &= ApprovalInstance._.ProcessName.Contains(ProcessName!.Trim());
        if (!Title.IsNullOrWhiteSpace()) exp &= ApprovalInstance._.Title.Contains(Title!.Trim());

        var initiatorIds = ResolveUserIds(InitiatorId, Initiator, allUsers: true);
        if (initiatorIds != null)
        {
            if (initiatorIds.Count == 0) exp &= False();
            else if (initiatorIds.Count == 1) exp &= ApprovalInstance._.UserId == initiatorIds[0];
            else exp &= ApprovalInstance._.UserId.In(initiatorIds);
        }

        if (DepartmentId != null && DepartmentId > 0) exp &= ApprovalInstance._.DepartmentId == DepartmentId.Value;
        if (!Department.IsNullOrWhiteSpace()) exp &= ApprovalInstance._.DepartmentName.Contains(Department!.Trim());

        if (Start != null) exp &= ApprovalInstance._.StartTime >= Start.Value;
        if (End != null)
        {
            var end = End.Value.TimeOfDay == TimeSpan.Zero ? End.Value.AddDays(1).AddMilliseconds(-1) : End.Value;
            exp &= ApprovalInstance._.StartTime <= end;
        }

        if (Status != null && Status >= 0) exp &= ApprovalInstance._.Status == (InstanceStatus)Status.Value;
        return exp;
    }

    /// <summary>
    /// 按实例条件与指定办理人条件查出匹配的实例编号集合。两者都没有时返回 null（表示不按实例过滤）。
    /// </summary>
    public HashSet<Int64>? MatchInstanceIds()
    {
        var exp = BuildInstanceExpression();
        HashSet<Int64>? ids = null;
        if (exp != null)
        {
            ids = ApprovalInstance.FindAll(exp, null, "Id", 0, 0)
                .Select(inst => inst.Id)
                .ToHashSet();
        }
        var handlerIds = MatchHandlerInstanceIds();
        if (handlerIds == null) return ids;
        if (ids == null) return handlerIds;
        ids.IntersectWith(handlerIds);
        return ids;
    }

    /// <summary>
    /// 按指定办理人匹配历史实例：任一轮次、任一任务（含待办 / 已办 / 转办）的办理人命中即算。
    /// 与当前办理人不同，不要求任务仍在待处理。null 表示未指定；空集合表示指定了但无人命中。
    /// </summary>
    public HashSet<Int64>? MatchHandlerInstanceIds()
    {
        var ids = ResolveHandlerIds();
        if (ids == null) return null;
        if (ids.Count == 0) return [];
        return ApprovalTask.FindAll(ApprovalTask._.AssigneeId.In(ids))
            .Select(task => task.InstanceId)
            .ToHashSet();
    }

    /// <summary>解析指定办理人编号集合。null 表示未指定；空集合表示指定了但无人命中。</summary>
    public List<Int32>? ResolveHandlerIds() => ResolveUserIds(HandlerId, Handler, allUsers: true);

    /// <summary>解析当前办理人编号集合。null 表示未指定办理人条件；空集合表示指定了但无人命中。</summary>
    public List<Int32>? ResolveAssigneeIds() => ResolveUserIds(AssigneeId, Assignee, allUsers: true);

    /// <summary>
    /// 解析用户编号集合。两个入参都空返回 null；给了编号直接用；只给姓名关键字时按登录名或显示名包含匹配。
    /// </summary>
    public static List<Int32>? ResolveUserIds(Int32? id, String? keyword, Boolean allUsers = false)
    {
        if (id != null && id > 0) return [id.Value];
        if (keyword.IsNullOrWhiteSpace()) return null;
        var key = keyword!.Trim();
        var users = XCode.Membership.User.FindAll()
            .Where(user => user != null && user.Enable)
            .Where(user => (user.Name ?? "").Contains(key, StringComparison.OrdinalIgnoreCase)
                || (user.DisplayName ?? "").Contains(key, StringComparison.OrdinalIgnoreCase))
            .Select(user => user.ID)
            .Distinct()
            .ToList();
        return users;
    }

    /// <summary>任务是否命中当前办理人条件。未指定办理人条件时返回 true。</summary>
    public Boolean MatchAssignee(Int32 assigneeId)
    {
        var ids = ResolveAssigneeIds();
        if (ids == null) return true;
        return ids.Contains(assigneeId);
    }

    /// <summary>恒假条件。</summary>
    private static Expression False() => new Expression("1 = 0");
}
