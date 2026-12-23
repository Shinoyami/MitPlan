using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

/// <summary>
/// Reads the timeline out of a boss module of BossMod Reborn. Those have no timeline file: a "States" class describes the fight
/// as steps, each with the seconds since the one before. This runs that description, and only that: anything it does not know has no value.
/// </summary>
public sealed class BossModTimeline
{
    /// <summary>No mechanic takes this long. It is the last step, or stands for a part that is not written yet.</summary>
    private const double Endless = 300;
    /// <summary>With fewer mechanics than this a module is not finished.</summary>
    private const int FewestRows = 5;
    private const int MaxSteps = 300_000;

    private readonly record struct Token(char Kind, string Text, bool Glued);
    private sealed record Lambda(string[] Names, int From, int To, bool Block, Scope Scope);
    private sealed record Method(string Name, List<(string Name, int Default)> Parameters, int From, int To, bool Block, int BaseArguments);
    private sealed record Named(string Path);
    private sealed record Class(string Name, string Base, int BaseArguments, List<string> Parameters, List<Method> Methods, Dictionary<string, int> Fields);
    private sealed class Step
    {
        public double T;
        public string Name = "", Skill = "";
        public bool Quiet;
    }

    private sealed class Scope(Scope? parent)
    {
        private readonly Dictionary<string, object?> values = [];
        public void Declare(string name, object? value) => values[name] = value;
        public Scope? Owner(string name) => values.ContainsKey(name) ? this : parent?.Owner(name);
        public object? Get(string name) => values[name];
    }

    private sealed class Return(object? value) : Exception
    {
        public object? Value => value;
    }

    /// <summary>The names and order of what the builder's methods take.</summary>
    private static readonly Dictionary<string, string[]> Builder = new()
    {
        ["SimpleState"] = ["id", "duration", "name"], ["Timeout"] = ["id", "duration", "name"],
        ["Condition"] = ["id", "expected", "condition", "name"], ["ComponentCondition"] = ["id", "expected", "condition", "name"],
        ["ConditionFork"] = ["id", "expected", "condition", "select", "dispatch", "name"], ["ComponentConditionFork"] = ["id", "expected", "condition", "select", "dispatch", "name"],
        ["ActorCastStart"] = ["id", "actorAcc", "aid", "delay", "isBoss", "name"], ["CastStart"] = ["id", "aid", "delay", "name"],
        ["ActorCastStartMulti"] = ["id", "actorAcc", "aids", "delay", "isBoss", "name"], ["CastStartMulti"] = ["id", "aids", "delay", "name"],
        ["ActorCastStartFork"] = ["id", "actorAcc", "dispatch", "delay", "isBoss", "name"], ["CastStartFork"] = ["id", "dispatch", "delay", "name"],
        ["ActorCastEnd"] = ["id", "actorAcc", "castTime", "isBoss", "name"], ["CastEnd"] = ["id", "castTime", "name"],
        ["ActorCast"] = ["id", "actorAcc", "aid", "delay", "castTime", "isBoss", "name"], ["Cast"] = ["id", "aid", "delay", "castTime", "name"],
        ["ActorCastMulti"] = ["id", "actorAcc", "aids", "delay", "castTime", "isBoss", "name"], ["CastMulti"] = ["id", "aids", "delay", "castTime", "name"],
        ["ActorTargetable"] = ["id", "actorAcc", "targetable", "delay", "name"], ["Targetable"] = ["id", "targetable", "delay", "name"],
        ["SimplePhase"] = ["seqID", "buildState", "name", "dur"], ["DeathPhase"] = ["seqID", "buildState"], ["TrivialPhase"] = ["seqID", "enrage"],
    };

    private readonly List<Token> tokens;
    private readonly List<Class> classes = [];
    private readonly List<(string Name, List<Step> Steps, double End)> phases = [];
    private readonly Scope fields = new(null);
    private Class current = null!;
    private List<Class> family = [];
    private List<Step>? steps;
    private double time;
    private bool ended;
    private object? casting;
    private int at, work, depth;
    private bool forked;

    private BossModTimeline(string code) => tokens = Split(code);

    /// <summary>The phases of the fight, and whether it can also go in another order than this. No phases if the module has no timings.</summary>
    /// <exception cref="FormatException">The module does something this cannot follow.</exception>
    public static (List<PresetPhase> Phases, bool Forked) Read(string code)
    {
        var run = new BossModTimeline(code);
        try
        {
            run.Run();
        }
        catch (Exception e) when (e is FormatException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or InvalidCastException or KeyNotFoundException or OverflowException)
        {
            throw new FormatException("This BossMod module is written in a way MitPlan cannot read.", e);
        }
        var found = new List<PresetPhase>();
        double start = 0;
        foreach (var (name, made, end) in run.phases)
        {
            var number = $"P{found.Count + 1}";
            var rows = made.Where(x => !x.Quiet && x.Name.Length > 0 && x.Name != "???").Select(x => (T: Math.Round(start + x.T, 1), End: Math.Round(start + x.T, 1), Mech: Title(x))).ToList();
            found.Add(new PresetPhase(name.Length == 0 || name == "Boss death" ? number : Regex.IsMatch(name, @"^P\d") ? name : $"{number}: {name}", start, rows));
            // How long a phase takes depends on the group. The end of its last mechanic is the latest the next one can begin.
            start = Math.Ceiling((start + end) / 10) * 10;
        }
        while (found.Count > 1 && found[^1].Rows.Count == 0)
            found.RemoveAt(found.Count - 1);
        return found.Sum(x => x.Rows.Count) >= FewestRows ? (found, run.forked) : ([], false);
    }

