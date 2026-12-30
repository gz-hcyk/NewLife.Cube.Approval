using System.Globalization;
using System.Text.Json.Nodes;
using Approval.Data.Entities;
using NewLife;
using XCode.Membership;

namespace Approval.Data;

/// <summary>表达式求值上下文。applicant 与 initiator 目前口径一致（发起操作人，代发起时是代发起人）。</summary>
public sealed class FormContext
{
    /// <summary>发起操作人编号。</summary>
    public Int32 ApplicantId { get; set; }

    /// <summary>发起操作人部门编号。</summary>
    public Int32 ApplicantDepartmentId { get; set; }

    /// <summary>业务主体编号（学生）。发起前为 0。</summary>
    public Int32 SubjectUserId { get; set; }

    /// <summary>审批单编号（实例，办理阶段才有）。</summary>
    public Int64 InstanceId { get; set; }

    /// <summary>审批单号。</summary>
    public String? InstanceNo { get; set; }

    /// <summary>审批单状态。</summary>
    public Int32 InstanceStatus { get; set; }

    /// <summary>审批轮次。</summary>
    public Int32 Round { get; set; }

    /// <summary>用当前用户构造发起阶段上下文。</summary>
    public static FormContext ForStart(User op, Int32 subjectUserId = 0) => new()
    {
        ApplicantId = op.ID,
        ApplicantDepartmentId = op.DepartmentID,
        SubjectUserId = subjectUserId,
    };

    /// <summary>用实例构造办理阶段上下文。</summary>
    public static FormContext ForInstance(ApprovalInstance inst)
    {
        var op = inst.UserId > 0 ? User.FindByID(inst.UserId) : null;
        return new FormContext
        {
            ApplicantId = inst.UserId,
            ApplicantDepartmentId = op?.DepartmentID ?? inst.DepartmentId,
            SubjectUserId = inst.SubjectUserId,
            InstanceId = inst.Id,
            InstanceNo = inst.No,
            InstanceStatus = (Int32)inst.Status,
            Round = inst.Round,
        };
    }
}

/// <summary>表单一次求值的结果：计算字段已回填，附上显隐与条件必填的判定。</summary>
public sealed class FormEvaluation
{
    /// <summary>回填计算字段后的表单值（与传入的 JsonObject 是同一个对象）。</summary>
    public JsonObject Data { get; set; } = new();

    /// <summary>被显隐表达式判为隐藏的字段键。</summary>
    public HashSet<String> Hidden { get; } = new(StringComparer.Ordinal);

    /// <summary>条件必填表达式判为不需要填的字段键。</summary>
    public HashSet<String> NotRequired { get; } = new(StringComparer.Ordinal);

    /// <summary>表达式里引用的计算字段键。</summary>
    public HashSet<String> Computed { get; } = new(StringComparer.Ordinal);
}

/// <summary>表单表达式运行时：计算字段回填、显隐与条件必填判定。</summary>
public static class FormRuntime
{
    /// <summary>
    /// 求值：按依赖顺序回填计算字段，再判定显隐与条件必填。
    /// 表单没有表达式时直接返回空结果，不启动脚本引擎，历史表单零开销。
    /// </summary>
    public static FormEvaluation Apply(String? schema, JsonObject data, FormContext? context = null)
    {
        var result = new FormEvaluation { Data = data };
        var fields = FormSchema.LabelsDetailed(schema);
        if (fields.Count == 0) return result;

        var computed = fields.Where(field => !field.Compute.IsNullOrEmpty()).ToList();
        var hasRules = fields.Any(field => !field.Visible.IsNullOrEmpty() || !field.RequiredWhen.IsNullOrEmpty());
        if (computed.Count == 0 && !hasRules) return result;

        foreach (var field in computed) result.Computed.Add(field.Key);
        var scope = BuildScope(data, context);

        // 按依赖顺序求值：计算字段可能引用另一个计算字段
        var pending = computed.ToList();
        var guard = 0;
        while (pending.Count > 0 && guard++ <= computed.Count)
        {
            var progressed = false;
            foreach (var field in pending.ToList())
            {
                var refs = FormExpression.References(field.Compute, result.Computed);
                if (refs.Any(key => pending.Any(other => other.Key == key && other != field))) continue;
                var value = FormExpression.Eval(field.Compute, scope, $"字段「{field.Label}」的计算表达式");
                var typed = Coerce(value, field.ComputeType ?? field.Type);
                data[field.Key] = typed;
                scope[field.Key] = typed?.DeepClone();
                pending.Remove(field);
                progressed = true;
            }

            if (!progressed) break;
        }

        foreach (var field in fields)
        {
            if (!field.Visible.IsNullOrEmpty())
            {
                var visible = Truthy(FormExpression.Eval(field.Visible, scope, $"字段「{field.Label}」的显隐表达式"));
                if (!visible) result.Hidden.Add(field.Key);
            }

            if (!field.RequiredWhen.IsNullOrEmpty())
            {
                var required = Truthy(FormExpression.Eval(field.RequiredWhen, scope, $"字段「{field.Label}」的必填表达式"));
                if (!required) result.NotRequired.Add(field.Key);
            }
        }

        return result;
    }

