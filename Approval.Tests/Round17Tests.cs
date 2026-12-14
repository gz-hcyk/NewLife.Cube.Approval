using Approval.Data;
using Approval.Data.Entities;
using Xunit;
using XCode.Membership;
using TaskStatus = Approval.Data.Entities.TaskStatus;

namespace Approval.Tests;

/// <summary>
/// 第 17 轮：退回补正与发起人终止。退回让单据回到同一实例的待补充，轮次加一后可重提；
/// 终止只能由发起人做，审批中、待补充、撤回后的草稿都可终止；发布前宿主校验钩子能拦下不合规定义。
/// </summary>
[Collection("approval")]
public class Round17Tests
{
    private const String Schema = """{"fields":[{"key":"studentUserId"},{"key":"reason"},{"key":"days"}]}""";

    public Round17Tests(ApprovalWorld world) => _ = world;

    /// <summary>会签节点上退回一人：实例进待补充、另一待办取消、历史记 return；重提沿用原实例并加一轮。</summary>
    [Fact]
    public void Return_moves_to_supplement_and_resubmit_reuses_same_instance()
    {
        var mark = Mark();
        var first = MakeUser("d17-ap1-" + mark, "审批人甲");
        var second = MakeUser("d17-ap2-" + mark, "审批人乙");
        var student = MakeUser("d17-stu-" + mark, "学生乙");
        var process = Publish(mark, "退回补正", AllChain(first.ID, second.ID));

        var inst = Start(process, student, "d17-i-" + mark);
        var pending = ApprovalTask.FindPending(inst.Id);
        Assert.Equal(2, pending.Count);
        var task = pending.Single(t => t.AssigneeId == first.ID);
        var other = pending.Single(t => t.AssigneeId == second.ID);

        var notified = new List<Int64>();
        void Watch(Int64 id) => notified.Add(id);
        ApprovalHost.InstanceChanged += Watch;
        ApprovalInstance returned;
        try
        {
            returned = ApprovalInstance.Return(task.Id, first.ID, "请补交证明", "d17-return-" + mark, inst.Version, "127.0.0.1");
        }
        finally
        {
            ApprovalHost.InstanceChanged -= Watch;
        }

        Assert.Equal(InstanceStatus.Supplement, returned.Status);
        Assert.Equal("", returned.CurrentNodes);
        Assert.Equal(DateTime.MinValue, returned.EndTime);
        Assert.Equal(TaskStatus.Returned, ApprovalTask.FindById(task.Id)!.Status);
        Assert.Equal(TaskStatus.Canceled, ApprovalTask.FindById(other.Id)!.Status);
        Assert.Empty(ApprovalTask.FindPending(inst.Id));
        var history = ApprovalHistory.FindAllByInstanceId(inst.Id).Single(h => h.Action == "return");
        Assert.Equal(first.ID, history.OperatorId);
        Assert.Contains("请补交证明", history.Comment!);
        Assert.Contains("已退回补正", history.Comment!);
        Assert.Equal((Int32)InstanceStatus.Running, history.FromStatus);
        Assert.Equal((Int32)InstanceStatus.Supplement, history.ToStatus);
        Assert.Equal(new[] { inst.Id }, notified);

        // 同一请求号只重放给原办理人：不再写历史，也不再通知宿主
        var replay = ApprovalInstance.Return(task.Id, first.ID, "请补交证明", "d17-return-" + mark, inst.Version, "127.0.0.1");
        Assert.Equal(inst.Id, replay.Id);
        Assert.Equal(InstanceStatus.Supplement, replay.Status);
        Assert.Single(ApprovalHistory.FindAllByInstanceId(inst.Id), h => h.Action == "return");

        // 已办包含已退回，发起人的草稿列表口径在服务端按 Draft/Supplement 过滤
        Assert.Contains(ApprovalTask.Done(first.ID), t => t.Id == task.Id && t.Status == TaskStatus.Returned);

        var current = ApprovalInstance.FindById(inst.Id)!;
        var resubmitted = ApprovalInstance.Resubmit(inst.Id, student.ID, null, "d17-resubmit-" + mark, current.Version, "127.0.0.1");
        Assert.Equal(inst.Id, resubmitted.Id);
        Assert.Equal(InstanceStatus.Running, resubmitted.Status);
        Assert.Equal(inst.Round + 1, resubmitted.Round);
        Assert.Equal(2, ApprovalTask.FindPending(resubmitted.Id).Count);
        var submit = ApprovalHistory.FindAllByInstanceId(inst.Id).Single(h => h.Action == "resubmit");
        Assert.Equal((Int32)InstanceStatus.Supplement, submit.FromStatus);
        Assert.Equal((Int32)InstanceStatus.Running, submit.ToStatus);
    }

