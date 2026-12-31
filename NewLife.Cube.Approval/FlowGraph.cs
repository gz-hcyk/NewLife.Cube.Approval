using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewLife;
using Approval.Data.Entities;

namespace Approval.Data;

/// <summary>流程图。草稿以 JSON 保存，发布时拆成节点和连线。</summary>
public sealed class FlowGraph
{
    /// <summary>节点。</summary>
    public List<FlowNode> Nodes { get; set; } = [];

    /// <summary>连线。</summary>
    public List<FlowEdge> Edges { get; set; } = [];

    /// <summary>
    /// 流程级默认办理时限（分钟）。0 或负数表示不放默认时限，全部按节点自身配置。
    /// 节点 <see cref="FlowNode.TimeoutMinutes"/> 为 0 时回退到本值；节点为负数时本节点不限时。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public Int32 DefaultTimeoutMinutes { get; set; }

    /// <summary>
    /// 手动布局坐标（设计器拖拽）：节点键 → {x,y}。不参与校验，运行时完全忽略，
    /// 仅供设计页还原画布位置。为空时序列化省略键，保持旧草稿 diff 干净。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<String, NodePoint>? Layout { get; set; }

    /// <summary>一个手动布局坐标。</summary>
    public sealed class NodePoint
    {
        /// <summary>横坐标。</summary>
        public Double X { get; set; }

        /// <summary>纵坐标。</summary>
        public Double Y { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>解析流程定义。</summary>
    public static FlowGraph Parse(String? json)
    {
        if (json.IsNullOrEmpty()) throw new ApprovalException(4222, "流程定义为空");
        try
        {
            return JsonSerializer.Deserialize<FlowGraph>(json, JsonOptions)
                ?? throw new ApprovalException(4222, "流程定义无法解析");
        }
        catch (ApprovalException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApprovalException(4222, "流程定义无法解析：" + ex.Message);
        }
    }

    /// <summary>序列化，供草稿保存。</summary>
    public String ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>
    /// 收集全部校验错误而不抛异常。设计器「即时校验」用：返回带节点/连线定位的错误清单，
    /// 前端点错误项直接跳到对应抽屉。与 <see cref="Validate"/> 同一套规则，只是不短路。
    /// </summary>
    public List<(String Scope, String Key, String Message)> CollectErrors()
    {
        var errors = new List<(String, String, String)>();
        void Add(String scope, String key, String message) => errors.Add((scope, key, message));

        if (Nodes.Count == 0) Add("graph", "", "流程没有节点");
        var keys = new HashSet<String>(StringComparer.Ordinal);
        foreach (var node in Nodes)
        {
            if (node.Key.IsNullOrEmpty()) { Add("node", "", "节点键不能为空"); continue; }
            if (!keys.Add(node.Key)) { Add("node", node.Key, "节点键重复"); continue; }
            if (node.Name.IsNullOrEmpty()) node.Name = node.Key;
            node.Type = (node.Type ?? "").Trim().ToLowerInvariant();
            if (node.Type is not ("start" or "approve" or "end" or "cc" or "exclusive" or "parallel"))
                Add("node", node.Key, "节点类型不支持：" + node.Type);
            if (node.Type is "approve" or "cc")
            {
                var kind = node.Assignee?.Type?.Trim() ?? "";
                if (kind is not ("user" or "role" or "deptManager" or "subjectCounselor" or "applicant" or "initiator" or "deptMember" or "starterPick" or "formContact" or "roleDept" or "expression"))
                    Add("node", node.Key, "节点办理人规则不合法：" + kind);
                if (kind == "expression" && (node.Assignee?.Expr ?? "").IsNullOrWhiteSpace())
                    Add("node", node.Key, "表达式办理人必须填写表达式");
                if (kind != "expression" && !(node.Assignee?.Expr ?? "").IsNullOrWhiteSpace())
                    Add("node", node.Key, "只有表达式办理人可以配置表达式");
                if (kind == "expression" && !(node.Assignee?.Expr ?? "").IsNullOrWhiteSpace())
                {
                    try { FormExpression.Check(node.Assignee!.Expr, null, "办理人表达式", allowUnknownFields: true); }
                    catch (ApprovalException ex) { Add("node", node.Key, ex.Message); }
                }
                if (kind == "user" && (node.Assignee?.UserIds.Count(id => id > 0) ?? 0) == 0)
                    Add("node", node.Key, "指定成员必须选择至少一名用户");
                if (kind == "role" && (node.Assignee?.RoleIds.Count(id => id > 0) ?? 0) == 0)
                    Add("node", node.Key, "指定角色必须选择至少一个角色");
                if (kind == "deptMember" && (node.Assignee?.Departments().Count ?? 0) == 0)
                    Add("node", node.Key, "指定部门成员必须选择部门");
                if (kind == "formContact" && node.Assignee?.Field.IsNullOrEmpty() != false)
                    Add("node", node.Key, "表单内联系人必须指定字段");
                if (kind == "roleDept" && (node.Assignee?.RoleIds.Count(id => id > 0) ?? 0) == 0)
                    Add("node", node.Key, "角色与部门交集必须选择角色");
                if (kind == "roleDept" && (node.Assignee?.Departments().Count ?? 0) == 0)
                    Add("node", node.Key, "角色与部门交集必须选择部门");
                if (node.Type == "approve" && node.TimeoutMinutes != 0 && node.TimeoutMinutes < 0 && node.TimeoutMinutes != -1)
                    Add("node", node.Key, "办理时限不合法：只能为正数分钟或 -1（不限时）");
            }
            else if (node.TimeoutMinutes != 0)
            {
                Add("node", node.Key, "只有审批节点可以配置办理时限");
            }

            var fieldKeys = new HashSet<String>(StringComparer.Ordinal);
            foreach (var field in node.Fields)
            {
                if (field.Key.IsNullOrEmpty() || !fieldKeys.Add(field.Key))
                    Add("node", node.Key, "节点字段权限重复或为空：" + field.Key);
                var access = (field.Access ?? "").Trim().ToLowerInvariant();
                if (access is not ("editable" or "readonly" or "hidden"))
                    Add("node", node.Key, "字段权限不合法：" + field.Key);
                else field.Access = access;
            }
        }

        if (Nodes.Count > 0 && Nodes.Count(e => e.Type == "start") != 1)
            Add("graph", "", "流程必须有且只有一个开始节点");
        if (Nodes.Count > 0 && !Nodes.Any(e => e.Type == "end"))
            Add("graph", "", "流程至少要有一个结束节点");

        var index = 0;
        foreach (var edge in Edges)
        {
            index++;
            if (edge.Key.IsNullOrEmpty()) edge.Key = "e" + index;
            if (edge.From.IsNullOrEmpty() || edge.To.IsNullOrEmpty())
            { Add("edge", edge.Key, "连线两端不能为空"); continue; }
            if (!keys.Contains(edge.From) || !keys.Contains(edge.To))
                Add("edge", edge.Key, "连线指向了不存在的节点");
        }

        if (Edges.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count() != Edges.Count)
            Add("graph", "", "连线键重复");

        if (keys.Count > 0 && Nodes.Any(e => e.Type == "start"))
        {
            var start = Nodes.First(e => e.Type == "start").Key;
            var seen = new HashSet<String>(StringComparer.Ordinal);
            var stack = new Stack<String>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                var key = stack.Pop();
                if (!seen.Add(key)) continue;
                foreach (var edge in Edges.Where(e => e.From == key))
                    stack.Push(edge.To);
            }

            foreach (var missed in Nodes.Where(e => !seen.Contains(e.Key)).Select(e => e.Key))
                Add("node", missed, "有节点从开始节点不可达");
        }

        foreach (var node in Nodes.Where(e => e.Type == "exclusive"))
        {
            var outs = Edges.Where(e => e.From == node.Key).ToList();
            if (outs.Count(e => e.Default) != 1)
                Add("node", node.Key, "排他网关必须恰好有一条默认出线");
            foreach (var edge in outs.Where(e => !e.Default && e.Condition == null))
                Add("edge", edge.Key, "排他网关的非默认出线必须有条件");
            foreach (var edge in outs.Where(e => !e.Default && e.Condition != null))
            {
                try { CheckCondition(edge.Condition!, edge.Key); }
                catch (ApprovalException ex) { Add("edge", edge.Key, ex.Message); }
            }
        }

        foreach (var node in Nodes.Where(e => e.Type == "parallel"))
        {
            var outs = Edges.Count(e => e.From == node.Key);
            var ins = Edges.Count(e => e.To == node.Key);
            if (outs >= 2 && ins >= 2) Add("node", node.Key, "并行网关不能同时分支和汇聚");
            if (outs < 2 && ins < 2) Add("node", node.Key, "并行网关必须是分支或汇聚");
        }

        try { CheckParallelPairs(); }
        catch (ApprovalException ex) { Add("graph", "", ex.Message); }

        return errors;
    }

