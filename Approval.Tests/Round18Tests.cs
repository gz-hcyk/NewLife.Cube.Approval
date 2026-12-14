using Approval.Data;
using Approval.Data.Entities;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 18 轮：表单字段类型化与组合条件。
/// 目标：旧结构（无 type）保持完全兼容；新类型在设计与运行两侧都有校验；排他出线支持 and/or 组合。
/// </summary>
[Collection("approval")]
public class Round18Tests
{
    /// <summary>旧结构不带 type，按单行文本处理，发布与发起都不受影响。</summary>
    [Fact]
    public void Legacy_schema_without_type_defaults_to_text()
    {
        const String schema = """{"fields":[{"key":"studentUserId"},{"key":"reason","label":"事由","search":true}]}""";
        var fields = FormSchema.Fields(schema);
        Assert.Equal(2, fields.Count);
        Assert.All(fields, field => Assert.Equal("text", field.Type));
        Assert.Equal("事由", fields[1].Label);
        Assert.True(fields[1].Search);

        // 旧结构保存与发布不变，字段数按 key 统计
        var mark = Mark();
        var form = new ApprovalFormDefinition { Code = mark + "-legacy", Name = "旧结构", Enable = true };
        form.Insert();
        var draft = form.SaveDraft(schema);
        Assert.Equal(2, draft.FieldCount);
        var published = form.Publish(0);
        Assert.Equal("reason", published.SearchableKeys);

        // 文本字段仍接受任意字符串，不因类型化为 text 而变严
        var data = FieldRules.ParseObject("""{"studentUserId":1,"reason":"回家"}""");
        FieldRules.Validate(schema, data, null);
    }

