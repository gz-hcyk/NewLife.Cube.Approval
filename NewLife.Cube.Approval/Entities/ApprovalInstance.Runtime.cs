using System.Text.Json;
using System.Text.Json.Nodes;
using Approval.Data;
using NewLife;
using XCode;
using XCode.Membership;

namespace Approval.Data.Entities;

/// <summary>审批运行时。发起、同意、驳回和办理人解析都在实例上。</summary>
public partial class ApprovalInstance
{
    /// <summary>本人发起或代发起，进入同一条已发布流程。</summary>
    public static ApprovalInstance Start(StartArgs args)
    {
        EnsureRequestId(args.RequestId);
        var existed = ApprovalHistory.FindAllByRequestId(args.RequestId);
        if (existed.Count > 0)
        {
            // 只重放给当初写下这条历史的人。网关请求号 choose-轮次-节点可以猜到，不能据此把别人的单据还出去。
            var mine = existed.FirstOrDefault(row => row.OperatorId == args.OperatorUserId);
            if (mine == null) throw new ApprovalException(4031, "无权重放该请求");
            var old = FindById(mine.InstanceId);
            if (old != null) return old;
        }

        var process = ApprovalProcess.FindById(args.ProcessId)
            ?? throw new ApprovalException(4041, "流程不存在");
        EnsureTenant(process);
        if (!process.Enable || process.PublishedVersionId <= 0)
            throw new ApprovalException(4091, "流程未启用或尚未发布");
        var version = ApprovalProcessVersion.FindById(process.PublishedVersionId)
            ?? throw new ApprovalException(4041, "已发布的流程版本不存在");
        if (version.Status != VersionStatus.Published)
            throw new ApprovalException(4091, "流程版本不是已发布状态");

        var op = User.FindByID(args.OperatorUserId)
            ?? throw new ApprovalException(4041, "当前用户不存在");
        if (!op.Enable) throw new ApprovalException(4031, "当前用户已停用");

        User subject;
        User? proxy = null;
        if (!args.Proxy)
        {
            subject = op;
        }
        else
        {
            if (args.SubjectUserId <= 0) throw new ApprovalException(4001, "代发起必须选择学生");
            if (args.SubjectUserId == op.ID) throw new ApprovalException(4001, "代发起不能选择自己");
            subject = User.FindByID(args.SubjectUserId)
                ?? throw new ApprovalException(4041, "学生不存在");
            if (!subject.Enable) throw new ApprovalException(4221, "学生已停用");
            proxy = op;
        }

        var nodes = ApprovalNode.FindAllByProcessVersionId(version.Id).OrderBy(e => e.Sort).ToList();
        var transitions = ApprovalTransition.FindAllByProcessVersionId(version.Id);
        if (nodes.Count == 0) throw new ApprovalException(4222, "已发布流程没有节点");
        var needsCounselor = nodes.Any(e => e.AssigneeType == "subjectCounselor");
        var graph = FlowGraph.Parse(version.Definition);
        var schema = SchemaOf(version.FormVersionId);
        var posted = FieldRules.ParseObject(args.Data);
        var startNode = graph.Nodes.FirstOrDefault(e => e.Type == "start")
            ?? throw new ApprovalException(4222, "流程没有开始节点");
        var startRules = FieldRules.ForNode(graph, startNode.Key);
        // 第 22 轮：先做表达式求值，计算字段由服务端回填；客户端提交的计算值不采信
        var startContext = FormContext.ForStart(op, subject.ID);
        var preEval = FormRuntime.Apply(schema, posted, startContext);
        FieldRules.DropComputed(posted, preEval);
        FieldRules.GuardStart(posted, startRules, FormSchema.Keys(schema), preEval);
        // 先归一化（学生/辅导员由服务端回填），再按字段定义做必填与类型校验，避免服务端自己填的键被判缺失
        var data = NormalizeForm(posted.ToJsonString(), args.Proxy, subject.ID, out var counselorId);
        // 归一化可能改变表达式输入（学生/辅导员），重新求值后做校验
        FieldRules.ValidateStart(schema, data, startRules, startContext);
        AttachPicks(data, args.AssigneePicks);
        if (needsCounselor)
        {
            var counselor = counselorId > 0 ? User.FindByID(counselorId) : null;
            if (counselor == null || !counselor.Enable)
                throw new ApprovalException(4223, "该生辅导员没有可用用户");
        }

        var dept = Department.FindByID(op.DepartmentID);
        var now = DateTime.Now;
        var subjectName = Display(subject);
        var proxyName = proxy == null ? null : Display(proxy);
        var title = proxy == null
            ? $"{subjectName}的{process.Name}"
            : $"{proxyName}代{subjectName}发起的{process.Name}";
        if (title.Length > 200) title = title[..200];

        ApprovalFieldValue.EnsureReady();
        ApprovalInstance? created = null;
        Run(() =>
        {
            // 事务内复查一次同请求号。外层的查重在事务外，两个并发同号请求可能都查空后各自建单
            var again = ApprovalHistory.FindAllByRequestId(args.RequestId);
            if (again.Count > 0)
            {
                var mine = again.FirstOrDefault(row => row.OperatorId == args.OperatorUserId);
                if (mine == null) throw new ApprovalException(4031, "无权重放该请求");
                created = FindById(mine.InstanceId);
                return;
            }

            var inst = new ApprovalInstance
            {
                No = NextNo(now),
                Title = title,
                ProcessId = process.Id,
                ProcessVersionId = version.Id,
                FormVersionId = version.FormVersionId,
                ProcessName = process.Name,
                CategoryId = process.CategoryId,
                UserId = op.ID,
                DepartmentId = op.DepartmentID,
                DepartmentName = dept?.Name,
                SubjectUserId = subject.ID,
                ProxyUserId = proxy?.ID ?? 0,
                CounselorUserId = counselorId,
                Status = InstanceStatus.Running,
                Round = 1,
                StartTime = now,
                LastActionTime = now,
                Version = 1,
            };
            inst.Insert();

            var body = data.ToJsonString();
            new ApprovalFormData
            {
                Id = inst.Id,
                FormVersionId = version.FormVersionId,
                Data = body,
                DataSize = System.Text.Encoding.UTF8.GetByteCount(body),
                UpdateUserID = op.ID,
                UpdateTime = now,
            }.Insert();
            ApprovalFieldValue.Rebuild(inst.Id, version.FormVersionId, body);

            WriteHistory(inst, null, null, proxy == null ? "submit" : "submit", proxy == null ? "提交" : "代发起",
                proxy == null ? null : $"代发起人：{proxyName}，业务主体：{subjectName}",
                InstanceStatus.Draft, InstanceStatus.Running, args.RequestId, args.ClientIp, op, now);

            var start = nodes.FirstOrDefault(e => e.NodeType == "start")
                ?? throw new ApprovalException(4222, "流程没有开始节点");
            Enter(inst, start, nodes, transitions, now);
            inst.Update();
            created = inst;
        });

        return FindById(created!.Id) ?? created;
    }

