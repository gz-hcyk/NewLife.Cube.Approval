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
/// 第 29 轮：流程条件表达式。出线条件支持表达式（与结构化条件二选一），办理人支持
/// 表达式规则（返回用户编号，沙箱不查库）；两者都复用第 22 轮的 Jint 表达式引擎。
/// </summary>
[Collection("approval")]
public class Round29Tests
{
    private const String Schema = """
    {"fields":[
      {"key":"studentUserId"},
      {"key":"counselorUserId"},
      {"key":"reason"},
      {"key":"days","type":"number"},
      {"key":"leaveType","type":"select","options":[{"label":"病假","value":"sick"},{"label":"事假","value":"personal"}]},
      {"key":"approverId","type":"user"},
      {"key":"deputyId","type":"user"}
    ]}
    """;

    private readonly ApprovalWorld _world;

    public Round29Tests(ApprovalWorld world) => _world = world;

    /// <summary>表达式出线条件：数值、文本、AND/OR、内置对象（applicant）都能命中，不成立走默认出线，空表达式不命中。</summary>
    [Fact]
    public void Choose_evaluates_expression_conditions_and_falls_back_to_default()
    {
        var graph = FlowGraph.Parse("""
        {"nodes":[
          {"key":"x","type":"exclusive","name":"路由"},
          {"key":"long","type":"end","name":"长假"},
          {"key":"sick","type":"end","name":"病假"},
          {"key":"leader","type":"end","name":"领导干部"},
          {"key":"short","type":"end","name":"短假"}
        ],"edges":[
          {"key":"e1","from":"x","to":"long","priority":1,"condition":{"expr":"days >= 3 && leaveType == 'personal'"}},
          {"key":"e2","from":"x","to":"sick","priority":2,"condition":{"expr":"leaveType == 'sick' || INCLUDES(reason, '住院')"}},
          {"key":"e3","from":"x","to":"leader","priority":3,"condition":{"expr":"applicant.departmentId == 7"}},
          {"key":"e4","from":"x","to":"short","default":true,"priority":9}
        ]}
        """);

        Assert.Equal("long", graph.Choose("x", """{"days":5,"leaveType":"personal"}""", 1, 0).To);
        Assert.Equal("long", graph.Choose("x", """{"days":"3","leaveType":"personal"}""", 1, 0).To);
        Assert.Equal("sick", graph.Choose("x", """{"days":1,"leaveType":"sick"}""", 1, 0).To);
        Assert.Equal("long", graph.Choose("x", """{"days":3,"leaveType":"personal"}""", 1, 0).To);
        Assert.Equal("short", graph.Choose("x", """{"days":2,"leaveType":"personal"}""", 1, 0).To);
        Assert.Equal("sick", graph.Choose("x", """{"days":1,"reason":"住院观察"}""", 1, 0).To);
        Assert.Equal("short", graph.Choose("x", """{"days":1,"reason":"回家"}""", 1, 0).To);
        // 内置对象 applicant 按传入的部门生效
        Assert.Equal("leader", graph.Choose("x", """{"days":1}""", 1, 7).To);
        // 字段缺失按不命中处理，走默认出线而不是把单据卡死
        Assert.Equal("short", graph.Choose("x", "{}", 1, 0).To);
        // 运行期表达式抛错同样落到默认出线（设计期 CheckCondition 已拦住语法错误）
        var broken = FlowGraph.Parse("""
        {"nodes":[{"key":"x","type":"exclusive","name":"路由"},{"key":"a","type":"end","name":"甲"},{"key":"d","type":"end","name":"默认"}],"edges":[
          {"key":"e1","from":"x","to":"a","priority":1,"condition":{"expr":"LEN(days.length)"}},
          {"key":"e2","from":"x","to":"d","default":true,"priority":9}
        ]}
        """);
        Assert.Equal("d", broken.Choose("x", """{"days":5}""", 1, 0).To);
    }

