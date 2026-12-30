using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Approval.Data.Entities;
using Approval.Web.Widgets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NewLife.Cube;
using NewLife.Cube.Widgets;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 23 轮：魔方工作台审批 KPI 部件（待办 / 已办 / 未读抄送）。
/// 部件由 Cube 的 WidgetManager 扫描发现，数据口径与办理台 Inbox / Done / CcInbox 相同。
/// </summary>
[Collection("approval")]
public class Round23Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"counselorUserId"},{"key":"reason"}]}""";

    private readonly ApprovalWorld _world;

    public Round23Tests(ApprovalWorld world) => _world = world;

    /// <summary>三个部件都声明为 KPI 小卡，且不限制管理员/角色（个人数据，所有登录用户可见）。</summary>
    [Fact]
    public void Approval_widgets_are_declared_as_personal_kpi_cards()
    {
        var expected = new (Type Type, String Name)[]
        {
            (typeof(ApprovalTodoWidget), "ApprovalTodo"),
            (typeof(ApprovalDoneWidget), "ApprovalDone"),
            (typeof(ApprovalCcWidget), "ApprovalCc"),
        };

        foreach (var (type, name) in expected)
        {
            var attr = type.GetCustomAttributes(typeof(WidgetAttribute), false).OfType<WidgetAttribute>().Single();
            Assert.Equal(name, attr.Name);
            Assert.Equal(WidgetTypes.Kpi, attr.WidgetType);
            Assert.False(attr.AdminOnly);
            Assert.True(String.IsNullOrEmpty(attr.Permission));
            Assert.Equal("Approval", attr.Category);
            Assert.True(attr.Cols <= 3, "KPI 小卡栅格宽度应不超过 3");
            Assert.Contains(attr.Color, new[] { "blue", "green", "cyan", "orange", "red", "purple", "grey" });
        }
    }

    /// <summary>WidgetManager 能扫描到审批部件，且未登录时数据为 0 而不是抛异常。</summary>
    [Fact]
    public void Widget_manager_discovers_approval_widgets()
    {
        var manager = new WidgetManager();
        var widgets = manager.Scan();

        Assert.Contains("ApprovalTodo", widgets.Keys);
        Assert.Contains("ApprovalDone", widgets.Keys);
        Assert.Contains("ApprovalCc", widgets.Keys);

        // 不依赖登录态：没有当前用户按 0 展示，不能在部件数据里抛异常
        var model0 = Assert.IsType<KpiModel>(manager.GetData(widgets["ApprovalTodo"]));
        Assert.Equal("0", model0.Value);
        Assert.Equal("/Approval/Runtime", model0.Url);
    }

    /// <summary>工作台接口输出三个 KPI：数字与待办/已办/抄送列表口径一致，办理后随之变化。</summary>
    [Fact]
    public async Task Dashboard_exposes_approval_kpis_matching_inbox_done_and_cc()
    {
        var mark = Mark();
        var role = Role.Add("r23-" + mark, false, "工作台 KPI");
        var owner = MakeUser("r23-owner-" + mark, "学生甲", role.ID);
        var approver = MakeUser("r23-appr-" + mark, "审批人甲", role.ID);
        var ccUser = MakeUser("r23-cc-" + mark, "抄送人甲", role.ID);

        var process = Publish(mark, "KPI 流程", Chain(approver.ID, ccUser.ID));

        await using var factory = new DashboardFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var ownerToken = await Login(client, owner.Name, "pass1234");
        var approverToken = await Login(client, approver.Name, "pass1234");
        var ccToken = await Login(client, ccUser.Name, "pass1234");

        // 一开始三个数字都是 0
        var before = Kpis(await Dashboard(client, approverToken));
        Assert.Equal("0", before["ApprovalTodo"]!["value"]!.GetValue<String>());
        Assert.Equal("0", before["ApprovalDone"]!["value"]!.GetValue<String>());
        Assert.Equal("0", before["ApprovalCc"]!["value"]!.GetValue<String>());

        // 发起一单：审批人待办 +1，抄送人未读抄送 +1
        var started = Ok(await Send(client, HttpMethod.Post, "/api/Approval/Runtime/Start", ownerToken, new
        {
            processId = process.Id,
            proxy = false,
            data = "{\"studentUserId\":" + owner.ID + ",\"counselorUserId\":" + approver.ID + ",\"reason\":\"回家\"}",
            requestId = "r23-start-" + mark,
        }));

        var approverKpis = Kpis(await Dashboard(client, approverToken));
        Assert.Equal("1", approverKpis["ApprovalTodo"]!["value"]!.GetValue<String>());
        Assert.Equal("待我办理", approverKpis["ApprovalTodo"]!["trend"]!.GetValue<String>());
        Assert.Equal("/Approval/Runtime", approverKpis["ApprovalTodo"]!["url"]!.GetValue<String>());
        Assert.Equal("blue", approverKpis["ApprovalTodo"]!["color"]!.GetValue<String>());

        // 界面列表口径要与卡片一致；抄送节点在审批之后，此时抄送人还没有任务
        Assert.Single(ApprovalTask.Inbox(approver.ID));
        Assert.Empty(ApprovalTask.CcInbox(ccUser.ID));
        var ccBefore = Kpis(await Dashboard(client, ccToken));
        Assert.Equal("0", ccBefore["ApprovalCc"]!["value"]!.GetValue<String>());

        // 审批人同意后：待办归零，已办 +1；流程进入抄送节点，抄送人未读抄送 +1
        var task = ApprovalTask.Inbox(approver.ID).Single();
        Ok(await Send(client, HttpMethod.Post, "/api/Approval/Runtime/Agree", approverToken, new
        {
            taskId = task.Id.ToString(),
            comment = "同意",
            requestId = "r23-agree-" + mark,
            instanceVersion = started["version"]!.GetValue<Int32>(),
        }));

        var after = Kpis(await Dashboard(client, approverToken));
        Assert.Equal("0", after["ApprovalTodo"]!["value"]!.GetValue<String>());
        Assert.Equal("1", after["ApprovalDone"]!["value"]!.GetValue<String>());
        Assert.Equal("/Approval/Runtime?tab=done", after["ApprovalDone"]!["url"]!.GetValue<String>());
        Assert.Equal("green", after["ApprovalDone"]!["color"]!.GetValue<String>());

        var ccKpis = Kpis(await Dashboard(client, ccToken));
        Assert.Equal("1", ccKpis["ApprovalCc"]!["value"]!.GetValue<String>());
        Assert.Equal("/Approval/Runtime?tab=cc", ccKpis["ApprovalCc"]!["url"]!.GetValue<String>());
        Assert.Single(ApprovalTask.CcInbox(ccUser.ID));
    }

    /// <summary>未登录访问工作台接口仍被认证层拒绝，不会泄露任何人的数字。</summary>
    [Fact]
    public async Task Dashboard_requires_login()
    {
        await using var factory = new DashboardFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var response = await client.GetAsync("/api/Admin/Index/Dashboard");
        Assert.False(response.IsSuccessStatusCode, "未登录不应拿到工作台数据");
    }

    /// <summary>从工作台响应里按部件名取出 kpis 项。</summary>
    private static Dictionary<String, JsonNode> Kpis(JsonNode data)
    {
        var list = data["kpis"]!.AsArray();
        return list.Where(item => item != null).ToDictionary(item => item!["name"]!.GetValue<String>(), item => item!)!;
    }

    private static async Task<JsonNode> Dashboard(HttpClient client, String token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/Admin/Index/Dashboard");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, (Int32)response.StatusCode + " " + text);
        return Ok(JsonNode.Parse(text)!);
    }

    private static JsonNode Ok(JsonNode body)
    {
        Assert.True(body["code"]!.GetValue<Int32>() == 0, body.ToJsonString());
        return body["data"]!;
    }

    private static async Task<JsonNode> Send(HttpClient client, HttpMethod method, String url, String token, Object body)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(body);
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, (Int32)response.StatusCode + " " + text);
        return JsonNode.Parse(text)!;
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

    private static String Chain(Int32 approverId, Int32 ccUserId) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
        "{\"key\":\"c\",\"type\":\"cc\",\"name\":\"抄送\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + ccUserId + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"c\"},{\"key\":\"e3\",\"from\":\"c\",\"to\":\"e\"}]}";

    private static User MakeUser(String name, String display, Int32 roleId)
    {
        var user = User.Add(name, "pass1234", roleId, display);
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];

    private sealed class DashboardFactory : WebApplicationFactory<Program>
    {
        private readonly ApprovalWorld _world;

        public DashboardFactory(ApprovalWorld world) => _world = world;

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