    /// <summary>同意。或签一人即可；会签要全员同意；依次同意后才产生下一人。</summary>
    public static ApprovalInstance Agree(Int64 taskId, Int32 operatorUserId, String? comment, String requestId, Int32 instanceVersion, String? clientIp, String? data = null)
    {
        EnsureRequestId(requestId);
        ApprovalFieldValue.EnsureReady();
        ApprovalInstance? result = null;
        ApprovalTask? delegated = null;
        Run(() =>
        {
            var task = ApprovalTask.FindById(taskId) ?? throw new ApprovalException(4041, "任务不存在");
            var inst = FindById(task.InstanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(task);
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayAgree)
            {
                result = replayAgree;
                return;
            }

            EnsureHandle(task, inst, operatorUserId, instanceVersion);
            if (task.Kind != TaskKind.Approve) throw new ApprovalException(4091, "只有审批任务可以同意");
            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            ApplyHandleData(inst, task.NodeKey, data, now, op);
            var claimed = ApprovalTask.Update(
                ["Status", "HandleTime", "Comment", "UpdateTime"],
                [TaskStatus.Agreed, now, comment ?? "", now],
                ["Id", "Status"],
                [task.Id, TaskStatus.Pending]);
            if (claimed != 1) throw new ApprovalException(4092, "该任务已由他人处理");

            ClearTaskCache();
            var nodes = ApprovalNode.FindAllByProcessVersionId(inst.ProcessVersionId);
            var transitions = ApprovalTransition.FindAllByProcessVersionId(inst.ProcessVersionId);
            var node = nodes.First(e => e.NodeKey == task.NodeKey);
            var before = inst.Status;
            CompleteAfterAgree(inst, task, node, nodes, transitions, now);
            inst.LastActionTime = now;
            inst.Update();
            if (task.AssigneeId != op.ID) delegated = task;
            WriteHistory(inst, task, node, "agree", "同意", MarkAgent(comment, task, op),
                before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        // 跨库写不可随本事务回滚的动作放在提交之后：先扣委托次数，再通知业务宿主
        if (delegated != null) ConsumeQuietly(delegated, operatorUserId);
        ApprovalHost.Notify(result!.Id);
        return FindById(result!.Id) ?? result;
    }

    /// <summary>驳回给发起人。发起人在代发起时是代发人。</summary>
    public static ApprovalInstance Reject(Int64 taskId, Int32 operatorUserId, String? comment, String requestId, Int32 instanceVersion, String? clientIp, String? data = null)
    {
        EnsureRequestId(requestId);
        if (comment.IsNullOrEmpty()) throw new ApprovalException(4001, "驳回意见必填");
        ApprovalFieldValue.EnsureReady();
        ApprovalInstance? result = null;
        ApprovalTask? delegated = null;
        Run(() =>
        {
            var task = ApprovalTask.FindById(taskId) ?? throw new ApprovalException(4041, "任务不存在");
            var inst = FindById(task.InstanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(task);
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayReject)
            {
                result = replayReject;
                return;
            }

            EnsureHandle(task, inst, operatorUserId, instanceVersion);
            if (task.Kind != TaskKind.Approve) throw new ApprovalException(4091, "只有审批任务可以驳回");
            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            ApplyHandleData(inst, task.NodeKey, data, now, op);
            var claimed = ApprovalTask.Update(
                ["Status", "HandleTime", "Comment", "UpdateTime"],
                [TaskStatus.Rejected, now, comment, now],
                ["Id", "Status"],
                [task.Id, TaskStatus.Pending]);
            if (claimed != 1) throw new ApprovalException(4092, "该任务已由他人处理");

            ClearTaskCache();
            CancelPending(inst.Id, task.Id, "单据已驳回", now);

            var before = inst.Status;
            inst.Status = InstanceStatus.Rejected;
            inst.CurrentNodes = "";
            inst.EndTime = now;
            inst.LastActionTime = now;
            inst.Update();
            var node = ApprovalNode.FindAllByProcessVersionId(inst.ProcessVersionId).FirstOrDefault(e => e.NodeKey == task.NodeKey);
            if (task.AssigneeId != op.ID) delegated = task;
            var note = $"已退回发起人：{UserDisplay.Name(inst.UserId)}。{MarkAgent(comment, task, op)}";
            WriteHistory(inst, task, node, "reject", "驳回", note, before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        // 跨库写不可随本事务回滚的动作放在提交之后：先扣委托次数，再通知业务宿主
        if (delegated != null) ConsumeQuietly(delegated, operatorUserId);
        ApprovalHost.Notify(result!.Id);
        return FindById(result!.Id) ?? result;
    }

    /// <summary>
    /// 退回补正。审批人把单据退回发起人补充材料，本轮待办全部取消；
    /// 发起人可在同一实例上重新提交，轮次加一，不新建平行单。
    /// </summary>
    public static ApprovalInstance Return(Int64 taskId, Int32 operatorUserId, String? comment, String requestId, Int32 instanceVersion, String? clientIp, String? data = null)
    {
        EnsureRequestId(requestId);
        if (comment.IsNullOrEmpty()) throw new ApprovalException(4001, "退回意见必填");
        ApprovalFieldValue.EnsureReady();
        ApprovalInstance? result = null;
        ApprovalTask? delegated = null;
        Run(() =>
        {
            var task = ApprovalTask.FindById(taskId) ?? throw new ApprovalException(4041, "任务不存在");
            var inst = FindById(task.InstanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(task);
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayReturn)
            {
                result = replayReturn;
                return;
            }

            EnsureHandle(task, inst, operatorUserId, instanceVersion);
            if (task.Kind != TaskKind.Approve) throw new ApprovalException(4091, "只有审批任务可以退回补正");
            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            ApplyHandleData(inst, task.NodeKey, data, now, op);
            var claimed = ApprovalTask.Update(
                ["Status", "HandleTime", "Comment", "UpdateTime"],
                [TaskStatus.Returned, now, comment, now],
                ["Id", "Status"],
                [task.Id, TaskStatus.Pending]);
            if (claimed != 1) throw new ApprovalException(4092, "该任务已由他人处理");

            ClearTaskCache();
            CancelPending(inst.Id, 0, "单据已退回补正", now);

            var before = inst.Status;
            inst.Status = InstanceStatus.Supplement;
            inst.CurrentNodes = "";
            inst.EndTime = DateTime.MinValue;
            inst.LastActionTime = now;
            inst.Update();
            var node = ApprovalNode.FindAllByProcessVersionId(inst.ProcessVersionId).FirstOrDefault(e => e.NodeKey == task.NodeKey);
            if (task.AssigneeId != op.ID) delegated = task;
            var note = $"已退回补正：{UserDisplay.Name(inst.UserId)}。{MarkAgent(comment, task, op)}";
            WriteHistory(inst, task, node, "return", "退回补正", note, before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        // 跨库写不可随本事务回滚的动作放在提交之后：先扣委托次数，再通知业务宿主
        if (delegated != null) ConsumeQuietly(delegated, operatorUserId);
        ApprovalHost.Notify(result!.Id);
        return FindById(result!.Id) ?? result;
    }

    /// <summary>转办给另一名启用用户。原待办变为已转办，接任人收到同一节点的新待办。</summary>
    public static ApprovalInstance Transfer(Int64 taskId, Int32 operatorUserId, Int32 targetUserId, String? comment, String requestId, Int32 instanceVersion, String? clientIp)
    {
        EnsureRequestId(requestId);
        if (targetUserId <= 0) throw new ApprovalException(4001, "请选择转办对象");
        if (targetUserId == operatorUserId) throw new ApprovalException(4001, "不能转办给自己");
        ApprovalInstance? result = null;
        Run(() =>
        {
            var task = ApprovalTask.FindById(taskId) ?? throw new ApprovalException(4041, "任务不存在");
            var inst = FindById(task.InstanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(task);
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayTransfer)
            {
                result = replayTransfer;
                return;
            }

            EnsureHandle(task, inst, operatorUserId, instanceVersion);
            if (task.Kind != TaskKind.Approve) throw new ApprovalException(4091, "只有审批任务可以转办");
            // 转办改的是任务归属，必须由归属人本人操作；代办只允许同意和驳回
            if (task.AssigneeId != operatorUserId) throw new ApprovalException(4031, "转办必须由任务归属人本人操作");
            var target = User.FindByID(targetUserId) ?? throw new ApprovalException(4041, "转办对象不存在");
            if (!target.Enable) throw new ApprovalException(4221, "转办对象已停用");
            if (PendingOnNode(inst, task).Any(t => t.AssigneeId == target.ID))
                throw new ApprovalException(4001, "该用户已是当前节点的处理人");

            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            var claimed = ApprovalTask.Update(
                ["Status", "HandleTime", "Comment", "UpdateTime"],
                [TaskStatus.Transferred, now, comment ?? "", now],
                ["Id", "Status"],
                [task.Id, TaskStatus.Pending]);
            if (claimed != 1) throw new ApprovalException(4092, "该任务已由他人处理");

            ClearTaskCache();
            var node = ApprovalNode.FindAllByProcessVersionId(inst.ProcessVersionId).First(e => e.NodeKey == task.NodeKey);
            // 加签任务转办后仍保持加签来源，嵌套加签限制和或签的加签等待判定才不会漏
            var source = task.Source == TaskSource.AddSign ? TaskSource.AddSign : TaskSource.Transfer;
            CreateTask(inst, node, target, task.Mode, task.Seq, source, TaskKind.Approve, now);
            var before = inst.Status;
            inst.LastActionTime = now;
            inst.Update();
            WriteHistory(inst, task, node, "transfer", "转办", $"转给{Display(target)}。{comment}", before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        return FindById(result!.Id) ?? result;
    }

    /// <summary>撤回。默认只允许本轮还没有同意、驳回、转办或加签。代发起时只有发起人（代发人）可以撤。</summary>
    public static ApprovalInstance Withdraw(Int64 instanceId, Int32 operatorUserId, String? reason, String requestId, Int32 instanceVersion, String? clientIp)
    {
        EnsureRequestId(requestId);
        ApprovalInstance? result = null;
        Run(() =>
        {
            var inst = FindById(instanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayWithdraw)
            {
                result = replayWithdraw;
                return;
            }

            if (inst.UserId != operatorUserId) throw new ApprovalException(4031, "只有发起人可以撤回");
            if (inst.Status != InstanceStatus.Running) throw new ApprovalException(4091, "当前状态不允许撤回");
            if (instanceVersion > 0 && inst.Version != instanceVersion)
                throw new ApprovalException(4093, "单据已变化，请刷新后重试");
            var handled = ApprovalHistory.FindAllByInstanceId(inst.Id)
                .Any(h => h.Round == inst.Round && h.Action is "agree" or "reject" or "transfer" or "addSign");
            if (handled) throw new ApprovalException(4091, "已有人处理，不能撤回");

            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            CancelPending(inst.Id, 0, "发起人已撤回", now);

            var before = inst.Status;
            inst.Status = InstanceStatus.Draft;
            inst.CurrentNodes = "";
            inst.LastActionTime = now;
            inst.Update();
            WriteHistory(inst, null, null, "withdraw", "撤回", reason, before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        ApprovalHost.Notify(result!.Id);
        return FindById(result!.Id) ?? result;
    }

    /// <summary>
    /// 发起人终止。撤回后的草稿、审批中、待补充都可以终止，单据进入已终止；
    /// 本轮待办全部取消。代发起时只有发起人（代发人）可以终止。
    /// </summary>
    public static ApprovalInstance Cancel(Int64 instanceId, Int32 operatorUserId, String? reason, String requestId, Int32 instanceVersion, String? clientIp)
    {
        EnsureRequestId(requestId);
        ApprovalInstance? result = null;
        Run(() =>
        {
            var inst = FindById(instanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayCancel)
            {
                result = replayCancel;
                return;
            }

            if (inst.UserId != operatorUserId) throw new ApprovalException(4031, "只有发起人可以终止");
            if (inst.Status is not (InstanceStatus.Draft or InstanceStatus.Running or InstanceStatus.Supplement))
                throw new ApprovalException(4091, "当前状态不允许终止");
            if (instanceVersion > 0 && inst.Version != instanceVersion)
                throw new ApprovalException(4093, "单据已变化，请刷新后重试");

            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            CancelPending(inst.Id, 0, "发起人已终止", now);

            var before = inst.Status;
            inst.Status = InstanceStatus.Canceled;
            inst.CurrentNodes = "";
            inst.EndTime = now;
            inst.LastActionTime = now;
            inst.Update();
            WriteHistory(inst, null, null, "cancel", "终止", reason, before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        ApprovalHost.Notify(result!.Id);
        return FindById(result!.Id) ?? result;
    }

    /// <summary>
    /// 撤回或退回补正后的重新提交。轮次加一，仍走这张单当初绑定的流程版本，不跟随后来发布的新版本。
    /// 代发起时只有发起人可以重提，学生字段仍必须是业务主体。
    /// </summary>
    public static ApprovalInstance Resubmit(Int64 instanceId, Int32 operatorUserId, String? data, String requestId, Int32 instanceVersion, String? clientIp, String? assigneePicks = null)
    {
        if (requestId.IsNullOrEmpty()) throw new ApprovalException(4001, "缺少请求号");
        ApprovalFieldValue.EnsureReady();
        ApprovalInstance? result = null;
        Run(() =>
        {
            var inst = FindById(instanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayResubmit)
            {
                result = replayResubmit;
                return;
            }

            if (inst.UserId != operatorUserId) throw new ApprovalException(4031, "只有发起人可以重新提交");
            if (inst.Status != InstanceStatus.Draft && inst.Status != InstanceStatus.Supplement)
                throw new ApprovalException(4091, "只有撤回或退回补正的单据可以重新提交");
            if (instanceVersion > 0 && inst.Version != instanceVersion)
                throw new ApprovalException(4093, "单据已变化，请刷新后重试");

            var version = ApprovalProcessVersion.FindById(inst.ProcessVersionId)
                ?? throw new ApprovalException(4041, "流程版本不存在");
            var nodes = ApprovalNode.FindAllByProcessVersionId(version.Id).OrderBy(e => e.Sort).ToList();
            var transitions = ApprovalTransition.FindAllByProcessVersionId(version.Id);
            if (nodes.Count == 0) throw new ApprovalException(4222, "已发布流程没有节点");

            var graph = FlowGraph.Parse(version.Definition);
            var schema = SchemaOf(inst.FormVersionId);
            var startNode = graph.Nodes.FirstOrDefault(e => e.Type == "start")
                ?? throw new ApprovalException(4222, "流程没有开始节点");
            var current = FieldRules.ParseObject(ApprovalFormData.FindById(inst.Id)?.Data);
            var posted = data.IsNullOrEmpty() ? null : FieldRules.ParseObject(data);
            var startRules = FieldRules.ForNode(graph, startNode.Key);
            var resubmitContext = FormContext.ForInstance(inst);
            if (posted != null)
            {
                // 计算字段由服务端重新求值，不采信客户端提交的计算值
                var pre = FormRuntime.Apply(schema, posted, resubmitContext);
                FieldRules.DropComputed(posted, pre);
            }
            var merged = FieldRules.Merge(current, posted, startRules, FormSchema.Keys(schema), inst.SubjectUserId);
            var normalized = NormalizeForm(merged.ToJsonString(), inst.ProxyUserId > 0, inst.SubjectUserId, out var counselorId);
            FieldRules.ValidateStart(schema, normalized, startRules, resubmitContext);
            AttachPicks(normalized, assigneePicks);
            if (nodes.Any(e => e.AssigneeType == "subjectCounselor"))
            {
                var counselor = counselorId > 0 ? User.FindByID(counselorId) : null;
                if (counselor == null || !counselor.Enable)
                    throw new ApprovalException(4223, "该生辅导员没有可用用户");
            }

            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            SaveForm(inst, normalized, op, now);
            var before = inst.Status;
            inst.Round++;
            inst.Status = InstanceStatus.Running;
            inst.CounselorUserId = counselorId;
            inst.EndTime = DateTime.MinValue;
            inst.LastActionTime = now;
            inst.CurrentNodes = "";
            var start = nodes.FirstOrDefault(e => e.NodeType == "start")
                ?? throw new ApprovalException(4222, "流程没有开始节点");
            Enter(inst, start, nodes, transitions, now);
            inst.Update();
            WriteHistory(inst, null, null, "resubmit", "重新提交", null, before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        ApprovalHost.Notify(result!.Id);
        return FindById(result!.Id) ?? result;
    }

    /// <summary>向后加签一级。当前任务记为已同意，同节点挂上加签待办，节点先不往下走。</summary>
    public static ApprovalInstance AddSign(Int64 taskId, Int32 operatorUserId, Int32 targetUserId, String? comment, String requestId, Int32 instanceVersion, String? clientIp)
    {
        EnsureRequestId(requestId);
        if (targetUserId <= 0) throw new ApprovalException(4001, "请选择加签对象");
        if (targetUserId == operatorUserId) throw new ApprovalException(4001, "不能加签给自己");
        ApprovalInstance? result = null;
        Run(() =>
        {
            var task = ApprovalTask.FindById(taskId) ?? throw new ApprovalException(4041, "任务不存在");
            var inst = FindById(task.InstanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(task);
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayAddSign)
            {
                result = replayAddSign;
                return;
            }

            EnsureHandle(task, inst, operatorUserId, instanceVersion);
            if (task.Kind != TaskKind.Approve) throw new ApprovalException(4091, "只有审批任务可以加签");
            if (task.Source == TaskSource.AddSign) throw new ApprovalException(4091, "向后加签只允许一级");
            // 加签在本节点追加办理人，必须由归属人本人操作；代办只允许同意和驳回
            if (task.AssigneeId != operatorUserId) throw new ApprovalException(4031, "加签必须由任务归属人本人操作");
            var target = User.FindByID(targetUserId) ?? throw new ApprovalException(4041, "加签对象不存在");
            if (!target.Enable) throw new ApprovalException(4221, "加签对象已停用");
            if (PendingOnNode(inst, task).Any(t => t.AssigneeId == target.ID))
                throw new ApprovalException(4001, "该用户已是当前节点的处理人");

            var op = Operator(operatorUserId);
            ClaimInstance(inst);
            var now = DateTime.Now;
            var claimed = ApprovalTask.Update(
                ["Status", "HandleTime", "Comment", "UpdateTime"],
                [TaskStatus.Agreed, now, comment ?? "", now],
                ["Id", "Status"],
                [task.Id, TaskStatus.Pending]);
            if (claimed != 1) throw new ApprovalException(4092, "该任务已由他人处理");

            ClearTaskCache();
            var node = ApprovalNode.FindAllByProcessVersionId(inst.ProcessVersionId).First(e => e.NodeKey == task.NodeKey);
            CreateTask(inst, node, target, task.Mode, task.Seq, TaskSource.AddSign, TaskKind.Approve, now);
            var before = inst.Status;
            inst.LastActionTime = now;
            inst.Update();
            WriteHistory(inst, task, node, "addSign", "加签", $"加签给{Display(target)}。{comment}", before, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        return FindById(result!.Id) ?? result;
    }

    /// <summary>抄送标为已阅。不推进流程，也不改实例版本，避免挡住正在办理的同意。</summary>
    public static ApprovalInstance Read(Int64 taskId, Int32 operatorUserId, String requestId, String? clientIp)
    {
        EnsureRequestId(requestId);
        ApprovalInstance? result = null;
        Run(() =>
        {
            var task = ApprovalTask.FindById(taskId) ?? throw new ApprovalException(4041, "任务不存在");
            var inst = FindById(task.InstanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(task);
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayRead)
            {
                result = replayRead;
                return;
            }

            if (task.Kind != TaskKind.Cc) throw new ApprovalException(4091, "只有抄送可以标为已阅");
            // 代办的抄送同样可以标已阅，与待办展开保持一致；CanHandle 按有效委托和范围放行
            if (task.AssigneeId != operatorUserId && !ApprovalAgent.CanHandle(operatorUserId, task))
                throw new ApprovalException(4031, "您不是该抄送的接收人");
            if (task.Status != TaskStatus.Pending) throw new ApprovalException(4092, "该抄送已处理");
            var op = Operator(operatorUserId);
            var now = DateTime.Now;
            var claimed = ApprovalTask.Update(
                ["Status", "HandleTime", "UpdateTime"],
                [TaskStatus.Read, now, now],
                ["Id", "Status"],
                [task.Id, TaskStatus.Pending]);
            if (claimed != 1) throw new ApprovalException(4092, "该抄送已处理");

            ClearTaskCache();
            var node = ApprovalNode.FindAllByProcessVersionId(inst.ProcessVersionId).FirstOrDefault(e => e.NodeKey == task.NodeKey);
            WriteHistory(inst, task, node, "read", "已阅", MarkAgent(null, task, op), inst.Status, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        return FindById(result!.Id) ?? result;
    }

    /// <summary>
    /// 办理人接收待办：只写一条 receive 历史，不改变任务状态、不推进流程，也不改实例版本。
    /// 同一任务重复接收幂等；任务仍须是分配给自己的待处理审批任务（有效委托同权）。
    /// </summary>
    public static ApprovalInstance Receive(Int64 taskId, Int32 operatorUserId, String requestId, String? clientIp)
    {
        EnsureRequestId(requestId);
        ApprovalInstance? result = null;
        Run(() =>
        {
            var task = ApprovalTask.FindById(taskId) ?? throw new ApprovalException(4041, "任务不存在");
            var inst = FindById(task.InstanceId) ?? throw new ApprovalException(4041, "审批单不存在");
            EnsureTenant(task);
            EnsureTenant(inst);
            if (OwnedReplay(inst, requestId, operatorUserId) is { } replayReceive)
            {
                result = replayReceive;
                return;
            }

            if (task.Kind != TaskKind.Approve) throw new ApprovalException(4091, "只有待处理的审批任务可以接收");
            // 与已阅同口径：本人或有效委托范围内的代理人可接收，不能借此探测别人的任务
            if (task.AssigneeId != operatorUserId && !ApprovalAgent.CanHandle(operatorUserId, task))
                throw new ApprovalException(4031, "您不是该任务的办理人");
            if (task.Status != TaskStatus.Pending) throw new ApprovalException(4092, "该任务已处理，无需接收");

            // 同一任务只记一条接收历史：换了请求号重试也保持幂等
            if (ApprovalHistory.FindAll(ApprovalHistory._.TaskId == task.Id & ApprovalHistory._.Action == ApprovalHistory.ReceiveAction).Any())
            {
                result = inst;
                return;
            }

            var op = Operator(operatorUserId);
            var now = DateTime.Now;
            var node = ApprovalNode.FindAllByProcessVersionId(inst.ProcessVersionId).FirstOrDefault(e => e.NodeKey == task.NodeKey);
            WriteHistory(inst, task, node, ApprovalHistory.ReceiveAction, "接收", MarkAgent("办理人接收任务", task, op), inst.Status, inst.Status, requestId, clientIp, op, now);
            result = inst;
        });
        return FindById(result!.Id) ?? result;
    }

    /// <summary>
    /// 流程监控。只在这里套数据范围，不注册拦截器，因此待办仍只按办理人过滤。
    /// </summary>
    public static IList<ApprovalInstance> Monitor(User viewer)
    {
        if (viewer == null || !viewer.Enable) throw new ApprovalException(4031, "当前用户已停用");
        var ctx = DataScopeContext.Create(viewer, null);
        var exp = new WhereExpression();
        exp = exp.ApplyScope<ApprovalInstance>(ctx);
        return FindAll(exp);
    }

    /// <summary>
    /// 同一请求号只重放给当初的操作者。不是这个人时拒绝，并且不把单据交出去。
    /// 重放不再触发宿主通知：各办理入口在事务提交后统一通知。
    /// </summary>
    /// <param name="inst">已经按任务或实例载入的单据。</param>
    /// <param name="requestId">客户端请求号。</param>
    /// <param name="operatorUserId">当前操作者。</param>
    /// <returns>可以重放时返回原单据；这个请求号还没用过时返回 null。</returns>
    private static ApprovalInstance? OwnedReplay(ApprovalInstance inst, String requestId, Int32 operatorUserId)
    {
        var dup = ApprovalHistory.FindByInstanceIdAndRequestId(inst.Id, requestId);
        if (dup == null) return null;
        if (dup.OperatorId != operatorUserId) throw new ApprovalException(4031, "无权重放该请求");
        return inst;
    }

    /// <summary>
    /// 租户模式下校验数据归属当前租户。管理后台（无租户上下文）与影子兼容期不校验。
    /// 实体查询已由 <see cref="TenantInterceptor"/> 自动附加租户条件，这里是纵深防御，
    /// 保证即使查询过滤被绕过，跨租户的办理请求也进不到业务流程里。
    /// </summary>
    private static void EnsureTenant(ITenantScope entity)
    {
        var tenantId = TenantContext.CurrentId;
        if (tenantId <= 0) return;
        if (entity.TenantId != tenantId)
            throw new ApprovalException(4031, "无权操作其它租户的数据");
    }

    private static void EnsureHandle(ApprovalTask task, ApprovalInstance inst, Int32 operatorUserId, Int32 instanceVersion)
    {
        // 委托代理：任务归属人把待办委托给办理人时放行，范围由 ApprovalAgent 按流程或分类判定
        if (task.AssigneeId != operatorUserId && !ApprovalAgent.CanHandle(operatorUserId, task))
            throw new ApprovalException(4031, "您不是该任务的处理人");
        if (task.Status != TaskStatus.Pending) throw new ApprovalException(4092, "该任务已由他人处理");
        if (inst.Status != InstanceStatus.Running) throw new ApprovalException(4091, "当前状态不允许该操作");
        if (instanceVersion > 0 && inst.Version != instanceVersion)
            throw new ApprovalException(4093, "单据已变化，请刷新后重试");
    }

    /// <summary>
    /// 请求号非空，且不能占用系统保留前缀 choose-。排他网关把选中出线记在
    /// choose-轮次-节点 这个请求号上，靠历史的 (InstanceId, RequestId) 唯一索引去重；
    /// 客户端抢占同号会让选择记录写不进去，含排他的并行流程在汇聚处等不到跳过判定而卡死。
    /// </summary>
    private static void EnsureRequestId(String requestId)
    {
        if (requestId.IsNullOrEmpty()) throw new ApprovalException(4001, "缺少请求号");
        if (requestId.StartsWith("choose-", StringComparison.OrdinalIgnoreCase))
            throw new ApprovalException(4001, "请求号使用了系统保留前缀");
    }

    /// <summary>办理人必须存在且启用。停用用户的存活会话不能再同意、驳回、转办、加签、已阅、撤回或重提。</summary>
    private static User Operator(Int32 userId) =>
        User.FindByID(userId) is { Enable: true } op
            ? op
            : throw new ApprovalException(4221, "当前用户不存在或已停用");

    /// <summary>
    /// 抢占这张单的办理权：把实例版本原子加一。同一单上的并发办理（或签两人同时同意、同意对撤回）
    /// 只有一个事务能更新成功，另一个在这里失败回滚（4093），避免节点重复推进和任务被并发覆盖。
    /// 后续的 inst.Update() 不再手动 Version++，版本变化全部经此门。
    /// </summary>
    private static void ClaimInstance(ApprovalInstance inst)
    {
        var claimed = Update(
            ["Version"],
            [inst.Version + 1],
            ["Id", "Version"],
            [inst.Id, inst.Version]);
        if (claimed != 1) throw new ApprovalException(4093, "单据已变化，请刷新后重试");
        inst.Version++;
    }

    /// <summary>
    /// 事务提交后扣减委托次数。PrincipalAgent 在 Membership 库，扣减不能随审批事务回滚；
    /// 放在提交后意味着极端崩溃窗口可能少扣一次（宽松方向），失败只记日志不阻断已成功的办理。
    /// </summary>
    private static void ConsumeQuietly(ApprovalTask task, Int32 operatorUserId)
    {
        try
        {
            ApprovalAgent.Consume(task, operatorUserId);
        }
        catch (Exception ex)
        {
            NewLife.Log.XTrace.WriteException(ex);
        }
    }

    /// <summary>进入节点。或签、会签为每个办理人生成待办；依次审批只生成当前这一人。</summary>
    private static void Enter(ApprovalInstance inst, ApprovalNode node, IList<ApprovalNode> nodes, IList<ApprovalTransition> transitions, DateTime now)
    {
        if (node.NodeType == "end")
        {
            inst.Status = InstanceStatus.Approved;
            inst.CurrentNodes = node.Name;
            inst.EndTime = now;
            return;
        }

        if (node.NodeType is "start" or "cc" or "exclusive" or "parallel")
        {
            EnterGateway(inst, node, nodes, transitions, now);
            return;
        }

        if (node.NodeType != "approve")
            throw new ApprovalException(4222, "本切片不执行该节点类型：" + node.NodeType);

        var users = ResolveAssignees(inst, node);
        if (users.Count == 0) throw new ApprovalException(4223, $"节点“{node.Name}”没有可用审批人");
        var mode = node.ApproveMode is ApproveMode.None ? ApproveMode.Any : node.ApproveMode;
        if (mode == ApproveMode.Sequential)
            CreateTask(inst, node, users[0], mode, 1, TaskSource.Rule, TaskKind.Approve, now);
        else
        {
            var seq = 1;
            foreach (var user in users)
            {
                CreateTask(inst, node, user, mode, seq, TaskSource.Rule, TaskKind.Approve, now);
                seq++;
            }
        }

        inst.CurrentNodes = node.Name;
        inst.Status = InstanceStatus.Running;
    }

    /// <summary>
    /// 同意之后判断节点是否走完。或签取消其余待办；会签留下其他人；依次未到最后一人时只生成下一位。
    /// </summary>
    private static void CompleteAfterAgree(ApprovalInstance inst, ApprovalTask task, ApprovalNode node, IList<ApprovalNode> nodes, IList<ApprovalTransition> transitions, DateTime now)
    {
        var mode = task.Mode is ApproveMode.None ? ApproveMode.Any : task.Mode;
        if (mode == ApproveMode.Any)
        {
            if (NodeTasks(inst, node.NodeKey).Any(t => t.Source == TaskSource.AddSign && t.Status == TaskStatus.Pending))
                return;
            CancelOthers(inst.Id, task, "他人已处理", now);
            Advance(inst, node.NodeKey, nodes, transitions, now);
            return;
        }

        if (PendingOnNode(inst, task).Count > 0) return;

        if (mode == ApproveMode.Sequential)
        {
            var users = ResolveAssignees(inst, node);
            var done = SequentialSlotsDone(inst, task.NodeKey);
            if (done < users.Count)
            {
                CreateTask(inst, node, users[done], ApproveMode.Sequential, done + 1, TaskSource.Rule, TaskKind.Approve, now);
                return;
            }
        }

        Advance(inst, node.NodeKey, nodes, transitions, now);
    }

    private static void Advance(ApprovalInstance inst, String nodeKey, IList<ApprovalNode> nodes, IList<ApprovalTransition> transitions, DateTime now)
    {
        // 非排他节点有多条出线时只走一条：优先级小者先，并列时按 Sort（与发布校验的口径一致）
        var edge = transitions.Where(e => e.FromKey == nodeKey).OrderBy(e => e.Priority).ThenBy(e => e.Sort).FirstOrDefault()
            ?? throw new ApprovalException(4222, "当前节点没有出线");
        var next = nodes.FirstOrDefault(e => e.NodeKey == edge.ToKey)
            ?? throw new ApprovalException(4222, "出线指向了不存在的节点");
        Enter(inst, next, nodes, transitions, now);
    }

    private static IList<ApprovalTask> NodeTasks(ApprovalInstance inst, String nodeKey) =>
        ApprovalTask.FindAll(ApprovalTask._.InstanceId == inst.Id & ApprovalTask._.NodeKey == nodeKey & ApprovalTask._.Round == inst.Round & ApprovalTask._.Kind == TaskKind.Approve);

    private static IList<ApprovalTask> PendingOnNode(ApprovalInstance inst, ApprovalTask task) =>
        ApprovalTask.FindPending(inst.Id).Where(t => t.NodeKey == task.NodeKey && t.Round == task.Round).ToList();

    /// <summary>依次审批已经走完的前缀长度。转办出去的那一位，要等接任人同意才算完成。</summary>
    private static Int32 SequentialSlotsDone(ApprovalInstance inst, String nodeKey)
    {
        var tasks = NodeTasks(inst, nodeKey);
        var done = 0;
        while (true)
        {
            var seq = done + 1;
            var rule = tasks.FirstOrDefault(t => t.Source == TaskSource.Rule && t.Seq == seq);
            if (rule == null) break;
            if (rule.Status == TaskStatus.Agreed)
            {
                done++;
                continue;
            }

            if (rule.Status == TaskStatus.Transferred &&
                tasks.Any(t => t.Source == TaskSource.Transfer && t.Seq == seq && t.Status == TaskStatus.Agreed))
            {
                done++;
                continue;
            }

            break;
        }

        return done;
    }

    private static void EnterGateway(ApprovalInstance inst, ApprovalNode node, IList<ApprovalNode> nodes, IList<ApprovalTransition> transitions, DateTime now)
    {
        if (node.NodeType == "parallel")
        {
            var outs = transitions.Where(e => e.FromKey == node.NodeKey).OrderBy(e => e.Sort).ToList();
            var ins = transitions.Where(e => e.ToKey == node.NodeKey).Select(e => e.FromKey).Distinct().ToList();
            if (outs.Count >= 2)
            {
                var names = new List<String>();
                foreach (var edge in outs)
                {
                    var target = nodes.FirstOrDefault(e => e.NodeKey == edge.ToKey)
                        ?? throw new ApprovalException(4222, "并行分支没有目标");
                    Enter(inst, target, nodes, transitions, now);
                    names.Add(target.Name);
                }

                inst.CurrentNodes = String.Join(",", names);
                inst.Status = InstanceStatus.Running;
                return;
            }

            if (!BranchesReady(inst, ins, nodes)) return;
            if (outs.Count == 0) throw new ApprovalException(4222, "并行汇聚没有出线");
            var next = nodes.FirstOrDefault(e => e.NodeKey == outs[0].ToKey)
                ?? throw new ApprovalException(4222, "并行汇聚的出线没有目标");
            Enter(inst, next, nodes, transitions, now);
            return;
        }

        if (node.NodeType == "exclusive")
        {
            var version = ApprovalProcessVersion.FindById(inst.ProcessVersionId)
                ?? throw new ApprovalException(4041, "流程版本不存在");
            var graph = FlowGraph.Parse(version.Definition);
            var form = ApprovalFormData.FindById(inst.Id);
            var chosen = graph.Choose(node.NodeKey, form?.Data, inst.UserId, inst.DepartmentId);
            var target = nodes.FirstOrDefault(e => e.NodeKey == chosen.To)
                ?? throw new ApprovalException(4222, "排他网关的出线没有目标");
            RememberChoice(inst, node, chosen.To, now);
            Enter(inst, target, nodes, transitions, now);
            return;
        }

        if (node.NodeType == "cc")
        {
            var users = ResolveAssignees(inst, node);
            if (users.Count == 0) throw new ApprovalException(4223, $"节点“{node.Name}”没有可用抄送人");
            var seq = 1;
            foreach (var user in users)
            {
                CreateTask(inst, node, user, ApproveMode.None, seq, TaskSource.Rule, TaskKind.Cc, now);
                seq++;
            }
        }

        var forward = transitions.Where(e => e.FromKey == node.NodeKey).OrderBy(e => e.Priority).ThenBy(e => e.Sort).FirstOrDefault()
            ?? throw new ApprovalException(4222, "节点没有出线：" + node.Name);
        var following = nodes.FirstOrDefault(e => e.NodeKey == forward.ToKey)
            ?? throw new ApprovalException(4222, "出线指向了不存在的节点");
        Enter(inst, following, nodes, transitions, now);
    }

    private static Boolean BranchesReady(ApprovalInstance inst, IList<String> fromKeys, IList<ApprovalNode> nodes)
    {
        foreach (var key in fromKeys)
        {
            var from = nodes.FirstOrDefault(e => e.NodeKey == key);
            if (from == null) return false;
            if (from.NodeType == "approve")
            {
                var tasks = NodeTasks(inst, key);
                if (tasks.Count == 0)
                {
                    if (!OnActivePath(inst, key)) continue;
                    return false;
                }

                if (tasks.Any(t => t.Status == TaskStatus.Pending)) return false;
            }
            else if (from.NodeType == "cc")
            {
                var copied = ApprovalTask.FindAll(ApprovalTask._.InstanceId == inst.Id & ApprovalTask._.NodeKey == key & ApprovalTask._.Kind == TaskKind.Cc);
                if (copied.Count == 0) return false;
            }
        }

        return true;
    }

    private static void CreateTask(ApprovalInstance inst, ApprovalNode node, User user, ApproveMode mode, Int32 seq, TaskSource source, TaskKind kind, DateTime now)
    {
        new ApprovalTask
        {
            InstanceId = inst.Id,
            Round = inst.Round,
            ProcessId = inst.ProcessId,
            NodeKey = node.NodeKey,
            NodeName = node.Name,
            Kind = kind,
            Mode = mode,
            Seq = seq,
            Source = source,
            AssigneeId = user.ID,
            Status = TaskStatus.Pending,
            Title = inst.Title,
            ApplicantId = inst.UserId,
            ReceiveTime = now,
            DueTime = ResolveDueTime(inst, node, kind, now),
            CreateTime = now,
            UpdateTime = now,
        }.Insert();
    }

    /// <summary>
    /// 计算任务到期时间。节点 <see cref="ApprovalNode.TimeoutMinutes"/> 为正数时按节点；
    /// 为 -1 表示该节点不限时；为 0 时回退到流程级默认时限（定义里的 <c>defaultTimeoutMinutes</c>）。
    /// 两者都没有或抄送任务返回哨兵值 <see cref="DateTime.MinValue"/>（表示无期限）。
    /// </summary>
    /// <param name="inst">审批实例。</param>
    /// <param name="node">当前节点。</param>
    /// <param name="kind">任务类型，抄送不设时限。</param>
    /// <param name="now">当前时间。</param>
    /// <returns>到期时间；无期限时为 <see cref="DateTime.MinValue"/>。</returns>
    public static DateTime ResolveDueTime(ApprovalInstance inst, ApprovalNode node, TaskKind kind, DateTime now)
    {
        if (kind != TaskKind.Approve || node == null) return DateTime.MinValue;
        var minutes = node.TimeoutMinutes;
        if (minutes < 0) return DateTime.MinValue;
        if (minutes == 0)
        {
            var version = ApprovalProcessVersion.FindById(inst.ProcessVersionId);
            if (version != null && !version.Definition.IsNullOrEmpty())
            {
                try { minutes = FlowGraph.Parse(version.Definition).DefaultTimeoutMinutes; }
                catch (ApprovalException) { minutes = 0; }
            }
            if (minutes <= 0) return DateTime.MinValue;
        }
        return now.AddMinutes(minutes);
    }

    /// <summary>
    /// 解析办理人。指定成员、指定角色、部门负责人、相对申请人（applicant）与发起人（initiator）都按发起操作人（inst.UserId，代发起时是代发人）；
    /// 指定部门成员取规则里的部门；发起人自选读表单里的 <c>_starterPicks</c>；
    /// 表单内联系人读规则指定的字段；角色与部门取两者交集。
    /// 「该生辅导员」只读业务单上的辅导员用户，不读代发人，也不读表单联系人字段。
    /// </summary>
    public static IList<User> ResolveAssignees(ApprovalInstance inst, ApprovalNode node)
    {
        var rule = ParseAssignee(node.AssigneeJson);
        var found = new List<User>();
        switch (node.AssigneeType)
        {
            case "user":
                foreach (var id in rule.UserIds.Distinct())
                {
                    var user = User.FindByID(id);
                    if (user != null && user.Enable) found.Add(user);
                }
                break;
            case "role":
                foreach (var user in User.FindAll())
                {
                    if (user == null || !user.Enable) continue;
                    if (rule.RoleIds.Any(roleId => HasRole(user, roleId))) found.Add(user);
                }
                break;
            case "deptManager":
                var manager = FindManager(inst.DepartmentId, rule.Level <= 0 ? 1 : rule.Level);
                if (manager != null) found.Add(manager);
                break;
            case "applicant":
                var applicant = inst.UserId > 0 ? User.FindByID(inst.UserId) : null;
                if (applicant != null && applicant.Enable) found.Add(applicant);
                break;
            case "initiator":
                // 第 21 轮：独立的「发起人」规则，与 applicant 同口径（发起操作人；代发起时是代发起人，不读业务主体）
                var initiator = inst.UserId > 0 ? User.FindByID(inst.UserId) : null;
                if (initiator != null && initiator.Enable) found.Add(initiator);
                break;
            case "deptMember":
                var departments = rule.Departments().ToHashSet();
                foreach (var user in User.FindAll())
                {
                    if (user == null || !user.Enable || user.DepartmentID <= 0) continue;
                    if (departments.Contains(user.DepartmentID)) found.Add(user);
                }
                break;
            case "starterPick":
                AddEnabled(found, PicksFor(inst, node.NodeKey));
                break;
            case "formContact":
                if (!rule.Field.IsNullOrEmpty())
                    AddEnabled(found, ReadUserIds(FormObject(inst), rule.Field));
                break;
            case "roleDept":
                var roleSet = rule.RoleIds;
                var deptSet = rule.Departments().ToHashSet();
                foreach (var user in User.FindAll())
                {
                    if (user == null || !user.Enable || user.DepartmentID <= 0) continue;
                    if (!deptSet.Contains(user.DepartmentID)) continue;
                    if (roleSet.Any(roleId => HasRole(user, roleId))) found.Add(user);
                }
                break;
            case "subjectCounselor":
                // 辅导员编号在发起时从业务主体的表单值抄到实例上，这里不再看操作者或代发人。
                var counselor = inst.CounselorUserId > 0 ? User.FindByID(inst.CounselorUserId) : null;
                if (counselor != null && counselor.Enable) found.Add(counselor);
                break;
            case "expression":
                // 第 29 轮：动态办理人表达式，返回用户编号（单个 / 数组 / 逗号分隔字符串），沙箱里不查库
                AddEnabled(found, ResolveExpressionAssignees(inst, rule.Expr, node.Name));
                break;
            default:
                throw new ApprovalException(4222, "未知的办理人规则：" + node.AssigneeType);
        }

        return found.GroupBy(e => e.ID).Select(e => e.First()).ToList();
    }

    /// <summary>
    /// 求值办理人表达式并解析出用户编号。作用域与表单联动一致（表单值 + applicant / initiator / instance），
    /// 结果接受单个数字、数字数组或逗号分隔的编号串；表达式为空或求值失败返回空列表，由调用方按「没有可用审批人」4223 报错。
    /// </summary>
    /// <param name="inst">实例（读取表单值与发起人）。</param>
    /// <param name="expr">表达式文本。</param>
    /// <param name="nodeName">节点名称，仅用于给表达式错误定位。</param>
    public static IList<Int32> ResolveExpressionAssignees(ApprovalInstance inst, String? expr, String? nodeName = null)
    {
        if ((expr ?? "").IsNullOrWhiteSpace()) return [];
        var data = FormObject(inst);
        return ResolveExpressionIds(expr, data.ToJsonString(), inst.UserId, inst.DepartmentId, nodeName);
    }

    /// <summary>
    /// 按给定表单值求值办理人表达式（试算用，不读库）。作用域与 <see cref="ResolveExpressionAssignees"/> 相同，
    /// 返回去重后的用户编号；表达式为空或求值失败返回空列表。
    /// </summary>
    /// <param name="expr">表达式文本。</param>
    /// <param name="formJson">表单值 JSON。</param>
    /// <param name="applicantUserId">模拟申请人编号。</param>
    /// <param name="applicantDepartmentId">模拟申请人部门编号。</param>
    /// <param name="nodeName">节点名称，仅用于错误定位。</param>
    public static IList<Int32> ResolveExpressionIds(String? expr, String? formJson, Int32 applicantUserId, Int32 applicantDepartmentId, String? nodeName = null)
    {
        if ((expr ?? "").IsNullOrWhiteSpace()) return [];
        JsonObject data;
        try
        {
            data = JsonNode.Parse(formJson.IsNullOrEmpty() ? "{}" : formJson!) as JsonObject ?? new JsonObject();
        }
        catch
        {
            data = new JsonObject();
        }

        var scope = FormRuntime.BuildScope(data, new FormContext
        {
            ApplicantId = applicantUserId,
            ApplicantDepartmentId = applicantDepartmentId,
        });
        var value = FormExpression.Eval(expr, scope, $"节点「{nodeName}」的办理人表达式", fillMissing: true);
        return ParseUserIds(value);
    }

    /// <summary>把表达式结果转成用户编号列表：数字、数字数组、逗号分隔字符串都认。</summary>
    private static List<Int32> ParseUserIds(JsonNode? value)
    {
        var ids = new List<Int32>();
        if (value == null) return ids;
        if (value is JsonArray array)
        {
            foreach (var item in array) ids.AddRange(ParseUserIds(item));
            return ids.Distinct().ToList();
        }

        var id = OneId(value);
        if (id > 0) ids.Add(id);
        else if (value is JsonValue textValue && textValue.TryGetValue<String>(out var text) && !text.IsNullOrEmpty())
        {
            foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Int32.TryParse(part, out var parsed) && parsed > 0) ids.Add(parsed);
            }
        }

        return ids.Distinct().ToList();
    }

    /// <summary>记下排他网关选中的出线。汇聚时用它忽略没走进去的分支，不另建令牌表。</summary>
    private static void RememberChoice(ApprovalInstance inst, ApprovalNode node, String toKey, DateTime now)
    {
        var requestId = "choose-" + inst.Round + "-" + node.NodeKey;
        if (ApprovalHistory.FindByInstanceIdAndRequestId(inst.Id, requestId) != null) return;
        var op = User.FindByID(inst.UserId) ?? throw new ApprovalException(4041, "发起人不存在");
        WriteHistory(inst, null, node, "choose", "选择分支", toKey, inst.Status, inst.Status, requestId, null, op, now);
    }

    /// <summary>当前轮次里，这条节点是否还在已选路径上。没选过的排他出线返回 false。</summary>
    private static Boolean OnActivePath(ApprovalInstance inst, String nodeKey)
    {
        try
        {
            var version = ApprovalProcessVersion.FindById(inst.ProcessVersionId);
            if (version == null || version.Definition.IsNullOrEmpty()) return true;
            var choices = new Dictionary<String, String>(StringComparer.Ordinal);
            foreach (var row in ApprovalHistory.FindAllByInstanceId(inst.Id))
            {
                if (row.Round != inst.Round || row.Action != "choose") continue;
                if (row.NodeKey.IsNullOrEmpty() || row.Comment.IsNullOrEmpty()) continue;
                choices[row.NodeKey] = row.Comment;
            }

            return FlowGraph.Parse(version.Definition).ActiveNodes(choices).Contains(nodeKey);
        }
        catch (ApprovalException)
        {
            return true;
        }
    }

    private static User? FindManager(Int32 departmentId, Int32 level)
    {
        var dept = Department.FindByID(departmentId);
        for (var i = 1; i < level && dept != null; i++)
            dept = dept.ParentID > 0 ? Department.FindByID(dept.ParentID) : null;
        if (dept == null || dept.ManagerId <= 0) return null;
        var manager = User.FindByID(dept.ManagerId);
        return manager != null && manager.Enable ? manager : null;
    }

    private static Boolean HasRole(User user, Int32 roleId)
    {
        if (user.RoleID == roleId) return true;
        var raw = user.RoleIds;
        if (raw.IsNullOrEmpty()) return false;
        var wrapped = raw.StartsWith(',') ? raw : "," + raw;
        if (!wrapped.EndsWith(',')) wrapped += ",";
        return wrapped.Contains("," + roleId + ",");
    }

    private static FlowAssignee ParseAssignee(String? json)
    {
        if (json.IsNullOrEmpty()) return new FlowAssignee();
        return JsonSerializer.Deserialize<FlowAssignee>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new FlowAssignee();
    }

    /// <summary>同意或驳回附带的表单值，按当前节点的字段权限合并。</summary>
    private static void ApplyHandleData(ApprovalInstance inst, String nodeKey, String? data, DateTime now, User op)
    {
        if (data.IsNullOrEmpty()) return;
        var version = ApprovalProcessVersion.FindById(inst.ProcessVersionId)
            ?? throw new ApprovalException(4041, "流程版本不存在");
        var graph = FlowGraph.Parse(version.Definition);
        var schema = SchemaOf(inst.FormVersionId);
        var current = FieldRules.ParseObject(ApprovalFormData.FindById(inst.Id)?.Data);
        var rules = FieldRules.ForNode(graph, nodeKey);
        var posted = FieldRules.ParseObject(data);
        var context = FormContext.ForInstance(inst);
        var preEval = FormRuntime.Apply(schema, posted, context);
        // 计算字段的结果以服务端求值为准，客户端提交值不参与合并；被显隐表达式隐藏的字段不能提交
        foreach (var key in posted.Select(e => e.Key).ToList())
        {
            if (preEval.Hidden.Contains(key))
                throw new ApprovalException(4221, "隐藏字段不可提交：" + key);
        }
        FieldRules.DropComputed(posted, preEval);
        var merged = FieldRules.Merge(current, posted, rules, FormSchema.Keys(schema), inst.SubjectUserId);
        // 办理侧只校验本节点可编辑的必填字段：其余字段属别的节点，不该因为此节点没填而被拦
        FieldRules.ValidateHandle(schema, merged, rules, context);
        SaveForm(inst, merged, op, now);
    }

    private static void SaveForm(ApprovalInstance inst, JsonObject data, User op, DateTime now)
    {
        var body = data.ToJsonString();
        var row = ApprovalFormData.FindById(inst.Id) ?? throw new ApprovalException(4041, "表单值不存在");
        row.Data = body;
        row.DataSize = System.Text.Encoding.UTF8.GetByteCount(body);
        row.UpdateUserID = op.ID;
        row.UpdateTime = now;
        row.Update();
        ApprovalFieldValue.Rebuild(inst.Id, inst.FormVersionId, body);
    }

    /// <summary>把发起人自选挂到表单值上。这一键不在表单结构里，发起校验不会把它当成未知字段。</summary>
    private static void AttachPicks(JsonObject data, String? picks)
    {
        if (picks.IsNullOrEmpty()) return;
        JsonObject obj;
        try
        {
            obj = JsonNode.Parse(picks!) as JsonObject
                ?? throw new ApprovalException(4001, "发起人自选必须是对象");
        }
        catch (ApprovalException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApprovalException(4001, "发起人自选无法解析：" + ex.Message);
        }

        data["_starterPicks"] = JsonNode.Parse(obj.ToJsonString());
    }

    private static JsonObject FormObject(ApprovalInstance inst)
    {
        ApprovalFormData.Meta.Cache?.Clear("resolve", true);
        ApprovalFormData.Meta.SingleCache.Clear("resolve");
        return FieldRules.ParseObject(ApprovalFormData.FindById(inst.Id)?.Data);
    }

    /// <summary>发起人自选在当前节点上点名的用户。没选过则空。</summary>
    private static List<Int32> PicksFor(ApprovalInstance inst, String nodeKey)
    {
        var form = FormObject(inst);
        if (!form.TryGetPropertyValue("_starterPicks", out var bag) || bag is not JsonObject map) return [];
        return map.TryGetPropertyValue(nodeKey, out var chosen) ? ReadUserIds(chosen) : [];
    }

    private static List<Int32> ReadUserIds(JsonObject form, String field)
    {
        return form.TryGetPropertyValue(field, out var node) ? ReadUserIds(node) : [];
    }

    private static List<Int32> ReadUserIds(JsonNode? node)
    {
        var ids = new List<Int32>();
        if (node == null) return ids;
        if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                var id = OneId(item);
                if (id > 0) ids.Add(id);
            }
        }
        else
        {
            var id = OneId(node);
            if (id > 0) ids.Add(id);
        }

        return ids.Distinct().ToList();
    }

    private static Int32 OneId(JsonNode? node)
    {
        if (node is not JsonValue value) return 0;
        if (value.TryGetValue<Int32>(out var number)) return number;
        if (value.TryGetValue<Int64>(out var wide)) return (Int32)wide;
        if (value.TryGetValue<String>(out var text) && Int32.TryParse(text, out var parsed)) return parsed;
        return 0;
    }

    private static void AddEnabled(List<User> found, IEnumerable<Int32> ids)
    {
        foreach (var id in ids.Distinct())
        {
            var user = User.FindByID(id);
            if (user != null && user.Enable) found.Add(user);
        }
    }

    private static String SchemaOf(Int32 formVersionId)
    {
        var row = formVersionId > 0 ? ApprovalFormVersion.FindById(formVersionId) : null;
        return row?.Schema ?? """{"fields":[]}""";
    }

    /// <summary>
    /// 本人发起时学生字段强制为当前用户。代发起时必须等于所选学生。
    /// 辅导员字段写入表单值，供实例保存。业务主体只是用户编号，见 <see cref="SubjectLink"/>。
    /// </summary>
    private static JsonObject NormalizeForm(String? data, Boolean proxy, Int32 subjectUserId, out Int32 counselorId)
    {
        JsonObject obj;
        try
        {
            obj = JsonNode.Parse(data.IsNullOrEmpty() ? "{}" : data!) as JsonObject
                ?? throw new ApprovalException(4001, "表单值必须是对象");
        }
        catch (ApprovalException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApprovalException(4001, "表单值无法解析：" + ex.Message);
        }

        var postedStudent = ReadInt(obj, "studentUserId");
        if (!proxy)
        {
            if (postedStudent > 0 && postedStudent != subjectUserId)
                throw new ApprovalException(4221, "本人发起时学生字段不可修改");
        }
        else if (postedStudent != subjectUserId)
        {
            throw new ApprovalException(4221, "代发起时学生字段必须是所选学生");
        }

        obj["studentUserId"] = subjectUserId;
        counselorId = ReadInt(obj, "counselorUserId");
        return obj;
    }

    private static Int32 ReadInt(JsonObject obj, String key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node == null) return 0;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<Int32>(out var number)) return number;
            if (value.TryGetValue<Int64>(out var wide)) return (Int32)wide;
            if (Int32.TryParse(value.ToString(), out var parsed)) return parsed;
        }

        return Int32.TryParse(node.ToString(), out var text) ? text : 0;
    }

    private static void CancelOthers(Int64 instanceId, ApprovalTask kept, String comment, DateTime now)
    {
        var pending = ApprovalTask.FindPending(instanceId);
        foreach (var item in pending)
        {
            if (item.Id == kept.Id || item.NodeKey != kept.NodeKey || item.Round != kept.Round) continue;
            // 条件更新：只取消仍是待处理的任务，避免把并发期间已被他人处理的任务覆盖回已取消
            ApprovalTask.Update(
                ["Status", "Comment", "HandleTime", "UpdateTime"],
                [TaskStatus.Canceled, comment, now, now],
                ["Id", "Status"],
                [item.Id, TaskStatus.Pending]);
        }
    }

    /// <summary>单据结束或撤回时，取消本实例上所有仍待处理的审批和抄送。</summary>
    private static void CancelPending(Int64 instanceId, Int64 keptTaskId, String comment, DateTime now)
    {
        var pending = ApprovalTask.FindAll(ApprovalTask._.InstanceId == instanceId & ApprovalTask._.Status == TaskStatus.Pending);
        foreach (var item in pending)
        {
            if (item.Id == keptTaskId) continue;
            // 条件更新：只取消仍是待处理的任务，避免覆盖并发期间已被处理的结果
            ApprovalTask.Update(
                ["Status", "Comment", "HandleTime", "UpdateTime"],
                [TaskStatus.Canceled, comment, now, now],
                ["Id", "Status"],
                [item.Id, TaskStatus.Pending]);
        }
    }

    /// <summary>代办时把委托人带进意见，历史才能看出这件事是谁托办的。本人办理时原样返回。</summary>
    private static String? MarkAgent(String? comment, ApprovalTask task, User op)
    {
        if (task.AssigneeId == op.ID) return comment;
        var note = $"（代{UserDisplay.Name(task.AssigneeId)}办理）";
        return comment.IsNullOrEmpty() ? note : $"{comment}{note}";
    }

    private static void WriteHistory(ApprovalInstance inst, ApprovalTask? task, ApprovalNode? node, String action, String actionName, String? comment, InstanceStatus from, InstanceStatus to, String requestId, String? ip, User op, DateTime now)
    {
        var dept = Department.FindByID(op.DepartmentID);
        new ApprovalHistory
        {
            InstanceId = inst.Id,
            Round = inst.Round,
            TaskId = task?.Id ?? 0,
            NodeKey = node?.NodeKey ?? task?.NodeKey,
            NodeName = node?.Name ?? task?.NodeName,
            Action = action,
            ActionName = actionName,
            OperatorId = op.ID,
            OperatorDept = dept?.Name,
            Comment = comment,
            FromStatus = (Int32)from,
            ToStatus = (Int32)to,
            RequestId = requestId,
            CreateTime = now,
            CreateIP = ip,
        }.Insert();
    }

    private static String NextNo(DateTime now)
    {
        var prefix = "SP" + now.ToString("yyyyMMdd");
        // 不能用当日条数推算：历史单据被清理后条数会小于最大编号，复算出的编号与现存单据冲突。
        var last = FindAll(_.No.StartsWith(prefix), _.No.Desc(), "No", 0, 1).FirstOrDefault()?.No;
        var seq = 1;
        if (!last.IsNullOrEmpty() && last!.Length > prefix.Length && Int32.TryParse(last[prefix.Length..], out var n) && n > 0) seq = n + 1;
        return prefix + seq.ToString("0000");
    }

    private static String Display(User user) => UserDisplay.Name(user);

    private static void Run(Action action)
    {
        Meta.BeginTrans();
        try
        {
            action();
            Meta.Commit();
        }
        catch
        {
            Meta.Rollback();
            throw;
        }
        finally
        {
            ClearTaskCache();
            Meta.Cache?.Clear("runtime", true);
            Meta.SingleCache.Clear("runtime");
        }
    }

    private static void ClearTaskCache()
    {
        ApprovalTask.Meta.Cache?.Clear("runtime", true);
        ApprovalTask.Meta.SingleCache.Clear("runtime");
        ApprovalHistory.Meta.Cache?.Clear("runtime", true);
        ApprovalHistory.Meta.SingleCache.Clear("runtime");
        ApprovalFieldValue.Meta.Cache?.Clear("runtime", true);
        ApprovalFieldValue.Meta.SingleCache.Clear("runtime");
    }
}