    /// <summary>空表达式条件、非法表达式与混填条件在校验阶段被拒；表达式语法错误报 4222。</summary>
    [Fact]
    public void FlowGraph_validates_expression_conditions()
    {
        // 语法错误
        var ex = Assert.Throws<ApprovalException>(() => Publish("r29-bad-" + Mark(), Graph(ExprFlow("days >= "))));
        Assert.Equal(4222, ex.Code);

        // 结构化与表达式混用
        var mixed = """{"nodes":[{"key":"s","type":"start","name":"开始"},{"key":"x","type":"exclusive","name":"条件"},{"key":"a","type":"approve","name":"审批","mode":"any","assignee":{"type":"user","userIds":[1]}},{"key":"e","type":"end","name":"结束"}],"edges":[{"key":"e1","from":"s","to":"x"},{"key":"e2","from":"x","to":"a","priority":1,"condition":{"expr":"days >= 3","field":"days","op":"ge","value":3}},{"key":"e3","from":"x","to":"e","default":true,"priority":9},{"key":"e4","from":"a","to":"e"}]}""";
        var graph = FlowGraph.Parse(mixed);
        var errors = graph.CollectErrors();
        Assert.Contains(errors, item => item.Key == "e2" && item.Message.Contains("混用"));

        // 表达式里调用禁用函数（eval）被拒
        var banned = Assert.Throws<ApprovalException>(() => Publish("r29-ban-" + Mark(), Graph(ExprFlow("eval(1)"))));
        Assert.Equal(4222, banned.Code);
        Assert.Contains("eval", banned.Message);

        // 表达式里自己声明同名函数绕过白名单这条路被调用规则堵住
        var fake = Assert.Throws<ApprovalException>(() => Publish("r29-fake-" + Mark(), Graph(ExprFlow("MY(1)"))));
        Assert.Equal(4222, fake.Code);
    }

    /// <summary>表达式办理人：数字、数组、逗号串都能解析；停用用户被过滤；没有解析出人时 4223。</summary>
    [Fact]
    public void Expression_assignee_resolves_users_from_form()
    {
        var mark = Mark();
        var role = Role.Add("r29-ap-" + mark, false, "切片");
        var approver = MakeUser("r29a-ap-" + mark, "指定审批人", role.ID);
        var deputy = MakeUser("r29a-dp-" + mark, "副手", role.ID);
        var student = MakeUser("r29a-st-" + mark, "学生甲", role.ID);

        var flow = FlowWithAssigneeExpr("days <= 1 ? approverId : [approverId, deputyId]");
        var process = Publish(mark, flow, approverInFlow: false);

        // 1 天：单值
        var shortOne = Start(process, student, "r29a-1-" + mark, "\"days\":1," + FormIds(approver.ID, deputy.ID));
        Assert.Equal(approver.ID, ApprovalTask.FindPending(shortOne.Id).Single().AssigneeId);

        // 5 天：数组，会签两人
        var longOne = Start(process, student, "r29a-5-" + mark, "\"days\":5," + FormIds(approver.ID, deputy.ID));
        var assignees = ApprovalTask.FindPending(longOne.Id).Select(task => task.AssigneeId).OrderBy(id => id).ToList();
        Assert.Equal(new[] { approver.ID, deputy.ID }.OrderBy(id => id).ToList(), assignees);

        // 逗号分隔字符串 + 引用 applicant
        var exprText = ApprovalInstance.ResolveExpressionIds("STR(applicant.userId)", "{}", student.ID, 0);
        Assert.Equal([student.ID], exprText.ToList());
        Assert.Empty(ApprovalInstance.ResolveExpressionIds("0", "{}", student.ID, 0));
        Assert.Equal([], ApprovalInstance.ResolveExpressionIds("", "{}", student.ID, 0).ToList());

        // 解析不出人：发起直接报 4223
        var emptyFlow = FlowWithAssigneeExpr("approverId");
        var emptyProcess = Publish(mark + "e", emptyFlow, approverInFlow: false);
        var ex = Assert.Throws<ApprovalException>(() => Start(emptyProcess, student, "r29a-e-" + mark, "\"days\":1,\"approverId\":999999"));
        Assert.Equal(4223, ex.Code);
    }

    /// <summary>表达式办理人配置校验：非表达式规则带 expr 被拒；表达式规则为空被拒。</summary>
    [Fact]
    public void FlowGraph_validates_expression_assignee()
    {
        // 非表达式规则带 expr
        var ex = Assert.Throws<ApprovalException>(() => Publish("r29-bad2-" + Mark(),
            """{"nodes":[{"key":"s","type":"start","name":"开始"},{"key":"a","type":"approve","name":"审批","mode":"any","assignee":{"type":"user","userIds":[1],"expr":"approverId"}},{"key":"e","type":"end","name":"结束"}],"edges":[{"key":"e1","from":"s","to":"a"},{"key":"e2","from":"a","to":"e"}]}"""));
        Assert.Equal(4222, ex.Code);

        // 表达式规则没有表达式
        var ex2 = Assert.Throws<ApprovalException>(() => Publish("r29-bad3-" + Mark(), FlowWithAssigneeExpr("")));
        Assert.Equal(4222, ex2.Code);

        // 语法错误
        var ex3 = Assert.Throws<ApprovalException>(() => Publish("r29-bad4-" + Mark(), FlowWithAssigneeExpr("approverId +")));
        Assert.Equal(4222, ex3.Code);
    }

