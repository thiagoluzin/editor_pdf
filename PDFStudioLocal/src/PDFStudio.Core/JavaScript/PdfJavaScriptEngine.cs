using System.Globalization;
using System.Text;

namespace PDFStudio.Core.JavaScript;

public sealed record PdfJsTraceStep(int Line, string Statement, string? ResultPreview);

public sealed record FolderJsScript(string FileName, string FullPath, string Code);

public sealed record PdfJavaScriptExecutionResult(
    bool Success,
    object? LastValue,
    string? ErrorMessage,
    int? ErrorLine,
    bool HitBreakpoint,
    int? BreakpointLine,
    IReadOnlyList<string> ConsoleLines,
    IReadOnlyList<string> Alerts,
    IReadOnlyList<PdfJsTraceStep> Trace);

public sealed class PdfJavaScriptContext
{
    public Dictionary<string, string> Fields { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, bool> FieldReadOnly { get; } = new(StringComparer.Ordinal);
    public int PageNum { get; set; }
    public int NumPages { get; set; } = 1;
    public string DocumentTitle { get; set; } = string.Empty;
    public object? EventValue { get; set; }
    public List<string> ConsoleLines { get; } = [];
    public List<string> Alerts { get; } = [];
    public List<PdfJsTraceStep> Trace { get; } = [];
    public Dictionary<string, object?> Variables { get; } = new(StringComparer.Ordinal);
    public HashSet<int> Breakpoints { get; } = [];
    public bool PausedAtBreakpoint { get; set; }
    public int? PausedLine { get; set; }

    internal Dictionary<string, JsFunction> Functions { get; } = new(StringComparer.Ordinal);
}

internal sealed record JsFunction(string Name, IReadOnlyList<string> Parameters, IReadOnlyList<JsStmt> Body);

internal abstract record JsStmt(int Line, string SourcePreview);
internal sealed record JsVarStmt(int Line, string Preview, string Name, JsExpr? Initializer) : JsStmt(Line, Preview);
internal sealed record JsAssignStmt(int Line, string Preview, JsExpr Target, string Op, JsExpr Value) : JsStmt(Line, Preview);
internal sealed record JsIfStmt(int Line, string Preview, JsExpr Condition, IReadOnlyList<JsStmt> ThenBranch, IReadOnlyList<JsStmt>? ElseBranch) : JsStmt(Line, Preview);
internal sealed record JsReturnStmt(int Line, string Preview, JsExpr? Value) : JsStmt(Line, Preview);
internal sealed record JsFunctionDeclStmt(int Line, string Preview, JsFunction Function) : JsStmt(Line, Preview);
internal sealed record JsExprStmt(int Line, string Preview, JsExpr Expression) : JsStmt(Line, Preview);

internal abstract record JsExpr;
internal sealed record JsLiteralExpr(object? Value) : JsExpr;
internal sealed record JsIdentExpr(string Name) : JsExpr;
internal sealed record JsThisExpr() : JsExpr;
internal sealed record JsUnaryExpr(string Op, JsExpr Operand) : JsExpr;
internal sealed record JsBinaryExpr(string Op, JsExpr Left, JsExpr Right) : JsExpr;
internal sealed record JsMemberExpr(JsExpr Target, string Member) : JsExpr;
internal sealed record JsCallExpr(JsExpr Callee, IReadOnlyList<JsExpr> Arguments) : JsExpr;

/// <summary>
/// Interpretador sandboxed seguro de JavaScript para PDFs, com trace por linha e breakpoints.
/// </summary>
public sealed class PdfJavaScriptEngine
{
    public const int MaxSteps = 2000;

