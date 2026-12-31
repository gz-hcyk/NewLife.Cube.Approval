using System.ComponentModel;
using Approval.Data;
using Approval.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using NewLife;
using NewLife.Cube;
using XCode.Membership;

namespace NewLife.Cube.Approval.Mvc.Areas.ApprovalAdmin.Controllers;

/// <summary>MVC 流程列表页（审批管理）。</summary>
/// <remarks>
/// 与 WebApi 包分立：本控制器只渲染页面（View），不提供 JSON 数据接口；
/// 页面 JS 调 WebApi 包的 <c>GET /api/ApprovalAdmin/Instance/List</c> 取数，数据范围由流程管理设置决定。
/// 授权沿用菜单查看位（Detail）。
/// </remarks>
[DisplayName("流程列表")]
[Menu(16, true, Icon = "list", Mode = MenuModes.Admin | MenuModes.Tenant)]
[ApprovalDesignArea]
public class InstanceListController : Controller
{
    /// <summary>流程列表页。筛选（流程名称、发起人、当前办理人、发起时间范围、状态）由页面 JS 调接口完成。</summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("流程列表")]
    [HttpGet]
    public ActionResult Index()
    {
        ViewBag.Token = HttpContext.LoadToken() ?? "";
        return View();
    }
}
