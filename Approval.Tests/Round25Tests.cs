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
/// 第 25 轮：规模化基线。列表按魔方内置 Pager/PageModel 分页（待办/已办/抄送/检索/选人），
/// 选人名单支持关键字检索，KPI 计数改走轻量计数方法。
/// </summary>
[Collection("approval")]
public class Round25Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"counselorUserId"},{"key":"reason","search":true}]}""";

    private readonly ApprovalWorld _world;

    public Round25Tests(ApprovalWorld world) => _world = world;

    /// <summary>租户上下文作用域。TenantContext 是 AsyncLocal，用完还原，避免污染同进程后续测试。</summary>
    private sealed class TenantScope : IDisposable
    {
        private readonly TenantContext? _old;

        public TenantScope(Int32 tenantId)
        {
            _old = TenantContext.Current;
            TenantContext.Current = new TenantContext { TenantId = tenantId };
        }

        public void Dispose() => TenantContext.Current = _old;
    }

    /// <summary>待办分页：总数回填、页间不重不漏、顺序按到达时间倒序稳定切片。</summary>
    [Fact]
    public void Inbox_page_returns_total_and_stable_slices()
    {
        var mark = Mark();
        var role = Role.Add("r25-page-" + mark, false, "切片");
        var approver = MakeUser("r25-ap-" + mark, "审批人甲", role.ID);
        var student = MakeUser("r25-st-" + mark, "学生甲", role.ID);
        var process = Publish(mark, "分页流程", Chain(approver.ID));

        for (var i = 0; i < 5; i++)
            Start(process, student, "r25-pg-" + i + "-" + mark);

        var all = ApprovalTask.Inbox(approver.ID).Where(t => t.InstanceId > 0).ToList();
        var mine = all.Where(t => t.AssigneeId == approver.ID && t.ProcessId == process.Id).ToList();
        Assert.True(mine.Count >= 5, "应有至少 5 条待办");

        var page1 = new PageParameter { PageIndex = 1, PageSize = 2, RetrieveTotalCount = true };
        var first = ApprovalTask.InboxPage(approver.ID, page1);
        Assert.Equal(all.Count, page1.TotalCount);
        Assert.Equal(2, first.Count);
        Assert.Equal(2, page1.PageCount > 0 ? 2 : 0);

        var page2 = new PageParameter { PageIndex = 2, PageSize = 2, RetrieveTotalCount = true };
        var second = ApprovalTask.InboxPage(approver.ID, page2);
        Assert.Equal(2, second.Count);
        Assert.Equal(all.Count, page2.TotalCount);
        Assert.Empty(first.Select(t => t.Id).Intersect(second.Select(t => t.Id)));

        var page3 = new PageParameter { PageIndex = 3, PageSize = 2, RetrieveTotalCount = true };
        var third = ApprovalTask.InboxPage(approver.ID, page3);
        Assert.Equal(all.Count - 4, third.Count);
        Assert.Empty(first.Concat(second).Select(t => t.Id).Intersect(third.Select(t => t.Id)));

        // 越界页返回空集合，总数仍是全量
        var beyond = new PageParameter { PageIndex = 99, PageSize = 2, RetrieveTotalCount = true };
        Assert.Empty(ApprovalTask.InboxPage(approver.ID, beyond));
        Assert.Equal(all.Count, beyond.TotalCount);
    }

    /// <summary>边界：页码/页大小非法值时按默认归一，不抛异常也不返回全量。</summary>
    [Fact]
    public void Paging_parameters_are_normalized()
    {
        var mark = Mark();
        var role = Role.Add("r25-norm-" + mark, false, "切片");
        var approver = MakeUser("r25n-ap-" + mark, "审批人乙", role.ID);
        var student = MakeUser("r25n-st-" + mark, "学生乙", role.ID);
        var process = Publish(mark, "归一流程", Chain(approver.ID));
        Start(process, student, "r25-norm-s-" + mark);

        var zeroIndex = new PageParameter { PageIndex = 0, PageSize = 10, RetrieveTotalCount = true };
        var list = ApprovalTask.InboxPage(approver.ID, zeroIndex);
        Assert.NotEmpty(list);
        Assert.Equal(1, zeroIndex.PageIndex);

        var zeroSize = new PageParameter { PageIndex = 1, PageSize = 0, RetrieveTotalCount = true };
        _ = ApprovalTask.InboxPage(approver.ID, zeroSize);
        Assert.Equal(20, zeroSize.PageSize);

        var negativeSize = new PageParameter { PageIndex = 1, PageSize = -5, RetrieveTotalCount = true };
        _ = ApprovalTask.InboxPage(approver.ID, negativeSize);
        Assert.Equal(20, negativeSize.PageSize);

        // 传 null 表示不分页：返回全量，与旧 Inbox 口径一致
        var all = ApprovalTask.InboxPage(approver.ID, null);
        Assert.Equal(ApprovalTask.Inbox(approver.ID).Count, all.Count);
    }

    /// <summary>委托展开合并进分页与计数：代理人的待办总数 = 本人 + 有效委托范围内的委托人任务。</summary>
    [Fact]
    public void Delegated_tasks_are_counted_in_paged_inbox()
    {
        var mark = Mark();
        var role = Role.Add("r25-del-" + mark, false, "切片");
        var approver = MakeUser("r25d-ap-" + mark, "委托人甲", role.ID);
        var agent = MakeUser("r25d-ag-" + mark, "代理人甲", role.ID);
        var student = MakeUser("r25d-st-" + mark, "学生丙", role.ID);
        var process = Publish(mark, "委托分页流程", Chain(approver.ID));

        // 代理人自己也有一单
        var own = Publish(mark + "-own", "代理人自己的流程", Chain(agent.ID));
        Start(own, student, "r25d-own-" + mark);
        Assert.Equal(1, ApprovalTask.InboxCount(agent.ID));

        ApprovalAgent.Add(approver.ID, agent.ID, -1, DateTime.MinValue,
            new List<(AgentScope, Int32)> { (AgentScope.Process, process.Id) }, null, null);

        for (var i = 0; i < 3; i++)
            Start(process, student, "r25d-i-" + i + "-" + mark);

        var expected = ApprovalTask.Inbox(agent.ID).Count;
        Assert.True(expected >= 4, $"应有本人 1 条 + 委托 3 条，实际 {expected}");
        Assert.Equal(expected, ApprovalTask.InboxCount(agent.ID));

        var page = new PageParameter { PageIndex = 1, PageSize = 2, RetrieveTotalCount = true };
        var first = ApprovalTask.InboxPage(agent.ID, page);
        Assert.Equal(expected, page.TotalCount);
        Assert.Equal(2, first.Count);

        // 总数与不分页口径一致，页间无重复
        var second = new PageParameter { PageIndex = 2, PageSize = 2, RetrieveTotalCount = true };
        var rest = ApprovalTask.InboxPage(agent.ID, second);
        Assert.Equal(expected, second.TotalCount);
        Assert.Empty(first.Select(t => t.Id).Intersect(rest.Select(t => t.Id)));
        Assert.Equal(expected, first.Count + rest.Count);

        // 已办与抄送的计数方法口径与列表方法一致
        Assert.Equal(ApprovalTask.Done(agent.ID).Count, ApprovalTask.DoneCount(agent.ID));
        Assert.Equal(ApprovalTask.CcInbox(agent.ID).Count, ApprovalTask.CcInboxCount(agent.ID));
    }

    /// <summary>分页查询仍走租户过滤：另一租户的待办不会混进本租户的分页结果与总数。</summary>
    [Fact]
    public void Paging_keeps_tenant_filter()
    {
        var mark = Mark();
        var role = Role.Add("r25-ten-" + mark, false, "切片");
        var approver = MakeUser("r25t-ap-" + mark, "跨租户审批人", role.ID);
        var student = MakeUser("r25t-st-" + mark, "跨租户学生", role.ID);

        ApprovalProcess processA;
        ApprovalProcess processB;
        using (new TenantScope(9303))
        {
            processA = Publish(mark + "-ta", "租户甲流程", Chain(approver.ID));
            Start(processA, student, "r25t-a-" + mark);
        }

        using (new TenantScope(9404))
        {
            processB = Publish(mark + "-tb", "租户乙流程", Chain(approver.ID));
            Start(processB, student, "r25t-b-" + mark);
        }

        using (new TenantScope(9303))
        {
            var page = new PageParameter { PageIndex = 1, PageSize = 20, RetrieveTotalCount = true };
            var list = ApprovalTask.InboxPage(approver.ID, page);
            Assert.Single(list);
            Assert.Equal(9303, list[0].TenantId);
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(1, ApprovalTask.InboxCount(approver.ID));
        }

        using (new TenantScope(9404))
        {
            var page = new PageParameter { PageIndex = 1, PageSize = 20, RetrieveTotalCount = true };
            var list = ApprovalTask.InboxPage(approver.ID, page);
            Assert.Single(list);
            Assert.Equal(9404, list[0].TenantId);
            Assert.Equal(1, page.TotalCount);
        }
    }

    /// <summary>选人名单：带分页参数时按页返回并带总数；关键字按登录名/昵称包含匹配；无参保持全量兼容。</summary>
    [Fact]
    public async Task Candidates_supports_keyword_and_paging_over_http()
    {
        var mark = Mark();
        var sysRole = Role.Add("r25-sys-" + mark, true, "系统");
        var admin = MakeUser("r25-cand-" + mark, "选人甲-" + mark, sysRole.ID);
        // 另建 2 个名字里都带 mark 的启用用户，外加 1 个同关键字但停用的用户
        _ = MakeUser("r25-cand-b-" + mark, "选人乙-" + mark, sysRole.ID);
        _ = MakeUser("r25-cand-c-" + mark, "选人丙-" + mark, sysRole.ID);
        var off = MakeUser("r25-cand-off-" + mark, "选人停用-" + mark, sysRole.ID);
        off.Enable = false;
        off.Update();

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        _ = await Login(client, admin.Name, "pass1234");
        Grant(sysRole);
        var token = await Login(client, admin.Name, "pass1234");

        // 关键字 + 分页：命中 3 个启用用户（停用的不算），每页 2 条
        var paged = Ok(await Get(client, $"/api/Approval/Runtime/Candidates?keyword={mark}&pageIndex=1&pageSize=2", token));
        var page = paged["page"]!;
        Assert.Equal(3, page["totalCount"]!.GetValue<Int32>());
        Assert.Equal(2, paged["data"]!.AsArray().Count);
        var page2 = Ok(await Get(client, $"/api/Approval/Runtime/Candidates?keyword={mark}&pageIndex=2&pageSize=2", token));
        Assert.Single(page2["data"]!.AsArray());
        Assert.DoesNotContain(off.Name, page2["data"]!.ToJsonString());

        // 只给分页不给关键字：第一页按页大小切片，总数是启用用户总数
        var pagedAll = Ok(await Get(client, "/api/Approval/Runtime/Candidates?pageIndex=1&pageSize=1", token));
        Assert.Single(pagedAll["data"]!.AsArray());
        Assert.True(pagedAll["page"]!["totalCount"]!.GetValue<Int32>() >= 1);

        // 无参：保持旧行为，返回全量启用用户（数组，无 page）
        var legacy = Ok(await Get(client, "/api/Approval/Runtime/Candidates", token));
        Assert.True(legacy["data"]!.AsArray().Count >= 3);
        Assert.True(legacy["page"] == null, "无参选人不返回分页信息");

        // 不带关键字、只带关键字查不到：返回空页与 0 总数
        var miss = Ok(await Get(client, $"/api/Approval/Runtime/Candidates?keyword=zzz-no-such-{mark}&pageIndex=1&pageSize=5", token));
        Assert.Empty(miss["data"]!.AsArray());
        Assert.Equal(0, miss["page"]!["totalCount"]!.GetValue<Int32>());
    }

    /// <summary>待办/已办/抄送/检索的 HTTP 响应都带魔方分页信息，检索按可见性过滤后再分页。</summary>
    [Fact]
    public async Task Lists_and_search_expose_page_envelope()
    {
        var mark = Mark();
        var sysRole = Role.Add("r25-http-" + mark, true, "系统");
        var owner = MakeUser("r25h-owner-" + mark, "发起人甲", sysRole.ID);
        var approver = MakeUser("r25h-appr-" + mark, "审批人丙", sysRole.ID);
        var stranger = MakeUser("r25h-str-" + mark, "路人甲", sysRole.ID);
        var process = Publish(mark, "HTTP 分页流程", Chain(approver.ID));

        var reason = "r25-secret-" + mark;
        for (var i = 0; i < 3; i++)
            Start(process, owner, "r25h-s-" + i + "-" + mark, reason);

        await using var factory = new ListFactory(_world);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var ownerToken = await Login(client, owner.Name, "pass1234");
        var approverToken = await Login(client, approver.Name, "pass1234");
        var strangerToken = await Login(client, stranger.Name, "pass1234");

        // 待办：分页大小 2，总数 3
        var inbox = Ok(await Get(client, "/api/Approval/Runtime/Inbox?pageIndex=1&pageSize=2", approverToken));
        Assert.Equal(2, inbox["data"]!.AsArray().Count);
        Assert.Equal(3, inbox["page"]!["totalCount"]!.GetValue<Int32>());
        Assert.Equal(2, inbox["page"]!["pageSize"]!.GetValue<Int32>());
        Assert.Equal(1, inbox["page"]!["pageIndex"]!.GetValue<Int32>());

        // 无参：默认第一页（20 条），仍有 page 块，data 仍是数组
        var inboxDefault = Ok(await Get(client, "/api/Approval/Runtime/Inbox", approverToken));
        Assert.Equal(3, inboxDefault["data"]!.AsArray().Count);
        Assert.Equal(3, inboxDefault["page"]!["totalCount"]!.GetValue<Int32>());

        // 已办：尚无已办，空数组 + 总数 0
        var done = Ok(await Get(client, "/api/Approval/Runtime/Done?pageIndex=1&pageSize=2", approverToken));
        Assert.Empty(done["data"]!.AsArray());
        Assert.Equal(0, done["page"]!["totalCount"]!.GetValue<Int32>());

        // 抄送：尚无抄送
        var cc = Ok(await Get(client, "/api/Approval/Runtime/Cc?pageIndex=1&pageSize=2", approverToken));
        Assert.Empty(cc["data"]!.AsArray());
        Assert.Equal(0, cc["page"]!["totalCount"]!.GetValue<Int32>());

        // 检索：发起人可见 3 条，按页大小 2 切片，总数为可见集的 3 而非全部原始命中
        var searched = Ok(await Get(client, $"/api/Approval/Runtime/Search?field=reason&keyword={reason}&pageIndex=1&pageSize=2", ownerToken));
        Assert.Equal(2, searched["data"]!.AsArray().Count);
        Assert.Equal(3, searched["page"]!["totalCount"]!.GetValue<Int32>());
        var searched2 = Ok(await Get(client, $"/api/Approval/Runtime/Search?field=reason&keyword={reason}&pageIndex=2&pageSize=2", ownerToken));
        Assert.Single(searched2["data"]!.AsArray());
        Assert.Equal(3, searched2["page"]!["totalCount"]!.GetValue<Int32>());

        // 检索：无关人一条都不可见，总数按可见集的 0 计
        var hidden = Ok(await Get(client, $"/api/Approval/Runtime/Search?field=reason&keyword={reason}&pageIndex=1&pageSize=2", strangerToken));
        Assert.Empty(hidden["data"]!.AsArray());
        Assert.Equal(0, hidden["page"]!["totalCount"]!.GetValue<Int32>());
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

    private static User MakeUser(String name, String display, Int32 roleId)
    {
        var user = User.Add(name, "pass1234", roleId, display);
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static void Grant(Role role)
    {
        var menus = Menu.FindAll().Where(m =>
        {
            var text = (m.FullName ?? "") + " " + (m.Url ?? "") + " " + (m.Name ?? "");
            return text.Contains("Runtime", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Approval", StringComparison.OrdinalIgnoreCase)
                || text.Contains("审批");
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
