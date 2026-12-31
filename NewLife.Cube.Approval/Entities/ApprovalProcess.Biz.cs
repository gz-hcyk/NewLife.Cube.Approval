using System.Text.Json;
using NewLife;
using NewLife.Log;
using XCode;
using XCode.Membership;

namespace Approval.Data.Entities;

public partial class ApprovalProcess : Entity<ApprovalProcess>
{
    /// <summary>
    /// 发布前校验。返回非空字符串表示拒绝发布；宿主可在此校验平台强制节点、
    /// 必填办理人规则等业务约束。多个订阅者按注册顺序执行。
    /// </summary>
    public static event Func<ApprovalProcess, String, String?>? Validating;

    static ApprovalProcess()
    {
        Meta.Interceptors.Add(new UserInterceptor { AllowEmpty = true });
        Meta.Interceptors.Add<TimeInterceptor>();
        Meta.Interceptors.Add(new IPInterceptor { AllowEmpty = true });
        Meta.Interceptors.Add<TenantInterceptor>();
    }

    /// <summary>验证数据。</summary>
    public override Boolean Valid(DataMethod method)
    {
        if (method == DataMethod.Delete) return true;
        if (!HasDirty) return true;
        if (Code.IsNullOrEmpty()) throw new ArgumentNullException(nameof(Code), "编码不能为空！");
        if (Name.IsNullOrEmpty()) throw new ArgumentNullException(nameof(Name), "名称不能为空！");
        return base.Valid(method);
    }

