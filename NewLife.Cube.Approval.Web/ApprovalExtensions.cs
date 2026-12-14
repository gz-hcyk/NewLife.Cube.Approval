using Approval.Data.Entities;
using Approval.Web.Areas.Approval.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;
using NewLife.Cube;
using NewLife.Log;
using XCode;
using XCode.DataAccessLayer;
using XCode.Membership;

namespace NewLife.Cube.Approval;

/// <summary>把通用审批注册进 Cube WebApi 宿主。</summary>
public static class ApprovalExtensions
{
    /// <summary>
    /// 加载审批实体，挂上办理和设计控制器。
    /// 调用前先 <c>AddCube()</c>。Cube 6.16 起值集由 <c>LovRegistry</c> 反射自动发现，<paramref name="scanLov"/> 仅为兼容旧宿主保留。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="scanLov">兼容参数；Cube 6.16 不再需要手动扫描值集命名空间。</param>
    /// <param name="enableTenant">
    /// 为 true（默认）时开启魔方内置多租户 <c>CubeSetting.EnableTenant</c>。Cube 6.16 认证层 fail-closed：
    /// 已认证的普通用户请求必须携带租户标识（<c>X-Tenant</c> 头 / 查询串 / Cookie）且具备有效 TenantUser 绑定，
    /// 否则返回 403「无权限访问当前租户」；系统角色与未开启多租户时不校验。
    /// 审批 13 张表（含第 13 轮的 ApprovalAgentScope）均带 TenantId 列，查询过滤与写入回填由 <see cref="XCode.Membership.TenantInterceptor"/> 自动完成，
    /// 审批菜单按 Admin|Tenant 双可见声明。传 false 时不干预宿主既有配置。
    /// </param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddApproval(this IServiceCollection services, Boolean scanLov = true, Boolean enableTenant = true)
    {
        ArgumentNullException.ThrowIfNull(services);

        // UseCube 的 InitAll 只看到已经加载的程序集。
        _ = typeof(ApprovalInstance).Assembly;

        // 多租户默认开启。租户识别由 DataScopeMiddleware 按 X-Tenant 头/查询串/Cookie 解析，
        // 实体层拦截器按 TenantContext.CurrentId 自动过滤查询、回填写入，管理后台（TenantId=0）看全量。
        if (enableTenant) CubeSetting.Current.EnableTenant = true;

        var mvc = services.AddControllers(options =>
        {
            options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
        });
        var assembly = typeof(RuntimeController).Assembly;
        if (!mvc.PartManager.ApplicationParts.OfType<AssemblyPart>().Any(part => part.Assembly == assembly))
            mvc.PartManager.ApplicationParts.Add(new AssemblyPart(assembly));

        return services;
    }

    /// <summary>
    /// 挂上审批菜单权限；Cube 6.16 的值集中间件由 <c>UseCube</c> 统一注册，<paramref name="useLov"/> 仅为兼容旧宿主保留。
    /// 这些自定义位超出 <c>PermissionFlags.All</c>，系统角色不会自动带上。调用前先 <c>UseCube</c>。
    /// </summary>
    /// <param name="app">应用。</param>
    /// <param name="useLov">兼容参数；Cube 6.16 不再需要手动挂载值集中间件。</param>
    /// <returns>同一个应用。</returns>
    public static WebApplication UseApproval(this WebApplication app, Boolean useLov = true)
    {
        ArgumentNullException.ThrowIfNull(app);
        DropLegacyUniqueIndexes();
        GrantAdmin();
        return app;
    }

    /// <summary>
    /// 清理 1.0 遗留的全局唯一索引。租户化后 Code、No 改为 (TenantId, Code/No) 联合唯一，
    /// 残留的旧索引会挡住跨租户同编码、同单据号写入。新库没有这些索引，直接空转。
    /// XCode 迁移（Migration.On）只登记不执行删索引，这里主动补齐；失败不阻断启动。
    /// </summary>
    private static void DropLegacyUniqueIndexes()
    {
        var legacy = new (String Table, String Index)[]
        {
            ("ApprovalCategory", "IU_ApprovalCategory_Code"),
            ("ApprovalFormDefinition", "IU_ApprovalFormDefinition_Code"),
            ("ApprovalProcess", "IU_ApprovalProcess_Code"),
            ("ApprovalInstance", "IU_ApprovalInstance_No"),
        };
        try
        {
            var dal = DAL.Create("Approval");
            var meta = dal.Db.CreateMetaData();
            var tables = meta.GetTables();
            foreach (var (table, index) in legacy)
            {
                var dt = tables.FirstOrDefault(e => String.Equals(e.TableName, table, StringComparison.OrdinalIgnoreCase));
                if (dt == null) continue;
                var di = dt.Indexes.FirstOrDefault(e => String.Equals(e.Name, index, StringComparison.OrdinalIgnoreCase));
                if (di == null) continue;
                var sql = meta.GetSchemaSQL(DDLSchema.DropIndex, di);
                if (!sql.IsNullOrEmpty()) dal.Execute(sql);
                XTrace.WriteLine("清理审批遗留唯一索引[{0}]：{1}", index, sql);
            }
        }
        catch (Exception ex)
        {
            // 清理失败不阻断启动；最坏是升级库保留旧索引，留待运维手工处理
            XTrace.WriteException(ex);
        }
    }

    /// <summary>把名称或地址里带 Approval 的菜单权限授给 admin 的角色。</summary>
    private static void GrantAdmin()
    {
        try
        {
            var admin = User.FindByName("admin");
            if (admin == null || admin.RoleID <= 0) return;
            var role = Role.FindByID(admin.RoleID);
            if (role == null) return;
            var changed = false;
            foreach (var menu in Menu.FindAll())
            {
                var url = (menu.Url ?? "") + (menu.FullName ?? "") + (menu.Name ?? "");
                if (url.IndexOf("Approval", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var mask = 0;
                foreach (var part in (menu.Permission ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var head = part.Split('#')[0];
                    if (Int32.TryParse(head, out var bit)) mask |= bit;
                }

                if (mask == 0) continue;
                role.Set(menu.ID, (PermissionFlags)mask);
                changed = true;
            }

            if (!changed) return;
            role.Update();
            Role.Meta.Cache?.Clear("grant", true);
            Role.Meta.SingleCache.Clear("grant");
            User.Meta.Cache?.Clear("grant", true);
            User.Meta.SingleCache.Clear("grant");
        }
        catch (Exception ex)
        {
            XTrace.WriteException(ex);
        }
    }
}