    public PdfJavaScriptExecutionResult Execute(
        string script,
        PdfJavaScriptContext context,
        int startLine = 1,
        bool ignoreBreakpoints = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.PausedAtBreakpoint = false;
        context.PausedLine = null;

        if (string.IsNullOrWhiteSpace(script))
        {
            return new PdfJavaScriptExecutionResult(
                true, null, null, null, false, null,
                context.ConsoleLines.ToArray(), context.Alerts.ToArray(), context.Trace.ToArray());
        }

        int currentLine = 1;
        try
        {
            var tokens = Tokenize(script);
            var parser = new Parser(tokens, script);
            var statements = parser.ParseProgram();

            int steps = 0;
            object? last = null;
            bool returned = false;
            var hit = ExecuteBlock(statements, context, context.Variables, startLine, ignoreBreakpoints, ref steps, ref last, ref returned, ref currentLine);
            if (hit is not null)
            {
                context.PausedAtBreakpoint = true;
                context.PausedLine = hit;
                return new PdfJavaScriptExecutionResult(
                    true, last, null, null, true, hit,
                    context.ConsoleLines.ToArray(), context.Alerts.ToArray(), context.Trace.ToArray());
            }

            return new PdfJavaScriptExecutionResult(
                true, last, null, null, false, null,
                context.ConsoleLines.ToArray(), context.Alerts.ToArray(), context.Trace.ToArray());
        }
        catch (Exception ex)
        {
            return new PdfJavaScriptExecutionResult(
                false, null, ex.Message, currentLine, false, null,
                context.ConsoleLines.ToArray(), context.Alerts.ToArray(), context.Trace.ToArray());
        }
    }

    private static int? ExecuteBlock(
        IReadOnlyList<JsStmt> statements,
        PdfJavaScriptContext context,
        Dictionary<string, object?> scope,
        int startLine,
        bool ignoreBreakpoints,
        ref int steps,
        ref object? last,
        ref bool returned,
        ref int currentLine)
    {
        foreach (var stmt in statements)
        {
            currentLine = stmt.Line;
            if (stmt is JsFunctionDeclStmt fnDecl)
            {
                context.Functions[fnDecl.Function.Name] = fnDecl.Function;
                continue;
            }

            if (stmt.Line < startLine)
                continue;

            if (!ignoreBreakpoints && context.Breakpoints.Contains(stmt.Line))
                return stmt.Line;

            if (++steps > MaxSteps)
                throw new InvalidOperationException($"Limite de execução ({MaxSteps} passos) excedido no script.");

            switch (stmt)
            {
                case JsVarStmt v:
                    last = v.Initializer is not null ? Eval(v.Initializer, context, scope, ref steps) : null;
                    scope[v.Name] = last;
                    context.Trace.Add(new PdfJsTraceStep(stmt.Line, stmt.SourcePreview, FormatPreview(last)));
                    break;

                case JsAssignStmt a:
                    last = EvalAssignment(a, context, scope, ref steps);
                    context.Trace.Add(new PdfJsTraceStep(stmt.Line, stmt.SourcePreview, FormatPreview(last)));
                    break;

                case JsIfStmt iff:
                    bool cond = IsTruthy(Eval(iff.Condition, context, scope, ref steps));
                    context.Trace.Add(new PdfJsTraceStep(stmt.Line, stmt.SourcePreview, cond ? "true" : "false"));
                    var branch = cond ? iff.ThenBranch : iff.ElseBranch;
                    if (branch is not null)
                    {
                        var bp = ExecuteBlock(branch, context, scope, 1, ignoreBreakpoints: true, ref steps, ref last, ref returned, ref currentLine);
                        if (bp is not null) return bp;
                        if (returned) return null;
                    }
                    break;

                case JsReturnStmt ret:
                    last = ret.Value is not null ? Eval(ret.Value, context, scope, ref steps) : null;
                    returned = true;
                    context.Trace.Add(new PdfJsTraceStep(stmt.Line, stmt.SourcePreview, FormatPreview(last)));
                    return null;

                case JsExprStmt expr:
                    last = Eval(expr.Expression, context, scope, ref steps);
                    context.Trace.Add(new PdfJsTraceStep(stmt.Line, stmt.SourcePreview, FormatPreview(last)));
                    break;
            }
        }
        return null;
    }

