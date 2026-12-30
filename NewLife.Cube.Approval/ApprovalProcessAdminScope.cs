using Approval.Data.Entities;
using NewLife;
using XCode;
using XCode.Membership;

namespace Approval.Data;

/// <summary>流程列表数据范围解析。根据 <see cref="ApprovalProcessAdmin"/> 规则决定当前用户能看到哪些流程实例。</summary>
/// <remarks>
/// 规则语义：
/// - 系统角色看全部。
/// - 规则按流程生效。某个流程命中一条或多条规则时，取这些规则范围的并集；
///   某个流程没有命中任何规则时，默认「仅本人」（发起人/代发人/业务主体/参与过任务含委托代办）。
/// - 部门范围按实例的 <c>DepartmentId</c>（发起部门）匹配：本部门 = 实例部门 == 用户部门；
///   本部门及下属部门 = 实例部门属于用户部门及其所有下级；指定部门 = 实例部门属于规则配置的部门列表（不含下级）。
/// </remarks>
public static class ApprovalProcessAdminScope
{
    /// <summary>某个流程对当前用户可见的实例条件表达式。null 表示不受限（全部可见）。</summary>
    public static Expression? BuildFilter(User user, Int32 processId)
    {
        if (user == null || !user.Enable) return null;
        if (IsSystem(user)) return null;

        var rules = RulesFor(user, processId);
        if (rules.Count == 0) return SelfExpression(user);

        Expression? combined = null;
        foreach (var rule in rules)
        {
            var exp = ScopeExpression(user, rule);
            combined = combined == null ? exp : combined | exp;
        }
        return combined;
    }

    /// <summary>
    /// 当前用户在「流程列表」中所有流程的可见范围条件。null 表示不受限（全部可见）。
    /// 命中规则的流程按规则范围取并集；未命中规则的流程默认仅本人。
    /// </summary>
    public static Expression? BuildListFilter(User user)
    {
        if (user == null || !user.Enable) return null;
        if (IsSystem(user)) return null;

        var allRules = ApprovalProcessAdmin.FindAll(ApprovalProcessAdmin._.Id > 0);
        var matched = allRules.Where(rule => Matches(user, rule)).ToList();
        var coveredIds = matched.Select(rule => rule.ProcessId).Distinct().ToList();

        // 命中规则的流程：规则范围取并集，并限定在该流程内
        Expression? ruleExp = null;
        foreach (var rule in matched)
        {
            var exp = ApprovalInstance._.ProcessId == rule.ProcessId;
            exp &= ScopeExpression(user, rule);
            ruleExp = ruleExp == null ? exp : ruleExp | exp;
        }

        // 未命中规则的流程：默认仅本人
        var selfExp = SelfExpression(user);
        if (coveredIds.Count > 0)
            selfExp &= ApprovalInstance._.ProcessId.NotIn(coveredIds);

        return ruleExp == null ? selfExp : ruleExp | selfExp;
    }

    /// <summary>某个流程上，当前用户命中的管理规则。</summary>
    public static IList<ApprovalProcessAdmin> RulesFor(User user, Int32 processId)
    {
        if (user == null || !user.Enable || processId <= 0) return [];
        var rules = ApprovalProcessAdmin.FindAll(
            ApprovalProcessAdmin._.ProcessId == processId &
            ApprovalProcessAdmin._.Id > 0);
        return rules.Where(rule => Matches(user, rule)).ToList();
    }

    /// <summary>规则是否命中该用户：用户编号、角色编号、部门编号三者之一。</summary>
    public static Boolean Matches(User user, ApprovalProcessAdmin rule)
    {
        if (user == null || rule == null) return false;
        return rule.SubjectType switch
        {
            ProcessAdminSubject.User => rule.SubjectId == user.ID,
            ProcessAdminSubject.Role => user.GetRoleIDs().Contains(rule.SubjectId),
            ProcessAdminSubject.Department => rule.SubjectId == user.DepartmentID && user.DepartmentID > 0,
            _ => false,
        };
    }

