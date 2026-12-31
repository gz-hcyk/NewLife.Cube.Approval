using System.Globalization;
using System.Text.Json.Nodes;
using Acornima;
using Acornima.Ast;
using Jint;
using Jint.Native;
using NewLife;

namespace Approval.Data;

/// <summary>
/// 表单表达式引擎。纯表达式，不做 IO、不访问 CLR：用 Jint 沙箱求值，语句数与执行时长都有硬上限。
/// 同一套表达式用于计算字段、显隐/必填联动（第 22 轮），后续轮次复用给流程条件与事件钩子。
/// </summary>
public static class FormExpression
{
    /// <summary>表达式里允许调用的函数名（大写，与简道云/宜搭习惯一致）。</summary>
    public static readonly String[] Functions =
    [
        "IF", "AND", "OR", "NOT",
        "SUM", "MAX", "MIN", "ROUND", "ABS", "CEIL", "FLOOR",
        "LEN", "CONCAT", "LEFT", "RIGHT", "MID", "TRIM", "UPPER", "LOWER", "INCLUDES",
        "EMPTY", "COALESCE", "NUM", "STR",
        "NOW", "TODAY", "DAYS",
    ];

    /// <summary>表达式里可用的内置对象/全局。applicant 与 initiator 都是发起操作人（代发起时为代发起人）。</summary>
    public static readonly String[] Builtins =
    [
        "applicant", "initiator", "instance",
        "Math", "Number", "String", "Boolean", "Array", "JSON",
        "parseInt", "parseFloat", "isNaN", "isFinite",
        "true", "false", "null", "undefined", "NaN", "Infinity",
    ];

    /// <summary>JS 语言关键字，不算自由标识符。</summary>
    private static readonly HashSet<String> Keywords = new(StringComparer.Ordinal)
    {
        "this", "new", "typeof", "void", "delete", "in", "instanceof", "return",
    };

    private const String Prelude = """
        function IF(c, a, b) { return c ? a : b; }
        function AND() { for (var i = 0; i < arguments.length; i++) { if (!arguments[i]) return false; } return true; }
        function OR() { for (var i = 0; i < arguments.length; i++) { if (arguments[i]) return true; } return false; }
        function NOT(x) { return !x; }
        function SUM() { var s = 0; for (var i = 0; i < arguments.length; i++) { var n = Number(arguments[i]); if (!isNaN(n)) s += n; } return s; }
        function MAX() { var m = -Infinity; for (var i = 0; i < arguments.length; i++) { var n = Number(arguments[i]); if (!isNaN(n) && n > m) m = n; } return m === -Infinity ? 0 : m; }
        function MIN() { var m = Infinity; for (var i = 0; i < arguments.length; i++) { var n = Number(arguments[i]); if (!isNaN(n) && n < m) m = n; } return m === Infinity ? 0 : m; }
        function ROUND(x, n) { var p = Math.pow(10, n || 0); return Math.round(Number(x) * p) / p; }
        function ABS(x) { return Math.abs(Number(x)); }
        function CEIL(x) { return Math.ceil(Number(x)); }
        function FLOOR(x) { return Math.floor(Number(x)); }
        function LEN(x) { return x == null ? 0 : (typeof x === 'string' || Array.isArray(x)) ? x.length : String(x).length; }
        function CONCAT() { var s = ''; for (var i = 0; i < arguments.length; i++) { if (arguments[i] != null) s += String(arguments[i]); } return s; }
        function LEFT(s, n) { return String(s == null ? '' : s).slice(0, Number(n)); }
        function RIGHT(s, n) { var t = String(s == null ? '' : s); return t.slice(Math.max(0, t.length - Number(n))); }
        function MID(s, start, len) { return String(s == null ? '' : s).substr(Number(start), Number(len)); }
        function TRIM(s) { return String(s == null ? '' : s).trim(); }
        function UPPER(s) { return String(s == null ? '' : s).toUpperCase(); }
        function LOWER(s) { return String(s == null ? '' : s).toLowerCase(); }
        function INCLUDES(s, sub) { return String(s == null ? '' : s).indexOf(String(sub == null ? '' : sub)) >= 0; }
        function EMPTY(x) { return x == null || x === '' || (Array.isArray(x) && x.length === 0); }
        function COALESCE() { for (var i = 0; i < arguments.length; i++) { if (arguments[i] != null && arguments[i] !== '') return arguments[i]; } return ''; }
        function NUM(x) { var n = Number(x); return isNaN(n) ? 0 : n; }
        function STR(x) { return x == null ? '' : String(x); }
        var __now = new Date();
        function __fmt(d) {
            function p(v) { return (v < 10 ? '0' : '') + v; }
            return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' + p(d.getHours()) + ':' + p(d.getMinutes()) + ':' + p(d.getSeconds());
        }
        function NOW() { return __fmt(__now); }
        function TODAY() { return __fmt(__now).slice(0, 10); }
        function DAYS(a, b) {
            function t(v) { if (v instanceof Date) return v.getTime(); var ms = Date.parse(v); return isNaN(ms) ? NaN : ms; }
            var x = t(a), y = t(b);
            if (isNaN(x) || isNaN(y)) return 0;
            return Math.floor((y - x) / 86400000);
        }
        """;

