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
using NewLife.Data;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 26 轮：审批办理页通用查询栏。
/// 后端待办 / 已办 / 抄送 / 草稿四个端点接受统一查询条件：
/// 流程、标题、发起人、发起部门、发起时间范围、当前办理人、流程状态；条件只过滤，不扩大本人/委托可见集。
/// </summary>
[Collection("approval")]
public class Round26Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"counselorUserId"},{"key":"reason"}]}""";

    private readonly ApprovalWorld _world;

    public Round26Tests(ApprovalWorld world) => _world = world;

    /// <summary>实例级条件构造：流程、标题、发起人、部门、时间范围、状态都能收窄；无条件返回 null。</summary>
    [Fact]
    public void Query_expression_builds_only_when_conditions_present()
    {
        var empty = new ApprovalQuery();
        Assert.False(empty.HasInstanceFilter);
        Assert.False(empty.HasAny);
        Assert.Null(empty.BuildInstanceExpression());
        Assert.Null(empty.MatchInstanceIds());
        Assert.Null(empty.ResolveAssigneeIds());

        var onlyAssignee = new ApprovalQuery { Assignee = "张三" };
        Assert.False(onlyAssignee.HasInstanceFilter);
        Assert.True(onlyAssignee.HasAny);
        Assert.Null(onlyAssignee.BuildInstanceExpression());

        var full = new ApprovalQuery
        {
            ProcessId = 1,
            Title = "请假",
            Initiator = "李四",
            DepartmentId = 2,
            Start = new DateTime(2026, 1, 1),
            End = new DateTime(2026, 1, 2),
            Status = (Int32)InstanceStatus.Running,
        };
        Assert.True(full.HasInstanceFilter);
        var exp = full.BuildInstanceExpression();
        Assert.NotNull(exp);
        var sql = exp!.ToString();
        Assert.Contains(" title ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ProcessId", sql, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>待办/已办/抄送按通用条件过滤：流程、标题、发起人、部门、时间、状态、办理人。</summary>
    [Fact]
    public void Inbox_and_done_filter_by_query_conditions()
    {
        var mark = Mark();
        var role = Role.Add("r26-q-" + mark, false, "切片");
        var deptA = MakeDept("甲部门-" + mark, 0);
        var deptB = MakeDept("乙部门-" + mark, 0);
        var studentA = MakeUser("r26-sa-" + mark, "学生甲", role.ID, deptA.ID);
        var studentB = MakeUser("r26-sb-" + mark, "学生乙", role.ID, deptB.ID);
        var approver = MakeUser("r26-ap-" + mark, "审批人甲", role.ID, deptA.ID);

        var processA = Publish(mark + "-a", "请假流程甲", Chain(approver.ID));
        var processB = Publish(mark + "-b", "报销流程乙", Chain(approver.ID));

        // 两张不同的单：学生甲在甲部门发起请假流程甲；学生乙在乙部门发起报销流程乙
        var instA = Start(processA, studentA, "r26-a-" + mark, "回家探亲");
        var instB = Start(processB, studentB, "r26-b-" + mark, "报销差旅");
        Assert.NotEqual(instA.Id, instB.Id);

        var all = ApprovalTask.InboxPage(approver.ID, new PageParameter { PageIndex = 1, PageSize = 50, RetrieveTotalCount = true });
        Assert.True(all.Count >= 2);

        // 按流程编号
        var byProcess = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { ProcessId = processA.Id });
        Assert.All(byProcess, t => Assert.Equal(processA.Id, t.ProcessId));
        Assert.Contains(byProcess, t => t.InstanceId == instA.Id);
        Assert.DoesNotContain(byProcess, t => t.InstanceId == instB.Id);

        // 按流程名称关键字
        var byProcessName = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { ProcessName = "报销" });
        Assert.Contains(byProcessName, t => t.InstanceId == instB.Id);
        Assert.DoesNotContain(byProcessName, t => t.InstanceId == instA.Id);

        // 按标题关键字
        var byTitle = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { Title = "学生甲" });
        Assert.Contains(byTitle, t => t.InstanceId == instA.Id);
        Assert.DoesNotContain(byTitle, t => t.InstanceId == instB.Id);

        // 按发起人姓名与编号
        var byInitiatorName = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { Initiator = "学生乙" });
        Assert.Contains(byInitiatorName, t => t.InstanceId == instB.Id);
        Assert.DoesNotContain(byInitiatorName, t => t.InstanceId == instA.Id);
        var byInitiatorId = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { InitiatorId = studentA.ID });
        Assert.Contains(byInitiatorId, t => t.InstanceId == instA.Id);
        Assert.DoesNotContain(byInitiatorId, t => t.InstanceId == instB.Id);

        // 按发起部门编号与名称
        var byDeptId = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { DepartmentId = deptA.ID });
        Assert.Contains(byDeptId, t => t.InstanceId == instA.Id);
        Assert.DoesNotContain(byDeptId, t => t.InstanceId == instB.Id);
        var byDeptName = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { Department = "乙部门" });
        Assert.Contains(byDeptName, t => t.InstanceId == instB.Id);
        Assert.DoesNotContain(byDeptName, t => t.InstanceId == instA.Id);

        // 按发起时间范围
        var byFuture = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { Start = DateTime.Today.AddDays(2) });
        Assert.Empty(byFuture);
        var byToday = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { Start = DateTime.Today, End = DateTime.Today });
        Assert.Contains(byToday, t => t.InstanceId == instA.Id);

        // 按流程状态：待办底集本身是 Running 待处理任务，按状态 1 命中；按已通过 2 不命中
        var byRunning = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { Status = (Int32)InstanceStatus.Running });
        Assert.Contains(byRunning, t => t.InstanceId == instA.Id);
        var byApproved = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { Status = (Int32)InstanceStatus.Approved });
        Assert.Empty(byApproved);

        // 按当前办理人：审批人命中；学生（不是任务办理人）不命中
        var byAssignee = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { AssigneeId = approver.ID });
        Assert.Contains(byAssignee, t => t.InstanceId == instA.Id);
        var byOtherAssignee = ApprovalTask.InboxPage(approver.ID, null, new ApprovalQuery { AssigneeId = studentA.ID });
        Assert.Empty(byOtherAssignee);

        // 条件只过滤底集：路人查同样的条件也看不到别人的待办
        var stranger = MakeUser("r26-st-" + mark, "路人", role.ID, deptA.ID);
        var strangerList = ApprovalTask.InboxPage(stranger.ID, null, new ApprovalQuery { ProcessId = processA.Id });
        Assert.Empty(strangerList);
    }

    /// <summary>HTTP 全链路：四个列表端点接受统一查询参数，未传时行为与旧版一致。</summary>
    [Fact]
    public async Task Runtime_lists_accept_query_over_http()
    {
        var mark = Mark();
        var sysRole = Role.Add("r26-http-" + mark, true, "系统");
        var deptA = MakeDept("HTTP 部门甲-" + mark, 0);
        var owner = MakeUser("r26h-owner-" + mark, "发起人甲", sysRole.ID, deptA.ID);
        var approver = MakeUser("r26h-appr-" + mark, "审批人乙", sysRole.ID, deptA.ID);
        var process = Publish(mark, "查询流程", Chain(approver.ID));

        var started = Start(process, owner, "r26h-start-" + mark, "回家探亲");
        var task = ApprovalTask.Inbox(approver.ID).Single(t => t.InstanceId == started.Id);

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var approverToken = await Login(client, approver.Name, "pass1234");

        // 无条件：旧行为，待办里能看到
        var plain = Ok(await Get(client, "/api/Approval/Runtime/Inbox?pageIndex=1&pageSize=20", approverToken));
        Assert.Contains(plain["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());

        // 流程名称筛选命中
        var byName = Ok(await Get(client, "/api/Approval/Runtime/Inbox?processName=" + Uri.EscapeDataString("查询流程") + "&pageIndex=1&pageSize=20", approverToken));
        var row = byName["data"]!.AsArray().First(t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        Assert.Equal("查询流程", row["processName"]!.GetValue<String>());
        Assert.Equal("发起人甲", row["initiatorName"]!.GetValue<String>());
        Assert.Equal("HTTP 部门甲-" + mark, row["departmentName"]!.GetValue<String>());
        Assert.True(!String.IsNullOrEmpty(row["startTime"]!.GetValue<String>()));

        // 流程名称筛不中
        var miss = Ok(await Get(client, "/api/Approval/Runtime/Inbox?processName=" + Uri.EscapeDataString("不存在流程") + "&pageIndex=1&pageSize=20", approverToken));
        Assert.DoesNotContain(miss["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());

        // 标题、发起人、部门、时间范围、状态、当前办理人
        var byTitle = Ok(await Get(client, "/api/Approval/Runtime/Inbox?title=" + Uri.EscapeDataString("发起人甲") + "&pageIndex=1&pageSize=20", approverToken));
        Assert.Contains(byTitle["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        var byInitiator = Ok(await Get(client, "/api/Approval/Runtime/Inbox?initiator=" + Uri.EscapeDataString("发起人甲") + "&pageIndex=1&pageSize=20", approverToken));
        Assert.Contains(byInitiator["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        var byDept = Ok(await Get(client, "/api/Approval/Runtime/Inbox?departmentId=" + deptA.ID + "&pageIndex=1&pageSize=20", approverToken));
        Assert.Contains(byDept["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        var byStatus = Ok(await Get(client, "/api/Approval/Runtime/Inbox?status=1&pageIndex=1&pageSize=20", approverToken));
        Assert.Contains(byStatus["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        var byStatusMiss = Ok(await Get(client, "/api/Approval/Runtime/Inbox?status=2&pageIndex=1&pageSize=20", approverToken));
        Assert.DoesNotContain(byStatusMiss["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        var byAssignee = Ok(await Get(client, "/api/Approval/Runtime/Inbox?assigneeId=" + approver.ID + "&pageIndex=1&pageSize=20", approverToken));
        Assert.Contains(byAssignee["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        var byStart = Ok(await Get(client, "/api/Approval/Runtime/Inbox?start=" + DateTime.Today.AddDays(2).ToString("yyyy-MM-dd") + "&pageIndex=1&pageSize=20", approverToken));
        Assert.DoesNotContain(byStart["data"]!.AsArray(), t => t!["id"]!.GetValue<String>() == task.Id.ToString());

        // 已办 / 抄送端点也接受查询参数（当前均为空，带条件返回 0 总数）
        foreach (var path in new[] { "Done", "Cc" })
        {
            var body = Ok(await Get(client, $"/api/Approval/Runtime/{path}?processName=" + Uri.EscapeDataString("查询流程") + "&pageIndex=1&pageSize=20", approverToken));
            Assert.Equal(0, body["page"]!["totalCount"]!.GetValue<Int32>());
        }

        // 草稿端点：发起人（本人）的草稿/待补充也接受查询条件；先撤回成草稿再查
        var withdraw = await Send(client, HttpMethod.Post, "/api/Approval/Runtime/Withdraw", await Login(client, owner.Name, "pass1234"), new
        {
            instanceId = started.Id.ToString(),
            reason = "先撤回",
            requestId = "r26h-wd-" + mark,
            instanceVersion = started.Version,
        });
        Assert.Equal(0, withdraw["code"]!.GetValue<Int32>());
        var ownerToken = await Login(client, owner.Name, "pass1234");
        var drafts = Ok(await Get(client, "/api/Approval/Runtime/Drafts?processName=" + Uri.EscapeDataString("查询流程") + "&pageIndex=1&pageSize=20", ownerToken));
        var draft = drafts["data"]!.AsArray().First(d => d!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        Assert.Equal("查询流程", draft["processName"]!.GetValue<String>());
        var draftsMiss = Ok(await Get(client, "/api/Approval/Runtime/Drafts?processName=" + Uri.EscapeDataString("不存在流程") + "&pageIndex=1&pageSize=20", ownerToken));
        Assert.DoesNotContain(draftsMiss["data"]!.AsArray(), d => d!["instanceId"]!.GetValue<String>() == started.Id.ToString());
        // 草稿页的当前办理人条件：草稿没有待处理审批任务，命中 0 条
        var draftsAssignee = Ok(await Get(client, "/api/Approval/Runtime/Drafts?assigneeId=" + approver.ID + "&pageIndex=1&pageSize=20", ownerToken));
        Assert.Empty(draftsAssignee["data"]!.AsArray());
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

    private static ApprovalInstance Start(ApprovalProcess process, User op, String requestId, String? reason = null) =>
        ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = op.ID,
            Proxy = false,
            Data = "{\"studentUserId\":" + op.ID + ",\"counselorUserId\":" + op.ID + ",\"reason\":\"" + (reason ?? "回家") + "\"}",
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
