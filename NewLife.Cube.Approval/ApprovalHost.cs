namespace Approval.Data;

/// <summary>
/// 业务宿主回写自己的单据。核心包没有请假单或其他业务表。
/// 同意、驳回、撤回、重新提交之后触发，包括用同一请求号重放的那一次。
/// </summary>
public static class ApprovalHost
{
    /// <summary>实例编号。订阅方按这个编号把审批状态抄回自己的业务单。</summary>
    public static event Action<Int64>? InstanceChanged;

    /// <summary>
    /// 待办逾期（超过办理时限仍未处理）时触发。参数是任务编号；订阅方按任务编号查任务与实例，
    /// 自己发提醒。逾期只是提醒，不改变审批结果。
    /// </summary>
    public static event Action<Int64>? TaskOverdue;

    /// <summary>
    /// 通知已注册的业务宿主。没有订阅时什么都不做。
    /// 单个宿主的回调异常只记日志，不回滚、不阻断审批主流程和其他宿主。
    /// </summary>
    /// <param name="instanceId">审批实例编号。</param>
    internal static void Notify(Int64 instanceId)
    {
        var handlers = InstanceChanged;
        if (handlers == null) return;
        foreach (Action<Int64> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(instanceId);
            }
            catch (Exception ex)
            {
                NewLife.Log.XTrace.WriteException(ex);
            }
        }
    }

    /// <summary>
    /// 通知已注册的业务宿主有待办逾期。单个回调异常只记日志，不回滚、不阻断其它订阅者。
    /// </summary>
    /// <param name="task">已标记逾期的审批任务。</param>
    internal static void NotifyOverdue(Entities.ApprovalTask task)
    {
        var handlers = TaskOverdue;
        if (handlers == null) return;
        foreach (Action<Int64> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(task.Id);
            }
            catch (Exception ex)
            {
                NewLife.Log.XTrace.WriteException(ex);
            }
        }
    }
}