    private static object? EvalAssignment(JsAssignStmt a, PdfJavaScriptContext context, Dictionary<string, object?> scope, ref int steps)
    {
        object? rhs = Eval(a.Value, context, scope, ref steps);
        if (a.Op is "+=" or "-=")
        {
            object? current = Eval(a.Target, context, scope, ref steps);
            rhs = a.Op == "+=" ? AddValues(current, rhs) : ToNumber(current) - ToNumber(rhs);
        }

        switch (a.Target)
        {
            case JsIdentExpr id:
                scope[id.Name] = rhs;
                return rhs;

            case JsMemberExpr member:
                if (member.Target is JsThisExpr)
                {
                    if (member.Member == "pageNum")
                    {
                        int page = Math.Clamp((int)Math.Round(ToNumber(rhs)), 0, Math.Max(0, context.NumPages - 1));
                        context.PageNum = page;
                        return page;
                    }
                    if (member.Member == "title")
                    {
                        context.DocumentTitle = FormatString(rhs);
                        return context.DocumentTitle;
                    }
                }
                else if (member.Target is JsIdentExpr { Name: "event" } && member.Member == "value")
                {
                    context.EventValue = rhs;
                    return rhs;
                }
                else if (Eval(member.Target, context, scope, ref steps) is FieldRef fieldRef)
                {
                    if (member.Member == "value")
                    {
                        string text = FormatString(rhs);
                        context.Fields[fieldRef.Name] = text;
                        return text;
                    }
                    if (member.Member == "readonly")
                    {
                        bool ro = IsTruthy(rhs);
                        context.FieldReadOnly[fieldRef.Name] = ro;
                        return ro;
                    }
                }
                break;
        }
        throw new InvalidOperationException($"Destino de atribuição inválido: {a.Preview}");
    }

    private static object? Eval(JsExpr expr, PdfJavaScriptContext context, Dictionary<string, object?> scope, ref int steps)
    {
        switch (expr)
        {
            case JsLiteralExpr lit:
                return lit.Value;

            case JsThisExpr:
                return ThisHost.Instance;

            case JsIdentExpr id:
                if (id.Name is "console" or "app" or "Math" or "event")
                    return new BuiltinObject(id.Name);
                if (scope.TryGetValue(id.Name, out var localVal)) return localVal;
                if (context.Variables.TryGetValue(id.Name, out var globalVal)) return globalVal;
                return null;

            case JsUnaryExpr un:
                var inner = Eval(un.Operand, context, scope, ref steps);
                return un.Op switch
                {
                    "!" => !IsTruthy(inner),
                    "-" => -ToNumber(inner),
                    "+" => ToNumber(inner),
                    _ => throw new InvalidOperationException($"Operador unário não suportado: {un.Op}")
                };

            case JsBinaryExpr bin:
                if (bin.Op == "&&")
                    return IsTruthy(Eval(bin.Left, context, scope, ref steps)) && IsTruthy(Eval(bin.Right, context, scope, ref steps));
                if (bin.Op == "||")
                {
                    var lv = Eval(bin.Left, context, scope, ref steps);
                    return IsTruthy(lv) ? lv : Eval(bin.Right, context, scope, ref steps);
                }
                var left = Eval(bin.Left, context, scope, ref steps);
                var right = Eval(bin.Right, context, scope, ref steps);
                return bin.Op switch
                {
                    "+" => AddValues(left, right),
                    "-" => ToNumber(left) - ToNumber(right),
                    "*" => ToNumber(left) * ToNumber(right),
                    "/" => ToNumber(left) / ToNumber(right),
                    "%" => ToNumber(left) % ToNumber(right),
                    "<" => ToNumber(left) < ToNumber(right),
                    "<=" => ToNumber(left) <= ToNumber(right),
                    ">" => ToNumber(left) > ToNumber(right),
                    ">=" => ToNumber(left) >= ToNumber(right),
                    "==" or "===" => AreEqual(left, right),
                    "!=" or "!==" => !AreEqual(left, right),
                    _ => throw new InvalidOperationException($"Operador binário não suportado: {bin.Op}")
                };

            case JsMemberExpr mem:
                object? target = Eval(mem.Target, context, scope, ref steps);
                if (target is ThisHost)
                {
                    return mem.Member switch
                    {
                        "pageNum" => (double)context.PageNum,
                        "numPages" => (double)context.NumPages,
                        "title" => context.DocumentTitle,
                        _ => null
                    };
                }
                if (target is BuiltinObject { Name: "event" } && mem.Member == "value")
                    return context.EventValue;
                if (target is FieldRef fr)
                {
                    return mem.Member switch
                    {
                        "value" => context.Fields.GetValueOrDefault(fr.Name, string.Empty),
                        "readonly" => context.FieldReadOnly.GetValueOrDefault(fr.Name, false),
                        "name" => fr.Name,
                        _ => null
                    };
                }
                if (target is string s && mem.Member == "length")
                    return (double)s.Length;
                return null;

            case JsCallExpr call:
                return EvalCall(call, context, scope, ref steps);
        }
        return null;
    }

