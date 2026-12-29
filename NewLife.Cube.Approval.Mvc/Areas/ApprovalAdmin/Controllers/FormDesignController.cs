using System.ComponentModel;
using Approval.Data;
using Approval.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using NewLife;
using NewLife.Cube;
using XCode.Membership;

namespace NewLife.Cube.Approval.Mvc.Areas.ApprovalAdmin.Controllers;

/// <summary>MVC 表单设计页。拖拽画布 + 属性面板 + PC/H5 实时预览。</summary>
/// <remarks>
/// 与 WebApi 包分立：本控制器只渲染页面（View），不提供 JSON 数据接口；
/// 页面 JS 直接调 WebApi 包 FormDefinitionController 的 Design/SaveDesign/Publish（/api 前缀路由）。
/// 授权沿用设计类端点位：Detail 读取，保存/发布由 JSON 接口侧校验 32/16 位。
/// </remarks>
[DisplayName("表单设计")]
[Menu(30, true, Icon = "edit", Mode = MenuModes.Admin | MenuModes.Tenant)]
[ApprovalDesignArea]
public class FormDesignController : Controller
{
    /// <summary>表单设计页。schema 由服务端渲染进页面，避免首屏再发一次请求。</summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("表单设计")]
    [HttpGet]
    public ActionResult Index(Int32 id)
    {
        var form = ApprovalFormDefinition.FindById(id);
        if (form == null)
        {
            ViewBag.Message = "表单不存在（Id=" + id + "）";
            return View("~/Areas/ApprovalAdmin/Views/FormDesign/Error.cshtml");
        }

        var draft = ApprovalFormVersion.FindByFormIdAndVersion(form.Id, 0);
        var published = form.PublishedVersionId > 0 ? ApprovalFormVersion.FindById(form.PublishedVersionId) : null;
        var schema = draft?.Schema;
        if (schema.IsNullOrEmpty()) schema = published?.Schema;
        if (schema.IsNullOrEmpty()) schema = """{"fields":[]}""";

        ViewBag.FormId = form.Id;
        ViewBag.FormName = form.Name;
        ViewBag.FormCode = form.Code;
        ViewBag.Schema = schema;
        ViewBag.PublishedVersion = form.PublishedVersion;
        return View();
    }
}
