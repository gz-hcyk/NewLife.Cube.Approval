using Approval.Data;
using Approval.Data.Entities;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 19 轮：流程设计器增强。即时校验收集全部错误并定位到节点/连线；
/// 办理人试算只读解析；layout 手动坐标随草稿保存、运行时忽略。
/// </summary>
[Collection("approval")]
public class Round19Tests
{
    /// <summary>错误收集器不因首个错误短路：多个问题一次报全，且 scope/key 可定位。</summary>
    [Fact]
    public void CollectErrors_reports_all_problems_with_locations()
    {
        // 同时有：开始节点缺失、节点键重复（n1/n1）、连线指向不存在节点、排他没有默认出线
        var graph = FlowGraph.Parse("""
            {"nodes":[
              {"key":"n1","type":"approve","name":"审批","assignee":{"type":"user","userIds":[1]}},
              {"key":"n1","type":"approve","name":"重复","assignee":{"type":"user","userIds":[1]}},
              {"key":"x","type":"exclusive","name":"排他"},
              {"key":"e","type":"end","name":"结束"}],
             "edges":[
              {"key":"g1","from":"n1","to":"x"},
              {"key":"g2","from":"x","to":"e","condition":{"field":"days","op":"ge","value":3}},
              {"key":"g3","from":"n1","to":"ghost"}]}
            """);
        var errors = graph.CollectErrors();
        Assert.Contains(errors, e => e.Scope == "graph" && e.Message.Contains("开始节点"));
        Assert.Contains(errors, e => e.Scope == "node" && e.Key == "n1" && e.Message.Contains("重复"));
        Assert.Contains(errors, e => e.Scope == "edge" && e.Key == "g3" && e.Message.Contains("不存在"));
        Assert.Contains(errors, e => e.Scope == "node" && e.Key == "x" && e.Message.Contains("默认出线"));

        // 合法图返回空清单
        Assert.Empty(FlowGraph.Parse(Chain(1)).CollectErrors());
    }

    /// <summary>办理人规则的设计期补充检查：user 无成员、role 无角色在收集器里提示（发布前就能看到）。</summary>
    [Fact]
    public void CollectErrors_flags_empty_user_and_role_rules()
    {
        var graph = FlowGraph.Parse("""
            {"nodes":[
              {"key":"s","type":"start","name":"开始"},
              {"key":"a","type":"approve","name":"审批","assignee":{"type":"user","userIds":[]}},
              {"key":"c","type":"cc","name":"抄送","assignee":{"type":"role","roleIds":[]}},
              {"key":"e","type":"end","name":"结束"}],
             "edges":[
              {"key":"e1","from":"s","to":"a"},{"key":"e2","from":"a","to":"c"},{"key":"e3","from":"c","to":"e"}]}
            """);
        var errors = graph.CollectErrors();
        Assert.Contains(errors, e => e.Scope == "node" && e.Key == "a" && e.Message.Contains("指定成员"));
        Assert.Contains(errors, e => e.Scope == "node" && e.Key == "c" && e.Message.Contains("指定角色"));
    }

    /// <summary>layout 段随草稿保存并在再次读取时还原；不含 layout 时键不落 JSON（旧草稿 diff 干净）。</summary>
    [Fact]
    public void Layout_round_trips_through_save_draft()
    {
        var mark = Mark();
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "布局表单", Enable = true };
        form.Insert();
        form.SaveDraft("""{"fields":[{"key":"studentUserId"},{"key":"reason"}]}""");
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "布局流程", FormId = form.Id, Enable = true };
        process.Insert();

        // 带 layout 保存
        var withLayout = Chain(1).Replace("\"edges\"", "\"layout\":{\"s\":{\"x\":30.5,\"y\":40},\"a\":{\"x\":230,\"y\":40}},\"edges\"");
        process.SaveDraft(withLayout);
        var draft = ApprovalProcessVersion.FindByProcessIdAndVersion(process.Id, 0)!;
        Assert.NotNull(draft.Definition);
        var round = FlowGraph.Parse(draft.Definition);
        Assert.NotNull(round.Layout);
        Assert.Equal(30.5, round.Layout!["s"].X);
        Assert.Equal(40, round.Layout["a"].Y);
        Assert.Equal(2, round.Layout.Count);

        // 无 layout 保存时不出键
        process.SaveDraft(Chain(1));
        draft = ApprovalProcessVersion.FindByProcessIdAndVersion(process.Id, 0)!;
        Assert.DoesNotContain("layout", draft.Definition, StringComparison.Ordinal);
    }

    /// <summary>layout 不影响校验与运行时：脏坐标（指向已删节点）不报错，发布照常。</summary>
    [Fact]
    public void Layout_is_ignored_by_validation_and_runtime()
    {
        var mark = Mark();
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "惰性布局", Enable = true };
        form.Insert();
        form.SaveDraft("""{"fields":[{"key":"studentUserId"},{"key":"reason"}]}""");
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "惰性流程", FormId = form.Id, Enable = true };
        process.Insert();

        // layout 里带一个已不存在节点的坐标，校验与发布都不受影响
        var dirty = Chain(1).Replace("\"edges\"", "\"layout\":{\"ghost\":{\"x\":-5,\"y\":0}},\"edges\"");
        var draft = process.SaveDraft(dirty);
        Assert.True(FlowGraph.Parse(draft.Definition).TryValidate(out var errors));
        Assert.Empty(errors);
        var published = process.Publish(0);
        Assert.True(published.Version >= 1);
    }

    private static String Chain(Int32 approverId) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];
}
