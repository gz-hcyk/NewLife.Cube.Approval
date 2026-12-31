using System.Text.Json.Nodes;
using Approval.Data.Entities;
using NewLife;

namespace Approval.Data;

/// <summary>按节点强制表单字段可编辑、只读或隐藏。</summary>
public static class FieldRules
{
    /// <summary>节点上的字段权限。没写的字段按可编辑。</summary>
    public static Dictionary<String, String> ForNode(FlowGraph graph, String? nodeKey)
    {
        var map = new Dictionary<String, String>(StringComparer.Ordinal);
        var node = nodeKey.IsNullOrEmpty() ? null : graph.FindNode(nodeKey!);
        if (node == null) return map;
        foreach (var field in node.Fields)
        {
            if (!field.Key.IsNullOrEmpty()) map[field.Key] = field.Access;
        }

        return map;
    }

    /// <summary>给界面用的字段清单。隐藏字段也返回，由调用方不展示。</summary>
    /// <remarks>第 18 轮起带上字段类型与校验元数据，前端按 type 渲染对应控件；旧结构没有 type 时为 text。</remarks>
    public static IList<FieldView> Views(String? schema, FlowNode? node) =>
        Views(schema, node, null);

    /// <summary>给界面用的字段清单，可附加已保存的表单值。</summary>
    public static IList<FieldView> Views(String? schema, FlowNode? node, String? data) =>
        Views(schema, node, data, null);

    /// <summary>
    /// 给界面用的字段清单，附表达式求值结果。传入上下文时会计算显隐、条件必填并回填计算值；
    /// 不传则只返回原始定义（设计器、岗位配置等静态场景）。
    /// </summary>
    public static IList<FieldView> Views(String? schema, FlowNode? node, String? data, FormContext? context)
    {
        var rules = ForNode(node);
        var values = data.IsNullOrEmpty() ? null : ParseObject(data);
        var evaluation = context != null ? FormRuntime.Apply(schema, values ?? new JsonObject(), context) : null;
        if (context != null && values == null) values = evaluation!.Data;

        var list = FormSchema.LabelsDetailed(schema).Select(field =>
        {
            var view = new FieldView
            {
                Key = field.Key,
                Label = field.Label,
                Type = field.Type,
                Required = field.Required,
                Search = field.Search,
                Placeholder = field.Placeholder,
                Hint = field.Hint,
                MaxLength = field.MaxLength,
                Min = field.Min,
                Max = field.Max,
                Options = field.Options.Select(option => new OptionView { Label = option.Label, Value = option.Value }).ToList(),
                Access = rules.TryGetValue(field.Key, out var access) ? access : "editable",
                Compute = field.Compute,
                Visible = field.Visible,
                RequiredWhen = field.RequiredWhen,
                Columns = field.Columns.Select(column => new FieldView
                {
                    Key = column.Key,
                    Label = column.Label,
                    Type = column.Type,
                    Required = column.Required,
                    Placeholder = column.Placeholder,
                    Hint = column.Hint,
                    MaxLength = column.MaxLength,
                    Min = column.Min,
                    Max = column.Max,
                    Options = column.Options.Select(option => new OptionView { Label = option.Label, Value = option.Value }).ToList(),
                    Default = column.Default != null ? JsonNode.Parse(column.Default) : null,
                }).ToList(),
            };

            if (field.Default != null) view.Default = JsonNode.Parse(field.Default);
            if (values != null && values.TryGetPropertyValue(field.Key, out var saved)) view.Value = saved?.DeepClone();
            return view;
        }).ToList();

        if (evaluation != null) ApplyEvaluation(list, evaluation);
        return list;
    }

