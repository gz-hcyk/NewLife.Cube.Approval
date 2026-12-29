using System.ComponentModel;
using Approval.Data.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NewLife;
using NewLife.Cube;
using XCode.Membership;

namespace NewLife.Cube.Approval.Mvc.Areas.ApprovalAdmin.Controllers;

/// <summary>MVC 流程设计页（bpmn-js Modeler）。</summary>
/// <remarks>
/// 页面只负责渲染；读取、校验、保存、发布、试算办理人全部调用 WebApi 包
/// <c>/api/ApprovalAdmin/Process/*</c> 的既有接口，数据结构与 Vue 设计页一致（FlowGraph JSON）。
/// 设计器前端在 FlowGraph 与 BPMN 2.0 XML 之间双向转换，业务属性挂在 <c>approval:*</c> 扩展属性上。
/// </remarks>
[DisplayName("流程设计")]
[Menu(21, true, Icon = "share", Mode = MenuModes.Admin | MenuModes.Tenant)]
[ApprovalDesignArea]
public class ProcessDesignController : Controller
{
    /// <summary>bpmn-js 与页面样式资源：资源名 → 内容类型。</summary>
    private static readonly Dictionary<String, String> AssetTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bpmn-modeler.production.min.js"] = "text/javascript; charset=utf-8",
        ["approval-bpmn-core.js"] = "text/javascript; charset=utf-8",
        ["approval-bpmn-ui.js"] = "text/javascript; charset=utf-8",
        ["diagram-js.css"] = "text/css; charset=utf-8",
        ["bpmn-js.css"] = "text/css; charset=utf-8",
        ["bpmn-embedded.css"] = "text/css; charset=utf-8",
        ["approval-bpmn.css"] = "text/css; charset=utf-8",
    };

    /// <summary>流程列表。点「BPMN 设计」进入流程定义界面。</summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("流程设计列表")]
    [HttpGet]
    public ActionResult Index()
    {
        // 无参 FindAll() 不经过租户拦截器；带恒真条件的表达式查询才会附加当前租户
        var list = ApprovalProcess.FindAll(ApprovalProcess._.Id > 0)
            .OrderBy(e => e.Sort)
            .ThenBy(e => e.Id)
            .ToList();
        return View(list);
    }

    /// <summary>BPMN 流程设计页。</summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("BPMN 流程设计")]
    [HttpGet]
    public ActionResult Design(Int32 id)
    {
        var process = ApprovalProcess.FindById(id);
        if (process == null)
        {
            ViewBag.Message = "流程不存在（Id=" + id + "）";
            return View("~/Areas/ApprovalAdmin/Views/FormDesign/Error.cshtml");
        }

        ViewBag.ProcessId = process.Id;
        ViewBag.ProcessName = process.Name;
        ViewBag.ProcessCode = process.Code;
        ViewBag.Token = HttpContext.LoadToken() ?? "";
        ViewBag.Version = "1.0";
        return View();
    }

    /// <summary>内嵌静态资源（bpmn-js 脚本与样式）。公开读取，不涉及业务数据。</summary>
    [AllowAnonymous]
    [DisplayName("静态资源")]
    [HttpGet]
    public ActionResult Asset(String? name)
    {
        if (name.IsNullOrEmpty() || !AssetTypes.TryGetValue(name!, out var contentType))
            return NotFound();

        var assembly = typeof(ProcessDesignController).Assembly;
        var suffix = ".Assets.bpmn." + name;
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(item => item.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (resource == null)
            return NotFound();

        var stream = assembly.GetManifestResourceStream(resource);
        if (stream == null)
            return NotFound();

        Response.Headers.CacheControl = "public,max-age=86400";
        return File(stream, contentType);
    }
}
