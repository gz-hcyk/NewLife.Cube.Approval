using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Approval.Data;
using Approval.Data.Entities;
using Approval.Web.Jobs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NewLife.Cube;
using NewLife.Cube.Jobs;
using Xunit;
using XCode.Membership;
using TaskStatus = Approval.Data.Entities.TaskStatus;

namespace Approval.Tests;

/// <summary>
/// 第 27 轮：时限与逾期。节点级办理时限（分钟）与流程级默认时限（defaultTimeoutMinutes），
/// 超时动作为「仅提醒/逾期标记」：扫描把到期未处理的待办标记逾期并写一条历史，不改审批结果。
/// </summary>
[Collection("approval")]
public class Round27Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"counselorUserId"},{"key":"reason"}]}""";

    private readonly ApprovalWorld _world;

    public Round27Tests(ApprovalWorld world) => _world = world;

    /// <summary>节点时限校验：审批节点接受正数与 -1（不限时），其它节点不允许配置时限。</summary>
    [Fact]
    public void FlowGraph_validates_node_timeout_minutes()
    {
        // 正数分钟：通过
        var ok = Publish(mark: "r27-ok-" + Mark(), definition: FlowWithTimeout(0, 60));
        var node = ApprovalNode.FindAllByProcessVersionId(ApprovalProcess.FindById(ok.Id)!.PublishedVersionId)
            .Single(e => e.NodeKey == "a");
        Assert.Equal(60, node.TimeoutMinutes);

        // -1：不限时，通过
        var unlimited = Publish("r27-un-" + Mark(), FlowWithTimeout(0, -1));
        Assert.Equal(-1, ApprovalNode.FindAllByProcessVersionId(ApprovalProcess.FindById(unlimited.Id)!.PublishedVersionId)
            .Single(e => e.NodeKey == "a").TimeoutMinutes);

        // 非法负数（非 -1）：拒绝
        var ex = Assert.Throws<ApprovalException>(() => Publish("r27-bad-" + Mark(), FlowWithTimeout(0, -5)));
        Assert.Equal(4222, ex.Code);

        // 非审批节点（开始节点）配时限：拒绝
        var bad = """{"nodes":[{"key":"s","type":"start","name":"开始","timeoutMinutes":10},{"key":"e","type":"end","name":"结束"}],"edges":[{"key":"e1","from":"s","to":"e"}]}""";
        var ex2 = Assert.Throws<ApprovalException>(() => Publish("r27-start-" + Mark(), bad));
        Assert.Equal(4222, ex2.Code);
    }

    /// <summary>发起时按节点时限计算到期时间；节点为 0 时回退流程级默认；都为 0 时不设时限（哨兵）。</summary>
    [Fact]
    public void Task_due_time_uses_node_timeout_then_process_default()
    {
        var mark = Mark();
        var role = Role.Add("r27-due-" + mark, false, "切片");
        var approver = MakeUser("r27d-ap-" + mark, "审批人甲", role.ID);
        var student = MakeUser("r27d-st-" + mark, "学生甲", role.ID);
        var before = DateTime.Now;

        // 节点 60 分钟
        var p1 = Publish("r27d-p1-" + mark, FlowWithTimeout(0, 60, approver.ID));
        var t1 = ApprovalTask.FindPending(Start(p1, student, "r27d-1-" + mark).Id).Single();
        Assert.True(t1.DueTime > before.AddMinutes(59) && t1.DueTime < DateTime.Now.AddMinutes(61),
            $"节点时限 60 分钟，实际 DueTime={t1.DueTime}");

        // 节点 0 回退流程默认 120 分钟
        var p2 = Publish("r27d-p2-" + mark, FlowWithTimeout(120, 0, approver.ID));
        var t2 = ApprovalTask.FindPending(Start(p2, student, "r27d-2-" + mark).Id).Single();
        Assert.True(t2.DueTime > before.AddMinutes(119) && t2.DueTime < DateTime.Now.AddMinutes(121),
            $"回退流程默认 120 分钟，实际 DueTime={t2.DueTime}");

        // 节点 -1 即便有流程默认也不限时
        var p3 = Publish("r27d-p3-" + mark, FlowWithTimeout(120, -1, approver.ID));
        var t3 = ApprovalTask.FindPending(Start(p3, student, "r27d-3-" + mark).Id).Single();
        Assert.Equal(DateTime.MinValue, t3.DueTime);

        // 都为 0：不设时限
        var p4 = Publish("r27d-p4-" + mark, FlowWithTimeout(0, 0, approver.ID));
        var t4 = ApprovalTask.FindPending(Start(p4, student, "r27d-4-" + mark).Id).Single();
        Assert.Equal(DateTime.MinValue, t4.DueTime);
    }

    /// <summary>扫描到期任务：标记逾期、写逾期历史一次，重复扫描幂等；未到期任务不受影响。</summary>
    [Fact]
    public void Overdue_scan_marks_overdue_once_and_writes_history()
    {
        var mark = Mark();
        var role = Role.Add("r27-scan-" + mark, false, "切片");
        var approver = MakeUser("r27s-ap-" + mark, "审批人乙", role.ID);
        var student = MakeUser("r27s-st-" + mark, "学生乙", role.ID);
        var process = Publish("r27s-p-" + mark, FlowWithTimeout(0, 1, approver.ID));

        var inst = Start(process, student, "r27s-1-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        Assert.False(task.IsOverdue);

        // 把 DueTime 改到 10 分钟前，模拟到期
        var past = DateTime.Now.AddMinutes(-10);
        ApprovalTask.Update(["DueTime"], [past], ["Id"], [task.Id]);

        // 先扫一次：命中
        var count = ApprovalOverdue.Scan(DateTime.Now);
        Assert.True(count >= 1);

        var after = ApprovalTask.FindById(task.Id)!;
        Assert.True(after.IsOverdue);
        Assert.True(after.OverdueRemindTime.Year >= 2020, "应写入提醒时间");

        var history = ApprovalHistory.FindAllByInstanceId(inst.Id).Where(h => h.Action == ApprovalOverdue.ActionCode).ToList();
        Assert.Single(history);
        Assert.Equal(ApprovalOverdue.ActionName, history[0].ActionName);
        Assert.Equal(0, history[0].OperatorId);
        Assert.Contains("办理时限", history[0].Comment);
        Assert.Equal("overdue-" + task.Id, history[0].RequestId);

        // 再扫一次：本任务已标记，不再重复写历史（扫描是全局的，其他用例的任务可能同时被命中）
        _ = ApprovalOverdue.Scan(DateTime.Now);
        Assert.Single(ApprovalHistory.FindAllByInstanceId(inst.Id).Where(h => h.Action == ApprovalOverdue.ActionCode));

        // 已逾期任务仍可正常同意，审批结果不受影响
        var agreed = ApprovalInstance.Agree(task.Id, approver.ID, "同意", "r27s-ag-" + mark, inst.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Approved, agreed.Status);
    }

    /// <summary>未到期（Even 未到 DueTime 或压根不设时限）的任务不会被扫描置为逾期。</summary>
    [Fact]
    public void Overdue_scan_skips_future_and_unlimited_tasks()
    {
        var mark = Mark();
        var role = Role.Add("r27-skip-" + mark, false, "切片");
        var approver = MakeUser("r27k-ap-" + mark, "审批人丙", role.ID);
        var student = MakeUser("r27k-st-" + mark, "学生丙", role.ID);
        var future = Publish("r27k-f-" + mark, FlowWithTimeout(0, 600, approver.ID));
        var none = Publish("r27k-n-" + mark, FlowWithTimeout(0, 0, approver.ID));

        var instFuture = Start(future, student, "r27k-f-" + mark);
        var instNone = Start(none, student, "r27k-n-" + mark);
        // 扫描是全局的，共享库里其他用例留下的历史任务可能同时被命中；这里只断言本用例的任务不受影响
        _ = ApprovalOverdue.Scan(DateTime.Now);

        Assert.False(ApprovalTask.FindPending(instFuture.Id).Single().IsOverdue);
        Assert.False(ApprovalTask.FindPending(instNone.Id).Single().IsOverdue);
        Assert.Equal(DateTime.MinValue, ApprovalTask.FindPending(instNone.Id).Single().DueTime);

        // 未来到期时间不触发；到期时间改成过去后才会命中
        var task = ApprovalTask.FindPending(instFuture.Id).Single();
        ApprovalTask.Update(["DueTime"], [DateTime.Now.AddMinutes(-1)], ["Id"], [task.Id]);
        Assert.True(ApprovalOverdue.Scan(DateTime.Now) >= 1);
        Assert.True(ApprovalTask.FindById(task.Id)!.IsOverdue);
    }

    /// <summary>逾期任务只在列表里带 isOverdue / dueTime 标记，并支持 overdue 条件筛选。</summary>
    [Fact]
    public async Task Runtime_list_exposes_overdue_fields_and_filter()
    {
        var mark = Mark();
        var role = Role.Add("r27-http-" + mark, false, "切片");
        var approver = MakeUser("r27h-ap-" + mark, "审批人丁", role.ID);
        var student = MakeUser("r27h-st-" + mark, "学生丁", role.ID);
        var process = Publish("r27h-p-" + mark, FlowWithTimeout(0, 30, approver.ID));

        var inst = Start(process, student, "r27h-1-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        ApprovalTask.Update(["DueTime"], [DateTime.Now.AddMinutes(-5)], ["Id"], [task.Id]);

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var token = await Login(client, approver.Name, "pass1234");

        // 标记前：dueTime 有值、isOverdue=false
        var before = Ok(await Get(client, "/api/Approval/Runtime/Inbox", token));
        var row = before["data"]!.AsArray().Single(t => t!["instanceId"]!.GetValue<String>() == inst.Id.ToString());
        Assert.False(row!["isOverdue"]!.GetValue<Boolean>());
        Assert.False(String.IsNullOrEmpty(row["dueTime"]!.GetValue<String>()));

        ApprovalOverdue.Scan(DateTime.Now);

        // 标记后：isOverdue=true，且 overdue=true 能筛到，overdue=false 筛不到
        var after = Ok(await Get(client, "/api/Approval/Runtime/Inbox", token));
        var row2 = after["data"]!.AsArray().Single(t => t!["instanceId"]!.GetValue<String>() == inst.Id.ToString());
        Assert.True(row2!["isOverdue"]!.GetValue<Boolean>());
        Assert.NotEmpty(row2["overdueRemindTime"]!.GetValue<String>());

        var onlyOverdue = Ok(await Get(client, "/api/Approval/Runtime/Inbox?overdue=true", token));
        Assert.Contains(onlyOverdue["data"]!.AsArray(), t => t!["instanceId"]!.GetValue<String>() == inst.Id.ToString());
        var notOverdue = Ok(await Get(client, "/api/Approval/Runtime/Inbox?overdue=false", token));
        Assert.DoesNotContain(notOverdue["data"]!.AsArray(), t => t!["instanceId"]!.GetValue<String>() == inst.Id.ToString());
    }

    /// <summary>作业已声明定时任务特性、实现了 ICubeJob，并能被执行。</summary>
    [Fact]
    public void Overdue_job_is_declared_and_executable()
    {
        var attr = typeof(ApprovalOverdueJob).GetCustomAttributes(typeof(CronJobAttribute), false).OfType<CronJobAttribute>().Single();
        Assert.Equal("ApprovalOverdue", attr.Name);
        // 默认不启用，由管理员在「定时作业」页按需开启（同 Cube 自带作业约定）
        Assert.False(attr.Enable);
        Assert.Contains("*/5", attr.Cron);
        Assert.True(typeof(ICubeJob).IsAssignableFrom(typeof(ApprovalOverdueJob)));

        var job = new ApprovalOverdueJob();
        var result = job.Execute("100").GetAwaiter().GetResult();
        Assert.Contains("逾期扫描完成", result);
    }

    private static String FlowWithTimeout(Int32 defaultTimeout, Int32 nodeTimeout, Int32 approverId = 1) =>
        "{" + (defaultTimeout > 0 ? $"\"defaultTimeoutMinutes\":{defaultTimeout}," : "") +
        "\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"timeoutMinutes\":" + nodeTimeout +
        ",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static ApprovalProcess Publish(String mark, String definition)
    {
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "时限表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);

        var process = new ApprovalProcess { Code = mark + "-p", Name = "时限流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(definition);
        process.Publish(0);
        return ApprovalProcess.FindById(process.Id)!;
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

    private static async Task<JsonNode> Get(HttpClient client, String url, String token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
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
