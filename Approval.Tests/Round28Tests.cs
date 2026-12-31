using System.Text.Json.Nodes;
using Approval.Data;
using Approval.Data.Entities;
using Xunit;
using XCode.Membership;

namespace Approval.Tests;

/// <summary>
/// 第 28 轮：表单子表 table 字段。列只允许 9 类标量字段（不含嵌套子表），
/// 子表只支持外层显隐/条件必填、不支持计算；失效/成功路径都覆盖。
/// </summary>
[Collection("approval")]
public class Round28Tests
{
    private const String TableSchema = """
    {"fields":[
      {"key":"studentUserId"},
      {"key":"counselorUserId"},
      {"key":"reason"},
      {"key":"items","label":"费用明细","type":"table","required":true,"columns":[
        {"key":"name","label":"项目","type":"text","required":true},
        {"key":"amount","label":"金额","type":"amount","required":true},
        {"key":"day","label":"日期","type":"date"},
        {"key":"kind","label":"类型","type":"select","options":[{"label":"交通","value":"traffic"},{"label":"住宿","value":"hotel"}]}
      ]}
    ]}
    """;

    private readonly ApprovalWorld _world;

    public Round28Tests(ApprovalWorld world) => _world = world;

    /// <summary>子表结构校验：列键重复、未知列类型、嵌套子表、下拉列缺选项都被 4222 拒绝。</summary>
    [Fact]
    public void Table_schema_check_rejects_bad_columns()
    {
        // 正常结构通过并返回列定义
        var fields = FormSchema.Fields(TableSchema);
        var table = fields.Single(field => field.Key == "items");
        Assert.Equal("table", table.Type);
        Assert.Equal(4, table.Columns.Count);
        Assert.Equal("amount", table.Columns[1].Key);
        Assert.Equal("amount", table.Columns[1].Type);

        // 列缺 key
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table","columns":[{"type":"text"}]}]}"""));
        // 列键重复
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table","columns":[{"key":"a","type":"text"},{"key":"a","type":"number"}]}]}"""));
        // 列类型未知
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table","columns":[{"key":"a","type":"unknown"}]}]}"""));
        // 嵌套子表被拒
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table","columns":[{"key":"a","type":"table","columns":[{"key":"b","type":"text"}]}]}]}"""));
        // 列类型是标量但不支持下拉无选项
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table","columns":[{"key":"a","type":"select"}]}]}"""));
        // 缺少 columns
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table"}]}"""));
        // 没有列
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table","columns":[]}]}"""));
        // 非子表字段声明 columns
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"a","type":"text","columns":[{"key":"x","type":"text"}]}]}"""));
        // 子表字段配计算表达式被拒
        Throws(4222, () => FormSchema.Check("""{"fields":[{"key":"t","type":"table","columns":[{"key":"a","type":"text"}],"compute":"1"}]}"""));
    }

    /// <summary>字段视图带列定义，列不进入 FieldSchema.Keys（不参与表达式字段引用）。</summary>
    [Fact]
    public void Table_columns_are_exposed_in_views_and_excluded_from_keys()
    {
        var keys = FormSchema.Keys(TableSchema);
        Assert.Contains("items", keys);
        Assert.DoesNotContain("name", keys);
        Assert.DoesNotContain("amount", keys);

        var views = FieldRules.Views(TableSchema, null);
        var table = views.Single(view => view.Key == "items");
        Assert.Equal("table", table.Type);
        Assert.Equal(4, table.Columns.Count);
        Assert.Equal("name", table.Columns[0].Key);
        Assert.Equal("项目", table.Columns[0].Label);
        Assert.True(table.Columns[0].Required);
        Assert.Equal(2, table.Columns[3].Options.Count);
    }

    /// <summary>值校验：合法行通过；缺必填列、价格超范围、未知列、行类型错误都按行定位报 4221。</summary>
    [Fact]
    public void Table_values_validate_row_by_row()
    {
        var fields = FormSchema.Fields(TableSchema);
        var required = new HashSet<String> { "items" };

        // 合法子表
        var good = JsonNode.Parse("""{"items":[{"name":"打车","amount":12.5,"day":"2026-12-01","kind":"traffic"}]}""")!.AsObject();
        FormSchema.ValidateValues(good, fields, required);

        // 空数组：必填字段不拦（子表没有行，required 只在 rows 存在时判列必填）
        var empty = JsonNode.Parse("""{"items":[]}""")!.AsObject();
        var ex0 = Assert.Throws<ApprovalException>(() => FormSchema.ValidateValues(empty, fields, required));
        Assert.Equal(4221, ex0.Code);
        // 空数组在非必填时通过
        FormSchema.ValidateValues(empty, fields, new HashSet<String>());

        // 缺必填列
        var missing = JsonNode.Parse("""{"items":[{"name":"打车"}]}""")!.AsObject();
        var ex1 = Assert.Throws<ApprovalException>(() => FormSchema.ValidateValues(missing, fields, required));
        Assert.Equal(4221, ex1.Code);
        Assert.Contains("第1行", ex1.Message);
        Assert.Contains("金额", ex1.Message);

        // 列值类型错误（金额为负数）
        var negative = JsonNode.Parse("""{"items":[{"name":"打车","amount":-1}]}""")!.AsObject();
        var ex2 = Assert.Throws<ApprovalException>(() => FormSchema.ValidateValues(negative, fields, required));
        Assert.Equal(4221, ex2.Code);
        Assert.Contains("金额", ex2.Message);

        // 未知列
        var unknown = JsonNode.Parse("""{"items":[{"name":"打车","amount":1,"evil":1}]}""")!.AsObject();
        var ex3 = Assert.Throws<ApprovalException>(() => FormSchema.ValidateValues(unknown, fields, required));
        Assert.Equal(4221, ex3.Code);
        Assert.Contains("未知列", ex3.Message);

        // 子表不是数组
        var notArray = JsonNode.Parse("""{"items":{"name":"打车"}}""")!.AsObject();
        var ex4 = Assert.Throws<ApprovalException>(() => FormSchema.ValidateValues(notArray, fields, required));
        Assert.Equal(4221, ex4.Code);
        Assert.Contains("子表必须是数组", ex4.Message);

        // 行不是对象
        var rowNotObject = JsonNode.Parse("""{"items":["x"]}""")!.AsObject();
        var ex5 = Assert.Throws<ApprovalException>(() => FormSchema.ValidateValues(rowNotObject, fields, required));
        Assert.Equal(4221, ex5.Code);
    }

    /// <summary>发起全链路：子表通过 ApprovalInstance.Start 写入并读回；未知列/缺必填列被实体层拒绝。</summary>
    [Fact]
    public void Table_field_round_trips_through_start()
    {
        var mark = Mark();
        var role = Role.Add("r28-start-" + mark, false, "切片");
        var approver = MakeUser("r28s-ap-" + mark, "审批人甲", role.ID);
        var student = MakeUser("r28s-st-" + mark, "学生甲", role.ID);
        var process = Publish(mark, approver.ID);

        var data = "{\"studentUserId\":" + student.ID + ",\"counselorUserId\":" + approver.ID + "," +
                   "\"reason\":\"出差\",\"items\":[{\"name\":\"打车\",\"amount\":12.5,\"kind\":\"traffic\"}]}";
        var inst = ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Proxy = false,
            Data = data,
            RequestId = "r28-ok-" + mark,
            ClientIp = "127.0.0.1",
        });
        var saved = ApprovalFormData.FindById(inst.Id)!.Data;
        Assert.Contains("items", saved);
        // 中文会按 \uXXXX 转义，用反序列化后的对象值断言
        var savedObj = JsonNode.Parse(saved)!.AsObject();
        Assert.Equal("打车", savedObj["items"]!.AsArray()[0]!["name"]!.GetValue<String>());
        Assert.Equal(12.5m, savedObj["items"]!.AsArray()[0]!["amount"]!.GetValue<Decimal>());

        // 非法子表：未知列被拦截
        var bad = "{\"studentUserId\":" + student.ID + ",\"counselorUserId\":" + approver.ID + "," +
                  "\"reason\":\"出差\",\"items\":[{\"name\":\"打车\",\"amount\":1,\"evil\":1}]}";
        var ex = Assert.Throws<ApprovalException>(() => ApprovalInstance.Start(new ApprovalInstance.StartArgs
        {
            ProcessId = process.Id,
            OperatorUserId = student.ID,
            Proxy = false,
            Data = bad,
            RequestId = "r28-bad-" + mark,
            ClientIp = "127.0.0.1",
        }));
        Assert.Equal(4221, ex.Code);
    }

    /// <summary>子表外层显隐/条件必填表达式生效：隐藏时必填被释放，列不参与表达式作用域。</summary>
    [Fact]
    public void Table_outer_visible_and_required_when_expressions()
    {
        var schema = """
        {"fields":[
          {"key":"studentUserId"},
          {"key":"counselorUserId"},
          {"key":"hasCost","type":"switch"},
          {"key":"items","label":"费用明细","type":"table","required":true,"visible":"hasCost == true","columns":[
            {"key":"name","label":"项目","type":"text","required":true}
          ]}
        ]}
        """;
        // 静态校验通过：hasCost 是字段，子表列不进入引用作用域
        FormSchema.Check(schema);
        var fields = FormSchema.Fields(schema);
        var table = fields.Single(field => field.Key == "items");

        // 隐藏时必填释放：Data 中没有 items 也通过
        var data = JsonNode.Parse("""{"studentUserId":1,"counselorUserId":1,"hasCost":false}""")!.AsObject();
        var evaluation = FormRuntime.Apply(schema, data, FormContext.ForStart(new User { ID = 1 }));
        Assert.Contains("items", evaluation.Hidden);
        Assert.True(table.Visible == "hasCost == true");

        // 显隐为真时必填仍拦：Data 缺 items 报 4221
        var shown = JsonNode.Parse("""{"studentUserId":1,"counselorUserId":1,"hasCost":true}""")!.AsObject();
        var ev2 = FormRuntime.Apply(schema, shown, FormContext.ForStart(new User { ID = 1 }));
        Assert.DoesNotContain("items", ev2.Hidden);
        var ex = Assert.Throws<ApprovalException>(() => FormSchema.ValidateValues(shown, FormSchema.Fields(schema), new HashSet<String> { "items" }));
        Assert.Equal(4221, ex.Code);
    }

    private static ApprovalProcess Publish(String mark, Int32 approverId)
    {
        var form = new ApprovalFormDefinition { Code = mark + "-f", Name = "子表表单", Enable = true };
        form.Insert();
        form.SaveDraft(TableSchema);
        form.Publish(0);

        var process = new ApprovalProcess { Code = mark + "-p", Name = "子表流程", FormId = form.Id, Enable = true };
        process.Insert();
        process.SaveDraft(
            "{\"nodes\":[{\"key\":\"s\",\"type\":\"start\",\"name\":\"开始\"}," +
            "{\"key\":\"a\",\"type\":\"approve\",\"name\":\"审批\",\"mode\":\"any\",\"assignee\":{\"type\":\"user\",\"userIds\":[" + approverId + "]}}," +
            "{\"key\":\"e\",\"type\":\"end\",\"name\":\"结束\"}]," +
            "\"edges\":[{\"key\":\"e1\",\"from\":\"s\",\"to\":\"a\"},{\"key\":\"e2\",\"from\":\"a\",\"to\":\"e\"}]}");
        process.Publish(0);
        return ApprovalProcess.FindById(process.Id)!;
    }

    private static User MakeUser(String name, String display, Int32 roleId)
    {
        var user = User.Add(name, "pass1234", roleId, display);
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