    private const Int32 MaxStatements = 2000;
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// 求值表达式并返回 JSON 结果。scope 是表达式里能直接引用的对象（表单字段键 + 内置变量）。
    /// 语法错误或运行错误抛 <see cref="ApprovalException"/> 4221。
    /// </summary>
    public static JsonNode? Eval(String? expr, JsonObject? scope, String? label = null, Boolean fillMissing = false)
    {
        var text = (expr ?? "").Trim();
        if (text.Length == 0) return null;
        var name = label.IsNullOrEmpty() ? "表达式" : label;

        // 表达式引用了 scope 里没有的字段时（如旧表单删了字段、流程条件引用新字段），
        // with(scope) 下会抛 ReferenceError；fillMissing 时把自由标识符预置为 null，
        // 让表达式按「缺失判空」走，与结构化条件的口径一致（字段缺失 -> 条件不成立 -> 默认出线）。
        // 表单联动默认不走这条：那里的字段一定在 scope 里，未知名字应当报 4221（第 22 轮约定）。
        var filled = scope ?? new JsonObject();
        if (fillMissing)
        {
            var cloned = false;
            foreach (var missing in FreeIdentifiers(text))
            {
                if (filled.ContainsKey(missing) || Builtins.Contains(missing) || Functions.Contains(missing)) continue;
                if (!cloned) { filled = (JsonObject)filled.DeepClone(); cloned = true; }
                filled[missing] = null;
            }
        }

        try
        {
            var engine = new Engine(options =>
            {
                options.MaxStatements(MaxStatements);
                options.TimeoutInterval(Timeout);
                options.Strict = false;
                options.Interop.Enabled = false;
            });
            engine.Execute(Prelude);
            engine.Execute("function __run(__json){ var __s = JSON.parse(__json); with (__s) { return (" + text + "); } }");
            var scopeJson = filled.ToJsonString();
            var result = engine.Invoke("__run", scopeJson);
            return FromJs(result);
        }
        catch (ApprovalException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApprovalException(4221, $"{name}执行失败：{Brief(ex.Message)}");
        }
    }

    /// <summary>把 Jint 结果转成 JsonNode。数字保留整数形态，小数用 decimal 避免 0.30000000000000004。</summary>
    private static JsonNode? FromJs(JsValue value)
    {
        if (value == null || value.IsNull() || value.IsUndefined()) return null;
        if (value.IsBoolean()) return JsonValue.Create(value.AsBoolean());
        if (value.IsString()) return JsonValue.Create(value.AsString());
        if (value.IsNumber())
        {
            var number = value.AsNumber();
            if (Double.IsNaN(number) || Double.IsInfinity(number)) return null;
            if (number == Math.Floor(number) && Math.Abs(number) < 9e15) return JsonValue.Create((Int64)number);
            if (Decimal.TryParse(number.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var dec))
                return JsonValue.Create(dec);
            return JsonValue.Create(number);
        }
        if (value.IsArray())
        {
            var array = new JsonArray();
            foreach (var item in value.AsArray())
                array.Add(FromJs(item));
            return array;
        }
        if (value.IsObject())
        {
            var obj = new JsonObject();
            foreach (var pair in value.AsObject().GetOwnProperties())
                obj[pair.Key.AsString()] = FromJs(pair.Value.Value);
            return obj;
        }

        return null;
    }