    private static object? EvalCall(JsCallExpr call, PdfJavaScriptContext context, Dictionary<string, object?> scope, ref int steps)
    {
        var args = new object?[call.Arguments.Count];
        for (int i = 0; i < args.Length; i++)
            args[i] = Eval(call.Arguments[i], context, scope, ref steps);

        if (call.Callee is JsIdentExpr fnIdent)
        {
            switch (fnIdent.Name)
            {
                case "Number": return args.Length > 0 ? ToNumber(args[0]) : 0.0;
                case "String": return args.Length > 0 ? FormatString(args[0]) : string.Empty;
            }
            if (context.Functions.TryGetValue(fnIdent.Name, out var userFn))
            {
                var fnScope = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (int i = 0; i < userFn.Parameters.Count; i++)
                    fnScope[userFn.Parameters[i]] = i < args.Length ? args[i] : null;
                object? fnLast = null;
                bool fnReturned = false;
                int dummyLine = 1;
                ExecuteBlock(userFn.Body, context, fnScope, 1, ignoreBreakpoints: true, ref steps, ref fnLast, ref fnReturned, ref dummyLine);
                return fnReturned ? fnLast : null;
            }
            throw new InvalidOperationException($"Função '{fnIdent.Name}' não definida.");
        }

        if (call.Callee is JsMemberExpr mem)
        {
            var host = Eval(mem.Target, context, scope, ref steps);
            if (host is ThisHost && mem.Member == "getField")
            {
                string fieldName = args.Length > 0 ? FormatString(args[0]) : string.Empty;
                return new FieldRef(fieldName);
            }
            if (host is BuiltinObject bo)
            {
                if (bo.Name == "console" && mem.Member == "println")
                {
                    string line = args.Length > 0 ? FormatString(args[0]) : string.Empty;
                    context.ConsoleLines.Add(line);
                    return null;
                }
                if (bo.Name == "app" && mem.Member == "alert")
                {
                    string msg = args.Length > 0 ? FormatString(args[0]) : string.Empty;
                    context.Alerts.Add(msg);
                    return null;
                }
                if (bo.Name == "Math")
                {
                    double x = args.Length > 0 ? ToNumber(args[0]) : 0;
                    return mem.Member switch
                    {
                        "round" => Math.Round(x, MidpointRounding.AwayFromZero),
                        "floor" => Math.Floor(x),
                        "ceil" => Math.Ceiling(x),
                        "abs" => Math.Abs(x),
                        "max" => args.Select(ToNumber).DefaultIfEmpty(double.NegativeInfinity).Max(),
                        "min" => args.Select(ToNumber).DefaultIfEmpty(double.PositiveInfinity).Min(),
                        _ => throw new InvalidOperationException($"Math.{mem.Member} não suportado.")
                    };
                }
            }
            if (host is string str)
            {
                return mem.Member switch
                {
                    "toUpperCase" => str.ToUpperInvariant(),
                    "toLowerCase" => str.ToLowerInvariant(),
                    "trim" => str.Trim(),
                    _ => throw new InvalidOperationException($"Método string.{mem.Member} não suportado.")
                };
            }
        }
        throw new InvalidOperationException("Chamada de função não suportada.");
    }