    /// <summary>
    /// 核对表达式条件与表达式办理人引用的表单字段是否存在。流程定义校验时不带表单 schema，
    /// 所以字段存在性放在这里由宿主（发布前、设计页校验）拿已发布表单的 key 集合核对。
    /// 返回 (scope, key, message) 清单：表达式条件落到 edge，表达式办理人落到 node。
    /// </summary>
    /// <param name="schema">表单结构 JSON；为空时不核对。</param>
    public List<(String Scope, String Key, String Message)> CheckExpressionFields(String? schema)
    {
        var errors = new List<(String, String, String)>();
        if (schema.IsNullOrEmpty()) return errors;
        var known = FormSchema.Keys(schema);

        foreach (var edge in Edges.Where(e => e.Condition != null))
        {
            var exprs = new List<String>();
            CollectExpressions(edge.Condition!, exprs);
            foreach (var expr in exprs)
            {
                foreach (var name in FormExpression.FreeIdentifiers(expr).Where(f => !known.Contains(f)))
                    errors.Add(("edge", edge.Key, "条件表达式引用的字段不存在：" + name));
            }
        }

        foreach (var node in Nodes.Where(e => e.Type is "approve" or "cc" && e.Assignee?.Type == "expression"))
        {
            var expr = node.Assignee?.Expr;
            if ((expr ?? "").IsNullOrWhiteSpace()) continue;
            foreach (var name in FormExpression.FreeIdentifiers(expr).Where(f => !known.Contains(f)))
                errors.Add(("node", node.Key, "办理人表达式引用的字段不存在：" + name));
        }

        return errors;
    }

    /// <summary>递归收集条件树里的表达式文本（组合条件的子项也算）。</summary>
    private static void CollectExpressions(FlowCondition condition, List<String> exprs)
    {
        if (!(condition.Expr ?? "").IsNullOrWhiteSpace()) exprs.Add(condition.Expr!);
        foreach (var item in condition.Items ?? []) CollectExpressions(item, exprs);
    }

    /// <summary>校验并返回节点键集合（校验通过时为全量节点键）。</summary>
    public Boolean TryValidate(out List<(String Scope, String Key, String Message)> errors)
    {
        errors = CollectErrors();
        return errors.Count == 0;
    }

    /// <summary>发布前校验。会签、依次审批允许保存，不在这里拒绝。</summary>
    public void Validate()
    {
        if (Nodes.Count == 0) throw new ApprovalException(4222, "流程没有节点");
        var keys = new HashSet<String>(StringComparer.Ordinal);
        foreach (var node in Nodes)
        {
            if (node.Key.IsNullOrEmpty()) throw new ApprovalException(4222, "节点键不能为空");
            if (!keys.Add(node.Key)) throw new ApprovalException(4222, "节点键重复：" + node.Key);
            if (node.Name.IsNullOrEmpty()) node.Name = node.Key;
            node.Type = (node.Type ?? "").Trim().ToLowerInvariant();
            if (node.Type is not ("start" or "approve" or "end" or "cc" or "exclusive" or "parallel"))
                throw new ApprovalException(4222, "节点类型不支持：" + node.Key);
            if (node.Type is "approve" or "cc")
            {
                var kind = node.Assignee?.Type?.Trim() ?? "";
                if (kind is not ("user" or "role" or "deptManager" or "subjectCounselor" or "applicant" or "initiator" or "deptMember" or "starterPick" or "formContact" or "roleDept" or "expression"))
                    throw new ApprovalException(4222, "节点办理人规则不合法：" + node.Key);
                if (kind == "expression")
                {
                    if ((node.Assignee?.Expr ?? "").IsNullOrWhiteSpace())
                        throw new ApprovalException(4222, "表达式办理人必须填写表达式：" + node.Key);
                    FormExpression.Check(node.Assignee!.Expr, null, "办理人表达式", allowUnknownFields: true);
                }
                else if (!(node.Assignee?.Expr ?? "").IsNullOrWhiteSpace())
                {
                    throw new ApprovalException(4222, "只有表达式办理人可以配置表达式：" + node.Key);
                }
                if (kind == "deptMember" && (node.Assignee?.Departments().Count ?? 0) == 0)
                    throw new ApprovalException(4222, "指定部门成员必须选择部门：" + node.Key);
                if (kind == "formContact" && node.Assignee?.Field.IsNullOrEmpty() != false)
                    throw new ApprovalException(4222, "表单内联系人必须指定字段：" + node.Key);
                if (kind == "roleDept" && (node.Assignee?.RoleIds.Count(id => id > 0) ?? 0) == 0)
                    throw new ApprovalException(4222, "角色与部门交集必须选择角色：" + node.Key);
                if (kind == "roleDept" && (node.Assignee?.Departments().Count ?? 0) == 0)
                    throw new ApprovalException(4222, "角色与部门交集必须选择部门：" + node.Key);
                if (node.Type == "approve") node.ApproveMode = ParseMode(node.Mode);
                if (node.TimeoutMinutes < 0 && node.TimeoutMinutes != -1)
                    throw new ApprovalException(4222, "办理时限不合法：" + node.Key);
            }
            else if (node.TimeoutMinutes != 0)
            {
                throw new ApprovalException(4222, "只有审批节点可以配置办理时限：" + node.Key);
            }

            var fieldKeys = new HashSet<String>(StringComparer.Ordinal);
            foreach (var field in node.Fields)
            {
                if (field.Key.IsNullOrEmpty() || !fieldKeys.Add(field.Key))
                    throw new ApprovalException(4222, "节点字段权限重复或为空：" + node.Key);
                var access = (field.Access ?? "").Trim().ToLowerInvariant();
                if (access is not ("editable" or "readonly" or "hidden"))
                    throw new ApprovalException(4222, "字段权限不合法：" + field.Key);
                field.Access = access;
            }
        }

        if (Nodes.Count(e => e.Type == "start") != 1)
            throw new ApprovalException(4222, "流程必须有且只有一个开始节点");
        if (!Nodes.Any(e => e.Type == "end"))
            throw new ApprovalException(4222, "流程至少要有一个结束节点");

        var index = 0;
        foreach (var edge in Edges)
        {
            index++;
            if (edge.Key.IsNullOrEmpty()) edge.Key = "e" + index;
            if (edge.From.IsNullOrEmpty() || edge.To.IsNullOrEmpty())
                throw new ApprovalException(4222, "连线两端不能为空");
            if (!keys.Contains(edge.From) || !keys.Contains(edge.To))
                throw new ApprovalException(4222, "连线指向了不存在的节点：" + edge.Key);
        }

        if (Edges.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count() != Edges.Count)
            throw new ApprovalException(4222, "连线键重复");

        var start = Nodes.First(e => e.Type == "start").Key;
        var seen = new HashSet<String>(StringComparer.Ordinal);
        var stack = new Stack<String>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var key = stack.Pop();
            if (!seen.Add(key)) continue;
            foreach (var edge in Edges.Where(e => e.From == key))
                stack.Push(edge.To);
        }

