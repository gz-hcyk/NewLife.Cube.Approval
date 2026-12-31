using Approval.Data;
using NewLife.Data;
using XCode;
using XCode.Membership;

namespace Approval.Data.Entities;

public partial class ApprovalTask : Entity<ApprovalTask>
{
    static ApprovalTask()
    {
        Meta.Interceptors.Add<TenantInterceptor>();
    }

    /// <summary>某实例当前待处理的审批任务。</summary>
    public static IList<ApprovalTask> FindPending(Int64 instanceId) =>
        FindAll(_.InstanceId == instanceId & _.Status == TaskStatus.Pending & _.Kind == TaskKind.Approve);

    /// <summary>
    /// 当前用户的待办：本人的，加上有效委托范围内委托人的。只看办理人，不受流程监控的数据范围影响。
    /// 抄送另见 <see cref="CcInbox"/>。
    /// </summary>
    public static IList<ApprovalTask> Inbox(Int32 userId)
    {
        var list = FindAll(_.AssigneeId == userId & _.Kind == TaskKind.Approve & _.Status == TaskStatus.Pending).ToList();
        list.AddRange(Delegated(userId, _.Kind == TaskKind.Approve & _.Status == TaskStatus.Pending));
        return list;
    }

    /// <summary>当前用户尚未阅读的抄送：本人的，加上有效委托范围内委托人的。</summary>
    public static IList<ApprovalTask> CcInbox(Int32 userId)
    {
        var list = FindAll(_.AssigneeId == userId & _.Kind == TaskKind.Cc & _.Status == TaskStatus.Pending).ToList();
        list.AddRange(Delegated(userId, _.Kind == TaskKind.Cc & _.Status == TaskStatus.Pending));
        return list;
    }

    /// <summary>当前用户的已办：已同意、已驳回、已退回、已转办。含委托范围内委托人的对应已办。</summary>
    public static IList<ApprovalTask> Done(Int32 userId) =>
        DonePage(userId, null);

    /// <summary>
    /// 待办分页。本人任务与有效委托范围内的委托人任务合并后，按到达时间倒序、编号倒序稳定排序再分页；
    /// 传入 <paramref name="page"/> 时会同时回填 <see cref="PageParameter.TotalCount"/>。
    /// </summary>
    /// <param name="userId">当前用户编号。</param>
    /// <param name="page">分页参数，可为 null 表示不分页。</param>
    /// <returns>当前页的任务。</returns>
    public static IList<ApprovalTask> InboxPage(Int32 userId, PageParameter? page) =>
        Page(userId, _.Kind == TaskKind.Approve & _.Status == TaskStatus.Pending, page);

    /// <summary>待办分页（带通用查询条件）。条件只过滤，不扩大「本人 + 有效委托」的底集。</summary>
    public static IList<ApprovalTask> InboxPage(Int32 userId, PageParameter? page, ApprovalQuery? query) =>
        Page(userId, _.Kind == TaskKind.Approve & _.Status == TaskStatus.Pending, page, query);

    /// <summary>待办总数。口径与 <see cref="InboxPage"/> 一致，用于 KPI 小卡等只要数字的场景。</summary>
    /// <param name="userId">当前用户编号。</param>
    /// <returns>待办任务数。</returns>
    public static Int32 InboxCount(Int32 userId) =>
        Count(userId, _.Kind == TaskKind.Approve & _.Status == TaskStatus.Pending);

    /// <summary>未读抄送分页。本人任务与有效委托范围内的委托人任务合并后分页，口径与 <see cref="InboxPage"/> 一致。</summary>
    /// <param name="userId">当前用户编号。</param>
    /// <param name="page">分页参数，可为 null 表示不分页。</param>
    /// <returns>当前页的抄送任务。</returns>
    public static IList<ApprovalTask> CcInboxPage(Int32 userId, PageParameter? page) =>
        Page(userId, _.Kind == TaskKind.Cc & _.Status == TaskStatus.Pending, page);

    /// <summary>未读抄送分页（带通用查询条件）。</summary>
    public static IList<ApprovalTask> CcInboxPage(Int32 userId, PageParameter? page, ApprovalQuery? query) =>
        Page(userId, _.Kind == TaskKind.Cc & _.Status == TaskStatus.Pending, page, query);