    private sealed class ThisHost { public static readonly ThisHost Instance = new(); }
    private sealed record BuiltinObject(string Name);
    private sealed record FieldRef(string Name);

    private static object? AddValues(object? left, object? right)
    {
        if (left is string || right is string)
            return FormatString(left) + FormatString(right);
        return ToNumber(left) + ToNumber(right);
    }

    private static double ToNumber(object? value) => value switch
    {
        null => 0.0,
        double d => d,
        int i => i,
        bool b => b ? 1.0 : 0.0,
        string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => d,
        _ => 0.0
    };

    private static string FormatString(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        bool b => b ? "true" : "false",
        double d => d.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };

    private static string? FormatPreview(object? value) => value is null ? null : FormatString(value);

    private static bool IsTruthy(object? value) => value switch
    {
        null => false,
        bool b => b,
        double d => d != 0 && !double.IsNaN(d),
        string s => s.Length > 0,
        _ => true
    };

    private static bool AreEqual(object? left, object? right)
    {
        if (left is null && right is null) return true;
        if (left is null || right is null) return false;
        if (left is double ld && right is double rd) return Math.Abs(ld - rd) < 1e-12;
        return string.Equals(FormatString(left), FormatString(right), StringComparison.Ordinal);
    }

    private enum TokKind { Ident, Number, String, Symbol, Eof }
    private readonly record struct Tok(TokKind Kind, string Text, int Line, int Offset);

    private static List<Tok> Tokenize(string src)
    {
        var list = new List<Tok>();
        int i = 0, line = 1;
        while (i < src.Length)
        {
            char c = src[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                while (i < src.Length && src[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < src.Length && !(src[i] == '*' && src[i + 1] == '/'))
                {
                    if (src[i] == '\n') line++;
                    i++;
                }
                i = Math.Min(src.Length, i + 2);
                continue;
            }
            if (c is '\'' or '"')
            {
                int startLine = line, startOff = i;
                char quote = c;
                i++;
                var sb = new StringBuilder();
                while (i < src.Length && src[i] != quote)
                {
                    if (src[i] == '\\' && i + 1 < src.Length)
                    {
                        char esc = src[i + 1];
                        sb.Append(esc switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => esc });
                        i += 2;
                    }
                    else
                    {
                        if (src[i] == '\n') line++;
                        sb.Append(src[i++]);
                    }
                }
                if (i < src.Length) i++;
                list.Add(new Tok(TokKind.String, sb.ToString(), startLine, startOff));
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int start = i;
                while (i < src.Length && (char.IsAsciiDigit(src[i]) || src[i] == '.')) i++;
                list.Add(new Tok(TokKind.Number, src[start..i], line, start));
                continue;
            }
            if (char.IsLetter(c) || c == '_' || c == '$')
            {
                int start = i;
                while (i < src.Length && (char.IsLetterOrDigit(src[i]) || src[i] == '_' || src[i] == '$')) i++;
                list.Add(new Tok(TokKind.Ident, src[start..i], line, start));
                continue;
            }
            foreach (string op in new[] { "===", "!==", "==", "!=", "<=", ">=", "&&", "||", "+=", "-=" })
            {
                if (i + op.Length <= src.Length && src.AsSpan(i, op.Length).SequenceEqual(op))
                {
                    list.Add(new Tok(TokKind.Symbol, op, line, i));
                    i += op.Length;
                    goto NextTok;
                }
            }
            list.Add(new Tok(TokKind.Symbol, src[i].ToString(), line, i));
            i++;
        NextTok:;
        }
        list.Add(new Tok(TokKind.Eof, string.Empty, line, src.Length));
        return list;
    }

    private sealed class Parser(IReadOnlyList<Tok> tokens, string source)
    {
        private int _pos;
        private Tok Peek(int offset = 0) => _pos + offset < tokens.Count ? tokens[_pos + offset] : tokens[^1];
        private Tok Next() => _pos < tokens.Count ? tokens[_pos++] : tokens[^1];
        private bool Match(string sym) { if (Peek().Text == sym) { _pos++; return true; } return false; }

