using Approval.Data.Entities;
using NewLife;
using XCode;
using XCode.Configuration;
using TaskStatus = Approval.Data.Entities.TaskStatus;

namespace Approval.Data;

/// <summary>
/// 逾期扫描。把超过办理时限仍未处理的待办标记为逾期（<see cref="ApprovalTask.IsOverdue"/>），
/// 追加一条「逾期提醒」审批历史并通知宿主。超时动作只有「提醒」这一档：不改审批结果、不推进流程，
/// 办理人仍可正常同意、驳回、退回补正、转办、加签。
/// </summary>
/// <remarks>
/// 扫描是跨租户的：调用方须保证 <c>TenantContext.CurrentId</c> 为 0（后台作业默认即为 0）。
/// 每条任务的租户以任务自身 <see cref="ApprovalTask.TenantId"/> 写入历史，不回填到当前上下文。
/// 并发安全靠条件更新：只有 <c>Status=Pending AND IsOverdue=false</c> 的任务会被置位并写一次历史。
/// </remarks>
public static class ApprovalOverdue
{
    /// <summary>写入历史时使用的系统操作人编号。0 表示系统自动。</summary>
    public const Int32 SystemOperatorId = 0;

    /// <summary>逾期历史动作码。</summary>
    public const String ActionCode = "overdue";

    /// <summary>逾期历史动作名称。</summary>
    public const String ActionName = "逾期提醒";

    /// <summary>到期时间的有效哨兵：小于该年份表示任务不设时限。</summary>
    public const Int32 ValidYear = 1900;

    /// <summary>
    /// 扫描一次：找出全部已到期、尚未标记逾期的待处理审批任务，逐条标记逾期并写历史。
    /// 尽量小的事务粒度——每条任务单独提交，某一条失败不影响其它任务。
    /// </summary>
    /// <param name="now">当前时间。到期时间早于或等于该时间的待办被处理。</param>
    /// <param name="max">单次扫描最多处理的任务数，防止一次锁表；0 表示不限。</param>
    /// <returns>本次新标记逾期的任务数。</returns>
    public static Int32 Scan(DateTime now, Int32 max = 500)
    {
        var exp = ApprovalTask._.Status == TaskStatus.Pending
            & ApprovalTask._.Kind == TaskKind.Approve
            & ApprovalTask._.IsOverdue == false
            & ApprovalTask._.DueTime >= new DateTime(ValidYear, 1, 1)
            & ApprovalTask._.DueTime <= now;
        var list = ApprovalTask.FindAll(exp, ApprovalTask._.DueTime.Asc(), null, 0, max > 0 ? max : 0);
        if (list == null || list.Count == 0) return 0;

        var count = 0;
        foreach (var task in list)
        {
            if (MarkOverdue(task, now)) count++;
        }
        return count;
    }

    /// <summary>
    /// 标记单条任务逾期。条件更新保证并发下只有一方成功；成功后写历史并触发
    /// <see cref="ApprovalHost.TaskOverdue"/>。成功返回 true。
    /// </summary>
    /// <param name="task">待处理任务，须仍为 <see cref="TaskStatus.Pending"/>、未逾期且有到期时间。</param>
    /// <param name="now">当前时间。</param>
    /// <returns>是否由本次调用完成了标记。</returns>
    public static Boolean MarkOverdue(ApprovalTask task, DateTime now)
    {
        if (task == null || task.Status != TaskStatus.Pending || task.IsOverdue) return false;
        if (task.DueTime.Year < ValidYear || task.DueTime > now) return false;

        var claimed = ApprovalTask.Update(
            ["IsOverdue", "OverdueRemindTime", "UpdateTime"],
            [true, now, now],
            ["Id", "Status", "IsOverdue"],
            [task.Id, TaskStatus.Pending, false]);
        if (claimed != 1) return false;

        // 条件更新已经落库，内存对象同步取值，后续事件订阅方不必重查
        task.IsOverdue = true;
        task.OverdueRemindTime = now;
        task.UpdateTime = now;

        var inst = ApprovalInstance.FindById(task.InstanceId);
        var status = inst == null ? 0 : (Int32)inst.Status;
        var due = task.DueTime.ToString("yyyy-MM-dd HH:mm");
        new ApprovalHistory
        {
            // 扫描在无租户上下文下运行，租户从任务自身带入；历史写路径按 TenantId=0 宽容处理，不覆盖显式赋值
            TenantId = task.TenantId,
            InstanceId = task.InstanceId,
            Round = task.Round,
            TaskId = task.Id,
            NodeKey = task.NodeKey,
            NodeName = task.NodeName,
            Action = ActionCode,
            ActionName = ActionName,
            OperatorId = SystemOperatorId,
            Comment = $"待办已超过办理时限（到期时间 {due}）",
            FromStatus = status,
            ToStatus = status,
            RequestId = "overdue-" + task.Id,
            CreateTime = now,
        }.Insert();

        ApprovalTask.Meta.Cache?.Clear("overdue", true);
        ApprovalHistory.Meta.Cache?.Clear("overdue", true);
        ApprovalHost.NotifyOverdue(task);
        return true;
    }

    /// <summary>
    /// 按实例上有效时限估算某条待办的任务到期时间。只读辅助，供展示层在没有落库 DueTime 时兜底。
    /// </summary>
    /// <param name="inst">审批实例。</param>
    /// <param name="node">节点定义。</param>
    /// <param name="kind">任务类型。</param>
    /// <param name="now">到达时间。</param>
    /// <returns>到期时间；不设时限时为 <see cref="DateTime.MinValue"/>。</returns>
    public static DateTime ResolveDueTime(ApprovalInstance inst, ApprovalNode node, TaskKind kind, DateTime now) =>
        ApprovalInstance.ResolveDueTime(inst, node, kind, now);
}
