using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Approval.Data;
using Approval.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NewLife.Cube;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 21 轮：流程节点新增独立办理人规则「发起人」（initiator）；MVC 版 bpmn-js 流程定义界面。
/// 发起人规则与 applicant 同口径——派给发起操作人（inst.UserId），代发起时是代发人，不读业务主体。
/// </summary>
[Collection("approval")]
public class Round21Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"reason"}]}""";

    private readonly ApprovalWorld _world;

    public Round21Tests(ApprovalWorld world) => _world = world;

    /// <summary>initiator 通过发布校验并进入已发布节点表。</summary>
    [Fact]
    public void Initiator_rule_publishes_and_records_assignee_type()
    {
        var mark = Mark();
        var process = Publish(mark, "发起人规则", Chain("initiator"));

        var version = ApprovalProcessVersion.FindById(process.PublishedVersionId)!;
        var node = ApprovalNode.FindAllByProcessVersionId(version.Id).First(e => e.NodeKey == "a");
        Assert.Equal("initiator", node.AssigneeType);
        Assert.Contains("\"type\":\"initiator\"", node.AssigneeJson);
        Assert.Empty(FlowGraph.Parse(version.Definition).CollectErrors());
    }

    /// <summary>本人发起时待办落到发起人自己，同意后流程结束。</summary>
    [Fact]
    public void Initiator_receives_task_when_starting_self()
    {
        var mark = Mark();
        var starter = UserOf("r21-self-" + mark, "发起人甲");
        var process = Publish(mark, "本人办理", Chain("initiator"));

        var inst = Start(process, starter, "r21-self-start-" + mark, proxy: false, subject: starter);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        Assert.Equal(starter.ID, task.AssigneeId);
        Assert.Contains(task.AssigneeId, ApprovalTask.Inbox(starter.ID).Select(e => e.AssigneeId));

        var agreed = ApprovalInstance.Agree(task.Id, starter.ID, "同意", "r21-self-ag-" + mark, inst.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Approved, agreed.Status);
    }

    /// <summary>代发起时发起人是代发人：待办派给代发人本身，不是业务主体学生。</summary>
    [Fact]
    public void Initiator_is_proxy_operator_not_subject_on_proxy_start()
    {
        var mark = Mark();
        var proxy = UserOf("r21-proxy-" + mark, "代发人乙");
        var student = UserOf("r21-stu-" + mark, "学生乙");
        var process = Publish(mark, "代发办理", Chain("initiator"));

        var inst = Start(process, proxy, "r21-proxy-start-" + mark, proxy: true, subject: student);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        Assert.Equal(proxy.ID, task.AssigneeId);
        Assert.NotEqual(student.ID, task.AssigneeId);

        // 学生本人不能替代发人办理这张单
        var ex = Assert.Throws<ApprovalException>(() =>
            ApprovalInstance.Agree(task.Id, student.ID, "同意", "r21-proxy-ag-" + mark, inst.Version, "127.0.0.1"));
        Assert.Equal(4031, ex.Code);

        var agreed = ApprovalInstance.Agree(task.Id, proxy.ID, "同意", "r21-proxy-ag2-" + mark, inst.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Approved, agreed.Status);
    }

    /// <summary>校验收集器认 initiator，也仍拒绝未知规则；设计接口的文案标签为「发起人」。</summary>
    [Fact]
    public void Flow_validation_accepts_initiator_and_rejects_unknown()
    {
        Assert.Empty(FlowGraph.Parse(Chain("initiator")).CollectErrors());
        var errors = FlowGraph.Parse(Chain("bogus")).CollectErrors();
        Assert.Contains(errors, e => e.Scope == "node" && e.Key == "a" && e.Message.Contains("办理人规则不合法"));
    }

    /// <summary>
    /// MVC 版 bpmn-js 设计页可渲染，静态资源与既有设计接口同源可访问。
    /// </summary>
    [Fact]
    [DisplayName("MVC 流程设计页与静态资源可访问")]
    public async Task Mvc_bpmn_design_page_and_assets_are_served()
    {
        var mark = Mark();
        var role = Role.Add("r21-mvc-" + mark, false, "MVC 设计页");
        var user = User.Add("r21-mvc-u-" + mark, "pass1234", role.ID, "管理员甲");
        user.Enable = true;
        user.Update();
        var process = Publish(mark, "MVC 设计页流程", Chain("initiator"));

        await using var factory = new DesignFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        // 首次登录让 Menu 扫描完成，再把设计菜单的权限位授给测试角色
        _ = await Login(client, user.Name, "pass1234");
        GrantDesign(role);

        var token = await Login(client, user.Name, "pass1234");

        using (var req = new HttpRequestMessage(HttpMethod.Get, "/ApprovalAdmin/ProcessDesign/Design?id=" + process.Id))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var resp = await client.SendAsync(req);
            var html = await resp.Content.ReadAsStringAsync();
            Assert.True(resp.IsSuccessStatusCode, (Int32)resp.StatusCode + " " + html);
            Assert.Contains("approval-bpmn", html);
            Assert.Contains("bpmn-modeler.production.min.js", html);
            Assert.Contains("approval-bpmn-core.js", html);
            Assert.Contains("approval-bpmn-ui.js", html);
            Assert.Contains(process.Name, html);
        }

        // 静态资源匿名可取（页面脚本标签不带令牌）
        var js = await client.GetAsync("/ApprovalAdmin/ProcessDesign/Asset?name=bpmn-modeler.production.min.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Contains("bpmn-js", await js.Content.ReadAsStringAsync());

        var core = await client.GetAsync("/ApprovalAdmin/ProcessDesign/Asset?name=approval-bpmn-core.js");
        Assert.Equal(HttpStatusCode.OK, core.StatusCode);
        var coreText = await core.Content.ReadAsStringAsync();
        Assert.Contains("toBpmnXml", coreText);
        Assert.Contains("fromElements", coreText);

        var missing = await client.GetAsync("/ApprovalAdmin/ProcessDesign/Asset?name=nope.js");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // 既有设计接口返回的节点标签对 initiator 显示「发起人」
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/ApprovalAdmin/Process/Design?id=" + process.Id))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var resp = await client.SendAsync(req);
            var body = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!;
            Assert.Equal(0, body["code"]!.GetValue<Int32>());
            var nodes = body["data"]!["nodes"]!.AsArray();
            Assert.Contains(nodes, n => (String?)n!["assigneeType"] == "initiator"
                && (String?)n["assigneeLabel"] == "发起人");
        }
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

    private static String Chain(String rule) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"发起人办理\",\"mode\":\"any\",\"assignee\":{\"type\":\"" + rule + "\"}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static ApprovalInstance Start(ApprovalProcess process, User op, String requestId, Boolean proxy, User subject) =>
        ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = op.ID,
            Proxy = proxy,
            SubjectUserId = proxy ? subject.ID : 0,
            Data = "{\"studentUserId\":" + subject.ID + ",\"reason\":\"回归\"}",
            RequestId = requestId,
            ClientIp = "127.0.0.1",
        });

    private static User UserOf(String name, String display)
    {
        var user = User.Add(name, "pass1234", 0, display);
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];

    private static async Task<String> Login(HttpClient client, String username, String password)
    {
        var response = await client.PostAsJsonAsync("/Auth/Login", new { username, password });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, (Int32)response.StatusCode + " " + body);
        var node = JsonNode.Parse(body)!;
        var data = node["data"];
        var token = data?["access_token"]?.GetValue<String>() ?? data?["accessToken"]?.GetValue<String>();
        Assert.False(String.IsNullOrEmpty(token), body);
        return token!;
    }

    /// <summary>把流程设计菜单上的权限位全部授给角色（含 Detail/32/16，页面与设计接口都走这里）。</summary>
    private static void GrantDesign(Role role)
    {
        var menus = Menu.FindAll().Where(m =>
        {
            var text = (m.FullName ?? "") + " " + (m.Url ?? "") + " " + (m.Name ?? "");
            return text.Contains("ProcessDesign", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Process", StringComparison.OrdinalIgnoreCase)
                || text.Contains("审批", StringComparison.OrdinalIgnoreCase);
        }).ToList();
        Assert.NotEmpty(menus);
        foreach (var menu in menus)
        {
            var mask = 0;
            foreach (var part in (menu.Permission ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var head = part.Split('#')[0];
                if (Int32.TryParse(head, out var bit)) mask |= bit;
            }

            // 菜单权限串里可能没有显式 Detail 位，页面与设计接口至少需要查看/保存/发布
            if (mask == 0) mask = 15;
            mask |= 1 | 2 | 4 | 8 | 16 | 32;
            role.Set(menu.ID, (PermissionFlags)mask);
        }

        role.Update();
        Role.Meta.Cache?.Clear("grant", true);
        Role.Meta.SingleCache.Clear("grant");
        Role.Meta.Session.ClearCache("grant", true);
        User.Meta.Cache?.Clear("grant", true);
        User.Meta.SingleCache.Clear("grant");
        User.Meta.Session.ClearCache("grant", true);
    }

    private sealed class DesignFactory : WebApplicationFactory<Program>
    {
        private readonly ApprovalWorld _world;

        public DesignFactory(ApprovalWorld world) => _world = world;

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