        public List<JsStmt> ParseProgram()
        {
            var stmts = new List<JsStmt>();
            while (Peek().Kind != TokKind.Eof)
            {
                if (Match(";")) continue;
                stmts.Add(ParseStatement());
            }
            return stmts;
        }

        private JsStmt ParseStatement()
        {
            var tok = Peek();
            int startOff = tok.Offset;
            int line = tok.Line;

            if (tok.Kind == TokKind.Ident && tok.Text == "function")
            {
                Next();
                string fnName = Next().Text;
                Expect("(");
                var parameters = new List<string>();
                while (Peek().Text != ")" && Peek().Kind != TokKind.Eof)
                {
                    parameters.Add(Next().Text);
                    if (!Match(",")) break;
                }
                Expect(")");
                var body = ParseBlock();
                return new JsFunctionDeclStmt(line, SlicePreview(startOff), new JsFunction(fnName, parameters, body));
            }

            if (tok.Kind == TokKind.Ident && tok.Text is "var" or "let" or "const")
            {
                Next();
                string name = Next().Text;
                JsExpr? init = null;
                if (Match("=")) init = ParseExpression();
                Match(";");
                return new JsVarStmt(line, SlicePreview(startOff), name, init);
            }

            if (tok.Kind == TokKind.Ident && tok.Text == "if")
            {
                Next();
                Expect("(");
                var cond = ParseExpression();
                Expect(")");
                var thenBranch = Peek().Text == "{" ? ParseBlock() : [ParseStatement()];
                List<JsStmt>? elseBranch = null;
                if (Peek().Kind == TokKind.Ident && Peek().Text == "else")
                {
                    Next();
                    elseBranch = Peek().Text == "{" ? ParseBlock() : [ParseStatement()];
                }
                return new JsIfStmt(line, SlicePreview(startOff), cond, thenBranch, elseBranch);
            }

            if (tok.Kind == TokKind.Ident && tok.Text == "return")
            {
                Next();
                JsExpr? val = Peek().Text is ";" or "}" || Peek().Kind == TokKind.Eof ? null : ParseExpression();
                Match(";");
                return new JsReturnStmt(line, SlicePreview(startOff), val);
            }

            var expr = ParseExpression();
            if (Peek().Text is "=" or "+=" or "-=")
            {
                string op = Next().Text;
                var val = ParseExpression();
                Match(";");
                return new JsAssignStmt(line, SlicePreview(startOff), expr, op, val);
            }
            Match(";");
            return new JsExprStmt(line, SlicePreview(startOff), expr);
        }

        private List<JsStmt> ParseBlock()
        {
            Expect("{");
            var list = new List<JsStmt>();
            while (Peek().Text != "}" && Peek().Kind != TokKind.Eof)
            {
                if (Match(";")) continue;
                list.Add(ParseStatement());
            }
            Expect("}");
            return list;
        }

        private void Expect(string sym)
        {
            if (Peek().Text != sym)
                throw new InvalidOperationException($"Esperado '{sym}' próximo à linha {Peek().Line}, encontrado '{Peek().Text}'.");
            Next();
        }

        private string SlicePreview(int startOffset)
        {
            int endOffset = Math.Clamp(_pos > 0 ? tokens[_pos - 1].Offset + tokens[_pos - 1].Text.Length : startOffset, startOffset, source.Length);
            string raw = source[startOffset..endOffset].Replace('\r', ' ').Replace('\n', ' ').Trim();
            return raw.Length <= 80 ? raw : raw[..80] + "…";
        }

        private JsExpr ParseExpression() => ParseLogicalOr();

        private JsExpr ParseLogicalOr()
        {
            var e = ParseLogicalAnd();
            while (Peek().Text == "||") { string op = Next().Text; e = new JsBinaryExpr(op, e, ParseLogicalAnd()); }
            return e;
        }

