using NewLife.Cube;
using NewLife.Data;
using NewLife.Web;
using XCode;
using XCode.Model;

namespace Approval.Web.Areas.ApprovalAdmin.Controllers;

/// <summary>审批管理实体控制器基类。</summary>
/// <remarks>
/// NewLife.Cube 6.16 的 <c>ReadOnlyEntityController.Index</c> 会把 <c>PageParameter.State</c> 直接
/// 强转为 <typeparamref name="TEntity"/> 作为统计行。多租户过滤生效时 <c>CreateWhere</c> 把
/// <c>WhereBuilder</c> 写进 State，列表接口就会抛 <c>InvalidCastException</c>。
/// 查询完成后清掉 WhereBuilder 形态的 State，租户隔离仍由 XCode 拦截器和 SQL 条件保证；
/// RetrieveState 产生的真实统计实体保持原样。
/// </remarks>
public abstract class ApprovalAdminEntityController<TEntity> : EntityController<TEntity> where TEntity : Entity<TEntity>, new()
{
    /// <inheritdoc/>
    protected override IEnumerable<TEntity> SearchData(Pager p)
    {
        var list = base.SearchData(p);
        if (((PageParameter)p).State is WhereBuilder) ((PageParameter)p).State = null;

        return list;
    }
}