    /// <summary>构造表达式作用域：表单字段值在前，内置对象在后（内置名覆盖同名字段）。</summary>
    public static JsonObject BuildScope(JsonObject data, FormContext? context)
    {
        var scope = new JsonObject();
        foreach (var item in data)
            scope[item.Key] = item.Value?.DeepClone();

        var applicantId = context?.ApplicantId ?? 0;
        var deptId = context?.ApplicantDepartmentId ?? 0;
        var person = new JsonObject
        {
            ["userId"] = applicantId,
            ["departmentId"] = deptId,
        };
        scope["applicant"] = person.DeepClone();
        scope["initiator"] = person.DeepClone();
        scope["instance"] = new JsonObject
        {
            ["id"] = context?.InstanceId ?? 0,
            ["no"] = context?.InstanceNo ?? "",
            ["status"] = context?.InstanceStatus ?? 0,
            ["round"] = context?.Round ?? 0,
            ["userId"] = applicantId,
            ["subjectUserId"] = context?.SubjectUserId ?? 0,
        };
        return scope;
    }

    /// <summary>把计算表达式结果转成字段声明的类型。数字字段转数字，文本转文本，日期转字符串。</summary>
    private static JsonNode? Coerce(JsonNode? value, String? type)
    {
        if (value == null) return type is "number" or "amount" ? JsonValue.Create(0) : null;
        switch (type)
        {
            case "number":
            case "amount":
                if (value is JsonValue number && number.TryGetValue<Decimal>(out var dec)) return JsonValue.Create(dec);
                if (value is JsonValue integer && integer.TryGetValue<Int64>(out var wide)) return JsonValue.Create(wide);
                if (value is JsonValue real && real.TryGetValue<Double>(out var dbl)) return JsonValue.Create((Decimal)dbl);
                if (Decimal.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return JsonValue.Create(parsed);
                throw new ApprovalException(4221, "计算表达式的结果不是数字：" + value.ToJsonString());
            case "text":
            case "textarea":
            case "date":
                if (value is JsonValue text && text.TryGetValue<String>(out var str)) return JsonValue.Create(str);
                return JsonValue.Create(value.ToString());
            default:
                return value.DeepClone();
        }
    }

    /// <summary>真值判定：false、null、0、空串视为假，其余为真。</summary>
    public static Boolean Truthy(JsonNode? value)
    {
        if (value == null) return false;
        if (value is JsonValue item)
        {
            if (item.TryGetValue<Boolean>(out var flag)) return flag;
            if (item.TryGetValue<String>(out var text)) return text.Length > 0;
            if (item.TryGetValue<Int32>(out var i)) return i != 0;
            if (item.TryGetValue<Int64>(out var l)) return l != 0;
            if (item.TryGetValue<Decimal>(out var d)) return d != 0;
            if (item.TryGetValue<Double>(out var f)) return f != 0;
            return true;
        }

        return true;
    }
}
