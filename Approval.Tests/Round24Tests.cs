using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Approval.Data;
using Approval.Data.Entities;
using Approval.Web.Areas.ApprovalAdmin.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NewLife.Cube;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 24 轮：审批管理「流程列表」+ 流程管理设置（数据范围）。
/// 覆盖五项筛选（流程名称、发起人、当前办理人、发起时间范围、状态）与五档数据范围（全部、本部门及下属部门、本部门、本人、指定部门）。
/// </summary>
[Collection("approval")]
public class Round24Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"counselorUserId"},{"key":"reason"}]}""";

    private readonly ApprovalWorld _world;

    public Round24Tests(ApprovalWorld world) => _world = world;

    /// <summary>流程未配置规则时：非系统用户默认仅本人；系统角色看全部。</summary>
    [Fact]
    public void Default_scope_is_self_for_non_system_and_all_for_system()
    {
        var mark = Mark();
        var role = Role.Add("r24-default-" + mark, false, "切片");
        var sysRole = Role.Add("r24-sys-" + mark, true, "系统");
        var owner = MakeUser("r24-owner-" + mark, "发起人甲", role.ID, 0);
        var approver = MakeUser("r24-appr-" + mark, "审批人甲", role.ID, 0);
        var stranger = MakeUser("r24-str-" + mark, "路人甲", role.ID, 0);
        var admin = MakeUser("r24-admin-" + mark, "管理员", sysRole.ID, 0);
        var process = Publish(mark, "默认范围", Chain(approver.ID));

        var inst = Start(process, owner, "r24-default-start-" + mark);

        // 发起人本人与审批人都属「仅本人」范围
        Assert.True(Visible(owner, inst.Id));
        Assert.True(Visible(approver, inst.Id));
        // 路人不可见
        Assert.False(Visible(stranger, inst.Id));
        // 系统角色不受限
        Assert.True(Visible(admin, inst.Id));
    }

    /// <summary>五档数据范围：全部 / 本部门 / 本部门及下属部门 / 指定部门 / 仅本人。</summary>
    [Fact]
    public void Five_scope_types_expand_to_expected_instance_sets()
    {
        var mark = Mark();
        var role = Role.Add("r24-scope-" + mark, false, "切片");
        var parentDept = MakeDept("父部门-" + mark, 0);
        var childDept = MakeDept("子部门-" + mark, parentDept.ID);
        var otherDept = MakeDept("其它部门-" + mark, 0);

        var parentUser = MakeUser("r24-parent-" + mark, "父部门人", role.ID, parentDept.ID);
        var childUser = MakeUser("r24-child-" + mark, "子部门人", role.ID, childDept.ID);
        var otherUser = MakeUser("r24-other-" + mark, "其它部门人", role.ID, otherDept.ID);
        var approver = MakeUser("r24-appr2-" + mark, "审批人2", role.ID, 0);

        var process = Publish(mark, "范围流程", Chain(approver.ID));
        // 三张单分别由父部门、子部门、其它部门发起
        var instParent = Start(process, parentUser, "r24-p-" + mark);
        var instChild = Start(process, childUser, "r24-c-" + mark);
        var instOther = Start(process, otherUser, "r24-o-" + mark);

        // 本部门：parentUser 只能看到父部门那张（他自己的那张也属于父部门）
        SaveAdmin(process, ProcessAdminSubject.User, parentUser.ID, ProcessDataScope.Department, null);
        Assert.True(Visible(parentUser, instParent.Id));
        Assert.False(Visible(parentUser, instChild.Id));
        Assert.False(Visible(parentUser, instOther.Id));

        // 本部门及下属部门：parentUser 能看到父与子，看不到其它部门
        ClearAdmins(process);
        SaveAdmin(process, ProcessAdminSubject.User, parentUser.ID, ProcessDataScope.DepartmentAndChildren, null);
        Assert.True(Visible(parentUser, instParent.Id));
        Assert.True(Visible(parentUser, instChild.Id));
        Assert.False(Visible(parentUser, instOther.Id));

        // 指定部门：只有指定子部门本身，不展开下级（这里用父部门做指定，不应含子部门）
        ClearAdmins(process);
        SaveAdmin(process, ProcessAdminSubject.User, otherUser.ID, ProcessDataScope.SpecifiedDepartments, new List<Int32> { parentDept.ID });
        Assert.True(Visible(otherUser, instParent.Id));
        Assert.False(Visible(otherUser, instChild.Id));
        Assert.False(Visible(otherUser, instOther.Id));

        // 全部：其它部门人能看到三张
        ClearAdmins(process);
        SaveAdmin(process, ProcessAdminSubject.User, otherUser.ID, ProcessDataScope.All, null);
        Assert.True(Visible(otherUser, instParent.Id));
        Assert.True(Visible(otherUser, instChild.Id));
        Assert.True(Visible(otherUser, instOther.Id));

        // 仅本人：父部门人只看到自己发起的那张
        ClearAdmins(process);
        SaveAdmin(process, ProcessAdminSubject.User, parentUser.ID, ProcessDataScope.Self, null);
        Assert.True(Visible(parentUser, instParent.Id));
        Assert.False(Visible(parentUser, instChild.Id));
        Assert.False(Visible(parentUser, instOther.Id));
    }

    /// <summary>角色规则与部门规则：主体按角色成员 / 部门成员命中并生效。</summary>
    [Fact]
    public void Role_and_department_subject_rules_take_effect()
    {
        var mark = Mark();
        var dutyRole = Role.Add("r24-duty-" + mark, false, "切片");
        var plainRole = Role.Add("r24-plain-" + mark, false, "切片");
        var dept = MakeDept("部门-" + mark, 0);
        var inDept = MakeUser("r24-in-" + mark, "部门成员", dutyRole.ID, dept.ID);
        var otherRole = MakeUser("r24-out-" + mark, "外角色", plainRole.ID, 0);
        var approver = MakeUser("r24-ap3-" + mark, "审批人3", plainRole.ID, 0);
        var process = Publish(mark, "角色部门流程", Chain(approver.ID));
        var inst = Start(process, otherRole, "r24-role-start-" + mark);

        // 角色规则：没配规则前 otherRole 看不到（他是发起人？不是；发起人是 otherRole 本人，能看到）
        // 换一个真正无关的用户来做旁观者
        var bystander = MakeUser("r24-by-" + mark, "旁观者", plainRole.ID, 0);
        Assert.False(Visible(bystander, inst.Id));

        // 角色规则命中：dutyRole 成员（inDept）可看全部
        SaveAdmin(process, ProcessAdminSubject.Role, dutyRole.ID, ProcessDataScope.All, null);
        Assert.True(Visible(inDept, inst.Id));
        Assert.False(Visible(bystander, inst.Id));

        // 部门规则命中：bystander 挂到同一部门后，部门规则（仅本人→这里用全部）生效
        bystander.DepartmentID = dept.ID;
        bystander.Update();
        ClearAdmins(process);
        SaveAdmin(process, ProcessAdminSubject.Department, dept.ID, ProcessDataScope.All, null);
        Assert.True(Visible(bystander, inst.Id));
    }

    /// <summary>HTTP 全链路：流程列表接口按五项筛选，并受数据范围约束。</summary>
    [Fact]
    public async Task Instance_list_filters_and_respects_scope_over_http()
    {
        var mark = Mark();
        var role = Role.Add("r24-http-" + mark, false, "切片");
        var sysRole = Role.Add("r24-http-sys-" + mark, true, "系统");
        var owner = MakeUser("r24h-owner-" + mark, "发起人乙", role.ID, 0);
        var approver = MakeUser("r24h-appr-" + mark, "审批人乙", role.ID, 0);
        var bystander = MakeUser("r24h-by-" + mark, "路人乙", role.ID, 0);
        var admin = MakeUser("r24h-admin-" + mark, "管理员乙", sysRole.ID, 0);
        var process = Publish(mark, "列表流程", Chain(approver.ID));

        var started = Start(process, owner, "r24h-start-" + mark);
        var ccTask = ApprovalTask.FindPending(started.Id).Single();

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        // 先打一次登录，让 UseCube 扫完菜单，再把流程列表菜单的查看位授给角色
        _ = await Login(client, owner.Name, "pass1234");
        Grant(role);
        Grant(sysRole);
        var ownerToken = await Login(client, owner.Name, "pass1234");
        var approverToken = await Login(client, approver.Name, "pass1234");
        var bystanderToken = await Login(client, bystander.Name, "pass1234");
        var adminToken = await Login(client, admin.Name, "pass1234");

        // 系统角色可查且能看到这张单
        var all = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?pageIndex=1&pageSize=20", adminToken));
        Assert.Contains(all["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 路人零规则 → 默认仅本人，看不到
        var none = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?pageIndex=1&pageSize=20", bystanderToken));
        Assert.DoesNotContain(none["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 流程名称筛选命中 / 不命中
        var byName = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?processName=列表流程&pageIndex=1&pageSize=20", adminToken));
        Assert.Contains(byName["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        var byMiss = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?processName=不存在的流程名&pageIndex=1&pageSize=20", adminToken));
        Assert.DoesNotContain(byMiss["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 发起人按姓名与编号筛选
        var byInitiatorName = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?initiator=发起人乙&pageIndex=1&pageSize=20", adminToken));
        Assert.Contains(byInitiatorName["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        var byInitiatorId = Ok(await Get(client, $"/api/ApprovalAdmin/Instance/List?initiatorId={owner.ID}&pageIndex=1&pageSize=20", adminToken));
        Assert.Contains(byInitiatorId["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        var byInitiatorNone = Ok(await Get(client, $"/api/ApprovalAdmin/Instance/List?initiatorId={bystander.ID}&pageIndex=1&pageSize=20", adminToken));
        Assert.DoesNotContain(byInitiatorNone["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 当前办理人筛选：审批人命中，发起人不命中
        var byAssignee = Ok(await Get(client, $"/api/ApprovalAdmin/Instance/List?assigneeId={approver.ID}&pageIndex=1&pageSize=20", adminToken));
        var hit = byAssignee["data"]!.AsArray().First(row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        Assert.Equal("审批人乙", hit["currentAssigneeNames"]!.GetValue<String>());
        var byAssigneeMiss = Ok(await Get(client, $"/api/ApprovalAdmin/Instance/List?assigneeId={owner.ID}&pageIndex=1&pageSize=20", adminToken));
        Assert.DoesNotContain(byAssigneeMiss["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 状态筛选：审批中(1)命中，已通过(2)不命中
        var byStatus = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?status=1&pageIndex=1&pageSize=20", adminToken));
        Assert.Contains(byStatus["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        var byStatusMiss = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?status=2&pageIndex=1&pageSize=20", adminToken));
        Assert.DoesNotContain(byStatusMiss["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 发起时间范围：未来时间段不命中，当天命中
        var byFuture = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?start=" + DateTime.Today.AddDays(2).ToString("yyyy-MM-dd") + "&pageIndex=1&pageSize=20", adminToken));
        Assert.DoesNotContain(byFuture["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        var byToday = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?start=" + DateTime.Today.ToString("yyyy-MM-dd") + "&end=" + DateTime.Today.ToString("yyyy-MM-dd") + "&pageIndex=1&pageSize=20", adminToken));
        Assert.Contains(byToday["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 非系统用户：审批人（办理人=仅本人范围）看得到；配置「全部」范围给路人后可看到
        var approverView = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?pageIndex=1&pageSize=20", approverToken));
        Assert.Contains(approverView["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        SaveAdmin(process, ProcessAdminSubject.User, bystander.ID, ProcessDataScope.All, null);
        var bystanderView = Ok(await Get(client, "/api/ApprovalAdmin/Instance/List?pageIndex=1&pageSize=20", bystanderToken));
        Assert.Contains(bystanderView["data"]!.AsArray(), row => row!["instanceId"]!.GetValue<String>() == started.Id.ToString());

        // 未登录被拒（认证层 401）
        var anon = await client.GetAsync("/api/ApprovalAdmin/Instance/List");
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
    }

    /// <summary>流程管理设置的增删查接口可读写规则。</summary>
    [Fact]
    public async Task Process_admin_settings_crud_over_http()
    {
        var mark = Mark();
        var sysRole = Role.Add("r24-crud-" + mark, true, "系统");
        var admin = MakeUser("r24-crud-u-" + mark, "配置员", sysRole.ID, 0);
        var approver = MakeUser("r24-crud-a-" + mark, "审批人丙", sysRole.ID, 0);
        var process = Publish(mark, "配置流程", Chain(approver.ID));

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        _ = await Login(client, admin.Name, "pass1234");
        Grant(sysRole);
        var token = await Login(client, admin.Name, "pass1234");

        // 读取空规则
        var initial = Ok(await Get(client, $"/api/ApprovalAdmin/Process/Admins?processId={process.Id}", token));
        Assert.Empty(initial["data"]!["rules"]!.AsArray());

        // 新增规则
        var saved = await Post(client, "/api/ApprovalAdmin/Process/SaveAdmin", token, new
        {
            processId = process.Id,
            subjectType = (Int32)ProcessAdminSubject.User,
            subjectId = admin.ID,
            dataScope = (Int32)ProcessDataScope.All,
            departmentIds = Array.Empty<Int32>(),
        });
        var ruleId = saved["id"]!.GetValue<Int32>();
        Assert.True(ruleId > 0);

        var afterSave = Ok(await Get(client, $"/api/ApprovalAdmin/Process/Admins?processId={process.Id}", token));
        var rule = afterSave["data"]!["rules"]!.AsArray().Single();
        Assert.Equal("用户", rule!["subjectTypeName"]!.GetValue<String>());
        Assert.Equal("全部", rule["dataScopeName"]!.GetValue<String>());
        Assert.Equal("配置员", rule["subjectName"]!.GetValue<String>());

        // 删除规则
        using var delReq = new HttpRequestMessage(HttpMethod.Post, "/api/ApprovalAdmin/Process/DeleteAdmin");
        delReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        delReq.Content = JsonContent.Create(new { id = ruleId });
        var delResp = await client.SendAsync(delReq);
        var delText = await delResp.Content.ReadAsStringAsync();
        Assert.True(delResp.IsSuccessStatusCode, (Int32)delResp.StatusCode + " " + delText);
        Assert.Equal(0, JsonNode.Parse(delText)!["code"]!.GetValue<Int32>());
        var afterDelete = Ok(await Get(client, $"/api/ApprovalAdmin/Process/Admins?processId={process.Id}", token));
        Assert.Empty(afterDelete["data"]!["rules"]!.AsArray());
    }

    /// <summary>MVC 流程列表页可渲染，带筛选框与列表接口调用；菜单可见性 Admin|Tenant。</summary>
    [Fact]
    public async Task Mvc_instance_list_page_is_served_and_menu_visible()
    {
        var mark = Mark();
        var sysRole = Role.Add("r24-mvc-" + mark, true, "系统");
        var admin = MakeUser("r24-mvc-u-" + mark, "页面管理员", sysRole.ID, 0);
        var approver = MakeUser("r24-mvc-a-" + mark, "页面审批人", sysRole.ID, 0);
        var process = Publish(mark, "页面流程", Chain(approver.ID));

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        _ = await Login(client, admin.Name, "pass1234");
        Grant(sysRole);
        var token = await Login(client, admin.Name, "pass1234");

        using var req = new HttpRequestMessage(HttpMethod.Get, "/ApprovalAdmin/InstanceList/Index");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await client.SendAsync(req);
        var html = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.IsSuccessStatusCode, (Int32)resp.StatusCode + " " + html);
        Assert.Contains("流程列表", html);
        Assert.Contains("/api/ApprovalAdmin/Instance/List", html);
        Assert.Contains("f-initiator", html);
        Assert.Contains("f-assignee", html);
        Assert.Contains("f-start", html);
        Assert.Contains("f-status", html);

        // 菜单声明：流程列表控制器 Admin|Tenant 双可见，仅查/读权限位（Detail）
        foreach (var type in new[]
        {
            typeof(InstanceController),
            typeof(NewLife.Cube.Approval.Mvc.Areas.ApprovalAdmin.Controllers.InstanceListController),
        })
        {
            var att = type.GetCustomAttributes(typeof(MenuAttribute), false).OfType<MenuAttribute>().Single();
            Assert.True(att.Mode.HasFlag(MenuModes.Admin), type.Name + " 未声明管理后台可见");
            Assert.True(att.Mode.HasFlag(MenuModes.Tenant), type.Name + " 未声明租户可见");
        }

        // 数据范围解析：ScopeExpression 的「仅本人」含任务参与人
        Assert.True(Visible(approver, Start(process, admin, "r24-mvc-start-" + mark).Id));
    }

    /// <summary>某个用户对某实例是否可见（用列表范围条件套到 id 上验证）。</summary>
    private static Boolean Visible(User user, Int64 instanceId)
    {
        var all = ApprovalInstance.FindAll(ApprovalInstance._.Id == instanceId);
        Assert.Single(all);
        var exp = ApprovalProcessAdminScope.BuildListFilter(user);
        if (exp == null) return true;
        var api = ApprovalInstance.FindAll(exp & ApprovalInstance._.Id == instanceId);
        return api.Count > 0;
    }

    /// <summary>把审批菜单的查看位授给角色（菜单由 UseCube 扫描生成，权限位在 Role.Permission 里）。</summary>
    private static void Grant(Role role)
    {
        var menus = Menu.FindAll().Where(m =>
        {
            var text = (m.FullName ?? "") + " " + (m.Url ?? "") + " " + (m.Name ?? "");
            return text.Contains("Instance", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Process", StringComparison.OrdinalIgnoreCase)
                || text.Contains("审批", StringComparison.OrdinalIgnoreCase);
        }).ToList();
        Assert.NotEmpty(menus);
        foreach (var menu in menus) role.Set(menu.ID, PermissionFlags.All);
        role.Update();
        Role.Meta.Cache?.Clear("grant", true);
        Role.Meta.SingleCache.Clear("grant");
        Role.Meta.Session.ClearCache("grant", true);
        User.Meta.Cache?.Clear("grant", true);
        User.Meta.SingleCache.Clear("grant");
        User.Meta.Session.ClearCache("grant", true);
    }

    private static void SaveAdmin(ApprovalProcess process, ProcessAdminSubject type, Int32 subjectId, ProcessDataScope scope, List<Int32>? deptIds)
    {
        new ApprovalProcessAdmin
        {
            ProcessId = process.Id,
            SubjectType = type,
            SubjectId = subjectId,
            DataScope = scope,
            DepartmentIds = deptIds == null ? null : String.Join(",", deptIds),
        }.Insert();
    }

    private static void ClearAdmins(ApprovalProcess process)
    {
        foreach (var rule in ApprovalProcessAdmin.FindAllByProcessId(process.Id).ToList()) rule.Delete();
    }

    private static JsonNode Ok(JsonNode body)
    {
        Assert.True(body["code"]!.GetValue<Int32>() == 0, body.ToJsonString());
        return body;
    }

    private static async Task<JsonNode> Get(HttpClient client, String url, String token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, (Int32)response.StatusCode + " " + text);
        return JsonNode.Parse(text)!;
    }

    private static async Task<JsonNode> Post(HttpClient client, String url, String token, Object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(body);
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, (Int32)response.StatusCode + " " + text);
        return Ok(JsonNode.Parse(text)!)["data"]!;
    }

    private static async Task<String> Login(HttpClient client, String username, String password)
    {
        var response = await client.PostAsJsonAsync("/Auth/Login", new { username, password });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, (Int32)response.StatusCode + " " + text);
        var node = JsonNode.Parse(text)!;
        var data = node["data"];
        var token = data?["access_token"]?.GetValue<String>() ?? data?["accessToken"]?.GetValue<String>();
        Assert.False(String.IsNullOrEmpty(token), text);
        return token!;
    }

    private static ApprovalProcess Publish(String mark, String name, String definition)
    {
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = name + "表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);

        var process = new ApprovalProcess { Code = mark + "-p", Name = name, FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(definition);
        process.Publish(0);
        return ApprovalProcess.FindById(process.Id)!;
    }

    private static String Chain(Int32 approverId) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static ApprovalInstance Start(ApprovalProcess process, User op, String requestId) =>
        ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = op.ID,
            Proxy = false,
            Data = "{\"studentUserId\":" + op.ID + ",\"counselorUserId\":" + op.ID + ",\"reason\":\"回家\"}",
            RequestId = requestId,
            ClientIp = "127.0.0.1",
        });

    private static User MakeUser(String name, String display, Int32 roleId, Int32 departmentId)
    {
        var user = User.Add(name, "pass1234", roleId, display);
        user.DepartmentID = departmentId;
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static Department MakeDept(String name, Int32 parentId)
    {
        var dept = new Department
        {
            Name = name,
            Code = name,
            Enable = true,
            Visible = true,
            ParentID = parentId,
        };
        dept.Insert();
        return Department.FindByID(dept.ID)!;
    }

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];

    private sealed class ListFactory : WebApplicationFactory<Program>
    {
        private readonly ApprovalWorld _world;

        public ListFactory(ApprovalWorld world) => _world = world;

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            CubeSetting.Current.EnableTenant = false;
            return host;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<String, String?>
                {
                    ["ConnectionStrings:Membership"] = _world.Membership,
                    ["ConnectionStrings:Cube"] = _world.Cube,
                    ["ConnectionStrings:Log"] = _world.Log,
                    ["ConnectionStrings:Approval"] = _world.Approval,
                });
            });
        }
    }
}