    /// <summary>给已做表达式求值的字段清单附上显隐与条件必填。被显隐表达式隐藏的字段改为 hidden。</summary>
    public static void ApplyEvaluation(IList<FieldView> views, FormEvaluation evaluation)
    {
        foreach (var view in views)
        {
            if (evaluation.Hidden.Contains(view.Key)) view.Access = "hidden";
            if (evaluation.NotRequired.Contains(view.Key)) view.Required = false;
            view.Computed = evaluation.Computed.Contains(view.Key);
        }
    }

    /// <summary>
    /// 发起侧校验：先回填计算字段，再按表达式结果（隐藏/条件免填）限定必填范围，最后做类型校验。
    /// 没有表达式的表单与旧行为完全等价。
    /// </summary>
    public static FormEvaluation ValidateStart(String? schema, JsonObject data, IReadOnlyDictionary<String, String>? rules, FormContext context)
    {
        var evaluation = FormRuntime.Apply(schema, data, context);
        ValidateEvaluated(schema, data, rules, evaluation);
        return evaluation;
    }

    /// <summary>办理侧校验，口径同 <see cref="ValidateStart"/>。</summary>
    public static FormEvaluation ValidateHandle(String? schema, JsonObject data, IReadOnlyDictionary<String, String>? rules, FormContext context)
    {
        var evaluation = FormRuntime.Apply(schema, data, context);
        // 办理阶段隐藏字段可能在上个节点填过，保留原值即可，不再要求本节点填
        ValidateEvaluated(schema, data, rules, evaluation);
        return evaluation;
    }

    private static void ValidateEvaluated(String? schema, JsonObject data, IReadOnlyDictionary<String, String>? rules, FormEvaluation evaluation)
    {
        var fields = FormSchema.LabelsDetailed(schema);
        if (fields.Count == 0) return;
        var required = FormSchema.RequiredKeys(schema, rules);
        required.ExceptWith(evaluation.Hidden);
        required.ExceptWith(evaluation.NotRequired);
        FormSchema.ValidateValues(data, fields, required);
    }

    /// <summary>计算字段由服务端求值，客户端提交的计算值忽略。</summary>
    public static void DropComputed(JsonObject posted, FormEvaluation evaluation)
    {
        foreach (var key in evaluation.Computed) posted.Remove(key);
    }

    /// <summary>某个节点的字段权限表。</summary>
    private static Dictionary<String, String> ForNode(FlowNode? node)
    {
        var rules = new Dictionary<String, String>(StringComparer.Ordinal);
        if (node == null) return rules;
        foreach (var field in node.Fields)
        {
            if (!field.Key.IsNullOrEmpty()) rules[field.Key] = field.Access;
        }

        return rules;
    }

