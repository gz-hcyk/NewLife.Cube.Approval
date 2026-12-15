using Approval.Data;
using Approval.Data.Entities;
using NewLife;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 20 轮：设计器审计日志。SaveDraft/Publish 落 Cube 内置 Membership.Log，
/// 分类「流程设计」，Remark 带节点/连线增删明细——删除的节点事后可核对。
/// </summary>
[Collection("approval")]
public class Round20Tests
{
    /// <summary>保存草稿时把结构变化写成审计：删节点要在 Remark 里点名（键 + 名称）。</summary>
    [Fact]
    public void SaveDraft_writes_audit_with_removed_nodes()
    {
        var mark = Mark();
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "审计表单", Enable = true };
        form.Insert();
        form.SaveDraft("""{"fields":[{"key":"studentUserId"},{"key":"reason"}]}""");
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "审计流程", FormId = form.Id, Enable = true };
        process.Insert();

        // v1：s → a1 → a2 → e（两个审批节点）
        process.SaveDraft(Chain(["a1", "a2"]));
        // v2：删掉中间的 a1（前端会自动续接 s→a2，这里模拟最终形态）
        process.SaveDraft(Chain(["a2"]));

        var logs = Log.Search("流程设计", "保存草稿", null, 0, DateTime.Now.AddMinutes(-5), DateTime.Now, "", null)
            .Cast<Log>()
            .Where(e => e.Remark?.Contains(mark + "-p") == true || e.LinkID == process.Id)
            .ToList();
        // SQLite 测试库的 Membership.Log 与生产同库，按 LinkID 定位草稿行
        var draft = ApprovalProcessVersion.FindByProcessIdAndVersion(process.Id, 0)!;
        var row = logs.FirstOrDefault(e => e.LinkID == draft.Id && e.Action == "保存草稿" && e.Remark!.Contains("删节点"));
        Assert.NotNull(row);
        Assert.Contains("a1", row!.Remark);
        // 改名不改键的提示也在（a2 从「审批2」改名成了「审批1」）
        Assert.Contains("改节点名", row.Remark);
        // 删掉的连线也被点名
        Assert.Contains("删连线 s→a1", row.Remark);
    }

    /// <summary>发布也落审计，且在事务提交后（发布失败不写成功日志）。</summary>
    [Fact]
    public void Publish_writes_audit_after_commit()
    {
        var mark = Mark();
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "发布审计表单", Enable = true };
        form.Insert();
        form.SaveDraft("""{"fields":[{"key":"studentUserId"},{"key":"reason"}]}""");
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "发布审计流程", FormId = form.Id, Enable = true };
        process.Insert();

        process.SaveDraft(Chain(["a1"]));
        var published = process.Publish(0);
        Assert.True(published.Version >= 1);

        var row = Log.Search("流程设计", "发布", null, 0, DateTime.Now.AddMinutes(-5), DateTime.Now, "", null)
            .Cast<Log>()
            .FirstOrDefault(e => e.LinkID == published.Id);
        Assert.NotNull(row);
        Assert.Contains("v1", row!.Remark);
    }

    /// <summary>审计失败不阻断保存：Remark 不可能触发（同库），这里至少验证无异常路径——保存仍成功返回草稿。</summary>
    [Fact]
    public void SaveDraft_still_works_when_no_change()
    {
        var mark = Mark();
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "无变化表单", Enable = true };
        form.Insert();
        form.SaveDraft("""{"fields":[{"key":"studentUserId"},{"key":"reason"}]}""");
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "无变化流程", FormId = form.Id, Enable = true };
        process.Insert();

        var first = process.SaveDraft(Chain(["a1"]));
        var second = process.SaveDraft(Chain(["a1"]));
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(0, second.Version);
    }

    private static String Chain(String[] approvers) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        string.Join(",", approvers.Select((key, index) =>
            $"{{\"key\":\"{key}\",\"type\":\"approve\",\"name\":\"审批{index + 1}\",\"mode\":\"any\",\"assignee\":{{\"type\":\"user\",\"userIds\":[1]}}}}")) +
        ",{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[" +
        "{\"key\":\"e1\",\"from\":\"s\",\"to\":\"" + (approvers.Length > 0 ? approvers[0] : "e") + "\"}," +
        string.Join(",", approvers.Select((key, index) =>
            approvers.Length > index + 1
                ? $"{{\"key\":\"m{index + 1}\",\"from\":\"{key}\",\"to\":\"{approvers[index + 1]}\"}}"
                : $"{{\"key\":\"m{index + 1}\",\"from\":\"{key}\",\"to\":\"e\"}}")) +
        "]}";

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];
}