    /// <summary>一条规则展开成实例查询条件。</summary>
    private static Expression ScopeExpression(User user, ApprovalProcessAdmin rule)
    {
        switch (rule.DataScope)
        {
            case ProcessDataScope.All:
                return True();

            case ProcessDataScope.Self:
                return SelfExpression(user);

            case ProcessDataScope.Department:
                return user.DepartmentID > 0
                    ? ApprovalInstance._.DepartmentId == user.DepartmentID
                    : False();

            case ProcessDataScope.DepartmentAndChildren:
                if (user.DepartmentID <= 0) return False();
                var ids = DepartmentAndChildren(user.DepartmentID);
                return ids.Count <= 1
                    ? ApprovalInstance._.DepartmentId == ids[0]
                    : ApprovalInstance._.DepartmentId.In(ids);

            case ProcessDataScope.SpecifiedDepartments:
                var specified = ParseIds(rule.DepartmentIds);
                return specified.Count == 0
                    ? False()
                    : specified.Count == 1
                        ? ApprovalInstance._.DepartmentId == specified[0]
                        : ApprovalInstance._.DepartmentId.In(specified);

            default:
                return False();
        }
    }

    /// <summary>「仅本人」：发起人、代发人、业务主体，以及在我名下（含有效委托代办）有任务的实例。</summary>
    public static Expression SelfExpression(User user)
    {
        var exp = ApprovalInstance._.UserId == user.ID
            | ApprovalInstance._.ProxyUserId == user.ID
            | ApprovalInstance._.SubjectUserId == user.ID;

        var taskIds = TaskInstanceIds(user).ToList();
        if (taskIds.Count == 1)
            exp = exp | ApprovalInstance._.Id == taskIds[0];
        else if (taskIds.Count > 1)
            exp = exp | ApprovalInstance._.Id.In(taskIds);

        return exp;
    }

    /// <summary>当前用户有任务（本人任务 + 有效委托范围内委托人的任务）的实例编号。</summary>
    private static HashSet<Int64> TaskInstanceIds(User user)
    {
        var ids = new HashSet<Int64>();
        // 本人任务
        foreach (var task in ApprovalTask.FindAll(ApprovalTask._.AssigneeId == user.ID & ApprovalTask._.Id > 0))
            ids.Add(task.InstanceId);

        // 有效委托范围内委托人的任务（与办理台代办口径一致）
        var principals = ApprovalAgent.DelegablePrincipals(user.ID);
        if (principals.Count > 0)
        {
            var delegated = ApprovalTask.FindAll(ApprovalTask._.Id > 0)
                .Where(task => task.AssigneeId != user.ID && principals.Contains(task.AssigneeId) && ApprovalAgent.AgentOf(user.ID, task) > 0);
            foreach (var task in delegated) ids.Add(task.InstanceId);
        }
        return ids;
    }

    /// <summary>恒真条件（用主键范围表达，兼容各数据库）。</summary>
    private static Expression True() => ApprovalInstance._.Id > 0;

    /// <summary>恒假条件。</summary>
    private static Expression False() => new Expression("1 = 0");

    /// <summary>部门及其全部下级部门编号。</summary>
    public static List<Int32> DepartmentAndChildren(Int32 departmentId)
    {
        var list = new List<Int32> { departmentId };
        if (departmentId <= 0) return list;
        var seen = new HashSet<Int32> { departmentId };
        var queue = new Queue<Int32>();
        queue.Enqueue(departmentId);
        // 部门表数据量小，一次读出在内存里展开树，避免递归查询
        var all = Department.FindAll(Department._.ID > 0);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var child in all.Where(dept => dept.ParentID == cur))
            {
                if (!seen.Add(child.ID)) continue;
                list.Add(child.ID);
                queue.Enqueue(child.ID);
            }
        }
        return list;
    }

    private static Boolean IsSystem(User user) => user.Roles != null && user.Roles.Any(role => role.IsSystem);

    private static List<Int32> ParseIds(String? text)
    {
        var list = new List<Int32>();
        if (text.IsNullOrEmpty()) return list;
        foreach (var part in text!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Int32.TryParse(part, out var id) && id > 0 && !list.Contains(id)) list.Add(id);
        }
        return list;
    }
}
