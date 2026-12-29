using Approval.Leave;
using NewLife.Cube;
using NewLife.Cube.Approval;
using NewLife.Cube.Approval.Mvc.Areas.ApprovalAdmin;
using NewLife.Log;
using ILog = NewLife.Log.ILog;

var builder = WebApplication.CreateBuilder(args);

// Nullable enable 时，非可空 string 会被隐式当成必填。AddApproval 里也会再设一次。
builder.Services.AddControllers(options =>
{
    options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
});

// MVC 表单设计页（NewLife.Cube.Approval.Mvc）：AddCube 要求放在 AddControllersWithViews 之后，
// Razor 视图随包预编译（AddRazorSupportForMvc），/api 路由与常规区域路由并存。
builder.Services.AddControllersWithViews();

// 请假单在示例程序集里。UseCube 只会为已加载的程序集建表。
_ = typeof(LeaveRequest).Assembly;

builder.Services.AddCube();
// AddApproval 默认开启魔方内置多租户：审批 12 张表按 TenantId 隔离，
// 租户识别支持 X-Tenant 头 / ?tenantId= 查询串 / Cookie，管理后台（TenantId=0）看全量。
// Cube 6.16 认证层 fail-closed：非系统角色必须携带租户标识并具备 TenantUser 绑定。
// 不需要多租户时传 AddApproval(enableTenant: false)。
builder.Services.AddApproval();

// AddCube 内部会注册返回 null 的 ITracer 工厂，必须在其后再注册。
DefaultTracer.Instance ??= new DefaultTracer();
builder.Services.AddSingleton<ITracer>(_ => DefaultTracer.Instance!);
builder.Services.AddSingleton<ILog>(XTrace.Log);

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();
}

var app = builder.Build();

// 生产防线：示例密钥与 CORS 通配不能带上线。示例值标注过 not-for-production，
// 但没有机制阻止被原样部署，这里 fail fast（测试宿主显式 UseEnvironment("Development")，不受影响）。
if (app.Environment.IsProduction())
{
    var cube = CubeSetting.Current;
    if (!String.IsNullOrEmpty(cube.JwtSecret) && cube.JwtSecret.Contains("not-for-production", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("生产环境不能使用示例 JwtSecret，请修改 Config/Cube.config 后再启动。");
    if (cube.CorsOrigins == "*")
        XTrace.WriteLine("警告：CorsOrigins=* 允许任意来源携带凭据跨站访问，生产环境应改为域名白名单。");
}

// 不要手写 EntityFactory.InitAll / InitConnection，UseCube 已内置预热。
app.UseCube(app.Environment);
app.UseApproval();
// MVC 设计页区域路由：/{area}/{controller}/{action}。UseCube 已注册 /api 前缀路由，两者并存不冲突。
// 区域注册必须在使用前触发（扫描 Controllers 命名空间挂菜单），ApprovalDesignArea 与 WebApi 包共用 ApprovalAdmin 区域名。
AreaBase.RegisterArea<ApprovalDesignArea>("ApprovalAdmin");
app.MapControllerRoute(
    "ApprovalAreas",
    "{area:exists}/{controller=FormDesign}/{action=Index}/{id?}");
LeaveHost.Attach();
// 演示数据（含 student/counselor 弱口令账号）只在非生产环境播种
if (!app.Environment.IsProduction()) LeaveSample.Seed();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.RoutePrefix = "Swagger";
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "NewLife.Cube API v1");
    });
}

app.Run();

/// <summary>供测试宿主引用入口。</summary>
public partial class Program
{
}
