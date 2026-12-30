using System.ComponentModel;
using NewLife;
using XCode;
using XCode.Configuration;
using XCode.DataAccessLayer;
using XCode.Membership;

namespace Approval.Data.Entities;

/// <summary>流程管理设置。给流程配置数据范围：谁能看到哪些实例。</summary>
/// <remarks>
/// 一行 = 一个流程 + 一个授权主体（用户 / 角色 / 部门）+ 数据范围。
/// 主体可以有「其下所有成员」的语义：角色规则按角色成员生效，部门规则按部门成员生效。
/// 一个用户命中多条规则时取并集；系统角色始终看全部。同一流程不配任何规则时，默认仅本人可见
/// （发起人或参与过审批任务 / 抄送的人）。
/// </remarks>
[Serializable]
[DataObject]
[Description("流程管理设置。给流程配置数据范围：谁能看到哪些实例")]
[BindIndex("IX_ApprovalProcessAdmin_TenantId", false, "TenantId")]
[BindIndex("IX_ApprovalProcessAdmin_ProcessId", false, "ProcessId")]
[BindTable("ApprovalProcessAdmin", Description = "流程管理设置。给流程配置数据范围：谁能看到哪些实例", ConnName = "Approval", DbType = DatabaseType.None)]
public class ApprovalProcessAdmin : Entity<ApprovalProcessAdmin>, ITenantScope
{
    static ApprovalProcessAdmin()
    {
        Meta.Interceptors.Add(new UserInterceptor { AllowEmpty = true });
        Meta.Interceptors.Add<TimeInterceptor>();
        Meta.Interceptors.Add(new IPInterceptor { AllowEmpty = true });
        Meta.Interceptors.Add<TenantInterceptor>();
    }

    #region 属性
    private Int32 _Id;
    /// <summary>编号</summary>
    [DisplayName("编号")]
    [Description("编号")]
    [DataObjectField(true, true, false, 0)]
    [BindColumn("Id", "编号", "")]
    public Int32 Id { get => _Id; set { if (OnPropertyChanging(nameof(Id), value)) { _Id = value; OnPropertyChanged(nameof(Id)); } } }
    private Int32 _TenantId;
    /// <summary>租户</summary>
    [DisplayName("租户")]
    [Description("租户")]
    [DataObjectField(false, false, false, 0)]
    [BindColumn("TenantId", "租户", "")]
    public Int32 TenantId { get => _TenantId; set { if (OnPropertyChanging(nameof(TenantId), value)) { _TenantId = value; OnPropertyChanged(nameof(TenantId)); } } }

    private Int32 _ProcessId;
    /// <summary>流程</summary>
    [DisplayName("流程")]
    [Description("流程")]
    [DataObjectField(false, false, false, 0)]
    [BindColumn("ProcessId", "流程", "")]
    public Int32 ProcessId { get => _ProcessId; set { if (OnPropertyChanging(nameof(ProcessId), value)) { _ProcessId = value; OnPropertyChanged(nameof(ProcessId)); } } }

    private Approval.Data.Entities.ProcessAdminSubject _SubjectType;
    /// <summary>主体类型。用户/角色/部门</summary>
    [DisplayName("主体类型")]
    [Description("主体类型。用户/角色/部门")]
    [DataObjectField(false, false, false, 0)]
    [BindColumn("SubjectType", "主体类型", "")]
    public Approval.Data.Entities.ProcessAdminSubject SubjectType { get => _SubjectType; set { if (OnPropertyChanging(nameof(SubjectType), value)) { _SubjectType = value; OnPropertyChanged(nameof(SubjectType)); } } }

    private Int32 _SubjectId;
    /// <summary>主体编号。用户/角色/部门的编号</summary>
    [DisplayName("主体编号")]
    [Description("主体编号。用户/角色/部门的编号")]
    [DataObjectField(false, false, false, 0)]
    [BindColumn("SubjectId", "主体编号", "")]
    public Int32 SubjectId { get => _SubjectId; set { if (OnPropertyChanging(nameof(SubjectId), value)) { _SubjectId = value; OnPropertyChanged(nameof(SubjectId)); } } }

    private Approval.Data.Entities.ProcessDataScope _DataScope;
    /// <summary>数据范围</summary>
    [DisplayName("数据范围")]
    [Description("数据范围")]
    [DataObjectField(false, false, false, 0)]
    [BindColumn("DataScope", "数据范围", "")]
    public Approval.Data.Entities.ProcessDataScope DataScope { get => _DataScope; set { if (OnPropertyChanging(nameof(DataScope), value)) { _DataScope = value; OnPropertyChanged(nameof(DataScope)); } } }

    private String? _DepartmentIds;
    /// <summary>指定部门编号。逗号分隔，仅数据范围为指定部门时有效</summary>
    [DisplayName("指定部门")]
    [Description("指定部门编号。逗号分隔，仅数据范围为指定部门时有效")]
    [DataObjectField(false, false, true, 500)]
    [BindColumn("DepartmentIds", "指定部门", "")]
    public String? DepartmentIds { get => _DepartmentIds; set { if (OnPropertyChanging(nameof(DepartmentIds), value)) { _DepartmentIds = value; OnPropertyChanged(nameof(DepartmentIds)); } } }
    #endregion