        private JsExpr ParseLogicalAnd()
        {
            var e = ParseEquality();
            while (Peek().Text == "&&") { string op = Next().Text; e = new JsBinaryExpr(op, e, ParseEquality()); }
            return e;
        }

        private JsExpr ParseEquality()
        {
            var e = ParseRelational();
            while (Peek().Text is "==" or "===" or "!=" or "!==") { string op = Next().Text; e = new JsBinaryExpr(op, e, ParseRelational()); }
            return e;
        }

        private JsExpr ParseRelational()
        {
            var e = ParseAdditive();
            while (Peek().Text is "<" or "<=" or ">" or ">=") { string op = Next().Text; e = new JsBinaryExpr(op, e, ParseAdditive()); }
            return e;
        }

        private JsExpr ParseAdditive()
        {
            var e = ParseMultiplicative();
            while (Peek().Text is "+" or "-") { string op = Next().Text; e = new JsBinaryExpr(op, e, ParseMultiplicative()); }
            return e;
        }

        private JsExpr ParseMultiplicative()
        {
            var e = ParseUnary();
            while (Peek().Text is "*" or "/" or "%") { string op = Next().Text; e = new JsBinaryExpr(op, e, ParseUnary()); }
            return e;
        }

        private JsExpr ParseUnary()
        {
            if (Peek().Text is "!" or "-" or "+")
            {
                string op = Next().Text;
                return new JsUnaryExpr(op, ParseUnary());
            }
            return ParsePostfix();
        }

        private JsExpr ParsePostfix()
        {
            var expr = ParsePrimary();
            while (true)
            {
                if (Match("."))
                {
                    expr = new JsMemberExpr(expr, Next().Text);
                }
                else if (Match("("))
                {
                    var args = new List<JsExpr>();
                    while (Peek().Text != ")" && Peek().Kind != TokKind.Eof)
                    {
                        args.Add(ParseExpression());
                        if (!Match(",")) break;
                    }
                    Expect(")");
                    expr = new JsCallExpr(expr, args);
                }
                else break;
            }
            return expr;
        }

        private JsExpr ParsePrimary()
        {
            var tok = Next();
            return tok.Kind switch
            {
                TokKind.Number => new JsLiteralExpr(double.Parse(tok.Text, NumberStyles.Float, CultureInfo.InvariantCulture)),
                TokKind.String => new JsLiteralExpr(tok.Text),
                TokKind.Ident => tok.Text switch
                {
                    "true" => new JsLiteralExpr(true),
                    "false" => new JsLiteralExpr(false),
                    "null" or "undefined" => new JsLiteralExpr(null),
                    "this" => new JsThisExpr(),
                    _ => new JsIdentExpr(tok.Text)
                },
                TokKind.Symbol when tok.Text == "(" => ParseGrouped(),
                _ => throw new InvalidOperationException($"Token inesperado '{tok.Text}' na linha {tok.Line}.")
            };
        }

        private JsExpr ParseGrouped()
        {
            var inner = ParseExpression();
            Expect(")");
            return inner;
        }
    }
}

/// <summary>
/// Carrega scripts globais em nível de pasta (*.js) antes da execução de scripts de documento.
/// </summary>
public static class FolderLevelJavaScriptLoader
{
    public static string DefaultFolderPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PDFStudioLocal", "JavaScripts");

    public static IReadOnlyList<FolderJsScript> LoadScripts(string? folderPath = null)
    {
        string target = string.IsNullOrWhiteSpace(folderPath) ? DefaultFolderPath : folderPath;
        if (!Directory.Exists(target))
            return [];

        return Directory.EnumerateFiles(target, "*.js", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Select(path => new FolderJsScript(Path.GetFileName(path), path, File.ReadAllText(path)))
            .ToArray();
    }

    public static void ExecuteFolderScripts(
        PdfJavaScriptEngine engine,
        PdfJavaScriptContext context,
        string? folderPath = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var script in LoadScripts(folderPath))
        {
            engine.Execute(script.Code, context, startLine: 1, ignoreBreakpoints: true);
        }
    }
}