    /// <summary>保存流程草稿。节点和连线仍在 JSON 里，发布时才落成实体。</summary>
    public ApprovalProcessVersion SaveDraft(String definition)
    {
        var graph = FlowGraph.Parse(definition);
        graph.Validate();
        var json = JsonSerializer.Serialize(graph, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        var draft = ApprovalProcessVersion.FindByProcessIdAndVersion(Id, 0);
        if (draft == null)
        {
            draft = new ApprovalProcessVersion
            {
                ProcessId = Id,
                Version = 0,
                Status = VersionStatus.Draft,
                Definition = json,
                NodeCount = graph.Nodes.Count,
                FormVersionId = 0,
            };
            draft.Insert();
            WriteDesignLog("新建草稿", $"首次保存，{graph.Nodes.Count} 个节点", draft.Id);
            return draft;
        }

        if (draft.Status != VersionStatus.Draft)
            throw new ApprovalException(4091, "当前流程草稿不可修改");

        // 审计：对比旧草稿生成编辑摘要（删除/新增的节点与连线），旧内容在覆盖前取出
        var oldGraph = FlowGraph.Parse(draft.Definition);
        draft.Definition = json;
        draft.NodeCount = graph.Nodes.Count;
        draft.Update();
        WriteDesignLog("保存草稿", DiffSummary(oldGraph, graph), draft.Id);
        return draft;
    }

    /// <summary>
    /// 设计审计：写 Cube 内置日志（Membership.Log）。分类「流程设计」，LinkID 指向草稿版本行，
    /// 后台「日志」页按分类/动作/时间/用户直接筛选。跨库（Membership）不进审批事务，
    /// 失败只记 XTrace 不阻断保存——与引擎不变量「跨库动作隔离」同口径。
    /// </summary>
    private void WriteDesignLog(String action, String remark, Int64 linkId)
    {
        try
        {
            var log = new XCode.Membership.Log
            {
                Category = "流程设计",
                Action = action,
                Success = true,
                LinkID = linkId,
                Remark = remark,
            };
            log.Insert();
        }
        catch (Exception ex)
        {
            XTrace.WriteLine("设计审计日志写入失败：" + ex.Message);
        }
    }

    /// <summary>对比新旧流程图，生成节点/连线增删摘要。无变化返回占位说明。</summary>
    private static String DiffSummary(FlowGraph oldGraph, FlowGraph newGraph)
    {
        var parts = new List<String>();

        var oldNodes = oldGraph.Nodes.ToDictionary(e => e.Key, e => e, StringComparer.Ordinal);
        var newNodes = newGraph.Nodes.ToDictionary(e => e.Key, e => e, StringComparer.Ordinal);
        foreach (var removed in oldNodes.Values.Where(e => !newNodes.ContainsKey(e.Key)))
            parts.Add($"删节点「{removed.Name}」({removed.Key})");
        foreach (var added in newNodes.Values.Where(e => !oldNodes.ContainsKey(e.Key)))
            parts.Add($"加节点「{added.Name}」({added.Key})");
        // 改名不改键的节点也提示，方便核对「删掉的是哪个」
        foreach (var changed in newNodes.Values.Where(e => oldNodes.TryGetValue(e.Key, out var old) && old.Name != e.Name))
            parts.Add($"改节点名 {oldNodes[changed.Key].Name}→{changed.Name} ({changed.Key})");

        var oldEdges = oldGraph.Edges.Select(e => (e.Key, e.From, e.To)).ToHashSet();
        var newEdges = newGraph.Edges.Select(e => (e.Key, e.From, e.To)).ToHashSet();
        foreach (var removed in oldEdges.Where(e => !newEdges.Contains(e)))
            parts.Add($"删连线 {removed.From}→{removed.To}");
        foreach (var added in newEdges.Where(e => !oldEdges.Contains(e)))
            parts.Add($"加连线 {added.From}→{added.To}");

        if (parts.Count == 0) return "结构无变化（仅布局或属性调整）";
        // Remark 有长度上限，截断保头尾
        var text = string.Join("；", parts);
        return text.Length > 400 ? text[..400] + "…" : text;
    }

    /// <summary>发布草稿：绑定已发布表单版本，写入不可变节点和连线。</summary>
    public ApprovalProcessVersion Publish(Int32 userId)
    {
        var draft = ApprovalProcessVersion.FindByProcessIdAndVersion(Id, 0)
            ?? throw new ApprovalException(4222, "没有可发布的流程草稿");
        var graph = FlowGraph.Parse(draft.Definition);
        graph.Validate();
        ValidatePublish(this, draft.Definition);
        var form = ApprovalFormDefinition.FindById(FormId)
            ?? throw new ApprovalException(4222, "流程没有绑定表单");
        if (form.PublishedVersionId <= 0)
            throw new ApprovalException(4222, "绑定的表单尚未发布");
        var formVersion = ApprovalFormVersion.FindById(form.PublishedVersionId)
            ?? throw new ApprovalException(4222, "找不到已发布的表单版本");
        if (formVersion.Status != VersionStatus.Published)
            throw new ApprovalException(4222, "绑定的表单版本不是已发布状态");

        // 第 29 轮：表达式条件/表达式办理人引用的字段必须在已发布表单里，避免发布后运行时静默走默认出线
        var fieldErrors = graph.CheckExpressionFields(formVersion.Schema);
        if (fieldErrors.Count > 0)
            throw new ApprovalException(4222, fieldErrors[0].Message + "（" + fieldErrors[0].Key + "）");

        var next = ApprovalProcessVersion.FindAllByProcessId(Id).Max(e => e.Version) + 1;
        if (next < 1) next = 1;

        // 归档旧版、重写节点连线、草稿升版、改指针四步必须同进同出：
        // 中途失败会把 PublishedVersionId 指向已归档版本，该流程从此不能发起
        Meta.BeginTrans();
        try
        {
            if (PublishedVersionId > 0)
            {
                var old = ApprovalProcessVersion.FindById(PublishedVersionId);
                if (old != null && old.Status == VersionStatus.Published)
                {
                    old.Status = VersionStatus.Archived;
                    old.Update();
                }
            }

            ReplaceGraph(draft.Id, graph);

            draft.Version = next;
            draft.Status = VersionStatus.Published;
            draft.FormVersionId = formVersion.Id;
            draft.NodeCount = graph.Nodes.Count;
            draft.PublishTime = DateTime.Now;
            draft.PublishUserId = userId;
            draft.Update();

            PublishedVersionId = draft.Id;
            PublishedVersion = next;
            Update();
            Meta.Commit();
        }
        catch
        {
            Meta.Rollback();
            throw;
        }
        finally
        {
            ApprovalProcessVersion.Meta.Cache?.Clear("publish", true);
            ApprovalProcessVersion.Meta.SingleCache.Clear("publish");
            ApprovalNode.Meta.Cache?.Clear("publish", true);
            ApprovalNode.Meta.SingleCache.Clear("publish");
            ApprovalTransition.Meta.Cache?.Clear("publish", true);
            ApprovalTransition.Meta.SingleCache.Clear("publish");
        }

        // 审计在事务提交之后：发布是里程碑动作，成败都要可查（跨库不回滚）
        WriteDesignLog("发布", $"流程发布为 v{next}，{graph.Nodes.Count} 个节点", draft.Id);
        return draft;
    }

    private static void ValidatePublish(ApprovalProcess process, String definition)
    {
        var handlers = Validating;
        if (handlers == null) return;
        foreach (Func<ApprovalProcess, String, String?> handler in handlers.GetInvocationList())
        {
            var error = handler(process, definition);
            if (!error.IsNullOrEmpty()) throw new ApprovalException(4221, error!);
        }
    }

    private static void ReplaceGraph(Int32 versionId, FlowGraph graph)
    {
        foreach (var row in ApprovalNode.FindAllByProcessVersionId(versionId))
            row.Delete();
        foreach (var row in ApprovalTransition.FindAllByProcessVersionId(versionId))
            row.Delete();

        var sort = 0;
        foreach (var node in graph.Nodes)
        {
            sort++;
            var row = new ApprovalNode
            {
                ProcessVersionId = versionId,
                NodeKey = node.Key,
                Name = node.Name,
                NodeType = node.Type,
                ApproveMode = node.Type == "approve" ? node.ApproveMode : ApproveMode.None,
                AssigneeType = node.Type is "approve" or "cc" ? node.Assignee?.Type : null,
                AssigneeJson = node.Assignee == null ? null : JsonSerializer.Serialize(node.Assignee, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                }),
                Sort = sort,
                TimeoutMinutes = node.Type == "approve" ? node.TimeoutMinutes : 0,
            };
            row.Insert();
        }

        sort = 0;
        foreach (var edge in graph.Edges)
        {
            sort++;
            new ApprovalTransition
            {
                ProcessVersionId = versionId,
                EdgeKey = edge.Key,
                FromKey = edge.From,
                ToKey = edge.To,
                IsDefault = edge.Default,
                Priority = edge.Priority,
                Sort = edge.Sort != 0 ? edge.Sort : edge.Priority != 0 ? edge.Priority : sort,
            }.Insert();
        }
    }
}