    /// <summary>获取或设置字段值。插入和更新都走这里。</summary>
    public override Object? this[String name]
    {
        get => name switch
        {
            "Id" => _Id,
            "TenantId" => _TenantId,
            "ProcessId" => _ProcessId,
            "SubjectType" => _SubjectType,
            "SubjectId" => _SubjectId,
            "DataScope" => _DataScope,
            "DepartmentIds" => _DepartmentIds,
            _ => base[name]
        };
        set
        {
            switch (name)
            {
                case "Id": _Id = value.ToInt(); break;
                case "TenantId": _TenantId = value.ToInt(); break;
                case "ProcessId": _ProcessId = value.ToInt(); break;
                case "SubjectType": _SubjectType = (Approval.Data.Entities.ProcessAdminSubject)value.ToInt(); break;
                case "SubjectId": _SubjectId = value.ToInt(); break;
                case "DataScope": _DataScope = (Approval.Data.Entities.ProcessDataScope)value.ToInt(); break;
                case "DepartmentIds": _DepartmentIds = Convert.ToString(value); break;
                default: base[name] = value; break;
            }
        }
    }

    #region 扩展查询
    /// <summary>按编号查找。表达式查询走数据库并附带租户条件；无参 FindAll() 读全表，不过租户拦截器。</summary>
    public static ApprovalProcessAdmin? FindById(Int32 id)
    {
        if (id <= 0) return null;
        return Find(_.Id == id);
    }

    /// <summary>某个流程的全部管理设置。</summary>
    public static IList<ApprovalProcessAdmin> FindAllByProcessId(Int32 processId)
    {
        if (processId <= 0) return [];
        return FindAll(_.ProcessId == processId);
    }

    /// <summary>某个主体命中的所有流程管理设置。</summary>
    public static IList<ApprovalProcessAdmin> FindAllBySubject(ProcessAdminSubject subjectType, Int32 subjectId)
    {
        if (subjectId <= 0) return [];
        return FindAll(_.SubjectType == subjectType & _.SubjectId == subjectId);
    }

    /// <summary>当前用户可见的流程范围规则中命中的部分。返回命中的规则列表（调用方决定取并集与取最大）。</summary>
    public static IList<ApprovalProcessAdmin> MatchForUser(User user)
    {
        if (user == null || !user.Enable) return [];
        if (user.Roles != null && user.Roles.Any(role => role.IsSystem)) return [];

        var result = new List<ApprovalProcessAdmin>();
        // 用户直接命中
        result.AddRange(FindAllBySubject(ProcessAdminSubject.User, user.ID));
        // 角色成员命中
        var roleIds = user.GetRoleIDs();
        if (roleIds != null && roleIds.Length > 0)
        {
            foreach (var roleId in roleIds)
            {
                if (roleId <= 0) continue;
                result.AddRange(FindAllBySubject(ProcessAdminSubject.Role, roleId));
            }
        }
        // 部门成员命中（部门树由部门字段表达，这里只按用户所在部门精确匹配，含下属部门由规则语义展开）
        if (user.DepartmentID > 0)
            result.AddRange(FindAllBySubject(ProcessAdminSubject.Department, user.DepartmentID));
        return result;
    }
    #endregion

    #region 字段名
    /// <summary>取得流程管理设置字段信息的快捷方式</summary>
    public partial class _
    {
        /// <summary>编号</summary>
        public static readonly Field Id = FindByName("Id");

        /// <summary>租户</summary>
        public static readonly Field TenantId = FindByName("TenantId");

        /// <summary>流程</summary>
        public static readonly Field ProcessId = FindByName("ProcessId");

        /// <summary>主体类型</summary>
        public static readonly Field SubjectType = FindByName("SubjectType");

        /// <summary>主体编号</summary>
        public static readonly Field SubjectId = FindByName("SubjectId");

        /// <summary>数据范围</summary>
        public static readonly Field DataScope = FindByName("DataScope");

        /// <summary>指定部门编号</summary>
        public static readonly Field DepartmentIds = FindByName("DepartmentIds");

        static Field FindByName(String name) => Meta.Table.FindByName(name)!;
    }

    /// <summary>取得流程管理设置字段名称的快捷方式</summary>
    public partial class __
    {
        /// <summary>编号</summary>
        public const String Id = "Id";

        /// <summary>租户</summary>
        public const String TenantId = "TenantId";

        /// <summary>流程</summary>
        public const String ProcessId = "ProcessId";

        /// <summary>主体类型</summary>
        public const String SubjectType = "SubjectType";

        /// <summary>主体编号</summary>
        public const String SubjectId = "SubjectId";

        /// <summary>数据范围</summary>
        public const String DataScope = "DataScope";

        /// <summary>指定部门编号</summary>
        public const String DepartmentIds = "DepartmentIds";
    }
    #endregion
}
