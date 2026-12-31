using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Approval.Data;
using Approval.Data.Entities;
using Approval.Web.Areas.Approval;
using Microsoft.AspNetCore.Mvc;
using NewLife;
using NewLife.Cube;
using XCode.Membership;

namespace Approval.Web.Areas.ApprovalAdmin.Controllers;

/// <summary>流程定义。</summary>
[DisplayName("流程定义")]
[Menu(20, true, Icon = "share", Mode = MenuModes.Admin | MenuModes.Tenant)]
[ApprovalAdminArea]
public class ProcessController : ApprovalAdminEntityController<ApprovalProcess>
{
    static ProcessController()
    {
        ListFields.RemoveCreateField().RemoveUpdateField();
    }

    /// <summary>按模型做必填校验。</summary>
    protected override Boolean EnableFieldValidation => true;

    /// <summary>读取可编辑的流程草稿。没有草稿时用已发布定义。保存和发布走 SaveDesign、Publish。</summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("读取设计")]
    [HttpGet]
    public ActionResult Design(Int32 id)
    {
        try
        {
            var process = ApprovalProcess.FindById(id)
                ?? throw new ApprovalException(4041, "流程不存在");
            var draft = ApprovalProcessVersion.FindByProcessIdAndVersion(process.Id, 0);
            var published = process.PublishedVersionId > 0
                ? ApprovalProcessVersion.FindById(process.PublishedVersionId)
                : null;
            var version = draft ?? published;
            var definition = version == null || version.Definition.IsNullOrEmpty()
                ? """{"nodes":[],"edges":[]}"""
                : version.Definition;
            var graph = FlowGraph.Parse(definition);
            var form = ApprovalFormDefinition.FindById(process.FormId);
            var schema = form != null && form.PublishedVersionId > 0
                ? ApprovalFormVersion.FindById(form.PublishedVersionId)?.Schema
                : null;
            return Json(0, "ok", new
            {
                id = process.Id,
                code = process.Code,
                name = process.Name,
                readOnly = false,
                publishedVersion = process.PublishedVersion,
                definition,
                formFields = FormSchema.LabelsDetailed(schema).Select(field => new
                {
                    key = field.Key,
                    label = field.Label,
                    type = field.Type,
                    options = field.Options.Select(option => new { label = option.Label, value = option.Value }),
                }),
                users = XCode.Membership.User.FindAll().Where(user => user != null && user.Enable).Select(user => new
                {
                    id = user.ID,
                    name = user.DisplayName.IsNullOrEmpty() ? user.Name : user.DisplayName,
                }),
                roles = Role.FindAll().Select(role => new { id = role.ID, name = role.Name }),
                departments = Department.FindAll().Where(dept => dept.Enable).Select(dept => new { id = dept.ID, name = dept.Name }),
                nodes = graph.Nodes.Select(node => new
                {
                    key = node.Key,
                    name = node.Name,
                    type = node.Type,
                    typeLabel = TypeLabel(node.Type),
                    mode = node.Mode,
                    modeLabel = ModeLabel(node.Type, node.Mode),
                    assigneeType = node.Assignee?.Type,
                    assigneeLabel = AssigneeLabel(node.Assignee),
                    timeoutMinutes = node.TimeoutMinutes,
                    fields = node.Fields.Select(field => new
                    {
                        key = field.Key,
                        access = field.Access,
                        accessLabel = AccessLabel(field.Access),
                    }),
                }),
            }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>保存流程草稿。</summary>
    [EntityAuthorize((PermissionFlags)32)]
    [DisplayName("保存设计")]
    [HttpPost]
    public ActionResult SaveDesign([FromBody] DesignInput input)
    {
        try
        {
            var process = ApprovalProcess.FindById(input?.Id ?? 0)
                ?? throw new ApprovalException(4041, "流程不存在");
            var draft = process.SaveDraft(input?.Content ?? "");
            return Json(0, "ok", new { id = draft.Id, version = draft.Version, status = (Int32)draft.Status }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>
    /// 保存前即时校验。不落库，把当前编辑内容跑一遍完整校验并返回错误清单；
    /// 每条错误带 scope（graph/node/edge）和 key，前端点错误项直接跳到对应节点或连线。
    /// </summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("校验设计")]
    [HttpPost]
    public ActionResult ValidateDesign([FromBody] DesignInput input)
    {
        try
        {
            _ = ApprovalProcess.FindById(input?.Id ?? 0)
                ?? throw new ApprovalException(4041, "流程不存在");
            var graph = FlowGraph.Parse(input?.Content ?? "");
            var errors = graph.CollectErrors();

            // 条件引用的表单字段必须存在于已发布表单：发布后改字段会静默走默认出线，设计期就该提示
            var process = ApprovalProcess.FindById(input!.Id);
            var form = ApprovalFormDefinition.FindById(process.FormId);
            var schema = form != null && form.PublishedVersionId > 0
                ? ApprovalFormVersion.FindById(form.PublishedVersionId)?.Schema
                : null;
            if (schema.IsNullOrEmpty())
                errors.Add(("graph", "", "绑定的表单尚未发布，条件字段无法核对"));
            else
            {
                var known = FormSchema.Keys(schema);
                foreach (var edge in graph.Edges.Where(e => e.Condition != null))
                {
                    var fields = new List<String>();
                    CollectConditionFields(edge.Condition!, fields);
                    foreach (var field in fields.Where(f => !known.Contains(f)))
                        errors.Add(("edge", edge.Key, "条件引用的表单字段不存在：" + field));
                }

                // 第 29 轮：表达式条件与表达式办理人引用的字段核对（与发布前校验共用 FlowGraph.CheckExpressionFields）
                errors.AddRange(graph.CheckExpressionFields(schema));
            }

            return Json(0, "ok", new
            {
                valid = errors.Count == 0,
                errors = errors.Select(error => new { scope = error.Scope, key = error.Key, message = error.Message }),
            }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>递归收集条件里引用的表单字段名（不含 var 内置变量）。</summary>
    private static void CollectConditionFields(FlowCondition condition, List<String> fields)
    {
        if (!condition.Logic.IsNullOrEmpty())
        {
            foreach (var item in condition.Items ?? []) CollectConditionFields(item, fields);
            return;
        }

        if (!condition.Field.IsNullOrEmpty()) fields.Add(condition.Field!);
    }

    /// <summary>
    /// 办理人试算。给定模拟申请人（用户 + 表单值），逐审批/抄送节点解析办理人名单。
    /// 只读不改库：starterPick 返回占位说明，formContact/subjectCounselor 取决于表单值。
    /// </summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("预览办理人")]
    [HttpPost]
    public ActionResult PreviewAssignees([FromBody] PreviewInput input)
    {
        try
        {
            var process = ApprovalProcess.FindById(input?.Id ?? 0)
                ?? throw new ApprovalException(4041, "流程不存在");
            var graph = FlowGraph.Parse(input?.Content ?? "");
            var applicant = XCode.Membership.User.FindByID(input?.ApplicantUserId ?? 0)
                ?? throw new ApprovalException(4041, "申请人不存在");
            if (!applicant.Enable) throw new ApprovalException(4221, "申请人已停用");

            // 模拟实例：只填解析需要的字段（UserId/DepartmentId/SubjectUserId/CounselorUserId/FormJson）
            var mock = new ApprovalInstance
            {
                UserId = applicant.ID,
                DepartmentId = applicant.DepartmentID,
                SubjectUserId = applicant.ID,
                CounselorUserId = ReadCounselor(input?.FormData),
            };

            var list = new List<Object>();
            foreach (var node in graph.Nodes.Where(n => n.Type is "approve" or "cc").OrderBy(n => n.Key, StringComparer.Ordinal))
            {
                var rule = node.Assignee;
                if (rule == null || rule.Type.IsNullOrEmpty()) { list.Add(Make(node, [], "未配置办理人规则")); continue; }

                if (rule.Type == "starterPick")
                {
                    list.Add(Make(node, [], "发起时由发起人自选，这里无法预演"));
                    continue;
                }

                if (rule.Type == "formContact")
                {
                    var userIds = ReadUserIds(input?.FormData, rule.Field);
                    if (userIds.Count == 0) { list.Add(Make(node, [], $"表单字段 {rule.Field} 没有可用的联系人值")); continue; }
                    var found = userIds.Select(id => XCode.Membership.User.FindByID(id)).Where(user => user != null && user.Enable).ToList();
                    list.Add(Make(node, found, found.Count == 0 ? $"表单字段 {rule.Field} 指向的用户不存在或已停用" : null));
                    continue;
                }

                // 第 29 轮：表达式办理人按模拟表单值求值并解析用户（不查库失败也不抛，按警告回显），
                // 便于设计期直接验证「金额大走对应审批人」这类动态规则
                if (rule.Type == "expression")
                {
                    try
                    {
                        var ids = ApprovalInstance.ResolveExpressionIds(rule.Expr, input?.FormData, applicant.ID, applicant.DepartmentID, node.Name);
                        var found = ids.Select(id => XCode.Membership.User.FindByID(id)).Where(user => user != null && user.Enable).ToList();
                        list.Add(Make(node, found, found.Count == 0
                            ? (ids.Count == 0 ? $"办理人表达式 {rule.Expr} 没有解析出用户编号" : $"表达式解析出的用户 {String.Join(",", ids)} 不存在或已停用")
                            : null));
                    }
                    catch (ApprovalException ex)
                    {
                        list.Add(Make(node, [], ex.Message));
                    }
                    continue;
                }

                // 其余规则直接复用引擎解析（PicksFor 为空时 starterPick 已在上面拦住）
                var resolved = ApprovalInstance.ResolveAssignees(mock, new ApprovalNode
                {
                    NodeKey = node.Key,
                    NodeType = node.Type,
                    AssigneeType = rule.Type,
                    AssigneeJson = JsonSerializer.Serialize(rule, JsonOpts),
                });
                list.Add(Make(node, resolved, resolved.Count == 0 ? "按当前申请人解析不出任何人，请检查规则配置" : null));
            }

            return Json(0, "ok", new { nodes = list }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static Object Make(FlowNode node, IList<XCode.Membership.User> users, String? warning) => new
    {
        nodeKey = node.Key,
        nodeName = node.Name,
        type = node.Type,
        assigneeType = node.Assignee?.Type,
        warning,
        users = users.Select(user => new
        {
            id = user.ID,
            name = user.DisplayName.IsNullOrEmpty() ? user.Name : user.DisplayName,
        }),
    };

    /// <summary>从模拟表单值里读辅导员编号。字段键固定 counselorUserId。</summary>
    private static Int32 ReadCounselor(String? formData)
    {
        var ids = ReadUserIds(formData, "counselorUserId");
        return ids.Count > 0 ? ids[0] : 0;
    }

    /// <summary>从模拟表单值里读用户编号数组（接受单值或数组）。</summary>
    private static List<Int32> ReadUserIds(String? formData, String? field)
    {
        var result = new List<Int32>();
        if (formData.IsNullOrEmpty() || field.IsNullOrEmpty()) return result;
        try
        {
            var node = JsonNode.Parse(formData!)?[field!];
            if (node == null) return result;
            if (node is JsonArray array)
            {
                foreach (var item in array)
                    if (item != null && Int32.TryParse(item.ToString(), out var id) && id > 0) result.Add(id);
            }
            else if (Int32.TryParse(node.ToString(), out var single) && single > 0) result.Add(single);
        }
        catch
        {
            // 模拟值不合法时按空处理，试算提示会兜底
        }

        return result;
    }

    /// <summary>试算入参。Content 为当前编辑中的流程定义（未保存也能试算）。</summary>
    public class PreviewInput
    {
        /// <summary>流程编号。</summary>
        public Int32 Id { get; set; }

        /// <summary>流程定义 JSON（编辑态，未保存）。</summary>
        public String? Content { get; set; }

        /// <summary>模拟申请人（决定部门、相对申请人、辅导员取值）。</summary>
        public Int32 ApplicantUserId { get; set; }

        /// <summary>模拟表单值 JSON，供表单内联系人与辅导员字段解析。</summary>
        public String? FormData { get; set; }
    }

    /// <summary>发布为不可变版本，并固化节点和连线。</summary>
    [EntityAuthorize((PermissionFlags)16)]
    [DisplayName("发布")]
    [HttpPost]
    public ActionResult Publish([FromBody] IdInput input)
    {
        try
        {
            var userId = CurrentUser?.ID ?? 0;
            var process = ApprovalProcess.FindById(input?.Id ?? 0)
                ?? throw new ApprovalException(4041, "流程不存在");
            var version = process.Publish(userId);
            return Json(0, "ok", new { id = version.Id, version = version.Version, status = (Int32)version.Status }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    private static String TypeLabel(String? type) => (type ?? "").ToLowerInvariant() switch
    {
        "start" => "开始",
        "approve" => "审批",
        "cc" => "抄送",
        "exclusive" => "排他网关",
        "parallel" => "并行网关",
        "end" => "结束",
        _ => type ?? "",
    };

    private static String ModeLabel(String? type, String? mode)
    {
        if (!String.Equals(type, "approve", StringComparison.OrdinalIgnoreCase)) return "";
        return FlowGraph.ParseMode(mode) switch
        {
            ApproveMode.All => "会签",
            ApproveMode.Sequential => "依次审批",
            _ => "或签",
        };
    }

    private static String AccessLabel(String? access) => (access ?? "").ToLowerInvariant() switch
    {
        "editable" => "可编辑",
        "readonly" => "只读",
        "hidden" => "隐藏",
        _ => access ?? "",
    };

    private static String AssigneeLabel(FlowAssignee? assignee)
    {
        var kind = assignee?.Type?.Trim() ?? "";
        return kind switch
        {
            "user" => "指定成员",
            "role" => "指定角色",
            "deptManager" => "部门负责人",
            "applicant" => "相对申请人",
            "initiator" => "发起人",
            "deptMember" => "指定部门成员",
            "starterPick" => "发起人自选",
            "formContact" => "表单内联系人",
            "roleDept" => "角色与部门交集",
            "expression" => "表达式办理人",
            "subjectCounselor" => "该生辅导员",
            "" => "",
            _ => kind,
        };
    }

    /// <summary>读取流程管理设置。返回该流程的规则列表，供流程设计页配置数据范围。</summary>
    [EntityAuthorize(PermissionFlags.Detail)]
    [DisplayName("流程管理设置")]
    [HttpGet]
    public ActionResult Admins(Int32 processId)
    {
        try
        {
            _ = ApprovalProcess.FindById(processId) ?? throw new ApprovalException(4041, "流程不存在");
            var list = ApprovalProcessAdmin.FindAllByProcessId(processId).Select(rule => new
            {
                id = rule.Id,
                processId = rule.ProcessId,
                subjectType = (Int32)rule.SubjectType,
                subjectTypeName = SubjectLabel(rule.SubjectType),
                subjectId = rule.SubjectId,
                subjectName = SubjectName(rule.SubjectType, rule.SubjectId),
                dataScope = (Int32)rule.DataScope,
                dataScopeName = ScopeLabel(rule.DataScope),
                departmentIds = ParseIds(rule.DepartmentIds),
                departmentNames = ParseIds(rule.DepartmentIds).Select(id => Department.FindByID(id)?.Name ?? ("#" + id)).ToArray(),
            }).ToArray();
            return Json(0, "ok", new { rules = list }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>新增流程管理设置。同一流程同一主体同一范围只保留一条。</summary>
    [EntityAuthorize((PermissionFlags)32)]
    [DisplayName("保存流程管理设置")]
    [HttpPost]
    public ActionResult SaveAdmin([FromBody] ProcessAdminInput input)
    {
        try
        {
            var process = ApprovalProcess.FindById(input?.ProcessId ?? 0) ?? throw new ApprovalException(4041, "流程不存在");
            if (input == null || input.SubjectId <= 0) throw new ApprovalException(4001, "请选择主体");
            if (input.SubjectType is not (1 or 2 or 3)) throw new ApprovalException(4001, "主体类型不合法");
            if (input.DataScope is < 1 or > 5) throw new ApprovalException(4001, "数据范围不合法");
            var subjectType = (ProcessAdminSubject)input.SubjectType;
            var dataScope = (ProcessDataScope)input.DataScope;
            if (dataScope == ProcessDataScope.SpecifiedDepartments && (input.DepartmentIds == null || input.DepartmentIds.Count == 0))
                throw new ApprovalException(4001, "请选择指定部门");

            var rule = new ApprovalProcessAdmin
            {
                ProcessId = process.Id,
                SubjectType = subjectType,
                SubjectId = input.SubjectId,
                DataScope = dataScope,
                DepartmentIds = dataScope == ProcessDataScope.SpecifiedDepartments
                    ? String.Join(",", input.DepartmentIds!.Where(id => id > 0).Distinct())
                    : null,
            };
            rule.Insert();
            return Json(0, "ok", new { id = rule.Id }, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    /// <summary>删除流程管理设置。</summary>
    [EntityAuthorize((PermissionFlags)32)]
    [DisplayName("删除流程管理设置")]
    [HttpPost]
    public ActionResult DeleteAdmin([FromBody] ProcessAdminDeleteInput input)
    {
        try
        {
            var rule = ApprovalProcessAdmin.FindById(input?.Id ?? 0) ?? throw new ApprovalException(4041, "设置不存在");
            rule.Delete();
            return Json(0, "ok", null, null);
        }
        catch (ApprovalException ex)
        {
            return Json(ex.Code, ex.Message, null, null);
        }
    }

    private static String SubjectLabel(ProcessAdminSubject type) => type switch
    {
        ProcessAdminSubject.User => "用户",
        ProcessAdminSubject.Role => "角色",
        ProcessAdminSubject.Department => "部门",
        _ => type.ToString(),
    };

    private static String ScopeLabel(ProcessDataScope scope) => scope switch
    {
        ProcessDataScope.All => "全部",
        ProcessDataScope.DepartmentAndChildren => "本部门及下属部门",
        ProcessDataScope.Department => "本部门",
        ProcessDataScope.Self => "仅本人",
        ProcessDataScope.SpecifiedDepartments => "指定部门",
        _ => scope.ToString(),
    };

    private static String SubjectName(ProcessAdminSubject type, Int32 id) => type switch
    {
        ProcessAdminSubject.User => UserDisplay.Name(id),
        ProcessAdminSubject.Role => Role.FindByID(id)?.Name ?? ("#" + id),
        ProcessAdminSubject.Department => Department.FindByID(id)?.Name ?? ("#" + id),
        _ => id.ToString(),
    };

    private static List<Int32> ParseIds(String? text)
    {
        var list = new List<Int32>();
        if (text.IsNullOrEmpty()) return list;
        foreach (var part in text!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Int32.TryParse(part, out var id) && id > 0 && !list.Contains(id)) list.Add(id);
        }
        return list;
    }
}
