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
using TaskStatus = Approval.Data.Entities.TaskStatus;

namespace Approval.Tests;

/// <summary>
/// 第 30 轮：下游 Assets 回灌。接收待办（未接收 / 办理中）、当前节点 / 当前办理人列、
/// 历史办理人筛选（含已办 / 转办）、以及带通用查询条件的字段检索。
/// </summary>
[Collection("approval")]
public class Round30Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"counselorUserId"},{"key":"reason","search":true}]}""";

    private readonly ApprovalWorld _world;

    public Round30Tests(ApprovalWorld world) => _world = world;

    /// <summary>
    /// 接收待办只写一条 receive 历史，不推进流程、不改实例版本；重复接收幂等；
    /// 非办理人 4031，缺失请求号 4001，任务已办后 4092。
    /// </summary>
    [Fact]
    public void Receive_writes_single_history_and_does_not_advance_flow()
    {
        var mark = Mark();
        var role = Role.Add("r30-recv-" + mark, false, "接收");
        var owner = MakeUser("r30-owner-" + mark, "发起人" + mark, role.ID, 0);
        var approver = MakeUser("r30-approver-" + mark, "审批人" + mark, role.ID, 0);
        var process = Publish(mark, "接收流程", Chain(approver.ID));
        var inst = Start(process, owner, "r30-start-" + mark);
        var task = ApprovalTask.Inbox(approver.ID).Single(t => t.InstanceId == inst.Id);

        // 未接收前没有 receive 历史
        Assert.Empty(ReceiveHistory(task.Id));

        var after = ApprovalInstance.Receive(task.Id, approver.ID, "r30-recv-1-" + mark, "127.0.0.1");
        Assert.Equal(inst.Version, after.Version);
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(task.Id)!.Status);
        Assert.Equal(InstanceStatus.Running, ApprovalInstance.FindById(inst.Id)!.Status);

        var history = Assert.Single(ReceiveHistory(task.Id));
        Assert.Equal(approver.ID, history.OperatorId);
        Assert.Equal("接收", history.ActionName);
        Assert.Equal((Int32)InstanceStatus.Running, history.FromStatus);
        Assert.Equal((Int32)InstanceStatus.Running, history.ToStatus);

        // 换一个请求号重复接收：仍只保留一条历史，任务与实例都不变
        ApprovalInstance.Receive(task.Id, approver.ID, "r30-recv-2-" + mark, "127.0.0.1");
        Assert.Single(ReceiveHistory(task.Id));
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(task.Id)!.Status);
        Assert.Equal(inst.Version, ApprovalInstance.FindById(inst.Id)!.Version);

        // 非办理人不能接收（发起人也不行），不能借此探测别人的任务
        Throws(4031, () => ApprovalInstance.Receive(task.Id, owner.ID, "r30-recv-owner-" + mark, "127.0.0.1"));
        // 请求号缺失
        Throws(4001, () => ApprovalInstance.Receive(task.Id, approver.ID, "", "127.0.0.1"));

        // 任务办结后不能再接收
        ApprovalInstance.Agree(task.Id, approver.ID, "同意", "r30-agree-" + mark, inst.Version, "127.0.0.1");
        Throws(4092, () => ApprovalInstance.Receive(task.Id, approver.ID, "r30-recv-3-" + mark, "127.0.0.1"));
    }

    /// <summary>
    /// 指定办理人按「任意历史任务」匹配：上一节点已经办完的办理人仍能筛到该实例；
    /// 当前办理人只匹配待处理任务，两者口径不同。
    /// </summary>
    [Fact]
    public void Handler_filter_matches_history_not_just_current_assignee()
    {
        var mark = Mark();
        var role = Role.Add("r30-handler-" + mark, false, "办理人");
        var owner = MakeUser("r30-howner-" + mark, "发起人" + mark, role.ID, 0);
        var handlerA = MakeUser("r30-ha-" + mark, "历史办理甲" + mark, role.ID, 0);
        var handlerB = MakeUser("r30-hb-" + mark, "当前办理乙" + mark, role.ID, 0);
        var stranger = MakeUser("r30-hs-" + mark, "路人" + mark, role.ID, 0);
        var process = Publish(mark, "两级审批流程", Chain(handlerA.ID, handlerB.ID));
        var inst = Start(process, owner, "r30-hstart-" + mark);

        var first = ApprovalTask.Inbox(handlerA.ID).Single(t => t.InstanceId == inst.Id);
        ApprovalInstance.Agree(first.Id, handlerA.ID, "同意", "r30-hagree-" + mark, inst.Version, "127.0.0.1");

        // 指定办理人：上一节点的办理人仍命中
        var byHandlerId = ApprovalTask.InboxPage(handlerB.ID, null, new ApprovalQuery { HandlerId = handlerA.ID });
        Assert.Contains(byHandlerId, t => t.InstanceId == inst.Id);
        var byHandlerName = ApprovalTask.InboxPage(handlerB.ID, null, new ApprovalQuery { Handler = "历史办理甲" + mark });
        Assert.Contains(byHandlerName, t => t.InstanceId == inst.Id);
        // 当前办理人：只认当前待处理任务，已经办完的 handlerA 不再命中
        var byAssignee = ApprovalTask.InboxPage(handlerB.ID, null, new ApprovalQuery { AssigneeId = handlerA.ID });
        Assert.DoesNotContain(byAssignee, t => t.InstanceId == inst.Id);
        // 无关用户不命中
        var byStranger = ApprovalTask.InboxPage(handlerB.ID, null, new ApprovalQuery { HandlerId = stranger.ID });
        Assert.DoesNotContain(byStranger, t => t.InstanceId == inst.Id);

        var q = new ApprovalQuery { HandlerId = handlerA.ID };
        Assert.True(q.HasAny);
        Assert.True(q.HasHandlerFilter);
        Assert.False(q.HasInstanceFilter);
        Assert.Contains(inst.Id, q.MatchHandlerInstanceIds()!);
        Assert.Contains(inst.Id, q.MatchInstanceIds()!);
    }

    /// <summary>
    /// HTTP 全链路：待办行带当前节点 / 当前办理人 / 办理状态；接收后变「办理中」，
    /// 响应与再次读取都反映 isReceived；越权接收返回 4031；办结后显示实例状态名。
    /// </summary>
    [Fact]
    public async Task Runtime_inbox_shows_current_state_and_receive_is_idempotent_over_http()
    {
        var mark = Mark();
        var role = Role.Add("r30-http-" + mark, true, "系统");
        var owner = MakeUser("r30h-owner-" + mark, "HTTP发起人" + mark, role.ID, 0);
        var approver = MakeUser("r30h-appr-" + mark, "HTTP审批人" + mark, role.ID, 0);
        var process = Publish(mark, "接收查询流程", Chain(approver.ID));
        var started = Start(process, owner, "r30h-start-" + mark);
        var task = ApprovalTask.Inbox(approver.ID).Single(t => t.InstanceId == started.Id);

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var approverToken = await Login(client, approver.Name, "pass1234");
        var ownerToken = await Login(client, owner.Name, "pass1234");

        var before = await FindInboxRow(client, approverToken, task.Id);
        Assert.Equal("未接收", before["handleStatus"]!.GetValue<String>());
        Assert.False(before["isReceived"]!.GetValue<Boolean>());
        Assert.NotEqual("", before["currentNode"]!.GetValue<String>());
        Assert.Contains(approver.DisplayName, before["currentAssigneeNames"]!.AsArray().Select(n => n!.GetValue<String>()));

        var received = await Send(client, HttpMethod.Post, "/api/Approval/Runtime/Receive", approverToken, new
        {
            taskId = task.Id.ToString(),
            requestId = "r30h-recv-1-" + mark,
        });
        Assert.Equal(0, received["code"]!.GetValue<Int32>());
        var receivedTask = received["data"]!["tasks"]!.AsArray().First(t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        Assert.True(receivedTask!["isReceived"]!.GetValue<Boolean>());
        Assert.Equal("办理中", receivedTask["handleStatus"]!.GetValue<String>());

        var after = await FindInboxRow(client, approverToken, task.Id);
        Assert.Equal("办理中", after["handleStatus"]!.GetValue<String>());
        Assert.True(after["isReceived"]!.GetValue<Boolean>());

        // 换请求号重复接收：接口仍成功，但历史只有一条
        var again = await Send(client, HttpMethod.Post, "/api/Approval/Runtime/Receive", approverToken, new
        {
            taskId = task.Id.ToString(),
            requestId = "r30h-recv-2-" + mark,
        });
        Assert.Equal(0, again["code"]!.GetValue<Int32>());
        Assert.Single(ReceiveHistory(task.Id));

        // 非办理人接收：业务码 4031
        var denied = await Send(client, HttpMethod.Post, "/api/Approval/Runtime/Receive", ownerToken, new
        {
            taskId = task.Id.ToString(),
            requestId = "r30h-recv-owner-" + mark,
        });
        Assert.Equal(4031, denied["code"]!.GetValue<Int32>());

        // 办结后：已办行的办理状态显示实例终态
        var current = ApprovalInstance.FindById(started.Id)!;
        ApprovalInstance.Agree(task.Id, approver.ID, "同意", "r30h-agree-" + mark, current.Version, "127.0.0.1");
        var done = await Get(client, "/api/Approval/Runtime/Done?pageIndex=1&pageSize=20", approverToken);
        Assert.Equal(0, done["code"]!.GetValue<Int32>());
        var doneRow = done["data"]!.AsArray().First(t => t!["id"]!.GetValue<String>() == task.Id.ToString());
        Assert.Equal("已通过", doneRow!["handleStatus"]!.GetValue<String>());
    }

    /// <summary>
    /// 检索页接受同一组通用查询条件：流程 / 发起人 / 部门 / 标题 / 状态 / 当前办理人 / 指定办理人 / 逾期，
    /// 并与原有可见性过滤叠加；总数按过滤后的命中数返回。
    /// </summary>
    [Fact]
    public async Task Runtime_search_applies_runtime_query_filters_over_http()
    {
        var mark = Mark();
        var role = Role.Add("r30-search-" + mark, true, "系统");
        var deptA = MakeDept("搜索部门甲" + mark, 0);
        var deptB = MakeDept("搜索部门乙" + mark, 0);
        var ownerA = MakeUser("r30s-oa-" + mark, "搜索发起甲" + mark, role.ID, deptA.ID);
        var ownerB = MakeUser("r30s-ob-" + mark, "搜索发起乙" + mark, role.ID, deptB.ID);
        var handlerA = MakeUser("r30s-ha-" + mark, "搜索历史办理" + mark, role.ID, deptA.ID);
        var handlerX = MakeUser("r30s-hx-" + mark, "搜索当前办理" + mark, role.ID, deptA.ID);

        var processA = Publish(mark + "a", "搜索流程甲" + mark, Chain(handlerA.ID, handlerX.ID));
        var processB = Publish(mark + "b", "搜索流程乙" + mark, Chain(handlerX.ID));
        var instA = Start(processA, ownerA, "r30s-a-" + mark);
        var instB = Start(processB, ownerB, "r30s-b-" + mark);
        var first = ApprovalTask.Inbox(handlerA.ID).Single(t => t.InstanceId == instA.Id);
        ApprovalInstance.Agree(first.Id, handlerA.ID, "同意", "r30s-agree-" + mark, instA.Version, "127.0.0.1");

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var token = await Login(client, handlerX.Name, "pass1234");
        var keyword = Uri.EscapeDataString("回家");

        async Task<JsonNode> Search(String extra = "") =>
            Ok(await Get(client, "/api/Approval/Runtime/Search?field=reason&keyword=" + keyword + "&pageIndex=1&pageSize=20" + extra, token));
        HashSet<String> Ids(JsonNode body) => body["data"]!.AsArray().Select(n => n!["instanceId"]!.GetValue<String>()).ToHashSet();

        var all = Ids(await Search());
        Assert.Contains(instA.Id.ToString(), all);
        Assert.Contains(instB.Id.ToString(), all);

        Assert.Equal(new HashSet<String> { instA.Id.ToString() }, Ids(await Search("&processId=" + processA.Id)));
        Assert.Equal(new HashSet<String> { instA.Id.ToString() }, Ids(await Search("&initiatorId=" + ownerA.ID)));
        Assert.Equal(new HashSet<String> { instA.Id.ToString() }, Ids(await Search("&departmentId=" + deptA.ID)));
        Assert.Equal(new HashSet<String> { instB.Id.ToString() }, Ids(await Search("&title=" + Uri.EscapeDataString("搜索流程乙" + mark))));

        // 指定办理人：只匹配上一节点的历史办理人；当前办理人各自命中自己的待办
        Assert.Equal(new HashSet<String> { instA.Id.ToString() }, Ids(await Search("&handlerId=" + handlerA.ID)));
        Assert.Equal(new HashSet<String> { instA.Id.ToString() }, Ids(await Search("&handler=" + Uri.EscapeDataString("搜索历史办理" + mark))));
        Assert.Empty(Ids(await Search("&assigneeId=" + handlerA.ID)));
        Assert.Equal(all, Ids(await Search("&assigneeId=" + handlerX.ID)));

        // 状态、发起时间、逾期
        Assert.Equal(all, Ids(await Search("&status=1")));
        Assert.Empty(Ids(await Search("&status=2")));
        Assert.Empty(Ids(await Search("&start=" + DateTime.Today.AddDays(2).ToString("yyyy-MM-dd"))));
        Assert.Equal(all, Ids(await Search("&start=" + DateTime.Today.ToString("yyyy-MM-dd") + "&end=" + DateTime.Today.ToString("yyyy-MM-dd"))));
        Assert.Empty(Ids(await Search("&overdue=true")));
        Assert.Equal(all, Ids(await Search("&overdue=false")));

        // 总数按过滤后的命中数返回
        var filtered = await Search("&processId=" + processA.Id);
        Assert.Equal(1, filtered["page"]!["totalCount"]!.GetValue<Int32>());
    }

    private async Task<JsonNode> FindInboxRow(HttpClient client, String token, Int64 taskId)
    {
        var inbox = Ok(await Get(client, "/api/Approval/Runtime/Inbox?pageIndex=1&pageSize=50", token));
        return inbox["data"]!.AsArray().First(t => t!["id"]!.GetValue<String>() == taskId.ToString())!;
    }

    private static List<ApprovalHistory> ReceiveHistory(Int64 taskId) =>
        ApprovalHistory.FindAll(ApprovalHistory._.TaskId == taskId & ApprovalHistory._.Action == ApprovalHistory.ReceiveAction).ToList();

    private static void Throws(Int32 code, Action action)
    {
        var ex = Assert.Throws<ApprovalException>(action);
        Assert.Equal(code, ex.Code);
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

    /// <summary>生成从开始到结束的审批链，每个节点一个指定用户，任意一人办理即可。</summary>
    private static String Chain(params Int32[] approverIds)
    {
        var nodes = new List<String> { "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}" };
        var edges = new List<String>();
        var prev = "s";
        for (var i = 0; i < approverIds.Length; i++)
        {
            var key = "a" + (i + 1);
            nodes.Add("{\"key\":\"" + key + "\",\"type\":\"approve\",\"name\":\"审批" + (i + 1) + "\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverIds[i] + "]}}");
            edges.Add("{\"key\":\"e" + (i + 1) + "\",\"from\":\"" + prev + "\",\"to\":\"" + key + "\"}");
            prev = key;
        }
        nodes.Add("{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}");
        edges.Add("{\"key\":\"e" + (approverIds.Length + 1) + "\",\"from\":\"" + prev + "\",\"to\":\"e\"}");
        return "{\"nodes\":[" + String.Join(",", nodes) + "],\"edges\":[" + String.Join(",", edges) + "]}";
    }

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