    /// <summary>退回必须由审批待办的办理人本人发起，意见必填，抄送任务不能退回，版本过期拒绝。</summary>
    [Fact]
    public void Return_rejects_non_handler_empty_comment_cc_task_and_stale_version()
    {
        var mark = Mark();
        var approver = MakeUser("d17g-ap-" + mark, "审批人");
        var copied = MakeUser("d17g-cc-" + mark, "抄送人");
        var stranger = MakeUser("d17g-st-" + mark, "路人");
        var student = MakeUser("d17g-stu-" + mark, "学生乙");
        var process = Publish(mark + "g", "退回校验", ChainWithCc(approver.ID, copied.ID));

        var inst = Start(process, student, "d17g-i-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single(t => t.Kind == TaskKind.Approve);
        var cc = ApprovalTask.FindAll(ApprovalTask._.InstanceId == inst.Id & ApprovalTask._.Kind == TaskKind.Cc).Single();

        Throws(4001, () => ApprovalInstance.Return(task.Id, approver.ID, "", "d17g-c-" + mark, inst.Version, "127.0.0.1"));
        Throws(4031, () => ApprovalInstance.Return(task.Id, stranger.ID, "退回", "d17g-s-" + mark, inst.Version, "127.0.0.1"));
        Throws(4093, () => ApprovalInstance.Return(task.Id, approver.ID, "退回", "d17g-v-" + mark, inst.Version + 1, "127.0.0.1"));
        Throws(4091, () => ApprovalInstance.Return(cc.Id, copied.ID, "退回", "d17g-cc-" + mark, inst.Version, "127.0.0.1"));

        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(task.Id)!.Status);
        Assert.Equal(TaskStatus.Pending, ApprovalTask.FindById(cc.Id)!.Status);
        Assert.Equal(InstanceStatus.Running, ApprovalInstance.FindById(inst.Id)!.Status);
        Assert.DoesNotContain(ApprovalHistory.FindAllByInstanceId(inst.Id), h => h.Action == "return");
    }

    /// <summary>终止只能由发起人做；审批中、待补充、撤回后的草稿都能终止，终态不能再重提。</summary>
    [Fact]
    public void Cancel_terminates_running_supplement_and_draft_only_by_initiator()
    {
        var mark = Mark();
        var approver = MakeUser("d17c-ap-" + mark, "审批人");
        var student = MakeUser("d17c-stu-" + mark, "学生乙");
        var process = Publish(mark + "c", "发起人终止", Chain(approver.ID));

        // 审批中：非发起人 4031；发起人终止后待办取消
        var running = Start(process, student, "d17c-i1-" + mark);
        var task = ApprovalTask.FindPending(running.Id).Single();
        Throws(4031, () => ApprovalInstance.Cancel(running.Id, approver.ID, "越权", "d17c-x-" + mark, running.Version, "127.0.0.1"));
        var canceled = ApprovalInstance.Cancel(running.Id, student.ID, "不办了", "d17c-1-" + mark, running.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Canceled, canceled.Status);
        Assert.Equal(TaskStatus.Canceled, ApprovalTask.FindById(task.Id)!.Status);
        Assert.NotEqual(DateTime.MinValue, canceled.EndTime);
        var history = ApprovalHistory.FindAllByInstanceId(running.Id).Single(h => h.Action == "cancel");
        Assert.Equal(student.ID, history.OperatorId);
        Assert.Equal("不办了", history.Comment);
        Assert.Equal((Int32)InstanceStatus.Running, history.FromStatus);
        Assert.Equal((Int32)InstanceStatus.Canceled, history.ToStatus);

        // 重放只还给原操作者；同一请求号换个用户直接 4031
        var replay = ApprovalInstance.Cancel(running.Id, student.ID, "不办了", "d17c-1-" + mark, running.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Canceled, replay.Status);
        Assert.Single(ApprovalHistory.FindAllByInstanceId(running.Id), h => h.Action == "cancel");
        Throws(4031, () => ApprovalInstance.Cancel(running.Id, approver.ID, "不办了", "d17c-1-" + mark, 0, "127.0.0.1"));

        // 终态不能再重提
        Throws(4091, () => ApprovalInstance.Resubmit(running.Id, student.ID, null, "d17c-rs-" + mark, canceled.Version, "127.0.0.1"));

        // 待补充：退回后可直接终止
        var supplement = Start(process, student, "d17c-i2-" + mark);
        var supplementTask = ApprovalTask.FindPending(supplement.Id).Single();
        var returned = ApprovalInstance.Return(supplementTask.Id, approver.ID, "补材料", "d17c-ret-" + mark, supplement.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Supplement, returned.Status);
        var canceledSupplement = ApprovalInstance.Cancel(supplement.Id, student.ID, "不补了", "d17c-2-" + mark, returned.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Canceled, canceledSupplement.Status);
        Assert.Empty(ApprovalTask.FindPending(supplement.Id));

        // 撤回后的草稿：也能终止
        var draft = Start(process, student, "d17c-i3-" + mark);
        var withdrawn = ApprovalInstance.Withdraw(draft.Id, student.ID, "先撤回", "d17c-w-" + mark, draft.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Draft, withdrawn.Status);
        var canceledDraft = ApprovalInstance.Cancel(draft.Id, student.ID, "不要了", "d17c-3-" + mark, withdrawn.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Canceled, canceledDraft.Status);

        // 已通过：不允许终止
        var approved = Start(process, student, "d17c-i4-" + mark);
        var approvedTask = ApprovalTask.FindPending(approved.Id).Single();
        var done = ApprovalInstance.Agree(approvedTask.Id, approver.ID, "同意", "d17c-a-" + mark, approved.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Approved, done.Status);
        Throws(4091, () => ApprovalInstance.Cancel(approved.Id, student.ID, "反悔", "d17c-4-" + mark, done.Version, "127.0.0.1"));
    }