        var missed = Nodes.Where(e => !seen.Contains(e.Key)).Select(e => e.Key).ToList();
        if (missed.Count > 0)
            throw new ApprovalException(4222, "有节点从开始节点不可达：" + String.Join(",", missed));

        foreach (var node in Nodes.Where(e => e.Type == "exclusive"))
        {
            var outs = Edges.Where(e => e.From == node.Key).ToList();
            if (outs.Count(e => e.Default) != 1)
                throw new ApprovalException(4222, "排他网关必须恰好有一条默认出线：" + node.Key);
            if (outs.Any(e => !e.Default && e.Condition == null))
                throw new ApprovalException(4222, "排他网关的非默认出线必须有条件：" + node.Key);
            foreach (var edge in outs.Where(e => !e.Default && e.Condition != null))
                CheckCondition(edge.Condition!, edge.Key);
        }

        foreach (var node in Nodes.Where(e => e.Type == "parallel"))
        {
            var outs = Edges.Count(e => e.From == node.Key);
            var ins = Edges.Count(e => e.To == node.Key);
            if (outs >= 2 && ins >= 2)
                throw new ApprovalException(4222, "并行网关不能同时分支和汇聚：" + node.Key);
            if (outs < 2 && ins < 2)
                throw new ApprovalException(4222, "并行网关必须是分支或汇聚：" + node.Key);
        }

        CheckParallelPairs();
    }

