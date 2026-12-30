using Approval.Data.Entities;
using NewLife.Cube.Widgets;
using XCode.Membership;

namespace Approval.Web.Widgets;

/// <summary>
/// 审批待办。工作台 KPI 小卡，统计当前登录用户在办理台的待办数（本人的，加上有效委托范围内委托人的）。
/// 与 <see cref="ApprovalTask.Inbox"/> 同一口径，待办列表与卡片数字不会对不上。
/// </summary>
/// <remarks>
/// 部件由 Cube 的 <see cref="WidgetManager"/> 扫描后在 <c>/api/Admin/Index/Dashboard</c> 输出，
/// 实例由 WidgetManager 反射创建、不经 DI，因此当前用户只能取 <see cref="ManageProvider.User"/>。
/// 不设 AdminOnly / Permission：待办、已办、抄送都是个人数据，所有登录用户都应看到自己的数字。
/// </remarks>
[Widget("ApprovalTodo", "审批待办", Icon = "fa-tasks", Cols = 2, Sort = 10, Category = "Approval", Color = "blue", WidgetType = WidgetTypes.Kpi)]
public class ApprovalTodoWidget : IWidget
{
    /// <summary>获取组件数据</summary>
    public Object GetData()
    {
        var userId = ManageProvider.User?.ID ?? 0;
        var count = userId > 0 ? ApprovalTask.Inbox(userId).Count : 0;
        return new KpiModel
        {
            Value = count.ToString("n0"),
            Trend = "待我办理",
            Url = "/Approval/Runtime",
        };
    }
}

/// <summary>审批已办。工作台 KPI 小卡，统计当前登录用户已处理的审批任务数（已同意、已驳回、已退回、已转办，含有效委托代办的）。</summary>
[Widget("ApprovalDone", "审批已办", Icon = "fa-check-square-o", Cols = 2, Sort = 20, Category = "Approval", Color = "green", WidgetType = WidgetTypes.Kpi)]
public class ApprovalDoneWidget : IWidget
{
    /// <summary>获取组件数据</summary>
    public Object GetData()
    {
        var userId = ManageProvider.User?.ID ?? 0;
        var count = userId > 0 ? ApprovalTask.Done(userId).Count : 0;
        return new KpiModel
        {
            Value = count.ToString("n0"),
            Trend = "我已办理",
            Url = "/Approval/Runtime?tab=done",
        };
    }
}

/// <summary>未读抄送。工作台 KPI 小卡，统计当前登录用户尚未标记已阅的抄送任务数（含有效委托范围内的）。</summary>
[Widget("ApprovalCc", "未读抄送", Icon = "fa-envelope-o", Cols = 2, Sort = 30, Category = "Approval", Color = "orange", WidgetType = WidgetTypes.Kpi)]
public class ApprovalCcWidget : IWidget
{
    /// <summary>获取组件数据</summary>
    public Object GetData()
    {
        var userId = ManageProvider.User?.ID ?? 0;
        var count = userId > 0 ? ApprovalTask.CcInbox(userId).Count : 0;
        return new KpiModel
        {
            Value = count.ToString("n0"),
            Trend = "未读抄送",
            Url = "/Approval/Runtime?tab=cc",
        };
    }
}
