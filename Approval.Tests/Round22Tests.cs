using System.Text.Json.Nodes;
using Approval.Data;
using Approval.Data.Entities;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 22 轮：表达式引擎 + 计算字段 + 显隐/条件必填联动。
/// 目标：表达式纯计算、无 IO；计算字段服务端求值；显隐字段不拦必填也不可提交；表达式字段在发布期静态校验。
/// </summary>
[Collection("approval")]
public class Round22Tests
{
    /// <summary>表达式必须无 IO：访问 fetch 等宿主对象会直接失败（服务端只注入纯数据作用域）。</summary>
    [Fact]
    public void Expression_has_no_host_io()
    {
        var scope = new JsonObject { ["days"] = 1 };

        // 白名单外标识符在静态校验被拒
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","compute":"fetch('/x')"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","compute":"process.exit(1)"}]}"""));

        // 运行时直接调用宿主对象同样失败
        Assert.Throws<ApprovalException>(() => FormExpression.Eval("fetch('http://example.com')", scope));
    }

    /// <summary>死循环场景交给语句数/时长上限兜底，不允许表达式把审批事务卡死。</summary>
    [Fact]
    public void Expression_has_hard_bounds()
    {
        var scope = new JsonObject();
        Assert.Throws<ApprovalException>(() => FormExpression.Eval("(function(){ var i = 0; while (i < 100000) { i++; } return i; })()", scope));
    }

    /// <summary>表达式求值：算术、逻辑、字符串、内置函数与上下文对象。</summary>
    [Fact]
    public void Expression_evaluates_with_functions_and_context()
    {
        var scope = new JsonObject
        {
            ["days"] = 3,
            ["reason"] = "回家",
            ["opt"] = null,
            ["amount"] = 12.5m,
            ["tags"] = new JsonArray("a", "b"),
            ["applicant"] = new JsonObject { ["userId"] = 7, ["departmentId"] = 2 },
            ["initiator"] = new JsonObject { ["userId"] = 7, ["departmentId"] = 2 },
        };

        Assert.Equal("13", FormExpression.Eval("days * 2 + applicant.userId", scope)!.ToJsonString());
        Assert.Equal("4.5", FormExpression.Eval("ROUND(days * 1.5, 1)", scope)!.ToJsonString());
        Assert.Equal("短", Value(FormExpression.Eval("IF(days >= 3, '短', '长')", scope)));
        Assert.Equal("true", FormExpression.Eval("AND(days > 1, applicant.departmentId == 2)", scope)!.ToJsonString());
        Assert.Equal("true", FormExpression.Eval("OR(false, NOT(INCLUDES(reason, '假')))", scope)!.ToJsonString());
        Assert.Equal("回家-3-2", Value(FormExpression.Eval("CONCAT(reason, '-', days, '-', LEN(tags))", scope)));
        Assert.Equal("true", FormExpression.Eval("EMPTY(opt) && COALESCE(opt, 'x') == 'x'", scope)!.ToJsonString());
        Assert.Equal("15.5", FormExpression.Eval("SUM(days, amount)", scope)!.ToJsonString());
        Assert.Equal("回", Value(FormExpression.Eval("LEFT(reason, 1)", scope)));

        // 语法/运行错误统一 4221，不把内部异常抛给调用方
        Assert.Throws<ApprovalException>(() => FormExpression.Eval("days +", scope));
        Assert.Throws<ApprovalException>(() => FormExpression.Eval("unknownName + 1", scope));
    }

    /// <summary>静态校验：未定义标识符、未白名单函数、语法错误、计算循环依赖都在结构校验阶段拒绝。</summary>
    [Fact]
    public void Schema_check_rejects_bad_expressions()
    {
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","compute":"b + 1"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","compute":"EVIL(1)"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","compute":"1 +"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","compute":"a + 1"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","compute":"b + 1"},{"key":"b","type":"number","compute":"a + 1"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"select","options":[{"value":"x"}],"compute":"'x'"}]}"""));
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"number","visible":"b > 1"}]}"""));

        // 合法表达式通过，并正确识别依赖
        const String schema = """
            {"fields":[
              {"key":"days","type":"number","label":"天数"},
              {"key":"total","type":"number","label":"折算","compute":"days * 2","computeType":"number"},
              {"key":"note","type":"text","label":"说明","visible":"total > 2","requiredWhen":"total > 2"}
            ]}
            """;
        var fields = FormSchema.Fields(schema);
        Assert.Equal("days * 2", fields[1].Compute);
        Assert.Equal("total > 2", fields[2].Visible);
        Assert.Contains("days", FormExpression.References(fields[1].Compute, FormSchema.Keys(schema)));
        Assert.DoesNotContain("days", FormExpression.References(fields[2].Visible, FormSchema.Keys(schema)));
        Assert.Contains("total", FormExpression.References(fields[2].Visible, FormSchema.Keys(schema)));
    }

    /// <summary>计算字段由服务端求值回填；显隐字段拦截提交但不拦必填；条件必填按表达式生效。</summary>
    [Fact]
    public void Runtime_applies_compute_visibility_and_required_when()
    {
        const String schema = """
            {"fields":[
              {"key":"days","type":"number","label":"天数","required":true},
              {"key":"daysText","type":"text","label":"天数文本","compute":"'共' + days + '天'"},
              {"key":"reason","type":"text","label":"事由","required":true,"requiredWhen":"days > 7"},
              {"key":"detail","type":"text","label":"长假说明","visible":"days > 7"}
            ]}
            """;
        var context = new FormContext { ApplicantId = 1, ApplicantDepartmentId = 1 };

        // 短假：事由不要求、长假说明隐藏
        var shortData = new JsonObject { ["days"] = 3, ["daysText"] = "客户端伪造" };
        var shortEval = FormRuntime.Apply(schema, shortData, context);
        Assert.Equal("共3天", shortData["daysText"]!.GetValue<String>());
        Assert.Contains("detail", shortEval.Hidden);
        Assert.Contains("reason", shortEval.NotRequired);
        Assert.DoesNotContain("daysText", shortEval.Hidden);
        Assert.True(shortEval.Computed.Contains("daysText"));

        var rules = new Dictionary<String, String>(StringComparer.Ordinal);
        var validation = FieldRules.ValidateStart(schema, shortData, rules, context);
        Assert.Contains("detail", validation.Hidden);

        // 长假：事由必填、长假说明可见
        var longData = new JsonObject { ["days"] = 10 };
        Throws(4221, () => FieldRules.ValidateStart(schema, longData, rules, context));
        longData["reason"] = "回家";
        longData["detail"] = "说明";
        FieldRules.ValidateStart(schema, longData, rules, context);
        Assert.Equal("共10天", longData["daysText"]!.GetValue<String>());

        // 隐藏字段不可提交：短假时带 detail 直接拒绝
        var bad = new JsonObject { ["days"] = 3, ["detail"] = "不该出现" };
        var badEval = FormRuntime.Apply(schema, bad, context);
        Throws(4221, () => FieldRules.GuardStart(bad, rules, FormSchema.Keys(schema), badEval));
    }

    /// <summary>字段视图带上表达式元数据与求值结果，设计器和运行态可据此本地预演。</summary>
    [Fact]
    public void Field_views_carry_expression_metadata_and_evaluation()
    {
        const String schema = """
            {"fields":[
              {"key":"days","type":"number","label":"天数","required":true},
              {"key":"total","type":"number","label":"折算","compute":"days * 2"},
              {"key":"detail","type":"text","label":"说明","visible":"days > 7"}
            ]}
            """;
        var views = FieldRules.Views(schema, null, """{"days":3}""", new FormContext { ApplicantId = 1 });
        Assert.Equal("days * 2", views[1].Compute);
        Assert.True(views[1].Computed);
        Assert.Equal("6", views[1].Value!.ToJsonString());
        Assert.Equal("detail", views[2].Key);
        Assert.Equal("hidden", views[2].Access);
        Assert.Equal("days > 7", views[2].Visible);
        Assert.Equal("editable", views[0].Access);
    }

    /// <summary>发起端到端：计算字段落库为服务端结果，客户端伪造的计算值被忽略。</summary>
    [Fact]
    public void Start_computes_fields_server_side()
    {
        var mark = Mark();
        var approver = MakeUser("d22-ap-" + mark, "审批人");
        var student = MakeUser("d22-stu-" + mark, "学生丙");
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "计算表单", Enable = true };
        form.Insert();
        form.SaveDraft("""
            {"fields":[
              {"key":"studentUserId","type":"user","label":"学生"},
              {"key":"days","type":"number","label":"天数","required":true},
              {"key":"daysText","type":"text","label":"天数文本","compute":"'共' + days + '天'"},
              {"key":"reason","type":"text","label":"长假事由","required":true,"requiredWhen":"days > 7"},
              {"key":"detail","type":"text","label":"长假说明","visible":"days > 7"}
            ]}
            """);
        form.Publish(0);
        var process = new ApprovalProcess { Code = mark + "-p", Name = "计算流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(Chain(approver.ID));
        process.Publish(0);

        // 短假：事由免填，客户端伪造的计算值被覆盖
        var inst = ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = """{"studentUserId":""" + student.ID + ""","days":2,"daysText":"伪造"}""",
            RequestId = "d22-ok-" + mark,
        });
        var saved = FieldRules.ParseObject(ApprovalFormData.FindById(inst.Id)!.Data);
        Assert.Equal("共2天", saved["daysText"]!.GetValue<String>());

        // 长假：事由必填，隐藏字段不可提交
        Throws(4221, () => ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = """{"studentUserId":""" + student.ID + ""","days":10}""",
            RequestId = "d22-req-" + mark,
        }));
        Throws(4221, () => ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Data = """{"studentUserId":""" + student.ID + ""","days":2,"detail":"别带"}""",
            RequestId = "d22-hid-" + mark,
        }));
    }

    private static String Chain(Int32 approverId) =>
        "{\"nodes\":[" +
        "{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
        "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
        "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
        "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}";

    private static User MakeUser(String name, String display)
    {
        var role = Role.Add("第22轮-" + name, false, "切片");
        var user = User.Add(name, "pass1234", role.ID, display);
        user.Enable = true;
        user.Update();
        return User.FindByID(user.ID)!;
    }

    private static String Value(JsonNode? node) => node is JsonValue value && value.TryGetValue<String>(out var text) ? text : node?.ToString() ?? "";

    private static String Mark() => Guid.NewGuid().ToString("N")[..8];

    private static void Throws(Int32 code, Action action)
    {
        var ex = Assert.Throws<ApprovalException>(action);
        Assert.Equal(code, ex.Code);
    }
}
