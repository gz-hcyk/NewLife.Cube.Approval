using Approval.Data;

namespace Approval.Web.Areas.Approval;

/// <summary>发起请求。本人发起不需要学生编号；代发起必须选择学生。</summary>
public class StartInput
{
    /// <summary>已发布流程。</summary>
    public Int32 ProcessId { get; set; }

    /// <summary>true 为代发起。</summary>
    public Boolean Proxy { get; set; }

    /// <summary>业务主体。代发起时必填。</summary>
    public Int32 SubjectUserId { get; set; }

    /// <summary>表单 JSON。学生字段键 studentUserId，辅导员字段键 counselorUserId。</summary>
    public String? Data { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }

    /// <summary>发起人自选。JSON 对象，键是节点 key，值是用户编号或编号数组。</summary>
    public String? AssigneePicks { get; set; }
}

/// <summary>同意或驳回。任务编号用字符串，避免雪花编号在 JSON 数字里丢精度。</summary>
public class HandleInput
{
    /// <summary>任务编号。</summary>
    public String? TaskId { get; set; }

    /// <summary>意见。驳回必填。</summary>
    public String? Comment { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }

    /// <summary>实例乐观锁版本。0 表示不校验。</summary>
    public Int32 InstanceVersion { get; set; }

    /// <summary>按当前节点字段权限合并的表单 JSON。空表示不改表单。</summary>
    public String? Data { get; set; }
}

/// <summary>转办。</summary>
public class TransferInput
{
    /// <summary>任务编号。</summary>
    public String? TaskId { get; set; }

    /// <summary>接任人。</summary>
    public Int32 TargetUserId { get; set; }

    /// <summary>意见。</summary>
    public String? Comment { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }

    /// <summary>实例乐观锁版本。0 表示不校验。</summary>
    public Int32 InstanceVersion { get; set; }
}

/// <summary>撤回后重新提交。仍走原流程版本。</summary>
public class ResubmitInput
{
    /// <summary>实例编号。</summary>
    public String? InstanceId { get; set; }

    /// <summary>表单 JSON。隐藏字段不要带上。</summary>
    public String? Data { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }

    /// <summary>实例乐观锁版本。0 表示不校验。</summary>
    public Int32 InstanceVersion { get; set; }

    /// <summary>重新提交时改选的办理人。空表示沿用撤回前的选择。</summary>
    public String? AssigneePicks { get; set; }
}

/// <summary>撤回。实例编号用字符串，避免雪花编号在 JSON 数字里丢精度。</summary>
public class WithdrawInput
{
    /// <summary>实例编号。</summary>
    public String? InstanceId { get; set; }

    /// <summary>撤回原因。</summary>
    public String? Reason { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }

    /// <summary>实例乐观锁版本。0 表示不校验。</summary>
    public Int32 InstanceVersion { get; set; }
}

/// <summary>发起人终止。实例编号用字符串，避免雪花编号在 JSON 数字里丢精度。</summary>
public class CancelInput
{
    /// <summary>实例编号。</summary>
    public String? InstanceId { get; set; }

    /// <summary>终止原因。</summary>
    public String? Reason { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }

    /// <summary>实例乐观锁版本。0 表示不校验。</summary>
    public Int32 InstanceVersion { get; set; }
}

/// <summary>向后加签一级。</summary>
public class AddSignInput
{
    /// <summary>任务编号。</summary>
    public String? TaskId { get; set; }

    /// <summary>加签对象。</summary>
    public Int32 TargetUserId { get; set; }

    /// <summary>意见。</summary>
    public String? Comment { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }

    /// <summary>实例乐观锁版本。0 表示不校验。</summary>
    public Int32 InstanceVersion { get; set; }
}

/// <summary>抄送标为已阅。</summary>
public class ReadInput
{
    /// <summary>任务编号。</summary>
    public String? TaskId { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }
}

/// <summary>办理人接收待办。</summary>
public class ReceiveInput
{
    /// <summary>任务编号。</summary>
    public String? TaskId { get; set; }

    /// <summary>幂等请求号。</summary>
    public String? RequestId { get; set; }
}

/// <summary>保存表单或流程草稿。</summary>
public class DesignInput
{
    /// <summary>定义编号。</summary>
    public Int32 Id { get; set; }

    /// <summary>表单结构或流程定义 JSON。</summary>
    public String? Content { get; set; }
}

/// <summary>发布请求。</summary>
public class IdInput
{
    /// <summary>定义编号。</summary>
    public Int32 Id { get; set; }
}