    /// <summary>
    /// 条件结构校验：组合节点必须有 items 且 logic 为 and/or，叶子必须有比较符。
    /// 组合与叶子不能混填（既写 field 又写 items），否则运行时会含糊地短路。
    /// </summary>
    private static void CheckCondition(FlowCondition condition, String edgeKey, Int32 depth = 0)
    {
        if (depth > 5) throw new ApprovalException(4222, "条件嵌套过深：" + edgeKey);

        // 第 29 轮：表达式条件与结构化条件二选一。表达式叶子不能再写 field/var/op/logic/items
        if (!(condition.Expr ?? "").IsNullOrWhiteSpace())
        {
            if (!condition.Field.IsNullOrEmpty() || !condition.Var.IsNullOrEmpty() || !condition.Op.IsNullOrEmpty()
                || condition.Value != null || !condition.Logic.IsNullOrEmpty() || condition.Items is { Count: > 0 })
                throw new ApprovalException(4222, "表达式条件不能与结构化条件混用：" + edgeKey);
            FormExpression.Check(condition.Expr, null, "出线条件表达式", allowUnknownFields: true);
            condition.Expr = condition.Expr!.Trim();
            return;
        }

        var logic = (condition.Logic ?? "").Trim().ToLowerInvariant();
        if (logic.Length > 0)
        {
            if (logic is not ("and" or "or"))
                throw new ApprovalException(4222, $"条件组合只支持 and/or：{edgeKey}");
            if (!condition.Field.IsNullOrEmpty() || condition.Items == null || condition.Items.Count == 0)
                throw new ApprovalException(4222, "组合条件必须写成 items，且不能同时指定字段：" + edgeKey);
            foreach (var item in condition.Items)
                CheckCondition(item, edgeKey, depth + 1);
            return;
        }

        if (condition.Items is { Count: > 0 })
            throw new ApprovalException(4222, "条件缺少 logic：请选择 and 或 or：" + edgeKey);
        if (condition.Field.IsNullOrEmpty() && condition.Var.IsNullOrEmpty())
            throw new ApprovalException(4222, "条件必须指定表单字段或内置变量：" + edgeKey);
        if (!condition.Field.IsNullOrEmpty() && !condition.Var.IsNullOrEmpty())
            throw new ApprovalException(4222, "条件不能同时指定表单字段和内置变量：" + edgeKey);

        var op = (condition.Op ?? "eq").Trim().ToLowerInvariant();
        if (op is not ("eq" or "ne" or "gt" or "ge" or "gte" or "lt" or "le" or "lte" or "in"))
            throw new ApprovalException(4222, "条件比较符不支持：" + op);
        // 「属于」宽容处理存量数据：逗号分隔的字符串就地转成数组，运行时不至于静默判假
        if (op == "in" && condition.Value is not JsonArray)
        {
            var raw = condition.Value is JsonValue value && value.TryGetValue<String>(out var text) ? text : null;
            if (raw.IsNullOrEmpty()) throw new ApprovalException(4222, "「属于」的条件值不能为空：" + edgeKey);
            var array = new JsonArray();
            foreach (var part in raw!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                array.Add(JsonValue.Create(part));
            condition.Value = array;
        }
    }

    /// <summary>成对、不嵌套。每条分支在结束前都汇入同一个汇聚。</summary>
    private void CheckParallelPairs()
    {
        foreach (var split in Nodes.Where(e => e.Type == "parallel" && Edges.Count(x => x.From == e.Key) >= 2))
        {
            String? join = null;
            foreach (var edge in Edges.Where(e => e.From == split.Key))
            {
                var found = WalkToJoin(edge.To, split.Key);
                if (join == null) join = found;
                else if (join != found)
                    throw new ApprovalException(4222, "并行分支必须汇入同一个汇聚：" + split.Key);
            }
        }
    }

    /// <summary>
    /// 沿分支走到汇聚。排他网关的每一条出线都要走到同一个汇聚，不能只看优先级最高的那一条。
    /// </summary>
    private String WalkToJoin(String key, String splitKey)
    {
        var joins = new HashSet<String>(StringComparer.Ordinal);
        var seen = new HashSet<String>(StringComparer.Ordinal);
        var stack = new Stack<String>();
        stack.Push(key);
        var steps = 0;
        while (stack.Count > 0)
        {
            if (++steps > 80) throw new ApprovalException(4222, "并行分支过长");
            var current = stack.Pop();
            if (!seen.Add(current)) continue;
            var node = FindNode(current) ?? throw new ApprovalException(4222, "并行分支指向了不存在的节点");
            if (node.Type == "end") throw new ApprovalException(4222, "并行分支内不能放结束节点");
            if (node.Key == splitKey || (node.Type == "parallel" && Edges.Count(e => e.From == node.Key) >= 2))
                throw new ApprovalException(4222, "不允许嵌套并行");
            if (node.Type == "parallel" && Edges.Count(e => e.To == node.Key) >= 2)
            {
                joins.Add(node.Key);
                continue;
            }

            var nexts = Edges.Where(e => e.From == current).ToList();
            if (nexts.Count == 0) throw new ApprovalException(4222, "并行分支没有汇聚：" + current);
            if (node.Type == "exclusive")
            {
                foreach (var edge in nexts) stack.Push(edge.To);
                continue;
            }

            var one = nexts.OrderBy(e => e.Priority).ThenBy(e => e.Sort).ThenBy(e => e.Key, StringComparer.Ordinal).First();
            stack.Push(one.To);
        }

        if (joins.Count == 0) throw new ApprovalException(4222, "并行分支没有汇聚：" + key);
        if (joins.Count > 1) throw new ApprovalException(4222, "并行分支必须汇入同一个汇聚：" + splitKey);
        return joins.First();
    }

    /// <summary>
    /// 按已发生的排他选择，列出运行时还会进入的节点。未选择的排他出线不在其中。
    /// </summary>
    public HashSet<String> ActiveNodes(IReadOnlyDictionary<String, String> exclusiveChoices)
    {
        var active = new HashSet<String>(StringComparer.Ordinal);
        var start = Nodes.FirstOrDefault(e => e.Type == "start");
        if (start == null) return active;
        var stack = new Stack<String>();
        stack.Push(start.Key);
        var steps = 0;
        while (stack.Count > 0)
        {
            if (++steps > 200) break;
            var key = stack.Pop();
            if (!active.Add(key)) continue;
            var node = FindNode(key);
            if (node == null || node.Type == "end") continue;
            var outs = Edges.Where(e => e.From == key).ToList();
            if (outs.Count == 0) continue;
            if (node.Type == "exclusive" && exclusiveChoices.TryGetValue(key, out var chosen))
            {
                var edge = outs.FirstOrDefault(e => e.To == chosen);
                if (edge != null) stack.Push(edge.To);
                continue;
            }

            if (node.Type is "exclusive" or "parallel")
            {
                foreach (var edge in outs) stack.Push(edge.To);
                continue;
            }

            var next = outs.OrderBy(e => e.Sort).ThenBy(e => e.Priority).ThenBy(e => e.Key, StringComparer.Ordinal).First();
            stack.Push(next.To);
        }

        return active;
    }

    /// <summary>排他网关按优先级取第一条成立的条件，否则走默认出线。</summary>
    public FlowEdge Choose(String fromKey, String? formJson, Int32 applicantUserId, Int32 applicantDepartmentId)
    {
        var edges = Edges.Where(e => e.From == fromKey).OrderBy(e => e.Priority).ThenBy(e => e.Sort).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        foreach (var edge in edges.Where(e => !e.Default && e.Condition != null))
        {
            if (ConditionMatch(edge.Condition!, formJson, applicantUserId, applicantDepartmentId)) return edge;
        }

        return edges.FirstOrDefault(e => e.Default)
            ?? throw new ApprovalException(4222, "排他网关没有可用出线");
    }

    private static Boolean ConditionMatch(FlowCondition condition, String? formJson, Int32 applicantUserId, Int32 applicantDepartmentId)
    {
        // 第 29 轮：表达式条件在 Jint 沙箱里求值，作用域与表单联动一致（表单字段 + applicant / initiator / instance）
        if (!(condition.Expr ?? "").IsNullOrWhiteSpace())
        {
            try
            {
                var data = JsonNode.Parse(formJson.IsNullOrEmpty() ? "{}" : formJson!) as JsonObject ?? new JsonObject();
                var scope = FormRuntime.BuildScope(data, new FormContext
                {
                    ApplicantId = applicantUserId,
                    ApplicantDepartmentId = applicantDepartmentId,
                });
                return FormRuntime.Truthy(FormExpression.Eval(condition.Expr, scope, "出线条件表达式", fillMissing: true));
            }
            catch
            {
                // 表达式求值失败不把单据卡死：按不命中处理，由默认出线兜底
                return false;
            }
        }

        if (!condition.Logic.IsNullOrEmpty())
        {
            // 空 items 的 and 在 All() 下会恒为 true，等于无条件命中，必须按假处理
            var items = condition.Items;
            if (items == null || items.Count == 0) return false;
            var hits = items.Select(e => ConditionMatch(e, formJson, applicantUserId, applicantDepartmentId)).ToList();
            return condition.Logic.Equals("or", StringComparison.OrdinalIgnoreCase) ? hits.Any(e => e) : hits.All(e => e);
        }

        JsonNode? left = null;
        if (!condition.Field.IsNullOrEmpty())
        {
            try
            {
                var obj = JsonNode.Parse(formJson.IsNullOrEmpty() ? "{}" : formJson!) as JsonObject;
                if (obj != null && obj.TryGetPropertyValue(condition.Field, out var node)) left = node;
            }
            catch
            {
                return false;
            }
        }
        else if (condition.Var == "applicant.userId") left = applicantUserId;
        else if (condition.Var == "applicant.departmentId") left = applicantDepartmentId;
        else return false;

        if (left == null) return false;
        return Compare(left, condition.Op, condition.Value);
    }

    private static Boolean Compare(JsonNode left, String? op, JsonNode? right)
    {
        var text = (op ?? "eq").Trim().ToLowerInvariant();
        if (text == "gte") text = "ge";
        if (text == "lte") text = "le";
        if (text == "in")
        {
            if (right is not JsonArray array) return false;
            return array.Any(item => Same(left, item));
        }

        var ln = AsDecimal(left);
        var rn = AsDecimal(right);
        if (ln != null && rn != null)
        {
            return text switch
            {
                "gt" => ln > rn,
                "ge" => ln >= rn,
                "lt" => ln < rn,
                "le" => ln <= rn,
                "ne" => ln != rn,
                _ => ln == rn,
            };
        }

        var ls = left.ToString();
        var rs = right?.ToString() ?? "";
        return text switch
        {
            "ne" => !String.Equals(ls, rs, StringComparison.Ordinal),
            "gt" or "ge" or "lt" or "le" => false,
            _ => String.Equals(ls, rs, StringComparison.Ordinal),
        };
    }

    private static Boolean Same(JsonNode? left, JsonNode? right)
    {
        if (left == null || right == null) return false;
        var ln = AsDecimal(left);
        var rn = AsDecimal(right);
        return ln != null && rn != null ? ln == rn : String.Equals(left.ToString(), right.ToString(), StringComparison.Ordinal);
    }

    private static Decimal? AsDecimal(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<Decimal>(out var number)) return number;
        if (value.TryGetValue<Int32>(out var integer)) return integer;
        if (value.TryGetValue<Int64>(out var wide)) return wide;
        if (value.TryGetValue<Double>(out var real)) return (Decimal)real;
        if (value.TryGetValue<String>(out var text) && Decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    /// <summary>从某节点出发的下一条连线。排他网关用 Choose；其余多条出线取得分最低的一条。</summary>
    public FlowEdge? NextEdge(String fromKey) =>
        Edges.Where(e => e.From == fromKey).OrderBy(e => e.Sort).ThenBy(e => e.Key, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>按键取节点。</summary>
    public FlowNode? FindNode(String key) => Nodes.FirstOrDefault(e => e.Key == key);

    /// <summary>把处理方式文本转成枚举。无法识别时按或签保存。</summary>
    public static ApproveMode ParseMode(String? mode)
    {
        var text = (mode ?? "").Trim().ToLowerInvariant();
        return text switch
        {
            "all" or "and" or "会签" => ApproveMode.All,
            "sequential" or "seq" or "依次" or "依次审批" => ApproveMode.Sequential,
            _ => ApproveMode.Any,
        };
    }
}

/// <summary>流程节点。</summary>
public sealed class FlowNode
{
    /// <summary>节点键。</summary>
    public String Key { get; set; } = "";

    /// <summary>start、approve、end。</summary>
    public String Type { get; set; } = "";

    /// <summary>名称。</summary>
    public String Name { get; set; } = "";

    /// <summary>any、all、sequential。</summary>
    public String? Mode { get; set; }

    /// <summary>办理人规则。</summary>
    public FlowAssignee? Assignee { get; set; }

    /// <summary>解析后的处理方式，不写入 JSON。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ApproveMode ApproveMode { get; set; } = ApproveMode.Any;

    /// <summary>本节点上的字段权限。未列出的字段按可编辑。</summary>
    public List<FlowFieldRule> Fields { get; set; } = [];

    /// <summary>
    /// 办理时限（分钟）。0 表示沿用流程级默认时限；负数表示本节点不限时。
    /// 只在审批节点上有意义，超时后按「仅提醒」处理（标记逾期 + 写历史 + 通知办理人），不改审批结果。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public Int32 TimeoutMinutes { get; set; }
}

/// <summary>节点上的字段权限。</summary>
public sealed class FlowFieldRule
{
    /// <summary>表单字段键。</summary>
    public String Key { get; set; } = "";

    /// <summary>editable、readonly、hidden。</summary>
    public String Access { get; set; } = "";
}

/// <summary>办理人规则。</summary>
public sealed class FlowAssignee
{
    /// <summary>user、role、deptManager、subjectCounselor、applicant、initiator、deptMember、starterPick、formContact、roleDept。</summary>
    public String Type { get; set; } = "";

    /// <summary>指定成员。</summary>
    public List<Int32> UserIds { get; set; } = [];

    /// <summary>指定角色。</summary>
    public List<Int32> RoleIds { get; set; } = [];

    /// <summary>部门负责人上溯层级，1 表示发起人部门。</summary>
    public Int32 Level { get; set; } = 1;

    /// <summary>指定部门。和 <see cref="DepartmentIds"/> 合并使用。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public Int32 DepartmentId { get; set; }

    /// <summary>指定部门。成员取这些部门里启用的用户。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public List<Int32>? DepartmentIds { get; set; }

    /// <summary>表单内联系人读取的字段名。值是用户编号或编号数组。该生辅导员不走这个字段，仍读实例上的辅导员。</summary>
    public String? Field { get; set; }

    /// <summary>
    /// 表达式办理人（第 29 轮）。<see cref="Type"/> 为 <c>expression</c> 时生效：
    /// 表达式返回用户编号（单个、数组、逗号分隔字符串均可），运行期按编号取启用用户。
    /// 只能读表单字段、applicant / initiator，沙箱里不查库（不能写 ROLE()/DEPT() 之类函数）。
    /// </summary>
    public String? Expr { get; set; }

    /// <summary>这条规则点名的部门。</summary>
    public List<Int32> Departments()
    {
        var ids = new List<Int32>();
        if (DepartmentId > 0) ids.Add(DepartmentId);
        if (DepartmentIds != null) ids.AddRange(DepartmentIds.Where(id => id > 0));
        return ids.Distinct().ToList();
    }
}

/// <summary>连线。</summary>
public sealed class FlowEdge
{
    /// <summary>连线键。</summary>
    public String Key { get; set; } = "";

    /// <summary>起点。</summary>
    public String From { get; set; } = "";

    /// <summary>终点。</summary>
    public String To { get; set; } = "";

    /// <summary>排序。</summary>
    public Int32 Sort { get; set; }

    /// <summary>排他网关的默认出线。</summary>
    public Boolean Default { get; set; }

    /// <summary>条件优先级，数字小的先判断。</summary>
    public Int32 Priority { get; set; }

    /// <summary>排他条件。默认出线不填。</summary>
    public FlowCondition? Condition { get; set; }
}

/// <summary>条件。logic 为 and/or 时看 items，否则是叶子。</summary>
public sealed class FlowCondition
{
    /// <summary>and 或 or。</summary>
    public String? Logic { get; set; }

    /// <summary>表单字段。</summary>
    public String? Field { get; set; }

    /// <summary>内置变量，如 applicant.departmentId。</summary>
    public String? Var { get; set; }

    /// <summary>eq、ne、gt、ge、lt、le、in。</summary>
    public String? Op { get; set; }

    /// <summary>比较值。</summary>
    public JsonNode? Value { get; set; }

    /// <summary>组合条件的子项。</summary>
    public List<FlowCondition>? Items { get; set; }

    /// <summary>
    /// 表达式条件（第 29 轮）。与结构化条件（field/var/op/value/logic）二选一；
    /// 表达式为真即命中。由引用表单字段与内置对象在 Jint 沙箱里求值，不查库、不做 IO。
    /// </summary>
    public String? Expr { get; set; }
}

/// <summary>表单结构校验：字段键唯一、类型合法、选项与默认值自洽。</summary>
/// <remarks>
/// 第 18 轮把结构从「只有 key/label/search」扩到带类型的字段定义。旧结构不带 type，
/// 一律按 text 处理，因此历史表单和用例不改也能发布。
/// </remarks>
public static class FormSchema
{
    /// <summary>支持的字段类型（规范形态，大小写敏感）。table 是子表（明细行），第 28 轮加入。</summary>
    public static readonly String[] Types = ["text", "textarea", "number", "amount", "date", "select", "multiSelect", "user", "department", "switch", "table"];

    /// <summary>子表列可用的字段类型：9 类标量字段，不允许再嵌套 table。</summary>
    public static readonly String[] ColumnTypes = ["text", "textarea", "number", "amount", "date", "select", "multiSelect", "user", "department", "switch"];

    /// <summary>
    /// 把外部传入的类型规范成 <see cref="Types"/> 里的写法。multiSelect 是驼峰，
    /// 不能简单 ToLowerInvariant，否则会被判成未知类型。无法识别返回 null。
    /// </summary>
    private static String? NormalizeType(String? type)
    {
        var text = (type ?? "").Trim();
        if (text.Length == 0) return "text";
        foreach (var item in Types)
        {
            if (String.Equals(item, text, StringComparison.OrdinalIgnoreCase)) return item;
        }

        return null;
    }

    /// <summary>校验并返回字段数。</summary>
    public static Int32 Check(String? schema)
    {
        var fields = Fields(schema);
        if (fields.Count == 0) throw new ApprovalException(4222, "表单至少要有一个字段");
        return fields.Count;
    }

    /// <summary>解析并逐项校验字段定义。结构不合法直接抛 4222。</summary>
    public static List<FormField> Fields(String? schema)
    {
        if (schema.IsNullOrEmpty()) throw new ApprovalException(4222, "表单结构为空");
        try
        {
            using var doc = JsonDocument.Parse(schema);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("fields", out var fields) ||
                fields.ValueKind != JsonValueKind.Array)
                throw new ApprovalException(4222, "表单结构缺少 fields");

            var keys = new HashSet<String>(StringComparer.Ordinal);
            var list = new List<FormField>();
            foreach (var field in fields.EnumerateArray())
            {
                if (!field.TryGetProperty("key", out var keyNode))
                    throw new ApprovalException(4222, "字段缺少 key");
                var key = keyNode.GetString();
                if (key.IsNullOrEmpty() || !keys.Add(key))
                    throw new ApprovalException(4222, "字段键重复或为空");

                var item = ReadField(field, key!);
                list.Add(item);
            }

            // 第 22 轮：表达式字段的静态校验。引用必须存在，依赖不能成环。
            if (list.Any(field => !field.Compute.IsNullOrEmpty() || !field.Visible.IsNullOrEmpty() || !field.RequiredWhen.IsNullOrEmpty()))
                CheckExpressions(list, keys);
            return list;
        }
        catch (ApprovalException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApprovalException(4222, "表单结构无法解析：" + ex.Message);
        }
    }

    private static FormField ReadField(JsonElement field, String key)
    {
        var label = Text(field, "label");
        var type = NormalizeType(Text(field, "type"))
            ?? throw new ApprovalException(4222, $"字段类型不支持：{key}={Text(field, "type")}");

        var item = new FormField
        {
            Key = key,
            Label = label.IsNullOrEmpty() ? key : label!,
            Type = type,
            Required = Flag(field, "required"),
            Search = Flag(field, "search"),
            Placeholder = Text(field, "placeholder"),
            Hint = Text(field, "hint"),
            MaxLength = (Int32)(Number(field, "maxLength") ?? 0),
            Min = Number(field, "min"),
            Max = Number(field, "max"),
            Options = [],
        };

        if (item.MaxLength < 0) throw new ApprovalException(4222, "字段最大长度不能为负数：" + key);
        if (item.Min != null && item.Max != null && item.Min > item.Max)
            throw new ApprovalException(4222, "字段最小值大于最大值：" + key);

        if (field.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            var values = new HashSet<String>(StringComparer.Ordinal);
            foreach (var option in options.EnumerateArray())
            {
                var value = option.ValueKind == JsonValueKind.Object ? Text(option, "value") : option.ToString();
                if (value.IsNullOrEmpty()) continue;
                if (!values.Add(value!))
                    throw new ApprovalException(4222, $"字段选项值重复：{key}={value}");
                var text = option.ValueKind == JsonValueKind.Object ? Text(option, "label") : null;
                item.Options.Add(new FieldOption { Label = text.IsNullOrEmpty() ? value! : text!, Value = value! });
            }
        }

        if (type is "select" or "multiSelect")
        {
            if (item.Options.Count == 0) throw new ApprovalException(4222, "下拉字段必须有选项：" + key);
        }

        // 第 28 轮：子表列（明细行）。列只允许 9 类标量字段，不允许嵌套 table。
        if (type == "table")
        {
            if (field.TryGetProperty("columns", out var columns) && columns.ValueKind == JsonValueKind.Array)
            {
                foreach (var column in columns.EnumerateArray())
                {
                    var columnKey = Text(column, "key");
                    if (columnKey.IsNullOrEmpty()) throw new ApprovalException(4222, "子表列缺少 key：" + key);
                    var columnType = NormalizeType(Text(column, "type"));
                    if (columnType == null || !ColumnTypes.Contains(columnType))
                        throw new ApprovalException(4222, $"子表列类型不支持（不支持嵌套子表）：{key}.{columnKey}");
                    item.Columns.Add(ReadColumn(column, columnKey!, columnType));
                }

                var columnKeys = new HashSet<String>(StringComparer.Ordinal);
                foreach (var column in item.Columns)
                {
                    if (!columnKeys.Add(column.Key)) throw new ApprovalException(4222, $"子表列 key 重复：{key}.{column.Key}");
                }
                if (item.Columns.Count == 0) throw new ApprovalException(4222, "子表至少需要一列：" + key);
            }
            else
            {
                throw new ApprovalException(4222, "子表字段缺少 columns：" + key);
            }
        }
        else if (field.TryGetProperty("columns", out var stray) && stray.ValueKind == JsonValueKind.Array && stray.GetArrayLength() > 0)
        {
            throw new ApprovalException(4222, "只有子表字段可以声明 columns：" + key);
        }

        if (field.TryGetProperty("default", out var fallback) && fallback.ValueKind != JsonValueKind.Null)
        {
            item.Default = fallback.GetRawText();
            // 默认值也要过一遍类型校验（避免设计期埋下运行时必然失败的字段），
            // 但错误码要转成 4222：这是结构问题，不是用户填错值
            try
            {
                ValidateValue(key, type, fallback, item);
            }
            catch (ApprovalException ex)
            {
                throw new ApprovalException(4222, "字段默认值不合法：" + ex.Message);
            }
        }

        // 第 22 轮：计算字段与联动表达式（纯表达式，不含 IO）。
        // 第 28 轮：子表只支持外层显隐/条件必填，不支持计算（列不参与表达式作用域）。
        item.Compute = Text(field, "compute");
        item.ComputeType = Text(field, "computeType");
        item.Visible = Text(field, "visible");
        item.RequiredWhen = Text(field, "requiredWhen");
        if (!item.Compute.IsNullOrEmpty())
        {
            if (type is not ("number" or "amount" or "text" or "textarea" or "date"))
                throw new ApprovalException(4222, "该类型不支持计算表达式：" + key);
            var computed = NormalizeType(item.ComputeType);
            if (computed is not null and not ("number" or "amount" or "text" or "textarea" or "date"))
                throw new ApprovalException(4222, "计算表达式的结果类型不支持：" + key);
            if (item.ComputeType.IsNullOrEmpty()) item.ComputeType = null;
            else item.ComputeType = computed;
        }
        else if (!item.ComputeType.IsNullOrEmpty())
        {
            throw new ApprovalException(4222, "没有计算表达式却声明了结果类型：" + key);
        }

        if (type == "table" && !item.ComputeType.IsNullOrEmpty())
            throw new ApprovalException(4222, "子表字段不支持计算表达式：" + key);

        return item;
    }

    /// <summary>读取子表的一列。列只支持标量类型：必填、选项、长度与范围与顶层字段同口径校验。</summary>
    private static FormField ReadColumn(JsonElement column, String key, String type)
    {
        var label = Text(column, "label");
        var item = new FormField
        {
            Key = key,
            Label = label.IsNullOrEmpty() ? key : label!,
            Type = type,
            Required = Flag(column, "required"),
            Placeholder = Text(column, "placeholder"),
            Hint = Text(column, "hint"),
            MaxLength = (Int32)(Number(column, "maxLength") ?? 0),
            Min = Number(column, "min"),
            Max = Number(column, "max"),
            Options = [],
        };
        if (item.MaxLength < 0) throw new ApprovalException(4222, "子表列最大长度不能为负数：" + key);
        if (item.Min != null && item.Max != null && item.Min > item.Max)
            throw new ApprovalException(4222, "子表列最小值大于最大值：" + key);

        if (column.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            var values = new HashSet<String>(StringComparer.Ordinal);
            foreach (var option in options.EnumerateArray())
            {
                var value = option.ValueKind == JsonValueKind.Object ? Text(option, "value") : option.ToString();
                if (value.IsNullOrEmpty()) continue;
                if (!values.Add(value!)) throw new ApprovalException(4222, $"子表列选项值重复：{key}={value}");
                var text = option.ValueKind == JsonValueKind.Object ? Text(option, "label") : null;
                item.Options.Add(new FieldOption { Label = text.IsNullOrEmpty() ? value! : text!, Value = value! });
            }
        }
        if (type is "select" or "multiSelect" && item.Options.Count == 0)
            throw new ApprovalException(4222, "子表下拉列必须有选项：" + key);

        if (column.TryGetProperty("default", out var fallback) && fallback.ValueKind != JsonValueKind.Null)
        {
            item.Default = fallback.GetRawText();
            try
            {
                ValidateValue(key, type, fallback, item);
            }
            catch (ApprovalException ex)
            {
                throw new ApprovalException(4222, "子表列默认值不合法：" + ex.Message);
            }
        }
        return item;
    }

    /// <summary>表达式校验：语法、函数/变量白名单、字段引用存在、计算依赖无环。</summary>
    private static void CheckExpressions(List<FormField> fields, HashSet<String> keys)
    {
        foreach (var field in fields)
        {
            if (!field.Compute.IsNullOrEmpty())
                FormExpression.Check(field.Compute, keys, $"字段「{field.Label}」的计算表达式");
            if (!field.Visible.IsNullOrEmpty())
                FormExpression.Check(field.Visible, keys, $"字段「{field.Label}」的显隐表达式");
            if (!field.RequiredWhen.IsNullOrEmpty())
                FormExpression.Check(field.RequiredWhen, keys, $"字段「{field.Label}」的必填表达式");
        }

        // 计算依赖成环直接拒绝，否则运行时反复迭代无法收敛
        var map = fields.Where(field => !field.Compute.IsNullOrEmpty()).ToDictionary(field => field.Key, field => FormExpression.References(field.Compute, keys));
        var visiting = new HashSet<String>(StringComparer.Ordinal);
        var done = new HashSet<String>(StringComparer.Ordinal);
        foreach (var key in map.Keys)
        {
            if (!VisitCompute(key)) throw new ApprovalException(4222, "计算字段存在循环依赖：" + key);
        }

        Boolean VisitCompute(String key)
        {
            if (done.Contains(key)) return true;
            if (!visiting.Add(key)) return false;
            if (map.TryGetValue(key, out var next))
            {
                foreach (var dependency in next)
                {
                    if (!VisitCompute(dependency)) return false;
                }
            }

            visiting.Remove(key);
            done.Add(key);
            return true;
        }
    }

    private static String? Text(JsonElement element, String name) =>
        element.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String ? node.GetString() : null;

    private static Boolean Flag(JsonElement element, String name) =>
        element.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.True;

    private static Decimal? Number(JsonElement element, String name)
    {
        if (!element.TryGetProperty(name, out var node)) return null;
        return node.ValueKind switch
        {
            JsonValueKind.Number => node.GetDecimal(),
            JsonValueKind.String when Decimal.TryParse(node.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>
    /// 按字段定义校验表单值。只校验结构里存在的字段；required 只对 <paramref name="requiredKeys"/> 里的键生效，
    /// 由调用方按当前节点的可编辑范围给出（开始节点用可见字段，办理节点只认本轮可编辑字段）。
    /// </summary>
    public static void ValidateValues(JsonObject data, IReadOnlyList<FormField> fields, ISet<String>? requiredKeys)
    {
        foreach (var field in fields)
        {
            if (!data.TryGetPropertyValue(field.Key, out var node) || node == null || IsBlank(node))
            {
                if (requiredKeys != null && requiredKeys.Contains(field.Key))
                    throw new ApprovalException(4221, "请填写" + field.Label);
                continue;
            }

            // 统一转成 JsonElement 走同一套校验；JsonNode 侧只负责判断空值
            using var doc = JsonDocument.Parse(node.ToJsonString());
            ValidateValue(field.Key, field.Type, doc.RootElement, field);
        }
    }

    private static Boolean IsBlank(JsonNode node)
    {
        if (node is JsonArray array) return array.Count == 0;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<String>(out var text)) return text.IsNullOrEmpty();
            return false;
        }

        return false;
    }

    /// <summary>单个值的类型校验。数字允许数字字符串（历史数据把天数存成 "3"）。</summary>
    private static void ValidateValue(String key, String type, JsonElement value, FormField field)
    {
        if (type == "table")
        {
            if (value.ValueKind != JsonValueKind.Array)
                throw new ApprovalException(4221, "子表必须是数组：" + key);
            if (value.GetArrayLength() > 200)
                throw new ApprovalException(4221, $"{field.Label}最多 200 行");
            var row = 0;
            foreach (var line in value.EnumerateArray())
            {
                row++;
                if (line.ValueKind != JsonValueKind.Object)
                    throw new ApprovalException(4221, $"{field.Label}第{row}行必须是对象");
                foreach (var column in field.Columns)
                {
                    if (!line.TryGetProperty(column.Key, out var cell) || cell.ValueKind == JsonValueKind.Null)
                    {
                        if (column.Required)
                            throw new ApprovalException(4221, $"{field.Label}第{row}行「{column.Label}」必填");
                        continue;
                    }
                    if (cell.ValueKind == JsonValueKind.String && cell.GetString().IsNullOrEmpty())
                    {
                        if (column.Required)
                            throw new ApprovalException(4221, $"{field.Label}第{row}行「{column.Label}」必填");
                        continue;
                    }
                    if (cell.ValueKind == JsonValueKind.Array && cell.GetArrayLength() == 0)
                    {
                        if (column.Required)
                            throw new ApprovalException(4221, $"{field.Label}第{row}行「{column.Label}」必填");
                        continue;
                    }
                    // 列内类型错误按「子表 行号 列名」定位，不直接暴露列键
                    try
                    {
                        ValidateValue(column.Key, column.Type, cell, column);
                    }
                    catch (ApprovalException ex)
                    {
                        throw new ApprovalException(4221, $"{field.Label}第{row}行：{ex.Message}");
                    }
                }
                // 未知列拒绝：结构里未声明的键不能混进子表
                foreach (var property in line.EnumerateObject())
                {
                    if (!field.Columns.Any(column => column.Key == property.Name))
                        throw new ApprovalException(4221, $"{field.Label}第{row}行包含未知列：{property.Name}");
                }
            }
            return;
        }

        switch (type)
        {
            case "number":
            case "amount":
                {
                    var number = AsDecimal(value);
                    if (number == null) throw new ApprovalException(4221, "字段必须是数字：" + key);
                    if (type == "amount" && number < 0) throw new ApprovalException(4221, "金额不能为负数：" + key);
                    if (field.Min != null && number < field.Min) throw new ApprovalException(4221, $"{field.Label}不能小于{field.Min}");
                    if (field.Max != null && number > field.Max) throw new ApprovalException(4221, $"{field.Label}不能大于{field.Max}");
                    break;
                }
            case "date":
                if (value.ValueKind != JsonValueKind.String || !DateTime.TryParse(value.GetString(), out _))
                    throw new ApprovalException(4221, "字段必须是日期：" + key);
                break;
            case "select":
                {
                    if (value.ValueKind == JsonValueKind.Array || value.ValueKind == JsonValueKind.Object)
                        throw new ApprovalException(4221, "字段必须是单个选项：" + key);
                    var text = Scalar(value);
                    if (!field.Options.Any(option => String.Equals(option.Value, text, StringComparison.Ordinal)))
                        throw new ApprovalException(4221, $"{field.Label}不在可选范围内");
                    break;
                }
            case "multiSelect":
                {
                    if (value.ValueKind != JsonValueKind.Array)
                        throw new ApprovalException(4221, "字段必须是选项数组：" + key);
                    foreach (var item in value.EnumerateArray())
                    {
                        var text = Scalar(item);
                        if (!field.Options.Any(option => String.Equals(option.Value, text, StringComparison.Ordinal)))
                            throw new ApprovalException(4221, $"{field.Label}包含不可选的选项：{text}");
                    }
                    break;
                }
            case "user":
            case "department":
                if (value.ValueKind == JsonValueKind.Array) throw new ApprovalException(4221, "字段必须是单个编号：" + key);
                if (AsDecimal(value) is not > 0) throw new ApprovalException(4221, "字段必须是有效编号：" + key);
                break;
            case "switch":
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new ApprovalException(4221, "字段必须是开关值：" + key);
                break;
            default:
                if (value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    throw new ApprovalException(4221, "字段必须是文本：" + key);
                if (field.MaxLength > 0 && Scalar(value).Length > field.MaxLength)
                    throw new ApprovalException(4221, $"{field.Label}不能超过{field.MaxLength}个字符");
                break;
        }
    }

    private static String Scalar(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();

    private static Decimal? AsDecimal(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number) return value.GetDecimal();
        if (value.ValueKind == JsonValueKind.String &&
            Decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    /// <summary>字段键。结构不合法时返回空集，调用方再决定是否校验。</summary>
    public static HashSet<String> Keys(String? schema)
    {
        var keys = new HashSet<String>(StringComparer.Ordinal);
        if (schema.IsNullOrEmpty()) return keys;
        try
        {
            using var doc = JsonDocument.Parse(schema);
            if (!doc.RootElement.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
                return keys;
            foreach (var field in fields.EnumerateArray())
            {
                if (field.TryGetProperty("key", out var keyNode))
                {
                    var key = keyNode.GetString();
                    if (!key.IsNullOrEmpty()) keys.Add(key);
                }
            }
        }
        catch
        {
            return keys;
        }

        return keys;
    }

    /// <summary>标记了 search 的字段键，逗号分隔。发布时写入表单版本，运行时按这些键维护字段值索引。</summary>
    public static String SearchableKeys(String? schema)
    {
        if (schema.IsNullOrEmpty()) return "";
        var keys = new List<String>();
        using var doc = JsonDocument.Parse(schema);
        if (!doc.RootElement.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
            return "";
        foreach (var field in fields.EnumerateArray())
        {
            if (!field.TryGetProperty("key", out var keyNode)) continue;
            var key = keyNode.GetString();
            if (key.IsNullOrEmpty()) continue;
            var search = field.TryGetProperty("search", out var flag) && flag.ValueKind == JsonValueKind.True;
            if (search) keys.Add(key);
        }

        return String.Join(",", keys);
    }

    /// <summary>字段键和显示名。结构不合法时返回空集，不抛异常（调用方都是只读展示）。</summary>
    public static List<(String Key, String Label)> Labels(String? schema)
    {
        try
        {
            return LabelsDetailed(schema).Select(field => (field.Key, field.Label)).ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>完整字段定义。结构不合法时返回空集（只读展示的场景不该因设计态脏数据而报错）。</summary>
    public static List<FormField> LabelsDetailed(String? schema)
    {
        try
        {
            return Fields(schema);
        }
        catch
        {
            return [];
        }
    }

    /// <summary>需要参与必填校验的字段键：可见且未标只读的那些（只读字段由服务端回填，不该拦用户）。</summary>
    public static HashSet<String> RequiredKeys(String? schema, IReadOnlyDictionary<String, String>? access)
    {
        var keys = new HashSet<String>(StringComparer.Ordinal);
        foreach (var field in LabelsDetailed(schema))
        {
            if (!field.Required) continue;
            if (access != null && access.TryGetValue(field.Key, out var mode) && mode is "readonly" or "hidden") continue;
            keys.Add(field.Key);
        }

        return keys;
    }
}

/// <summary>表单字段定义。schema 里的一项。</summary>
public sealed class FormField
{
    /// <summary>字段键。表单值 JSON 的键名。</summary>
    public String Key { get; set; } = "";

    /// <summary>显示名。</summary>
    public String Label { get; set; } = "";

    /// <summary>字段类型，见 <see cref="FormSchema.Types"/>。</summary>
    public String Type { get; set; } = "text";

    /// <summary>是否必填。</summary>
    public Boolean Required { get; set; }

    /// <summary>是否参与关键字检索。</summary>
    public Boolean Search { get; set; }

    /// <summary>输入提示。</summary>
    public String? Placeholder { get; set; }

    /// <summary>字段说明。</summary>
    public String? Hint { get; set; }

    /// <summary>文本最大长度，0 表示不限。</summary>
    public Int32 MaxLength { get; set; }

    /// <summary>数字最小值。</summary>
    public Decimal? Min { get; set; }

    /// <summary>数字最大值。</summary>
    public Decimal? Max { get; set; }

    /// <summary>默认值，保留原始 JSON 文本以保住数字/布尔类型。</summary>
    public String? Default { get; set; }

    /// <summary>下拉与多选的选项。</summary>
    public List<FieldOption> Options { get; set; } = [];

    /// <summary>计算表达式（第 22 轮）。服务端求值并回填，客户端提交的计算值不采信。</summary>
    public String? Compute { get; set; }

    /// <summary>计算结果类型。缺省按字段类型。</summary>
    public String? ComputeType { get; set; }

    /// <summary>显隐表达式。false 时隐藏（不拦截必填，也不可提交）。</summary>
    public String? Visible { get; set; }

    /// <summary>条件必填表达式。字段标了 required 时才参与判断，为 false 时本规则不拦。</summary>
    public String? RequiredWhen { get; set; }

    /// <summary>子表列（仅 type=table 使用）。列只支持标量类型，不支持嵌套子表，不参与计算表达式。</summary>
    public List<FormField> Columns { get; set; } = [];
}

/// <summary>下拉选项。</summary>
public sealed class FieldOption
{
    /// <summary>显示名。</summary>
    public String Label { get; set; } = "";

    /// <summary>提交值。</summary>
    public String Value { get; set; } = "";
}