    /// <summary>已驳回是终态，不允许在原单上重提；撤回后的草稿仍可重提。</summary>
    [Fact]
    public void Resubmit_still_rejects_terminal_rejected()
    {
        var mark = Mark();
        var approver = MakeUser("d17r-ap-" + mark, "审批人");
        var student = MakeUser("d17r-stu-" + mark, "学生乙");
        var process = Publish(mark + "r", "重提边界", Chain(approver.ID));

        var inst = Start(process, student, "d17r-i-" + mark);
        var task = ApprovalTask.FindPending(inst.Id).Single();
        var rejected = ApprovalInstance.Reject(task.Id, approver.ID, "材料不全", "d17r-rej-" + mark, inst.Version, "127.0.0.1");
        Assert.Equal(InstanceStatus.Rejected, rejected.Status);
        Throws(4091, () => ApprovalInstance.Resubmit(inst.Id, student.ID, null, "d17r-rs1-" + mark, rejected.Version, "127.0.0.1"));

        var draft = Start(process, student, "d17r-i2-" + mark);
        var withdrawn = ApprovalInstance.Withdraw(draft.Id, student.ID, "先撤回", "d17r-w-" + mark, draft.Version, "127.0.0.1");
        var resubmitted = ApprovalInstance.Resubmit(draft.Id, student.ID, null, "d17r-rs2-" + mark, withdrawn.Version, "127.0.0.1");
        Assert.Equal(draft.Id, resubmitted.Id);
        Assert.Equal(InstanceStatus.Running, resubmitted.Status);
        Assert.Equal(draft.Round + 1, resubmitted.Round);
        Assert.Single(ApprovalTask.FindPending(resubmitted.Id));
    }

    /// <summary>宿主发布校验钩子：返回错误即 4221 且版本指针不动；取消订阅后正常发布。</summary>
    [Fact]
    public void Publish_validation_hook_can_reject_definition()
    {
        var mark = Mark();
        var approver = MakeUser("d17p-ap-" + mark, "审批人");
        var form = new ApprovalFormDefinition { Code = mark + "p-form", Name = "校验表单", Enable = true };
        form.Insert();
        form.SaveDraft(Schema);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "p", Name = "校验流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(Chain(approver.ID));

        var seen = 0;
        Func<ApprovalProcess, String, String?> handler = (target, definition) =>
        {
            seen++;
            Assert.Equal(process.Id, target.Id);
            Assert.Contains("\"nodes\"", definition);
            return "缺少平台强制节点";
        };
        ApprovalProcess.Validating += handler;
        try
        {
            var ex = Assert.Throws<ApprovalException>(() => process.Publish(0));
            Assert.Equal(4221, ex.Code);
            Assert.Contains("平台强制节点", ex.Message);
        }
        finally
        {
            ApprovalProcess.Validating -= handler;
        }

        Assert.Equal(1, seen);
        Assert.Equal(0, ApprovalProcess.FindById(process.Id)!.PublishedVersionId);
        Assert.DoesNotContain(
            ApprovalProcessVersion.FindAll(ApprovalProcessVersion._.ProcessId == process.Id),
            v => v.Status == VersionStatus.Published);

        var published = process.Publish(0);
        Assert.Equal(1, published.Version);
        Assert.Equal(published.Id, ApprovalProcess.FindById(process.Id)!.PublishedVersionId);
    }

    private static ApprovalInstance Start(ApprovalProcess process, User student, String requestId)
    {
        var data = "{\"studentUserId\":" + student.ID + ",\"reason\":\"回家\"}";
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

    private static String AllChain(params Int32[] approverIds) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"会签\",\"mode\":\"all\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + String.Join(",", approverIds) + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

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
        var role = Role.Add("第17轮-" + name, false, "切片");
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
