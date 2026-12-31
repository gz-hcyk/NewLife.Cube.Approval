using System.ComponentModel;
using Approval.Data;
using NewLife;
using NewLife.Cube.Jobs;

namespace Approval.Web.Jobs;

/// <summary>
/// 审批待办逾期扫描作业。魔方 <see cref="ICubeJob"/> 实现，随宿主启动自动注册到 CronJob；
/// 默认不启用（与 Cube 自带作业一致），由管理员在「定时作业」页启用或调整表达式。
/// </summary>
/// <remarks>
/// 超时动作为「仅提醒/逾期标记」：把超过办理时限的待办标为逾期并写一条逾期历史，
/// 不改审批结果、不推进流程。扫描跨租户运行，不受当前请求租户上下文约束。
/// </remarks>
[DisplayName("审批待办逾期扫描")]
[Description("扫描超过办理时限仍未处理的审批待办，标记逾期并写逾期历史")]
[CronJob("ApprovalOverdue", "0 */5 * * * *", Enable = false)]
public class ApprovalOverdueJob : ICubeJob
{
    /// <summary>执行逾期扫描。</summary>
    /// <param name="argument">作业参数。可选一个正整数作为单次扫描上限，空则默认 500。</param>
    /// <returns>本次扫描结果文本。</returns>
    public Task<String> Execute(String argument)
    {
        var max = 500;
        var text = argument?.Trim();
        if (!text.IsNullOrEmpty() && Int32.TryParse(text, out var parsed) && parsed > 0) max = parsed;
        var count = ApprovalOverdue.Scan(DateTime.Now, max);
        return Task.FromResult($"逾期扫描完成，新标记逾期 {count} 条");
    }
}
