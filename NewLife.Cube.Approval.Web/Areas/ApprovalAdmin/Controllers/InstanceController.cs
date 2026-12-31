using System.ComponentModel;
using Approval.Data;
using Approval.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using NewLife;
using NewLife.Cube;
using NewLife.Data;
using XCode;
using XCode.Membership;
using TaskStatus = Approval.Data.Entities.TaskStatus;
using TaskKind = Approval.Data.Entities.TaskKind;

namespace Approval.Web.Areas.ApprovalAdmin.Controllers;

/// <summary>流程列表。显示所有状态的审批流程实例，支持按流程名称、发起人、当前办理人、发起时间范围、状态筛选。</summary>
/// <remarks>
/// 数据范围由流程定义上的「流程管理设置」决定（<see cref="ApprovalProcessAdmin"/>）：
/// 用户 / 角色 / 部门命中规则后按规则范围（全部、本部门及下属部门、本部门、仅本人、指定部门）取并集；
/// 未命中任何规则的流程默认仅本人。系统角色看全部。
/// </remarks>
[DisplayName("流程列表")]
[Menu(15, true, Icon = "list", Mode = MenuModes.Admin | MenuModes.Tenant)]
[ApprovalAdminArea]
public class InstanceController : ControllerBaseX
{
    /// <summary>流程实例列表。支持流程名称、发起人、当前办理人、发起时间范围、状态筛选，分页返回。</summary>
    /// <param name="processName">流程名称，包含匹配。</param>
    /// <param name="initiator">发起人姓名关键字，或配合 initiatorId 精确指定用户。</param>
    /// <param name="assignee">当前办理人姓名关键字，或配合 assigneeId 精确指定用户。</param>
    /// <param name="start">发起时间起（含）。</param>
    /// <param name="end">发起时间止（含）。只传日期时按当天结束。</param>
    /// <param name="status">实例状态。</param>
    /// <param name="pageIndex">页码，从 1 开始。</param>
    /// <param name="pageSize">每页条数。</param>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("流程列表")]
    [HttpGet]
    public ActionResult List(String? processName, String? initiator, String? assignee, Int32? initiatorId, Int32? assigneeId, DateTime? start, DateTime? end, Int32? status, Int32 pageIndex = 1, Int32 pageSize = 20)
    {
        try
        {
            var user = Current();
            var exp = new WhereExpression();

            // 数据范围
            var scope = ApprovalProcessAdminScope.BuildListFilter(user);
            if (scope != null) exp &= scope;

            // 流程名称：实例上的流程名快照包含匹配
            if (!processName.IsNullOrEmpty()) exp &= ApprovalInstance._.ProcessName.Contains(processName!.Trim());

            // 发起人：编号精确匹配；只给姓名关键字时按姓名/显示名匹配出用户编号
            var initiatorIds = ResolveUserIds(initiatorId, initiator);
            if (initiatorIds != null)
            {
                if (initiatorIds.Count == 0) exp &= new Expression("1 = 0");
                else if (initiatorIds.Count == 1) exp &= ApprovalInstance._.UserId == initiatorIds[0];
                else exp &= ApprovalInstance._.UserId.In(initiatorIds);
            }

            // 当前办理人：存在待处理审批任务且办理人命中（编号或姓名关键字）
            var assigneeIds = ResolveUserIds(assigneeId, assignee);
            if (assigneeIds != null)
            {
                if (assigneeIds.Count == 0)
                {
                    exp &= new Expression("1 = 0");
                }
                else
                {
                    var taskExp = ApprovalTask._.AssigneeId.In(assigneeIds)
                        & ApprovalTask._.Kind == TaskKind.Approve
                        & ApprovalTask._.Status == TaskStatus.Pending
                        & ApprovalTask._.Id > 0;
                    var taskIds = ApprovalTask.FindAll(taskExp)
                        .Select(task => task.InstanceId)
                        .Distinct()
                        .ToList();
                    if (taskIds.Count == 1) exp &= ApprovalInstance._.Id == taskIds[0];
                    else if (taskIds.Count > 1) exp &= ApprovalInstance._.Id.In(taskIds);
                    else exp &= new Expression("1 = 0");
                }
            }
            // 状态
            if (status != null && status >= 0) exp &= ApprovalInstance._.Status == (InstanceStatus)status.Value;
            // 发起时间范围：按实例提交时间过滤；只传日期时结束日按当天 23:59:59 处理
            if (start != null) exp &= ApprovalInstance._.StartTime >= start.Value;
            if (end != null)
            {
                var endTime = end.Value.TimeOfDay == TimeSpan.Zero ? end.Value.AddDays(1).AddMilliseconds(-1) : end.Value;
                exp &= ApprovalInstance._.StartTime <= endTime;
            }
            // 列表没有自然条件时用恒真条件兜底，保证查询经过表达式路径并附加租户过滤
            exp &= ApprovalInstance._.Id > 0;

            if (pageIndex < 1) pageIndex = 1;
            if (pageSize < 1) pageSize = 20;
            if (pageSize > 200) pageSize = 200;

            var page = new PageParameter
            {
                PageIndex = pageIndex,
                PageSize = pageSize,
                RetrieveTotalCount = true,
                Sort = "Id Desc",
            };
            var list = ApprovalInstance.FindAll(exp, page);
            var rows = Describe(list);

            return Json(0, "ok", rows, new
            {
                page = new
                {
                    pageIndex,
                    pageSize,
                    totalCount = page.TotalCount,
                    pageCount = page.PageCount,
                },
            });
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>把这一页实例组装成行，当前办理人与当前节点按实例上的待处理审批任务取。</summary>
    private static IList<Object> Describe(IList<ApprovalInstance> list)
    {
        if (list.Count == 0) return [];
        var ids = list.Select(inst => inst.Id).ToList();
        var pending = ApprovalTask.FindAll(ApprovalTask._.InstanceId.In(ids) & ApprovalTask._.Status == TaskStatus.Pending & ApprovalTask._.Kind == TaskKind.Approve)
            .GroupBy(task => task.InstanceId)
            .ToDictionary(group => group.Key, group => group.ToList());
        return list.Select(inst =>
        {
            pending.TryGetValue(inst.Id, out var tasks);
            tasks ??= [];
            return (Object)new
            {
                instanceId = inst.Id.ToString(),
                no = inst.No,
                title = inst.Title,
                processId = inst.ProcessId,
                processName = inst.ProcessName,
                initiatorId = inst.UserId,
                initiatorName = UserDisplay.Name(inst.UserId),
                subjectUserId = inst.SubjectUserId,
                subjectName = UserDisplay.Name(inst.SubjectUserId),
                proxyUserId = inst.ProxyUserId,
                proxyName = inst.ProxyUserId > 0 ? UserDisplay.Name(inst.ProxyUserId) : null,
                currentNode = inst.CurrentNodes,
                currentAssignees = tasks.Select(task => new { id = task.AssigneeId, name = UserDisplay.Name(task.AssigneeId) }),
                currentAssigneeNames = String.Join("、", tasks.Select(task => UserDisplay.Name(task.AssigneeId)).Where(name => !name.IsNullOrEmpty()).Distinct()),
                startTime = inst.StartTime.Year < 1900 ? "" : inst.StartTime.ToString("yyyy-MM-dd HH:mm:ss"),
                endTime = inst.EndTime.Year < 1900 ? "" : inst.EndTime.ToString("yyyy-MM-dd HH:mm:ss"),
                status = (Int32)inst.Status,
                statusName = StatusName(inst.Status),
                round = inst.Round,
                version = inst.Version,
            };
        }).ToList();
    }

    private static String StatusName(InstanceStatus status) => status switch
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

    /// <summary>
    /// 解析筛选用的用户编号集合。null 表示不按用户筛选（两个入参都空）。
    /// 给了编号就直接用；只给姓名关键字时按登录名或显示名包含匹配，匹配不到返回空集合。
    /// </summary>
    private static List<Int32>? ResolveUserIds(Int32? id, String? keyword)
    {
        if (id != null && id > 0) return [id.Value];
        if (keyword.IsNullOrEmpty()) return null;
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

    private User Current()
    {
        var id = CurrentUser?.ID ?? 0;
        if (id <= 0) throw new ApprovalException(401, "没有登录或登录超时！");
        return XCode.Membership.User.FindByID(id) ?? throw new ApprovalException(401, "没有登录或登录超时！");
    }
}