    /// <summary>
    /// The files of the repository that have a timeline, newest fights first, with a name such as "Dawntrail / Savage / M09S Vamp Fatale".
    /// Most modules of small fights are one step and nothing else, which their size gives away.
    /// </summary>
    public static List<(string Name, string Path)> Files(IEnumerable<(string Path, long Size)> all)
    {
        string[] order = ["Dawntrail", "Endwalker", "Shadowbringers", "Stormblood", "Heavensward", "RealmReborn"];
        var found = new List<(string Name, string Path, int Order)>();
        foreach (var (path, _) in all.Where(x => x.Size >= 3000 && x.Path.StartsWith(Folder, StringComparison.Ordinal) && x.Path.EndsWith("States.cs", StringComparison.Ordinal)))
        {
            var parts = path[Folder.Length..^"States.cs".Length].Split('/');
            // The folder of a fight has its name as well.
            var name = Regex.Replace(parts[^1], @"(?<=[a-z])(?=[A-Z0-9])|(?<=[0-9][A-Z]?)(?=[A-Z][a-z])", " ");
            found.Add((string.Join(" / ", [.. parts[..Math.Max(0, parts.Length - 2)], name]), path, Array.IndexOf(order, parts[0]) is var at and >= 0 ? at : order.Length));
        }
        return [.. found.OrderBy(x => x.Order).ThenBy(x => x.Name, StringComparer.Ordinal).Select(x => (x.Name, x.Path))];
    }

    /// <summary>Whether a search finds a name. "m9s" also finds "M09S".</summary>
    public static bool Finds(string name, string search)
    {
        return Plain(name).Contains(Plain(search), StringComparison.OrdinalIgnoreCase);
        static string Plain(string text) => Regex.Replace(Regex.Replace(text, @"(?<=[A-Za-z])0(?=\d)", ""), @"[\s_]+", "");
    }

    private const string Folder = "BossMod/Modules/";