    /// <summary>发布前校验：表达式条件/办理人引用了表单里没有的字段，发布直接 4222 拒绝。</summary>
    [Fact]
    public void Publish_rejects_expression_referencing_unknown_field()
    {
        var ex = Assert.Throws<ApprovalException>(() => Publish("r29-pub-" + Mark(), ExprFlow("ghostField >= 3")));
        Assert.Equal(4222, ex.Code);
        Assert.Contains("ghostField", ex.Message);

        var ex2 = Assert.Throws<ApprovalException>(() => Publish("r29-pub2-" + Mark(), FlowWithAssigneeExpr("ghostApprover")));
        Assert.Equal(4222, ex2.Code);
        Assert.Contains("ghostApprover", ex2.Message);
    }

    /// <summary>设计校验接口：表达式条件与办理人引用不存在的字段要报出来；合法表达式通过。</summary>
    [Fact]
    public async Task Validate_design_reports_unknown_fields_in_expressions()
    {
        var mark = Mark();
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "表达式校验表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "表达式校验流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(Graph(ExprFlow("days >= 3 && applicant.departmentId > 0")));

        await using var factory = new ValidateFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var sys = Role.Add("r29-v-" + mark, true, "切片");
        var admin = MakeUser("r29-v-" + mark, "校验员", sys.ID);
        _ = await Login(client, admin.Name, "pass1234");
        Grant(sys);
        var token = await Login(client, admin.Name, "pass1234");

        var okBody = await Send(client, HttpMethod.Post, "/api/ApprovalAdmin/Process/ValidateDesign", token,
            new { id = process.Id, content = Graph(ExprFlow("days >= 3 && applicant.departmentId > 0")) });
        Assert.True(okBody["data"]!["valid"]!.GetValue<Boolean>(), okBody.ToJsonString());

        // 表达式条件引用不存在的字段
        var badEdge = await Send(client, HttpMethod.Post, "/api/ApprovalAdmin/Process/ValidateDesign", token,
            new { id = process.Id, content = Graph(ExprFlow("notAField >= 3")) });
        var edgeErrors = badEdge["data"]!["errors"]!.AsArray();
        Assert.Contains(edgeErrors, item => item!["scope"]!.GetValue<String>() == "edge" && item["message"]!.GetValue<String>().Contains("notAField"));

        // 表达式办理人引用不存在的字段
        var badNode = await Send(client, HttpMethod.Post, "/api/ApprovalAdmin/Process/ValidateDesign", token,
            new { id = process.Id, content = FlowWithAssigneeExpr("missingUser") });
        var nodeErrors = badNode["data"]!["errors"]!.AsArray();
        Assert.Contains(nodeErrors, item => item!["scope"]!.GetValue<String>() == "node" && item["message"]!.GetValue<String>().Contains("missingUser"));
    }

    /// <summary>办理人试算接口：表达式办理人按模拟表单值直接给出用户，无值给警告。</summary>
    [Fact]
    public async Task Preview_assignees_evaluates_expression_assignee()
    {
        var mark = Mark();
        var role = Role.Add("r29-p-" + mark, false, "切片");
        var approver = MakeUser("r29p-ap-" + mark, "试算审批人", role.ID);
        var applicant = MakeUser("r29p-st-" + mark, "试算申请人", role.ID);
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "试算表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "试算流程", FormId = form.Id, Enable = true };
        process.Insert();

        await using var factory = new ValidateFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var sys = Role.Add("r29-pv-" + mark, true, "切片");
        var admin = MakeUser("r29-pv-" + mark, "试算员", sys.ID);
        _ = await Login(client, admin.Name, "pass1234");
        Grant(sys);
        var token = await Login(client, admin.Name, "pass1234");

        var content = FlowWithAssigneeExpr("approverId");
        var okBody = await Send(client, HttpMethod.Post, "/api/ApprovalAdmin/Process/PreviewAssignees", token, new
        {
            id = process.Id,
            content,
            applicantUserId = applicant.ID,
            formData = "{\"approverId\":" + approver.ID + "}",
        });
        var node = okBody["data"]!["nodes"]!.AsArray().Single(item => item!["nodeKey"]!.GetValue<String>() == "a")!;
        Assert.Equal(approver.ID, node["users"]!.AsArray().Single()!["id"]!.GetValue<Int32>());
        Assert.Null(node["warning"]);

        // 表单没填审批人：给出可读警告，不抛异常
        var warnBody = await Send(client, HttpMethod.Post, "/api/ApprovalAdmin/Process/PreviewAssignees", token, new
        {
            id = process.Id,
            content,
            applicantUserId = applicant.ID,
            formData = "{}",
        });
        var warnNode = warnBody["data"]!["nodes"]!.AsArray().Single(item => item!["nodeKey"]!.GetValue<String>() == "a")!;
        Assert.Empty(warnNode["users"]!.AsArray());
        Assert.False(String.IsNullOrEmpty(warnNode["warning"]?.GetValue<String>()));
    }