    /// <summary>未读抄送总数。口径与 <see cref="CcInboxPage"/> 一致。</summary>
    /// <param name="userId">当前用户编号。</param>
    /// <returns>未读抄送任务数。</returns>
    public static Int32 CcInboxCount(Int32 userId) =>
        Count(userId, _.Kind == TaskKind.Cc & _.Status == TaskStatus.Pending);

    /// <summary>已办分页。状态过滤在查询侧完成，口径与 <see cref="Done(Int32)"/> 一致。</summary>
    /// <param name="userId">当前用户编号。</param>
    /// <param name="page">分页参数，可为 null 表示不分页。</param>
    /// <returns>当前页的已办任务。</returns>
    public static IList<ApprovalTask> DonePage(Int32 userId, PageParameter? page) =>
        Page(userId, _.Kind == TaskKind.Approve & DoneStatus, page);

    /// <summary>已办分页（带通用查询条件）。</summary>
    public static IList<ApprovalTask> DonePage(Int32 userId, PageParameter? page, ApprovalQuery? query) =>
        Page(userId, _.Kind == TaskKind.Approve & DoneStatus, page, query);

    /// <summary>已办总数。口径与 <see cref="DonePage"/> 一致。</summary>
    /// <param name="userId">当前用户编号。</param>
    /// <returns>已办任务数。</returns>
    public static Int32 DoneCount(Int32 userId) =>
        Count(userId, _.Kind == TaskKind.Approve & DoneStatus);

    /// <summary>已办状态集合：已同意、已驳回、已退回、已转办。</summary>
    private static Expression DoneStatus =>
        _.Status == TaskStatus.Agreed | _.Status == TaskStatus.Rejected | _.Status == TaskStatus.Returned | _.Status == TaskStatus.Transferred;

    /// <summary>待办 / 抄送 / 已办共用的合并分页实现。排序与分页口径对三者一致。查询条件只做过滤，不扩大底集。</summary>
    private static IList<ApprovalTask> Page(Int32 userId, Expression exp, PageParameter? page, ApprovalQuery? query = null)
    {
        var mine = FindAll(exp & _.AssigneeId == userId);
        var delegated = Delegated(userId, exp);
        // 合并后按「到达时间倒序、编号倒序」稳定排序，保证页间不重不漏
        var all = mine.Concat(delegated)
            .OrderByDescending(t => t.ReceiveTime)
            .ThenByDescending(t => t.Id)
            .ToList();
        if (query != null && query.HasAny) all = FilterByQuery(all, query);
        if (page == null) return all;

        if (page.PageIndex < 1) page.PageIndex = 1;
        if (page.PageSize <= 0) page.PageSize = 20;
        if (page.RetrieveTotalCount) page.TotalCount = all.Count;

        var start = (page.PageIndex - 1) * page.PageSize;
        if (start >= all.Count) return [];
        return all.Skip(start).Take(page.PageSize).ToList();
    }

    /// <summary>按通用查询条件过滤任务列表。实例级条件按匹配实例编号过滤，办理人条件按任务办理人过滤。</summary>
    private static List<ApprovalTask> FilterByQuery(List<ApprovalTask> list, ApprovalQuery query)
    {
        var instanceIds = query.MatchInstanceIds();
        if (instanceIds != null)
        {
            if (instanceIds.Count == 0) return [];
            list = list.Where(task => instanceIds.Contains(task.InstanceId)).ToList();
        }
        var assignees = query.ResolveAssigneeIds();
        if (assignees != null)
        {
            if (assignees.Count == 0) return [];
            list = list.Where(task => assignees.Contains(task.AssigneeId)).ToList();
        }
        if (query.Overdue != null)
            list = list.Where(task => task.IsOverdue == query.Overdue.Value).ToList();
        return list;
    }

    /// <summary>待办 / 抄送 / 已办的计数，与分页实现共用同一合并口径（本人 + 委托展开）。</summary>
    private static Int32 Count(Int32 userId, Expression exp) =>
        FindAll(exp & _.AssigneeId == userId).Count + Delegated(userId, exp).Count;

    /// <summary>委托人那边落在委托范围内的待办。办理人本人的任务不进来，避免重复。</summary>
    private static IList<ApprovalTask> Delegated(Int32 agentUserId, Expression exp)
    {
        var principals = ApprovalAgent.DelegablePrincipals(agentUserId);
        if (principals.Count == 0) return [];

        return FindAll(exp & _.AssigneeId.In(principals.ToArray()))
            .Where(t => ApprovalAgent.AgentOf(agentUserId, t) > 0)
            .ToList();
    }
}
