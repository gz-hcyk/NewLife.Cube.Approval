using Approval.Data;
using Approval.Data.Entities;
using NewLife.Cube.Entity;
using Xunit;
using XCode.Membership;
using TaskStatus = Approval.Data.Entities.TaskStatus;

namespace Approval.Tests;

/// <summary>
/// 第 16 轮：审计修复的回归门禁。抄送任务不能被同意/驳回/转办，代办只放行同意与驳回，
/// choose- 前缀请求号入口即拒，代办抄送可标已阅，代办视角的表单脱敏与参与人判定。
/// </summary>
[Collection("approval")]
public class Round16Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"reason"},{"key":"days"}]}""";

    public Round16Tests(ApprovalWorld world) => _ = world;

    /// <summary>抄送接收人对自己拿到的 Kind=Cc 任务调同意、驳回、转办都被 4091 拒绝，单据不受影响。</summary>
    [Fact]
    public void Cc_task_cannot_be_agreed_rejected_or_transferred()
    {
        var mark = Mark();
        var approver = MakeUser("d16-ap-" + mark, "审批人");
        var copied = MakeUser("d16-cc-" + mark, "抄送人");
        var student = MakeUser("d16-stu-" + mark, "学生乙");
        var other = MakeUser("d16-o-" + mark, "路人");
        var process = Publish(mark, "抄送边界", ChainWithCc(approver.ID, copied.ID));

        var inst = Start(process, student, "d16-i-" + mark);
        var cc = ApprovalTask.FindAll(ApprovalTask._.InstanceId == inst.Id & ApprovalTask._.Kind == TaskKind.Cc).Single();
        Assert.Equal(copied.ID, cc.AssigneeId);

        Throws(4091, () => ApprovalInstance.Agree(cc.Id, copied.ID, "同意", "d16-a-" + mark, inst.Version, "127.0.0.1"));
        Throws(4091, () => ApprovalInstance.Reject(cc.Id, copied.ID, "不行", "d16-r-" + mark, inst.Version, "127.0.0.1"));
        Throws(4091, () => ApprovalInstance.Transfer(cc.Id, copied.ID, other.ID, "转走", "d16-t-" + mark, inst.Version, "127.0.0.1"));

        // 抄送任务原样待处理，实例照常审批
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(cc.Id)!.Status);
        var approve = ApprovalTask.FindPending(inst.Id).Single();
        var done = ApprovalInstance.Agree(approve.Id, approver.ID, "同意", "d16-ok-" + mark, inst.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Approved, done.Status);
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(cc.Id)!.Status);
    }

    /// <summary>代办只放行同意与驳回：代理人转办、加签都按 4031 拒绝；代办可以标已阅代办的抄送。</summary>
    [Fact]
    public void Agent_can_only_agree_or_reject()
    {
        var mark = Mark();
        var approver = MakeUser("d16g-ap-" + mark, "原审批人");
        var agent = MakeUser("d16g-ag-" + mark, "代理人");
        var student = MakeUser("d16g-stu-" + mark, "学生乙");
        var other = MakeUser("d16g-o-" + mark, "接任人");
        var process = Publish(mark + "g", "代办边界", ChainWithCc(approver.ID, approver.ID));

        ApprovalAgent.Add(approver.ID, agent.ID, -1, DateTime.MinValue, new List<(AgentScope, Int32)>(), null, null);
        var inst = Start(process, student, "d16g-i-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        Assert.Contains(ApprovalTask.Inbox(agent.ID), t => t.Id == task.Id);

        Throws(4031, () => ApprovalInstance.Transfer(task.Id, agent.ID, other.ID, "转走", "d16g-t-" + mark, inst.Version, "127.0.0.1"));
        Throws(4031, () => ApprovalInstance.AddSign(task.Id, agent.ID, other.ID, "加签", "d16g-s-" + mark, inst.Version, "127.0.0.1"));
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(task.Id)!.Status);

        // 代办同意放行，随后代办人把委托人的抄送标已阅
        var done = ApprovalInstance.Agree(task.Id, agent.ID, "同意", "d16g-ok-" + mark, inst.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Approved, done.Status);
        var cc = ApprovalTask.CcInbox(approver.ID).Single();
        Assert.Contains(ApprovalTask.CcInbox(agent.ID), t => t.Id == cc.Id);
        ApprovalInstance.Read(cc.Id, agent.ID, "d16g-read-" + mark, "127.0.0.1");
        Assert.Equal(TaskStatus.Read, ApprovalTask.FindById(cc.Id)!.Status);
        var read = ApprovalHistory.FindAllByInstanceId(inst.Id).Single(h => h.Action == "read");
        Assert.Equal(agent.ID, read.OperatorId);
        Assert.Contains("代", read.Comment!);
    }

    /// <summary>choose- 是系统保留前缀：发起与办理入口一律 4001，不进入重放判定。</summary>
    [Fact]
    public void Reserved_choose_prefix_rejected_upfront()
    {
        var mark = Mark();
        var approver = MakeUser("d16p-ap-" + mark, "审批人");
        var student = MakeUser("d16p-stu-" + mark, "学生乙");
        var process = Publish(mark + "p", "前缀流程", Chain(approver.ID));

        var args = new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = "{\"studentUserId\":" + student.ID + ",\"reason\":\"回家\"}",
            RequestId = "choose-1-a",
        };
        Throws(4001, () => ApprovalInstance.Start(args));
        Assert.Empty(ApprovalInstance.FindAll(ApprovalInstance._.ProcessId == process.Id));

        var inst = Start(process, student, "d16p-i-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        Throws(4001, () => ApprovalInstance.Agree(task.Id, approver.ID, "同意", "choose-1-x", inst.Version, "127.0.0.1"));
        Throws(4001, () => ApprovalInstance.Read(task.Id, approver.ID, "choose-1-c", "127.0.0.1"));
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(task.Id)!.Status);
    }

    /// <summary>代理人与办理人同一视角：参与人判定放行，表单脱敏按被代理任务所在节点计算，隐藏字段不外泄。</summary>
    [Fact]
    public void Agent_is_participant_and_gets_redacted_form()
    {
        var mark = Mark();
        var approver = MakeUser("d16h-ap-" + mark, "审批人");
        var agent = MakeUser("d16h-ag-" + mark, "代理人");
        var student = MakeUser("d16h-stu-" + mark, "学生乙");
        var stranger = MakeUser("d16h-st-" + mark, "无关人");

        var form = new ApprovalFormDefinition { Code = mark + "h-form", Name = "脱敏表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "h", Name = "脱敏流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(
            "{\"nodes\":[" +
            "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\",\"fields\":[{\"key\":\"reason\",\"access\":\"editable\"},{\"key\":\"days\",\"access\":\"editable\"}]}," +
            "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approver.ID + "]}," +
            "\"fields\":[{\"key\":\"days\",\"access\":\"hidden\"},{\"key\":\"reason\",\"access\":\"readonly\"}]}," +
            "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
            "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}");
        process.Publish(0);

        ApprovalAgent.Add(approver.ID, agent.ID, -1, DateTime.MinValue, new List<(AgentScope, Int32)>(), null, null);
        var inst = Start(process, student, "d16h-i-" + mark, 5);
        var raw = ApprovalFormData.FindById(inst.Id)!.Data;
        Assert.Contains("\"days\"", raw);

        // 代理人是参与人（能打开详情），无关人不是
        Assert.True(ApprovalAccess.IsParticipant(agent, inst));
        Assert.False(ApprovalAccess.IsParticipant(stranger, inst));

        // 代理人视角与被代理的审批人一致：审批节点隐藏的天数被去掉；发起人（开始节点可编辑）看得到
        var agentView = ApprovalAccess.RedactForm(agent, inst, raw, null);
        Assert.DoesNotContain("\"days\"", agentView);
        Assert.Contains("\"reason\"", agentView);
        Assert.Contains("\"days\"", ApprovalAccess.RedactForm(student, inst, raw, null));
    }

    /// <summary>加签任务转办后仍是加签身份：接任人不能嵌套再加签。</summary>
    [Fact]
    public void Transferred_addsign_task_still_cannot_add_sign()
    {
        var mark = Mark();
        var approver = MakeUser("d16s-ap-" + mark, "审批人");
        var extra = MakeUser("d16s-x-" + mark, "加签人");
        var next = MakeUser("d16s-n-" + mark, "接任人");
        var student = MakeUser("d16s-stu-" + mark, "学生乙");
        var process = Publish(mark + "s", "加签流转", Chain(approver.ID));

        var inst = Start(process, student, "d16s-i-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        ApprovalInstance.AddSign(task.Id, approver.ID, extra.ID, "请再看", "d16s-add-" + mark, inst.Version, "127.0.0.1");
        var added = ApprovalTask.Inbox(extra.ID).Single(t => t.InstanceId == inst.Id);

        // 加签人把任务转办出去：新任务仍保持加签来源，接任人不能再加签（版本每次办理 +1，这里取最新值）
        var current = ApprovalInstance.FindById(inst.Id)!;
        ApprovalInstance.Transfer(added.Id, extra.ID, next.ID, "转给下一棒", "d16s-tr-" + mark, current.Version, "127.0.0.1");
        var handed = ApprovalTask.Inbox(next.ID).Single(t => t.InstanceId == inst.Id);
        Assert.Equal(TaskSource.AddSign, handed.Source);
        current = ApprovalInstance.FindById(inst.Id)!;
        Throws(4091, () => ApprovalInstance.AddSign(handed.Id, next.ID, extra.ID, "再加", "d16s-again-" + mark, current.Version, "127.0.0.1"));
    }

    /// <summary>停用用户的存活会话不能再办理：同意、撤回都按 4221 拒绝。</summary>
    [Fact]
    public void Disabled_operator_cannot_handle()
    {
        var mark = Mark();
        var approver = MakeUser("d16d-ap-" + mark, "审批人");
        var student = MakeUser("d16d-stu-" + mark, "学生乙");
        var process = Publish(mark + "d", "停用流程", Chain(approver.ID));

        var inst = Start(process, student, "d16d-i-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        approver.Enable = false;
        approver.Update();

        Throws(4221, () => ApprovalInstance.Agree(task.Id, approver.ID, "同意", "d16d-a-" + mark, inst.Version, "127.0.0.1"));
        student.Enable = false;
        student.Update();
        Throws(4221, () => ApprovalInstance.Withdraw(inst.Id, student.ID, "撤", "d16d-w-" + mark, inst.Version, "127.0.0.1"));
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(task.Id)!.Status);
    }

    private static ApprovalInstance Start(ApprovalProcess process, User student, String requestId, Int32? days = null)
    {
        var data = "{\"studentUserId\":" + student.ID + ",\"reason\":\"回家\"" + (days != null ? ",\"days\":" + days : "") + "}";
        return ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = data,
            RequestId = requestId,
        });
    }

    private static ApprovalProcess Publish(String mark, String name, String definition)
    {
        var form = new ApprovalFormDefinition { Code = mark + "-form", Name = name + "表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark, Name = name, FormId = form.Id, Enable = true };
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

    private static String ChainWithCc(Int32 approverId, Int32 ccUserId) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"c\",\"type\":\"cc\",\"name\":\"抄送\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + ccUserId + "]}}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"c\"},{\"key\":\"e2\",\"from\":\"c\",\"to\":\"a\"},{\"key\":\"e3\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static User MakeUser(String name, String display)
    {
        var role = Role.Add("第16轮-" + name, false, "切片");
        var user = User.Add(name, "pass1234", role.ID, display);
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];

    private static void Throws(Int32 code, Action action)
    {
        var ex = Assert.Throws<ApprovalException>(action);
        Assert.Equal(code, ex.Code);
    }
}