/// <summary>委托代理。一项范围：scopeType 1=流程、2=分类，scopeId 是对应的编号。空数组表示全部待办。</summary>
public class DelegationScopeInput
{
    /// <summary>范围类型。1=流程 2=分类。</summary>
    public Int32 ScopeType { get; set; }

    /// <summary>范围编号。</summary>
    public Int32 ScopeId { get; set; }
}

/// <summary>新增委托。</summary>
public class DelegationInput
{
    /// <summary>代理人。</summary>
    public Int32 AgentUserId { get; set; }

    /// <summary>可用次数。-1 无限制，0 立即用完，正数为次数。</summary>
    public Int32 Times { get; set; } = 1;

    /// <summary>有效期截止。空或早于当前时间的时间戳由服务端兜底为无限制。</summary>
    public DateTime? Expire { get; set; }

    /// <summary>委托范围。空数组表示全部待办。</summary>
    public List<DelegationScopeInput>? Scopes { get; set; }

    /// <summary>备注。</summary>
    public String? Remark { get; set; }
}

/// <summary>停用委托。</summary>
public class DelegationCancelInput
{
    /// <summary>委托编号。框架 PrincipalAgent.Id。</summary>
    public Int32 Id { get; set; }
}

/// <summary>流程管理设置：给流程保存一条数据范围规则。</summary>
public class ProcessAdminInput
{
    /// <summary>流程编号。</summary>
    public Int32 ProcessId { get; set; }

    /// <summary>授权主体类型。1=用户 2=角色 3=部门。</summary>
    public Int32 SubjectType { get; set; }

    /// <summary>授权主体编号。</summary>
    public Int32 SubjectId { get; set; }

    /// <summary>数据范围。1=全部 2=本部门及下属部门 3=本部门 4=仅本人 5=指定部门。</summary>
    public Int32 DataScope { get; set; }

    /// <summary>指定部门编号列表，仅数据范围为 5 时有效。</summary>
    public List<Int32>? DepartmentIds { get; set; }
}

/// <summary>删除流程管理设置。</summary>
public class ProcessAdminDeleteInput
{
    /// <summary>规则编号。</summary>
    public Int32 Id { get; set; }
}

/// <summary>办理台通用查询参数。各列表端点可选传入，不传时行为与旧版一致。</summary>
/// <remarks>
/// 流程名称、标题、发起人、发起部门、发起时间范围、当前办理人、流程状态；
/// 文本条件一律包含匹配，用户/部门也可用编号精确指定。
/// </remarks>
public class RuntimeQueryInput
{
    /// <summary>流程编号。</summary>
    public Int32? ProcessId { get; set; }

    /// <summary>流程名称关键字。</summary>
    public String? ProcessName { get; set; }

    /// <summary>标题关键字。</summary>
    public String? Title { get; set; }

    /// <summary>发起人编号。</summary>
    public Int32? InitiatorId { get; set; }

    /// <summary>发起人姓名关键字。</summary>
    public String? Initiator { get; set; }

    /// <summary>发起部门编号。</summary>
    public Int32? DepartmentId { get; set; }

    /// <summary>发起部门名称关键字。</summary>
    public String? Department { get; set; }

    /// <summary>发起时间起（含）。</summary>
    public DateTime? Start { get; set; }

    /// <summary>发起时间止（含）。只给日期时按当天结束。</summary>
    public DateTime? End { get; set; }

    /// <summary>流程状态（InstanceStatus）。</summary>
    public Int32? Status { get; set; }

    /// <summary>当前办理人编号。</summary>
    public Int32? AssigneeId { get; set; }

    /// <summary>当前办理人姓名关键字。</summary>
    public String? Assignee { get; set; }

    /// <summary>指定办理人编号：匹配任意历史任务（含已办 / 转办），不要求仍在待处理。</summary>
    public Int32? HandlerId { get; set; }

    /// <summary>指定办理人姓名关键字（登录名或显示名包含）。</summary>
    public String? Handler { get; set; }

    /// <summary>是否只看逾期（true）/只看未逾期（false）。空表示不过滤。</summary>
    public Boolean? Overdue { get; set; }

    /// <summary>转为查询对象。</summary>
    public ApprovalQuery ToQuery() => new()
    {
        ProcessId = ProcessId,
        ProcessName = ProcessName,
        Title = Title,
        InitiatorId = InitiatorId,
        Initiator = Initiator,
        DepartmentId = DepartmentId,
        Department = Department,
        Start = Start,
        End = End,
        Status = Status,
        AssigneeId = AssigneeId,
        Assignee = Assignee,
        HandlerId = HandlerId,
        Handler = Handler,
        Overdue = Overdue,
    };
}