    /// <summary>结构校验：类型白名单、下拉必选项、选项值唯一、默认值须符合类型、数值区间自洽。</summary>
    [Fact]
    public void Schema_check_rejects_bad_definition()
    {
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"unknown"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"select","options":[]}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"select","options":[{"value":"x"},{"value":"x"}]}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","min":5,"max":1}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","default":"abc"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"text","maxLength":-1}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a"},{"key":"a"}]}"""));

        // 合法定义不抛，字段元数据完整带出
        var fields = FormSchema.Fields("""
            {"fields":[
              {"key":"days","type":"number","label":"天数","required":true,"min":0,"max":365,"default":1},
              {"key":"type","type":"select","label":"假别","options":[{"label":"事假","value":"personal"},{"label":"病假","value":"sick"}]}
            ]}
            """);
        Assert.Equal("number", fields[0].Type);
        Assert.True(fields[0].Required);
        Assert.Equal(0m, fields[0].Min!.Value);
        Assert.Equal(365m, fields[0].Max!.Value);
        Assert.Equal("1", fields[0].Default);
        Assert.Equal(2, fields[1].Options.Count);
        Assert.Equal("事假", fields[1].Options[0].Label);
    }

    /// <summary>值校验：数字、金额、日期、单选、多选、编号、开关各自的类型边界。</summary>
    [Fact]
    public void Value_validation_covers_each_type()
    {
        const String schema = """
            {"fields":[
              {"key":"days","type":"number","label":"天数","min":0,"max":30},
              {"key":"amount","type":"amount","label":"金额"},
              {"key":"day","type":"date","label":"日期"},
              {"key":"leaveType","type":"select","label":"假别","options":[{"value":"personal"},{"value":"sick"}]},
              {"key":"tags","type":"multiSelect","label":"标签","options":[{"value":"urgent"},{"value":"normal"}]},
              {"key":"owner","type":"user","label":"负责人"},
              {"key":"urgent","type":"switch","label":"加急"}
            ]}
            """;
        var fields = FormSchema.Fields(schema);

        // 合法值全通过
        FormSchema.ValidateValues(FieldRules.ParseObject("""
            {"days":3,"amount":12.5,"day":"2026-12-14","leaveType":"sick","tags":["urgent"],"owner":7,"urgent":true}
            """), fields, null);

        // 数字允许数字字符串（历史数据把天数存成 "3"），但超区间拒绝
        FormSchema.ValidateValues(FieldRules.ParseObject("""{"days":"3"}"""), fields, null);
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"days":"abc"}"""), fields, null));
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"days":31}"""), fields, null));
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"amount":-1}"""), fields, null));

        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"day":"昨天"}"""), fields, null));
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"leaveType":"annual"}"""), fields, null));
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"tags":["unknown"]}"""), fields, null));
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"tags":"urgent"}"""), fields, null));
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"owner":0}"""), fields, null));
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"urgent":"yes"}"""), fields, null));
    }

    /// <summary>必填只对可见且非只读的字段生效，避免服务端回填的只读键拦住用户。</summary>
    [Fact]
    public void Required_keys_skip_readonly_and_hidden_fields()
    {
        const String schema = """
            {"fields":[
              {"key":"studentUserId","type":"user","label":"学生","required":true},
              {"key":"reason","type":"text","label":"事由","required":true},
              {"key":"days","type":"number","label":"天数","required":true}
            ]}
            """;
        var rules = new Dictionary<String, String>(StringComparer.Ordinal)
        {
            ["studentUserId"] = "readonly",
            ["reason"] = "editable",
            ["days"] = "hidden",
        };
        var required = FormSchema.RequiredKeys(schema, rules);
        Assert.Single(required);
        Assert.Contains("reason", required);

        // 事由缺失被拦；只读的学生、隐藏的天数不在此节点的必填范围
        Throws(4221, () => FormSchema.ValidateValues(FieldRules.ParseObject("""{"studentUserId":1}"""), FormSchema.Fields(schema), required));
        FormSchema.ValidateValues(FieldRules.ParseObject("""{"studentUserId":1,"reason":"回家"}"""), FormSchema.Fields(schema), required);
    }

    /// <summary>发起侧端到端：必填缺失 4221，类型不符 4221，合法值落库后原样读回。</summary>
    [Fact]
    public void Start_rejects_missing_required_and_wrong_type()
    {
        var mark = Mark();
        var approver = MakeUser("d18-ap-" + mark, "审批人");
        var student = MakeUser("d18-stu-" + mark, "学生乙");
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "类型表单", Enable = true };
        form.Insert();
        form.SaveDraft("""
            {"fields":[
              {"key":"studentUserId","type":"user","label":"学生"},
              {"key":"reason","type":"text","label":"事由","required":true},
              {"key":"days","type":"number","label":"天数","required":true,"min":0,"max":30},
              {"key":"leaveType","type":"select","label":"假别","options":[{"label":"事假","value":"personal"},{"label":"病假","value":"sick"}]}
            ]}
            """);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "类型流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(Chain(approver.ID));
        process.Publish(0);

        // 事由缺失
        Throws(4221, () => ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = """{"studentUserId":""" + student.ID + ""","days":2}""",
            RequestId = "d18-m-" + mark,
        }));

        // 天数超区间
        Throws(4221, () => ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = """{"studentUserId":""" + student.ID + ""","reason":"回家","days":99}""",
            RequestId = "d18-r-" + mark,
        }));

        // 假别不在选项内
        Throws(4221, () => ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = """{"studentUserId":""" + student.ID + ""","reason":"回家","days":2,"leaveType":"annual"}""",
            RequestId = "d18-o-" + mark,
        }));

        // 合法：数字与单选原样落库
        var inst = ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = """{"studentUserId":""" + student.ID + ""","reason":"回家","days":2,"leaveType":"sick"}""",
            RequestId = "d18-ok-" + mark,
        });
        var saved = FieldRules.ParseObject(ApprovalFormData.FindById(inst.Id)!.Data);
        Assert.Equal(2, saved["days"]!.GetValue<Int32>());
        Assert.Equal("sick", saved["leaveType"]!.GetValue<String>());
    }

    /// <summary>AND/OR 组合条件：且要全真、或要一真，空 items 判假不投毒。</summary>
    [Fact]
    public void Exclusive_supports_and_or_conditions()
    {
        var graph = FlowGraph.Parse("""
            {"nodes":[
              {"key":"s","type":"start","name":"开始"},
              {"key":"x","type":"exclusive","name":"分支"},
              {"key":"long","type":"approve","name":"长假","assignee":{"type":"user","userIds":[1]}},
              {"key":"short","type":"approve","name":"短假","assignee":{"type":"user","userIds":[1]}},
              {"key":"e","type":"end","name":"结束"}],
             "edges":[
              {"key":"e1","from":"s","to":"x"},
              {"key":"e2","from":"x","to":"long","priority":1,"condition":{"logic":"and","items":[
                {"field":"days","op":"ge","value":3},{"field":"leaveType","op":"eq","value":"personal"}]}},
              {"key":"e3","from":"x","to":"short","priority":2,"condition":{"logic":"or","items":[
                {"field":"days","op":"lt","value":3},{"field":"leaveType","op":"eq","value":"sick"}]}},
              {"key":"e4","from":"x","to":"e","default":true,"priority":9},
              {"key":"e5","from":"long","to":"e"},{"key":"e6","from":"short","to":"e"}]}
            """);
        graph.Validate();

        // 且：两个都成立才走长假
        Assert.Equal("long", graph.Choose("x", """{"days":5,"leaveType":"personal"}""", 1, 0).To);
        // 且：只有一条成立 → 落到「或」出线（天数 5 不 lt 3，假别 sick 成立）
        Assert.Equal("short", graph.Choose("x", """{"days":5,"leaveType":"sick"}""", 1, 0).To);
        // 或：第一条成立即可
        Assert.Equal("short", graph.Choose("x", """{"days":1,"leaveType":"personal"}""", 1, 0).To);
        // 都不成立走默认
        Assert.True(graph.Choose("x", """{"days":5,"leaveType":"annual"}""", 1, 0).Default);
        // 字段缺失按不成立处理
        Assert.True(graph.Choose("x", """{}""", 1, 0).Default);
    }

    /// <summary>条件结构校验：logic 只认 and/or，组合与叶子不能混填，空组合与非法比较符直接被拒。</summary>
    [Fact]
    public void Condition_structure_is_validated()
    {
        Throws(4222, () => ParseWith(ExclusiveGraph("""{"logic":"xor","items":[{"field":"days","op":"ge","value":1}]}""")).Validate());
        Throws(4222, () => ParseWith(ExclusiveGraph("""{"logic":"and","field":"days","items":[{"field":"days","op":"ge","value":1}]}""")).Validate());
        Throws(4222, () => ParseWith(ExclusiveGraph("""{"logic":"and","items":[]}""")).Validate());
        Throws(4222, () => ParseWith(ExclusiveGraph("""{"items":[{"field":"days","op":"ge","value":1}]}""")).Validate());
        Throws(4222, () => ParseWith(ExclusiveGraph("""{"field":"days","op":"like","value":"1"}""")).Validate());
        // 同时写 field 与 var 属于歧义条件，直接拒
        Throws(4222, () => ParseWith(ExclusiveGraph("""{"field":"days","var":"applicant.userId","op":"eq","value":1}""")).Validate());
        // 两者都空等于没有比较对象
        Throws(4222, () => ParseWith(ExclusiveGraph("""{"op":"eq","value":1}""")).Validate());

        // 「属于」写成逗号串的存量数据就地规范化成数组，不报错
        var lenient = ParseWith(ExclusiveGraph("""{"field":"days","op":"in","value":"1,3"}"""));
        lenient.Validate();
        Assert.IsType<System.Text.Json.Nodes.JsonArray>(lenient.Edges.Single(edge => edge.Key == "e2").Condition!.Value);
    }

    /// <summary>
    /// 空 items 的 and 不许恒真：否则一旦绕过设计期校验（历史脏数据直接写库），
    /// 排他出线就会无条件命中，把默认出线彻底架空。
    /// </summary>
    [Fact]
    public void Empty_and_condition_never_matches()
    {
        var graph = new FlowGraph();
        graph.Nodes.Add(new FlowNode { Key = "x", Type = "exclusive", Name = "排他" });
        graph.Nodes.Add(new FlowNode { Key = "y", Type = "end", Name = "结束" });
        graph.Edges.Add(new FlowEdge { Key = "e2", From = "x", To = "y", Priority = 1, Condition = new FlowCondition { Logic = "and", Items = [] } });
        graph.Edges.Add(new FlowEdge { Key = "e3", From = "x", To = "y", Default = true, Priority = 9 });

        // 运行时不走 Validate，直接求值：空 and 必须判假，落到默认出线
        Assert.True(graph.Choose("x", "{}", 1, 0).Default);
        Assert.Equal("e3", graph.Choose("x", "{}", 1, 0).Key);
    }

    private static FlowGraph ParseWith(String definition) => FlowGraph.Parse(definition);

    private static String ExclusiveGraph(String condition) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"x\",\"type\":\"exclusive\",\"name\":\"分支\"}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[" +
        "{\"key\":\"e1\",\"from\":\"s\",\"to\":\"x\"}," +
        "{\"key\":\"e2\",\"from\":\"x\",\"to\":\"e\",\"priority\":1,\"condition\":" + condition + "}," +
        "{\"key\":\"e3\",\"from\":\"x\",\"to\":\"e\",\"default\":true,\"priority\":9}]}";

    private static String Chain(Int32 approverId) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static User MakeUser(String name, String display)
    {
        var role = Role.Add("第18轮-" + name, false, "切片");
        var user = User.Add(name, "pass1234", role.ID, display);
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];

    private static void Throws(Int32 code, Action action)
    {
        var ex = Assert.Throws<ApprovalException>(action);
        Assert.Equal(code, ex.Code);
    }
}