    /// <summary>
    /// 静态校验表达式：语法合法、只调用白名单函数、自由标识符都是当前表单字段或内置变量。
    /// 发布/保存结构时调用，不合法抛 4222。
    /// </summary>
    /// <param name="expr">表达式文本。</param>
    /// <param name="fieldKeys">可引用的表单字段键。</param>
    /// <param name="label">诊断用的表达式名称。</param>
    /// <param name="allowUnknownFields">
    /// 为 true 时只校验语法、函数白名单与禁用调用，不再核对自由标识符是否在字段集合里。
    /// 流程定义（出线条件、办理人表达式）校验时表单字段尚未随图传入，字段存在性由宿主按表单 schema 另查。
    /// </param>
    public static void Check(String? expr, ISet<String>? fieldKeys, String label, Boolean allowUnknownFields = false)
    {
        var text = (expr ?? "").Trim();
        if (text.Length == 0) return;
        var allowed = new HashSet<String>(Builtins, StringComparer.Ordinal);
        allowed.UnionWith(Functions);
        if (fieldKeys != null) allowed.UnionWith(fieldKeys);

        Script script;
        try
        {
            script = new Parser().ParseScript("(" + text + ")");
        }
        catch (Exception ex)
        {
            throw new ApprovalException(4222, $"{label}语法错误：{Brief(ex.Message)}");
        }

        var errors = new List<String>();
        Walk(script, allowed, errors, allowUnknownFields);
        if (errors.Count > 0)
            throw new ApprovalException(4222, $"{label}引用了不可用的名字：{String.Join("、", errors.Distinct())}");
    }

    /// <summary>提取表达式引用的表单字段键（不在函数/内置/关键字里的自由标识符）。</summary>
    public static HashSet<String> References(String? expr, ISet<String>? fieldKeys)
    {
        var keys = new HashSet<String>(StringComparer.Ordinal);
        if (fieldKeys == null) return keys;
        foreach (var name in FreeIdentifiers(expr))
        {
            if (fieldKeys.Contains(name)) keys.Add(name);
        }

        return keys;
    }

    /// <summary>
    /// 表达式里全部自由标识符（不在函数/内置/关键字里）。流程定义校验时表单字段未随图传入，
    /// 先用它取出候选，再对照表单 schema 判断哪些名字不存在。
    /// </summary>
    public static HashSet<String> FreeIdentifiers(String? expr)
    {
        var free = new HashSet<String>(StringComparer.Ordinal);
        var text = (expr ?? "").Trim();
        if (text.Length == 0) return free;
        try
        {
            var script = new Parser().ParseScript("(" + text + ")");
            Walk(script, new HashSet<String>(Builtins.Concat(Functions).Concat(Keywords), StringComparer.Ordinal), [], collected: free);
        }
        catch
        {
            // 语法问题由 Check 报，这里只服务依赖分析
        }

        return free;
    }

    private static void Walk(Node node, HashSet<String> allowed, List<String> errors, Boolean allowUnknownFields = false, HashSet<String>? collected = null)
    {
        var declared = new HashSet<String>(StringComparer.Ordinal);
        Visit(node, allowed, errors, allowUnknownFields, collected, declared);
    }