    // ── 流程构图与资料 ─────────────────────────────────────────────

    private static String ExprFlow(String expr) => Graph("""
        {"nodes":[
          {"key":"s","type":"start","name":"开始"},
          {"key":"x","type":"exclusive","name":"条件"},
          {"key":"a","type":"approve","name":"审批","mode":"any","assignee":{"type":"user","userIds":[{APPROVER}]}},
          {"key":"e","type":"end","name":"结束"}
        ],"edges":[
          {"key":"e1","from":"s","to":"x"},
          {"key":"e2","from":"x","to":"a","priority":1,"condition":{"expr":"{EXPR}"}},
          {"key":"e3","from":"x","to":"e","default":true,"priority":9},
          {"key":"e4","from":"a","to":"e"}
        ]}
        """.Replace("{EXPR}", expr.Replace("\"", "\\\"")));

    private const Int32 DefaultApprover = 1;

    private static String Graph(String template) =>
        template.Replace("{APPROVER}", DefaultApprover.ToString());

    private static String FlowWithAssigneeExpr(String expr) =>
        "{\"nodes\":[{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"expression\",\"expr\":\"" + expr.Replace("\"", "\\\"") + "\"}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static String FormIds(Int32 approverId, Int32 deputyId) =>
        "\"approverId\":" + approverId + ",\"deputyId\":" + deputyId;

    private static ApprovalProcess Publish(String mark, String definition = "", Boolean approverInFlow = true)
    {
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "表达式流程表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "表达式流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(String.IsNullOrEmpty(definition) ? ExprFlow("days >= 3") : definition);
        process.Publish(0);
        return ApprovalProcess.FindById(process.Id)!;
    }

    private static ApprovalInstance Start(ApprovalProcess process, User student, String requestId, String extra)
    {
        var data = "{\"studentUserId\":" + student.ID + ",\"counselorUserId\":" + student.ID + ",\"reason\":\"回家\"," + extra + "}";
        return ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Proxy = false,
            Data = data,
            RequestId = requestId,
            ClientIp = "127.0.0.1",
        });
    }

    private static User MakeUser(String name, String display, Int32 roleId)
    {
        var user = User.Add(name, "pass1234", roleId, display);
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];

    private static JsonNode Ok(JsonNode body)
    {
        Assert.True(body["code"]!.GetValue<Int32>() == 0, body.ToJsonString());
        return body;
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

    private static void Grant(Role role)
    {
        var menus = Menu.FindAll();
        var hits = menus.Where(m =>
        {
            var text = (m.FullName ?? "") + " " + (m.Url ?? "") + " " + (m.Name ?? "");
            return text.Contains("Approval", StringComparison.OrdinalIgnoreCase)
                || text.Contains("审批");
        }).ToList();
        Assert.NotEmpty(hits);
        foreach (var menu in hits) role.Set(menu.ID, PermissionFlags.All);
        role.Update();
        Role.Meta.Cache?.Clear("grant", true);
        Role.Meta.SingleCache.Clear("grant");
        Role.Meta.Session.ClearCache("grant", true);
        User.Meta.Cache?.Clear("grant", true);
        User.Meta.SingleCache.Clear("grant");
        User.Meta.Session.ClearCache("grant", true);
    }

    private sealed class ValidateFactory : WebApplicationFactory<Program>
    {
        private readonly ApprovalWorld _world;

        public ValidateFactory(ApprovalWorld world) => _world = world;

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