    private static string Title(Step step)
    {
        var skill = Regex.Replace(Regex.Replace(step.Skill, @"^P\d+(?=[A-Z])", ""), @"(?<=[a-z0-9])(Cast|Visual|Boss|AOEs?|First|Rest)\d*$", "");
        skill = Regex.Replace(Regex.Replace(skill, @"\d+$|_", ""), @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ").Trim();
        var plain = Regex.Replace(step.Name, @"[^A-Za-z]", "");
        return skill.Length < 3 || skill.StartsWith("Arena Change", StringComparison.Ordinal) || plain.Contains(skill.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ? step.Name : $"{step.Name} ({skill})";
    }

    // ------------------------------------------------------------------------------------------------ text -> tokens

    private static List<Token> Split(string code)
    {
        var found = new List<Token>();
        for (var i = 0; i < code.Length;)
        {
            var c = code[i];
            var start = i;
            if (char.IsWhiteSpace(c) || c == '\uFEFF')
            {
                i++;
                continue;
            }
            if (c == '#')
            {
                while (i < code.Length && code[i] != '\n')
                    i++;
                continue;
            }
            if (c == '/' && i + 1 < code.Length && code[i + 1] is '/' or '*')
            {
                var end = code[i + 1] == '/' ? code.IndexOf('\n', i) : code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? code.Length : code[i + 1] == '/' ? end : end + 2;
                continue;
            }
            var glued = i > 0 && !char.IsWhiteSpace(code[i - 1]);
            if (char.IsLetter(c) || c == '_')
            {
                while (i < code.Length && (char.IsLetterOrDigit(code[i]) || code[i] == '_'))
                    i++;
                found.Add(new Token('w', code[start..i], glued));
            }
            else if (char.IsDigit(c) || c == '.' && i + 1 < code.Length && char.IsDigit(code[i + 1]) && (found.Count == 0 || found[^1].Kind != 'w'))
            {
                while (i < code.Length && (char.IsLetterOrDigit(code[i]) || code[i] == '_' || code[i] == '.' && i + 1 < code.Length && char.IsDigit(code[i + 1])))
                    i++;
                found.Add(new Token('n', code[start..i].Replace("_", ""), glued));
            }
            else if (c == '"' || c is '$' or '@' && i + 1 < code.Length && code[i + 1] == '"')
            {
                var filled = c == '$';
                i += c == '"' ? 1 : 2;
                var from = i;
                for (var open = 0; i < code.Length && (code[i] != '"' || open > 0); i++)
                {
                    if (code[i] == '\\' && c != '@')
                        i++;
                    else if (filled && code[i] is '{' or '}')
                        open += code[i] == '{' ? 1 : -1;
                }
                found.Add(new Token(filled ? 'f' : 's', code[from..Math.Min(i, code.Length)], glued));
                i++;
            }
            else if (c == '\'')
            {
                i = code.IndexOf('\'', i + (code[i + 1] == '\\' ? 3 : 2)) + 1;
                found.Add(new Token('s', code[(start + 1)..(i - 1)], glued));
            }
            else
            {
                var two = i + 1 < code.Length ? code.Substring(i, 2) : "";
                // ">>" stays apart, because it also closes two generics.
                i += two is "=>" or "==" or "!=" or "<=" or ">=" or "&&" or "||" or "??" or "?." or "++" or "--" or "+=" or "-=" or "*=" or "<<" or ".." ? 2 : 1;
                found.Add(new Token('p', code[start..i], glued));
            }
        }
        for (var i = 0; i < 3; i++)
            found.Add(new Token('e', "", false));
        return found;
    }

    // ------------------------------------------------------------------------------------------------ moving through the tokens

    private Token Now => tokens[at];
    private Token Next => tokens[Math.Min(at + 1, tokens.Count - 1)];
    private bool Is(string text) => Now.Kind is 'p' or 'w' && Now.Text == text;

    private bool Take(string text)
    {
        if (!Is(text))
            return false;
        at++;
        return true;
    }

    private void Need(string text)
    {
        if (!Take(text))
            throw new FormatException($"Expected \"{text}\" but found \"{Now.Text}\".");
    }

    /// <summary>The token after the bracket that closes the one here.</summary>
    private int After(int from)
    {
        var open = 0;
        for (var i = from; tokens[i].Kind != 'e'; i++)
        {
            if (tokens[i].Kind != 'p')
                continue;
            if (tokens[i].Text is "(" or "[" or "{")
                open++;
            else if (tokens[i].Text is ")" or "]" or "}" && --open == 0)
                return i + 1;
        }
        throw new FormatException("A bracket is not closed.");
    }

    /// <summary>The end of an expression that is not run: a comma, a closing bracket or a semicolon.</summary>
    private int EndOfExpression(int from)
    {
        var i = from;
        // A ":" without a "?" in front ends the first half of a choice.
        for (var open = 0; tokens[i] is not ({ Kind: 'e' } or { Kind: 'p', Text: "," or ")" or "]" or "}" or ";" }); )
        {
            if (tokens[i] is { Kind: 'p', Text: "?" or ":" } && (open += tokens[i].Text == "?" ? 1 : -1) < 0)
                break;
            i = tokens[i].Kind == 'p' && tokens[i].Text is "(" or "[" or "{" ? After(i) : AfterGeneric(i) ?? i + 1;
        }
        return i;
    }

    /// <summary>The token after "&lt;A, B&gt;", or null if this is no list of types that is followed by a call.</summary>
    private int? AfterGeneric(int from)
    {
        if (tokens[from] is not { Kind: 'p', Text: "<" })
            return null;
        var open = 0;
        for (var i = from; i < from + 80 && tokens[i].Kind is 'p' or 'w'; i++)
            switch (tokens[i].Text)
            {
                case "<":
                    open++;
                    break;
                case ">" when --open == 0:
                    return tokens[i + 1] is { Kind: 'p', Text: "(" or "{" or "[" or ")" or "." or "," } ? i + 1 : null;
                case "(" or ")" or "{" or "}" or ";" or "&&" or "||":
                    if (tokens[i].Text is not ("(" or ")"))
                        return null;
                    break;
            }
        return null;
    }

    // ------------------------------------------------------------------------------------------------ classes

    private void Run()
    {
        for (at = 0; Now.Kind != 'e';)
            if (Is("class") && Next.Kind == 'w')
                ReadClass();
            else
                at++;
        // A module that serves two difficulties has one class for each. The harder one says "true".
        var own = classes.Where(x => !classes.Any(y => y.Base == x.Name)).OrderByDescending(x => Harder(x)).FirstOrDefault(x => Constructor(x) != null || classes.Any(y => y.Name == x.Base));
        if (own is null)
            return;
        for (var x = own; x != null; x = classes.Find(y => y.Name == x.Base && y != x))
            family.Add(x);
        List<object?> given = [];
        foreach (var x in family)
        {
            current = x;
            var scope = new Scope(fields);
            var constructor = Constructor(x);
            string[] names = constructor != null ? [.. constructor.Parameters.Select(p => p.Name)] : [.. x.Parameters];
            for (var i = 0; i < names.Length; i++)
                (x.Parameters.Count > 0 ? fields : scope).Declare(names[i], i < given.Count ? given[i] : null);
            var up = constructor?.BaseArguments ?? x.BaseArguments;
            given = up > 0 ? [.. Arguments(up, scope).Select(a => a.Value)] : [];
            constructors.Add((constructor, scope));
        }
        foreach (var x in family)
            foreach (var (name, from) in x.Fields)
                fields.Declare(name, Try(from));
        // The base comes first, as in C#.
        for (var i = family.Count - 1; i >= 0; i--)
            if (constructors[i] is ({ } run, var scope))
                Body(run.From, run.Block, scope);
    }

    private readonly List<(Method? Method, Scope Scope)> constructors = [];

    private static Method? Constructor(Class x) => x.Methods.Find(m => m.Name == x.Name);

    private bool Harder(Class x)
    {
        var from = Constructor(x)?.BaseArguments ?? x.BaseArguments;
        return from > 0 && tokens.Skip(from).Take(After(from) - from).Any(t => t is { Kind: 'w', Text: "true" });
    }

    private object? Try(int from)
    {
        try
        {
            at = from;
            return Expression(fields);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private void ReadClass()
    {
        at++;
        var name = Now.Text;
        at++;
        if (AfterGeneric(at) is { } generic)
            at = generic;
        List<string> parameters = [];
        if (Is("("))
        {
            parameters = [.. Parameters(at).Select(x => x.Name)];
            at = After(at);
        }
        var (up, arguments) = ("", 0);
        if (Take(":"))
        {
            up = Now.Text;
            while (!Is("{") && !Is(";") && Now.Kind != 'e')
                if (Is("("))
                {
                    arguments = arguments > 0 ? arguments : at;
                    at = After(at);
                }
                else
                    at++;
        }
        var made = new Class(name, up, arguments, parameters, [], []);
        classes.Add(made);
        if (!Is("{"))
            return;
        var end = After(at) - 1;
        for (at++; at < end;)
            Member(made);
        at = end + 1;
    }

    private void Member(Class into)
    {
        // Skips what is in front: attributes, modifiers and the type.
        for (var start = at; ; at++)
        {
            if (Now.Kind == 'e' || Is("}"))
                return;
            if (Is("[") && at == start)
            {
                at = After(at);
                return;
            }
            if (Is(";"))
            {
                at++;
                return;
            }
            if (Is("{"))
            {
                at = After(at);
                return;
            }
            if (Now is { Kind: 'p', Text: "=" or "=>" })
            {
                if (tokens[at - 1].Kind == 'w')
                    into.Fields[tokens[at - 1].Text] = at + 1;
                at = EndOfStatement(at + 1);
                return;
            }
            if (Now.Kind == 'w' && Next is { Kind: 'p', Text: "(" } && (at > start || Now.Text == into.Name))
            {
                into.Methods.Add(ReadMethod());
                return;
            }
        }
    }

    private int EndOfStatement(int from)
    {
        var i = from;
        while (tokens[i].Kind != 'e' && tokens[i] is not { Kind: 'p', Text: ";" or "}" })
            i = tokens[i] is { Kind: 'p', Text: "(" or "[" or "{" } ? After(i) : i + 1;
        return tokens[i] is { Kind: 'p', Text: ";" } ? i + 1 : i;
    }

    /// <summary>From the name to the end of the body.</summary>
    private Method ReadMethod()
    {
        var name = Now.Text;
        at++;
        var parameters = Parameters(at);
        at = After(at);
        var arguments = 0;
        if (Take(":"))
        {
            at++;
            arguments = at;
            at = After(at);
        }
        while (!Is("{") && !Is("=>") && !Is(";") && Now.Kind != 'e')
            at++;
        var block = Is("{");
        var from = at + (block ? 0 : 1);
        at = block ? After(at) : EndOfStatement(at + (Is(";") ? 0 : 1));
        return new Method(name, parameters, from, at, block, arguments);
    }

    private List<(string Name, int Default)> Parameters(int open)
    {
        var found = new List<(string, int)>();
        var end = After(open) - 1;
        var (last, standard, angle) = ("", 0, 0);
        for (var i = open + 1; i <= end; i++)
        {
            var x = tokens[i];
            if (i == end || x is { Kind: 'p', Text: "," } && angle == 0)
            {
                if (last.Length > 0)
                    found.Add((last, standard));
                (last, standard) = ("", 0);
            }
            else if (x is { Kind: 'p', Text: "<" or ">" } && standard == 0)
                angle += x.Text == "<" ? 1 : -1;
            else if (x is { Kind: 'p', Text: "=" })
                standard = i + 1;
            else if (x.Kind == 'w' && standard == 0)
                last = x.Text;
            else if (x is { Kind: 'p', Text: "(" or "[" })
                i = After(i) - 1;
        }
        return found;
    }

    // ------------------------------------------------------------------------------------------------ statements

    /// <summary>Runs a body and comes back to where it was called.</summary>
    private object? Body(int from, bool block, Scope scope)
    {
        var back = at;
        if (++depth > 100)
            throw new FormatException("The module calls itself.");
        try
        {
            at = from;
            if (!block)
                return Expression(scope);
            Statement(scope);
            return null;
        }
        catch (Return e)
        {
            return e.Value;
        }
        finally
        {
            depth--;
            at = back;
        }
    }

    private void Statement(Scope scope)
    {
        if (++work > MaxSteps)
            throw new FormatException("The module never ends.");
        if (Is("{"))
        {
            var end = After(at);
            var inner = new Scope(scope);
            for (at++; at < end - 1;)
                Statement(inner);
            at = end;
        }
        else if (Take(";"))
        {
        }
        else if (Is("if") && Next.Text == "(")
        {
            at++;
            var past = After(at);
            at++;
            var yes = Expression(scope) is true;
            at = past;
            Either(yes, scope);
            if (Take("else"))
                Either(!yes, scope);
        }
        else if (Is("for") && Next.Text == "(")
        {
            at++;
            var body = After(at);
            var inner = new Scope(scope);
            at++;
            Statement(inner);
            var condition = at;
            var step = EndOfStatement(at);
            for (var round = 0; ; round++)
            {
                at = condition;
                if (round > 200 || Expression(inner) is not true)
                    break;
                at = body;
                Statement(inner);
                at = step;
                while (!Is(")"))
                {
                    Expression(inner);
                    Take(",");
                }
            }
            at = body;
            Skip();
        }
        else if ((Is("foreach") || Is("while")) && Next.Text == "(")
        {
            at = After(at + 1);
            Skip();
        }
        else if (Is("switch") && Next.Text == "(")
            Switch(scope);
        else if (Take("return"))
            throw new Return(Is(";") ? null : Expression(scope));
        else if (Is("break") || Is("continue") || Is("throw"))
            at = EndOfStatement(at);
        else if (LocalMethod() is { } method)
            scope.Declare(method.Name, (method, scope));
        else if (Declared() is { } name)
        {
            object? value = null;
            if (Take("="))
                value = Expression(scope);
            scope.Declare(name, value);
            at = EndOfStatement(at);
        }
        else
        {
            Expression(scope);
            at = EndOfStatement(at);
        }
    }

    private void Either(bool run, Scope scope)
    {
        if (run)
            Statement(new Scope(scope));
        else
            Skip();
    }

    private void Skip()
    {
        if (Is("{"))
            at = After(at);
        else if (Is("if") || Is("for") || Is("foreach") || Is("while"))
        {
            at = After(at + 1);
            Skip();
            if (Take("else"))
                Skip();
        }
        else
            at = EndOfStatement(at);
    }

    /// <summary>"var x", "float x", "State[] x" or "Dictionary&lt;A, B&gt; x". Goes past it.</summary>
    private string? Declared()
    {
        if (Now.Kind != 'w' || Is("new") || Is("await"))
            return null;
        var i = at + (Is("const") ? 2 : 1);
        while (tokens[i] is { Kind: 'p', Text: "." } && tokens[i + 1].Kind == 'w')
            i += 2;
        if (tokens[i] is { Kind: 'p', Text: "<" })
        {
            var open = 0;
            do
                open += tokens[i].Text == "<" ? 1 : tokens[i].Text == ">" ? -1 : 0;
            while (tokens[i++].Kind != 'e' && open > 0);
        }
        while (tokens[i] is { Kind: 'p', Text: "?" or "[" or "]" })
            i++;
        if (tokens[i].Kind != 'w' || tokens[i + 1] is not { Kind: 'p', Text: "=" or ";" })
            return null;
        at = i + 1;
        return tokens[i].Text;
    }

    private Method? LocalMethod()
    {
        var i = at + (Is("static") ? 1 : 0);
        if (tokens[i].Kind != 'w' || tokens[i].Text is "new" or "return" || tokens[i + 1].Kind != 'w' || tokens[i + 2] is not { Kind: 'p', Text: "(" } || tokens[After(i + 2)] is not { Kind: 'p', Text: "{" or "=>" })
            return null;
        at = i + 1;
        return ReadMethod();
    }

    private void Switch(Scope scope)
    {
        at += 2;
        var value = Expression(scope);
        Need(")");
        var end = After(at);
        var inner = new Scope(scope);
        var (matched, done, other) = (false, false, -1);
        for (at++; at < end - 1;)
        {
            if (Is("case") || Is("default"))
            {
                var standard = Take("default");
                if (standard)
                    other = at + 1;
                else
                {
                    at++;
                    matched |= Matches(value, inner);
                }
                Need(":");
            }
            else if (Is("break") || Is("return"))
            {
                done |= matched;
                matched = false;
                at = EndOfStatement(at);
            }
            else if (matched && !done)
                Statement(inner);
            else
                Skip();
        }
        if (!done && !matched && other >= 0)
            for (at = other; at < end - 1 && !Is("break") && !Is("return") && !Is("case");)
                Statement(inner);
        at = end;
    }

    /// <summary>A pattern such as "3", "1 or 2", "&lt; 4" or "_". Goes past it.</summary>
    private bool Matches(object? value, Scope scope)
    {
        var yes = false;
        do
        {
            var than = Is("<") || Is(">") || Is("<=") || Is(">=") ? tokens[at++].Text : "";
            if (Take("_"))
                yes = true;
            else
            {
                var with = Shift(scope);
                yes |= Compare(than.Length > 0 ? than : "==", value, with) is true;
            }
        }
        while (Take("or"));
        return yes;
    }

    // ------------------------------------------------------------------------------------------------ expressions

    private object? Expression(Scope scope)
    {
        if (++work > MaxSteps)
            throw new FormatException("The module never ends.");
        if (ReadLambda(scope) is { } lambda)
            return lambda;
        var start = at;
        var value = Coalesce(scope);
        if (Take("?"))
        {
            var yes = value is true;
            var first = Expression(scope, yes);
            Need(":");
            var second = Expression(scope, !yes);
            return yes ? first : second;
        }
        if (Now is { Kind: 'p', Text: "=" or "+=" or "-=" or "*=" })
        {
            var name = at == start + 1 && tokens[start].Kind == 'w' ? tokens[start].Text : "";
            var how = tokens[at++].Text;
            var given = Expression(scope);
            if (name.Length > 0 && scope.Owner(name) is { } owner)
                owner.Declare(name, value = how == "=" ? given : Calculate(how[..1], owner.Get(name), given));
        }
        return value;
    }

    /// <summary>Only goes past it if it is not to be run, so that no steps of the other branch are taken.</summary>
    private object? Expression(Scope scope, bool run)
    {
        if (run)
            return Expression(scope);
        // The "?" of a nested one brings a ":" of its own.
        for (var open = 0; ; at++)
        {
            while (Now is { Kind: 'p', Text: "(" or "[" or "{" })
                at = After(at);
            if (Now.Kind == 'e' || Now is { Kind: 'p', Text: "," or ")" or "]" or "}" or ";" } || Is(":") && open == 0)
                return null;
            open += Is("?") ? 1 : Is(":") ? -1 : 0;
        }
    }

    private Lambda? ReadLambda(Scope scope)
    {
        var i = at + (Is("static") ? 1 : 0);
        string[] names;
        if (tokens[i].Kind == 'w' && tokens[i + 1] is { Kind: 'p', Text: "=>" })
            (names, i) = ([tokens[i].Text], i + 2);
        else if (tokens[i] is { Kind: 'p', Text: "(" } && After(i) is var past && tokens[past] is { Kind: 'p', Text: "=>" })
            (names, i) = ([.. Parameters(i).Select(x => x.Name)], past + 1);
        else
            return null;
        var block = tokens[i] is { Kind: 'p', Text: "{" };
        at = block ? After(i) : EndOfExpression(i);
        return new Lambda(names, i, at, block, scope);
    }

    private object? Coalesce(Scope scope)
    {
        var value = Or(scope);
        while (Take("??"))
        {
            var other = Or(scope);
            value ??= other;
        }
        return value;
    }

    private object? Or(Scope scope)
    {
        var value = And(scope);
        while (Take("||"))
        {
            var other = And(scope);
            value = value is true || other is true ? true : value is false && other is false ? false : null;
        }
        return value;
    }

    private object? And(Scope scope)
    {
        var value = Bits(scope);
        while (Take("&&"))
        {
            var other = Bits(scope);
            value = value is false || other is false ? false : value is true && other is true ? true : null;
        }
        return value;
    }

    private object? Bits(Scope scope)
    {
        var value = Relation(scope);
        while (Now is { Kind: 'p', Text: "&" or "|" or "^" })
            value = Calculate(tokens[at++].Text, value, Relation(scope));
        return value;
    }

    private object? Relation(Scope scope)
    {
        var value = Shift(scope);
        while (true)
            if (Take("is"))
            {
                // What is asked here is about the game, which has no answer.
                while (Now.Kind != 'e' && Now is not { Kind: 'p', Text: "&&" or "||" or "?" or ":" or "," or ")" or "]" or "}" or ";" or "=>" })
                    at = Now is { Kind: 'p', Text: "(" or "[" or "{" } ? After(at) : at + 1;
                value = null;
            }
            else if (Take("as"))
                at++;
            else if (Now is { Kind: 'p', Text: "==" or "!=" or "<" or ">" or "<=" or ">=" })
                value = Compare(tokens[at++].Text, value, Shift(scope));
            else
                return value;
    }

    private object? Shift(Scope scope)
    {
        var value = Sum(scope);
        while (Is("<<") || Is(">") && Next is { Kind: 'p', Text: ">", Glued: true })
        {
            var left = Take("<<");
            at += left ? 0 : 2;
            var by = Sum(scope);
            value = value is long a && by is long b ? left ? a << (int)b : a >> (int)b : null;
        }
        return value;
    }

    private object? Sum(Scope scope)
    {
        var value = Product(scope);
        while (Now is { Kind: 'p', Text: "+" or "-" })
            value = Calculate(tokens[at++].Text, value, Product(scope));
        return value;
    }

    private object? Product(Scope scope)
    {
        var value = Unary(scope);
        while (Now is { Kind: 'p', Text: "*" or "/" or "%" })
            value = Calculate(tokens[at++].Text, value, Unary(scope));
        return value;
    }

    private object? Unary(Scope scope)
    {
        if (Take("!"))
            return Unary(scope) is bool b ? !b : null;
        if (Take("-"))
            return Unary(scope) switch { long l => (object)-l, double d => -d, _ => null };
        if (Is("++") || Is("--"))
        {
            var by = tokens[at++].Text;
            return Bump(Now.Text, by, scope, Unary(scope));
        }
        if (Is("(") && Next.Text is "uint" or "int" or "float" or "double" or "ushort" or "byte" or "ulong" or "long" && Is("(") && tokens[at + 2].Text == ")")
        {
            var type = Next.Text;
            at += 3;
            var value = Unary(scope);
            return type is "float" or "double" ? value is long whole ? (double)whole : value : value is double part ? (long)part : value;
        }
        return Postfix(scope);
    }

    private object? Bump(string name, string how, Scope scope, object? value)
    {
        var next = Calculate(how[..1], value, 1L);
        if (scope.Owner(name) is { } owner)
            owner.Declare(name, next);
        return next;
    }

    private object? Postfix(Scope scope)
    {
        var name = Now.Kind == 'w' ? Now.Text : "";
        var value = Primary(scope);
        while (true)
        {
            if (Take(".") || Take("?."))
            {
                var member = Now.Text;
                at++;
                var generic = AfterGeneric(at);
                at = generic ?? at;
                if (Is("["))
                    continue;
                if (Is("("))
                {
                    var given = Arguments(at, scope);
                    at = After(at);
                    // Everything a step or phase can be told returns itself.
                    if (value is not Step step)
                        value = value is Named { Path: "Math" or "MathF" } ? MathCall(member, given) : value is Phase ? value : null;
                    else if (member == "SetHint" && given.FirstOrDefault().Value is Named hint)
                    {
                        step.Quiet |= hint.Path.EndsWith("DowntimeStart", StringComparison.Ordinal) || hint.Path.EndsWith("DowntimeEnd", StringComparison.Ordinal);
                        // A step without a name can still say what it is.
                        if (step.Name.Length == 0 && (given.Count < 2 || given[1].Value is true) && Regex.Match(hint.Path, @"\.(Raidwide|Tankbuster)$") is { Success: true } kind)
                            step.Name = kind.Groups[1].Value;
                    }
                }
                else
                    value = value is Named path ? new Named($"{path.Path}.{member}") : member is "Length" or "Count" && value is List<object?> list ? (long)list.Count : value is Step or Phase && member == "Raw" ? value : null;
            }
            else if (Is("["))
            {
                var index = Arguments(at, scope).FirstOrDefault().Value;
                at = After(at);
                value = value is List<object?> list && index is long i && i >= 0 && i < list.Count ? list[(int)i] : null;
            }
            else if (Is("(") && name.Length == 0)
            {
                Arguments(at, scope);
                at = After(at);
                value = null;
            }
            else if (Now is { Kind: 'p', Text: "!" } && Next is { Kind: 'p', Text: "." or "," or ")" or ";" or "[" })
                at++;
            else if (Is("++") || Is("--"))
            {
                Bump(name, tokens[at].Text, scope, value);
                at++;
            }
            else if (Is("switch") && Next.Text == "{")
            {
                var end = After(++at);
                object? found = null;
                var done = false;
                for (at++; at < end - 1; Take(","))
                {
                    var yes = Matches(value, scope);
                    Need("=>");
                    var answer = Expression(scope, yes && !done);
                    if (yes && !done)
                        (found, done) = (answer, true);
                }
                (at, value) = (end, found);
            }
            else
                return value;
            name = "";
        }
    }

    private sealed class Phase;

    private object? Primary(Scope scope)
    {
        var token = Now;
        at++;
        switch (token.Kind)
        {
            case 'n':
                return Number(token.Text);
            case 's':
                return Regex.Unescape(token.Text);
            case 'f':
                return Fill(token.Text, scope);
            case 'p' when token.Text == "(":
                at--;
                var inside = Arguments(at, scope);
                at = After(at);
                return inside.Count == 1 ? inside[0].Value : inside.Select(x => x.Value).ToList();
            case 'p' when token.Text == "[":
                at--;
                var items = Arguments(at, scope).Select(x => x.Value).ToList();
                at = After(at);
                return items;
            case 'p' when token.Text is ".." or "&":
                return Unary(scope);
            case not 'w':
                throw new FormatException($"Did not expect \"{token.Text}\".");
        }
        switch (token.Text)
        {
            case "true":
                return true;
            case "false":
                return false;
            case "null":
                return null;
            case "default":
                if (Is("("))
                    at = After(at);
                return 0L;
            case "typeof" or "nameof" or "sizeof":
                at = After(at);
                return null;
            case "new":
                return New(scope);
            case "this" or "base":
                return null;
        }
        var type = "";
        if (AfterGeneric(at) is { } past)
        {
            type = tokens[at + 1].Text;
            for (var i = at + 2; tokens[i] is { Kind: 'p', Text: "." }; i += 2)
                type = tokens[i + 1].Text;
            at = past;
        }
        if (Is("("))
        {
            var open = at;
            var given = Arguments(open, scope);
            at = After(open);
            var back = at;
            var result = Call(token.Text, type, given, scope);
            at = back;
            return result;
        }
        if (scope.Owner(token.Text) is { } owner)
            return owner.Get(token.Text);
        return family.Any(x => x.Methods.Any(m => m.Name == token.Text)) ? new Named("method " + token.Text) : new Named(token.Text);
    }

    /// <summary>A new list or dictionary keeps what it is filled with, in order. Of a dictionary only the values matter.</summary>
    private object? New(Scope scope)
    {
        while (Now.Kind == 'w' || Is(".") || Is("?"))
            at++;
        if (Is("<"))
        {
            var open = 0;
            do
                open += Is("<") ? 1 : Is(">") ? -1 : 0;
            while (tokens[at++].Kind != 'e' && open > 0);
        }
        if (Is("["))
            at = After(at);
        if (Is("("))
            at = After(at);
        if (!Is("{"))
            return null;
        var end = After(at);
        var items = new List<object?>();
        for (at++; at < end - 1; Take(","))
            if (Is("[") && tokens[After(at)] is { Kind: 'p', Text: "=" })
            {
                at = After(at) + 1;
                items.Add(Expression(scope));
            }
            else if (Is("{"))
            {
                var pair = Arguments(at, scope);
                at = After(at);
                items.Add(pair.LastOrDefault().Value);
            }
            else
                items.Add(Expression(scope));
        at = end;
        return items;
    }

    /// <summary>What is between the brackets here. Stays in front of them.</summary>
    private List<(string Name, object? Value)> Arguments(int open, Scope scope)
    {
        var back = at;
        var end = After(open) - 1;
        var found = new List<(string, object?)>();
        for (at = open + 1; at < end; Take(","))
        {
            var name = "";
            if (Now.Kind == 'w' && Next is { Kind: 'p', Text: ":" })
            {
                name = Now.Text;
                at += 2;
            }
            if (Is("ref") || Is("out") || Is("in"))
                at++;
            var before = at;
            found.Add((name, Expression(scope)));
            if (at == before || at < end && !Is(","))
                throw new FormatException($"Did not expect \"{Now.Text}\".");
        }
        at = back;
        return found;
    }

    private string Fill(string text, Scope scope)
    {
        var made = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '{' || i + 1 < text.Length && text[i + 1] == '{')
            {
                made.Append(text[i]);
                i += text[i] is '{' or '}' ? 1 : 0;
                continue;
            }
            var (from, open) = (i + 1, 1);
            while (++i < text.Length && (open += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0) > 0)
            {
            }
            var (back, start) = (at, tokens.Count);
            tokens.AddRange(Split(text[from..Math.Min(i, text.Length)]));
            at = start;
            made.Append(Text(Expression(scope)));
            at = back;
            tokens.RemoveRange(start, tokens.Count - start);
        }
        return made.ToString();
    }

    private static object Number(string text)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.Parse(text[2..].TrimEnd('u', 'U', 'l', 'L'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var digits = text.TrimEnd('f', 'F', 'd', 'D', 'm', 'M', 'u', 'U', 'l', 'L');
        return digits.Contains('.') || digits.Contains('e') || text[^1] is 'f' or 'F' or 'd' or 'D' or 'm' or 'M'
            ? double.Parse(digits, CultureInfo.InvariantCulture) : (object)long.Parse(digits, CultureInfo.InvariantCulture);
    }

    private static string Text(object? value) => value is IFormattable x ? x.ToString(null, CultureInfo.InvariantCulture) : value as string ?? "";

    private static object? Calculate(string how, object? a, object? b)
    {
        if (how == "+" && (a is string || b is string))
            return Text(a) + Text(b);
        if (a is long x && b is long y)
            return how switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" when y != 0 => x / y, "%" when y != 0 => x % y, "&" => x & y, "|" => x | y, "^" => x ^ y, _ => null };
        return Real(a) is { } p && Real(b) is { } q ? how switch { "+" => p + q, "-" => p - q, "*" => p * q, "/" => p / q, _ => null } : null;
    }

    private static object? Compare(string how, object? a, object? b)
    {
        if (Real(a) is { } x && Real(b) is { } y)
            return how switch { "==" => x == y, "!=" => x != y, "<" => x < y, ">" => x > y, "<=" => x <= y, _ => x >= y };
        return a is null || b is null || a.GetType() != b.GetType() ? null : how switch { "==" => a.Equals(b), "!=" => !a.Equals(b), _ => null };
    }

    private static double? Real(object? value) => value switch { long l => l, double d => d, _ => null };

    private static object? MathCall(string name, List<(string Name, object? Value)> given) => given.Select(x => Real(x.Value)).ToList() switch
    {
        [{ } a, { } b] when name == "Max" => Math.Max(a, b),
        [{ } a, { } b] when name == "Min" => Math.Min(a, b),
        _ => null,
    };

    // ------------------------------------------------------------------------------------------------ the builder

    private object? Call(string name, string type, List<(string Name, object? Value)> given, Scope scope)
    {
        if (++work > MaxSteps)
            throw new FormatException("The module never ends.");
        if (scope.Owner(name) is { } owner)
            return owner.Get(name) switch { (Method local, Scope around) => Invoke(local, given, around), Lambda lambda => Invoke(lambda, given), _ => null };
        if (family.SelectMany(x => x.Methods.Where(m => m.Name == name && m.Name != x.Name && m.Parameters.Count >= given.Count && m.Parameters.Skip(given.Count).All(p => p.Default > 0 || given.Any(g => g.Name == p.Name)))).FirstOrDefault() is { } method)
            return Invoke(method, given, fields);
        if (!Builder.TryGetValue(name, out var parameters))
            return null;
        object? Get(string which)
        {
            var named = given.FindIndex(x => x.Name == which);
            var place = Array.IndexOf(parameters, which);
            return named >= 0 ? given[named].Value : place >= 0 && place < given.Count && given[place].Name.Length == 0 ? given[place].Value : null;
        }

        if (name is "SimplePhase" or "DeathPhase" or "TrivialPhase")
        {
            if (steps != null)
                throw new FormatException("A phase inside of a phase.");
            (steps, time, ended, casting) = ([], 0, false, null);
            Build(Get("buildState"), Get("seqID") is long number ? number << 24 : 0);
            phases.Add((Get("name") as string ?? "", steps, time));
            steps = null;
            return new Phase();
        }

        var title = Get("name") as string ?? "";
        if (name.EndsWith("Fork", StringComparison.Ordinal))
        {
            var made = Add(Get("expected") ?? Get("delay"), title, null, name);
            // Any of the ways has the same mechanics in most fights. The first one it is.
            if ((Get("dispatch") as List<object?>)?.FirstOrDefault() is List<object?> { Count: 2 } way)
            {
                forked = true;
                Build(way[1], way[0] is long number ? number << 24 : 0);
            }
            return made;
        }
        if (name.StartsWith("Actor", StringComparison.Ordinal) ? name.StartsWith("ActorCast", StringComparison.Ordinal) : name.StartsWith("Cast", StringComparison.Ordinal))
        {
            if (!name.EndsWith("End", StringComparison.Ordinal))
            {
                casting = Get("aid") ?? (Get("aids") as List<object?>)?.FirstOrDefault();
                var whole = !name.Contains("Start", StringComparison.Ordinal);
                var started = Add(Get("delay"), whole ? "" : title, casting, name);
                if (!whole)
                    return started;
            }
            return Add(Get("castTime"), title, casting, name);
        }
        var step = Add(Get("duration") ?? Get("expected") ?? Get("delay"), title, type.Length > 0 ? new Named(type) : null, name);
        step.Quiet = name.EndsWith("Targetable", StringComparison.Ordinal);
        return step;
    }

    private Step Add(object? duration, string name, object? skill, string what)
    {
        if (Real(duration) is not { } seconds)
            throw new FormatException($"The time of a step is not known ({what} \"{name}\").");
        var step = new Step { Name = name, Skill = skill is Named x ? x.Path[(x.Path.LastIndexOf('.') + 1)..] : "" };
        // The last step often waits forever.
        ended |= seconds >= Endless;
        if (ended || steps is null)
            return step;
        step.T = time += seconds;
        steps.Add(step);
        return step;
    }

    private void Build(object? how, long id)
    {
        if (how is Lambda lambda)
            Invoke(lambda, [("", id)]);
        else if (how is Named { Path: var path } && path.StartsWith("method ", StringComparison.Ordinal))
            Call(path[7..], "", [("", id)], fields);
        else if (how is (Method local, Scope around))
            Invoke(local, [("", id)], around);
    }

    private object? Invoke(Lambda lambda, List<(string Name, object? Value)> given)
    {
        var scope = new Scope(lambda.Scope);
        for (var i = 0; i < lambda.Names.Length; i++)
            scope.Declare(lambda.Names[i], i < given.Count ? given[i].Value : null);
        return Body(lambda.From, lambda.Block, scope);
    }

    private object? Invoke(Method method, List<(string Name, object? Value)> given, Scope around)
    {
        var scope = new Scope(around);
        for (var i = 0; i < method.Parameters.Count; i++)
        {
            var (name, standard) = method.Parameters[i];
            var named = given.FindIndex(x => x.Name == name);
            scope.Declare(name, named >= 0 ? given[named].Value : i < given.Count && given[i].Name.Length == 0 ? given[i].Value : standard > 0 ? Body(standard, false, around) : null);
        }
        return Body(method.From, method.Block, scope);
    }
}
