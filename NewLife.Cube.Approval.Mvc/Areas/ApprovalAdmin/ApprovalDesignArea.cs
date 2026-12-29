using System.ComponentModel;
using Approval.Data;
using Approval.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using NewLife;
using NewLife.Cube;

namespace NewLife.Cube.Approval.Mvc.Areas.ApprovalAdmin;

/// <summary>审批设计页区域。与 WebApi 包共用 ApprovalAdmin 区域名，菜单树同挂「审批管理」。</summary>
[DisplayName("审批设计")]
[Menu(0, true, LastUpdate = "2026-12-28", Mode = MenuModes.Admin | MenuModes.Tenant)]
public class ApprovalDesignArea : AreaBase
{
    /// <summary>区域名 ApprovalAdmin。与 WebApi 包的 ApprovalAdminArea 共存，区域注册幂等。</summary>
    public ApprovalDesignArea() : base("ApprovalAdmin") { }
}