    /// <summary>
    /// 只把真正会被解析成变量的标识符当自由变量：跳过非计算成员访问的属性名、
    /// 对象字面量的键、函数/箭头的参数名与局部声明名。
    /// 调用位置（CallExpression）无论是否放行未知字段都必须命中白名单：表达式不能自己定义函数名去调，
    /// 也不能调用 eval / Function 绕开沙箱。
    /// </summary>
    private static void Visit(Node node, HashSet<String> allowed, List<String> errors, Boolean allowUnknownFields, HashSet<String>? collected, HashSet<String> declared)
    {
        switch (node)
        {
            case CallExpression call:
                if (call.Callee is Identifier callee && !Keywords.Contains(callee.Name))
                {
                    if (!allowed.Contains(callee.Name) || BannedCalls.Contains(callee.Name))
                        errors.Add(callee.Name);
                }
                else
                {
                    Visit(call.Callee, allowed, errors, allowUnknownFields, collected, declared);
                }

                foreach (var argument in call.Arguments)
                    Visit(argument, allowed, errors, allowUnknownFields, collected, declared);
                return;
            case MemberExpression member:
                if (BannedCalls.Contains(DottedName(member)))
                    errors.Add(DottedName(member));
                Visit(member.Object, allowed, errors, allowUnknownFields, collected, declared);
                if (member.Computed && member.Property is Node computedProperty)
                    Visit(computedProperty, allowed, errors, allowUnknownFields, collected, declared);
                return;
            case Property property:
                if (property.Computed && property.Key is Node keyExpr)
                    Visit(keyExpr, allowed, errors, allowUnknownFields, collected, declared);
                Visit(property.Value, allowed, errors, allowUnknownFields, collected, declared);
                return;
            case FunctionDeclaration fn:
                if (fn.Id != null) declared.Add(fn.Id.Name);
                foreach (var parameter in fn.Params) CollectPattern(parameter, declared);
                Visit(fn.Body, allowed, errors, allowUnknownFields, collected, declared);
                return;
            case FunctionExpression fnExpr:
                if (fnExpr.Id != null) declared.Add(fnExpr.Id.Name);
                foreach (var parameter in fnExpr.Params) CollectPattern(parameter, declared);
                Visit(fnExpr.Body, allowed, errors, allowUnknownFields, collected, declared);
                return;
            case ArrowFunctionExpression arrow:
                foreach (var parameter in arrow.Params) CollectPattern(parameter, declared);
                Visit(arrow.Body, allowed, errors, allowUnknownFields, collected, declared);
                return;
            case VariableDeclarator declarator:
                CollectPattern(declarator.Id, declared);
                if (declarator.Init is Node init) Visit(init, allowed, errors, allowUnknownFields, collected, declared);
                return;
            case Identifier id:
                if (Keywords.Contains(id.Name) || declared.Contains(id.Name) || allowed.Contains(id.Name)) return;
                if (collected != null) { collected.Add(id.Name); return; }
                if (allowUnknownFields) return;
                errors.Add(id.Name);
                return;
            default:
                foreach (var child in node.ChildNodes)
                    Visit(child, allowed, errors, allowUnknownFields, collected, declared);
                return;
        }
    }

    /// <summary>无论上下文都不允许出现在表达式里的名字：自带函数构造、动态求值与宿主环境入口。</summary>
    private static readonly HashSet<String> BannedCalls = new(StringComparer.Ordinal)
    {
        "eval", "Function", "require", "import", "process", "globalThis", "window", "document",
    };

    /// <summary>把 `a.b.c` 链拼成点串，供禁用名单比对。</summary>
    private static String DottedName(MemberExpression member)
    {
        var parts = new List<String>();
        Node? current = member;
        while (current is MemberExpression item)
        {
            if (!item.Computed && item.Property is Identifier name) parts.Insert(0, name.Name);
            current = item.Object;
        }

        if (current is Identifier root) parts.Insert(0, root.Name);
        return String.Join(".", parts);
    }

    private static void CollectPattern(Node? pattern, HashSet<String> declared)
    {
        if (pattern == null) return;
        if (pattern is Identifier id)
        {
            declared.Add(id.Name);
            return;
        }

        foreach (var child in pattern.ChildNodes)
            CollectPattern(child, declared);
    }

    /// <summary>简短错误信息：AST 语法错误带行列时只取第一行。</summary>
    private static String Brief(String message)
    {
        if (message.IsNullOrEmpty()) return "未知错误";
        var line = message.Split('\n', '\r')[0].Trim();
        return line.Length > 160 ? line[..160] : line;
    }

    /// <summary>是否为合法的表达式文本。保存草稿时给设计器即时反馈用，不抛异常。</summary>
    public static Boolean IsValidSyntax(String? expr)
    {
        var text = (expr ?? "").Trim();
        if (text.Length == 0) return true;
        try
        {
            new Parser().ParseScript("(" + text + ")");
            return true;
        }
        catch
        {
            return false;
        }
    }
}