    /// <summary>解析表单对象。空串当成空对象。</summary>
    public static JsonObject ParseObject(String? data)
    {
        try
        {
            return JsonNode.Parse(data.IsNullOrEmpty() ? "{}" : data!) as JsonObject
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
    }

    /// <summary>发起时：隐藏字段不能出现，未知字段拒绝。只读字段除学生外不能由客户端写入。</summary>
    public static void GuardStart(JsonObject posted, IReadOnlyDictionary<String, String> rules, ISet<String> schemaKeys)
    {
        GuardStart(posted, rules, schemaKeys, null);
    }

    /// <summary>发起时校验，附加表达式求值结果：被显隐表达式隐藏的字段等同 hidden。</summary>
    public static void GuardStart(JsonObject posted, IReadOnlyDictionary<String, String> rules, ISet<String> schemaKeys, FormEvaluation? evaluation)
    {
        foreach (var key in posted.Select(e => e.Key).ToList())
        {
            if (!schemaKeys.Contains(key))
                throw new ApprovalException(4221, "表单没有这个字段：" + key);
            if (evaluation != null && evaluation.Hidden.Contains(key))
                throw new ApprovalException(4221, "隐藏字段不可提交：" + key);
            var access = AccessOf(rules, key);
            if (access == "hidden")
                throw new ApprovalException(4221, "隐藏字段不可提交：" + key);
            if (access == "readonly" && key != "studentUserId")
                throw new ApprovalException(4221, "只读字段不可修改：" + key);
        }
    }

    /// <summary>按字段定义做必填和类型校验。access 为当前节点字段权限，用来判断哪些必填字段真的需要用户填。</summary>
    public static void Validate(String? schema, JsonObject data, IReadOnlyDictionary<String, String>? rules)
    {
        var fields = FormSchema.LabelsDetailed(schema);
        if (fields.Count == 0) return;
        FormSchema.ValidateValues(data, fields, FormSchema.RequiredKeys(schema, rules));
    }

    /// <summary>
    /// 同意或驳回时合并可编辑字段。只读值必须和当前值相同，隐藏字段不能出现。
    /// 学生字段即使标成可编辑，也不能改成另一个人。
    /// </summary>
    public static JsonObject Merge(JsonObject current, JsonObject? posted, IReadOnlyDictionary<String, String> rules, ISet<String> schemaKeys, Int32 subjectUserId)
    {
        if (posted == null || posted.Count == 0) return current;
        foreach (var item in posted)
        {
            if (!schemaKeys.Contains(item.Key))
                throw new ApprovalException(4221, "表单没有这个字段：" + item.Key);
            var access = AccessOf(rules, item.Key);
            if (access == "hidden")
                throw new ApprovalException(4221, "隐藏字段不可提交：" + item.Key);
            if (access == "readonly")
            {
                if (!Same(current, item.Key, item.Value))
                    throw new ApprovalException(4221, "只读字段不可修改：" + item.Key);
                continue;
            }

            current[item.Key] = item.Value == null ? null : JsonNode.Parse(item.Value.ToJsonString());
        }

        if (ReadInt(current, "studentUserId") != subjectUserId)
            throw new ApprovalException(4221, "学生字段必须与业务主体一致");
        return current;
    }

    private static String AccessOf(IReadOnlyDictionary<String, String> rules, String key) =>
        rules.TryGetValue(key, out var access) ? access : "editable";

    private static Boolean Same(JsonObject current, String key, JsonNode? posted)
    {
        current.TryGetPropertyValue(key, out var old);
        if (old == null && posted == null) return true;
        if (old == null || posted == null) return false;
        return old.ToJsonString() == posted.ToJsonString();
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
}

/// <summary>一个字段在某个节点上的展示。</summary>
public sealed class FieldView
{
    /// <summary>字段键。</summary>
    public String Key { get; set; } = "";

    /// <summary>显示名。</summary>
    public String Label { get; set; } = "";

    /// <summary>editable、readonly 或 hidden。</summary>
    public String Access { get; set; } = "editable";

    /// <summary>字段类型。旧结构没有 type 时为 text。</summary>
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

    /// <summary>下拉与多选的选项。</summary>
    public List<OptionView> Options { get; set; } = [];

    /// <summary>该字段由计算表达式得出（只读，客户端提交值被忽略）。</summary>
    public Boolean Computed { get; set; }

    /// <summary>计算表达式原文，供前端本地预演。</summary>
    public String? Compute { get; set; }

    /// <summary>显隐表达式原文，供前端本地预演。</summary>
    public String? Visible { get; set; }

    /// <summary>条件必填表达式原文，供前端本地预演。</summary>
    public String? RequiredWhen { get; set; }

    /// <summary>默认值。</summary>
    public JsonNode? Default { get; set; }

    /// <summary>子表列（仅 type=table 时有值）。列是字段定义的子集：标量类型，不含嵌套子表。</summary>
    public List<FieldView> Columns { get; set; } = [];

    /// <summary>已保存的表单值。</summary>
    public JsonNode? Value { get; set; }
}

/// <summary>下拉选项的界面形态。</summary>
public sealed class OptionView
{
    /// <summary>显示名。</summary>
    public String Label { get; set; } = "";

    /// <summary>提交值。</summary>
    public String Value { get; set; } = "";
}
