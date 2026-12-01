using System.Management.Automation.Language;
using System.Text.Json;
using Rmb.Host.Control;

namespace Rmb.Host.Terminal;

/// <summary>What a Terminal approval may cover (M3bF-C2 §2.3).</summary>
public sealed class TerminalGrantScopes : IGrantScopes
{
    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".vbs", ".js", ".wsf", ".msc", ".lnk",
    };

    private static readonly HashSet<string> CodeRunners = new(StringComparer.OrdinalIgnoreCase)
    {
        "Invoke-Expression", "iex", "Invoke-Command", "icm", "Start-Process", "saps", "start", "Start-Job", "sajb",
        "Start-ThreadJob", "Invoke-Item", "ii", "Add-Type", "Import-Module", "ipmo", "New-Module", "nmo", "Set-Alias",
        "sal", "New-Alias", "nal", "Invoke-WmiMethod", "Invoke-CimMethod", "Register-ScheduledTask", "schtasks",
        "Set-ExecutionPolicy", "powershell", "pwsh", "cmd", "wsl", "bash", "sh", "wscript", "cscript", "mshta",
        "rundll32", "regsvr32", "New-Object",
    };

    private static readonly HashSet<string> PlainValueTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "int", "long", "float", "bool", "hashtable", "ordered", "pscustomobject",
        "Int32", "Int64", "Double", "Single", "Decimal", "String", "Boolean", "Char", "Byte", "DateTime",
        "TimeSpan", "Version", "Guid", "Array", "Collections.Hashtable",
        "System.Int32", "System.Int64", "System.Double", "System.Single", "System.Decimal", "System.String",
        "System.Boolean", "System.Char", "System.Byte", "System.DateTime", "System.TimeSpan", "System.Version",
        "System.Guid", "System.Array", "System.Collections.Hashtable",
    };

    private static readonly HashSet<string> ScriptBlockCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "ForEach-Object", "%", "foreach", "Where-Object", "?", "where",
    };

    private static readonly HashSet<string> ScriptBlockParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "Process", "Begin", "End",
    };

    public GrantScope? ScopeFor(string server, string tool, IReadOnlyDictionary<string, JsonElement>? arguments)
    {
        if (server == "servers" && tool is "add_server" or "change_server" or "remove_server")
        {
            return null;
        }

        if (server != "terminal" || tool != "run_command")
        {
            return GrantScope.WholeTool;
        }

        if (arguments is null || !arguments.TryGetValue("command", out var argument) || argument.ValueKind != JsonValueKind.String
            || argument.GetString() is not { } line || string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var script = Parser.ParseInput(line, out _, out var errors);
        if (errors.Length != 0 || script.ScriptRequirements is not null
            || script.Find(RequiresOnce, searchNestedScriptBlocks: true) is not null)
        {
            return null;
        }

        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var commands = script.FindAll(node => node is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>()
            .OrderBy(command => command.Extent.StartOffset);
        foreach (var command in commands)
        {
            var name = command.GetCommandName();
            if (string.IsNullOrWhiteSpace(name) || !CanGrant(name, command))
            {
                return null;
            }

            if (seen.Add(name))
            {
                names.Add(name);
            }
        }

        return names.Count == 0 ? null : new GrantScope(names.AsReadOnly());
    }

    private static bool RequiresOnce(Ast node) => node switch
    {
        InvokeMemberExpressionAst or FileRedirectionAst or UsingStatementAst => true,
        TypeConstraintAst constraint => !IsPlainValueType(constraint.TypeName),
        AssignmentStatementAst assignment => IsEnvironmentTarget(assignment.Left),
        UnaryExpressionAst { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus
            or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus } change => IsEnvironmentTarget(change.Child),
        StringConstantExpressionAst constant =>
            constant.Value.StartsWith("env:", StringComparison.OrdinalIgnoreCase)
            || constant.Value.StartsWith("alias:", StringComparison.OrdinalIgnoreCase)
            || constant.Value.StartsWith("function:", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static bool IsPlainValueType(ITypeName type)
    {
        while (type is ArrayTypeName { AssemblyName: null } array)
        {
            type = array.ElementType;
        }

        return type is TypeName { AssemblyName: null } && PlainValueTypes.Contains(type.FullName);
    }

    private static bool IsEnvironmentTarget(ExpressionAst target) => target switch
    {
        VariableExpressionAst variable => string.Equals(variable.VariablePath.DriveName, "env", StringComparison.OrdinalIgnoreCase),
        AttributedExpressionAst attributed => IsEnvironmentTarget(attributed.Child),
        ArrayLiteralAst array => array.Elements.Any(IsEnvironmentTarget),
        ParenExpressionAst parenthesized => parenthesized.Pipeline.GetPureExpression() is { } expression
            && IsEnvironmentTarget(expression),
        _ => false,
    };

    private static bool CanGrant(string name, CommandAst command)
    {
        if (name.AsSpan().ContainsAny('\\', '/', ':') || ScriptExtensions.Contains(Path.GetExtension(name)))
        {
            return false;
        }

        var executable = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return !CodeRunners.Contains(executable) && (!ScriptBlockCommands.Contains(name) || HasOnlyScriptBlockArguments(command));
    }

    private static bool HasOnlyScriptBlockArguments(CommandAst command)
    {
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is ScriptBlockExpressionAst)
            {
                continue;
            }

            if (elements[index] is not CommandParameterAst parameter || !ScriptBlockParameters.Contains(parameter.ParameterName))
            {
                return false;
            }

            if (parameter.Argument is null)
            {
                if (++index >= elements.Count || elements[index] is not ScriptBlockExpressionAst)
                {
                    return false;
                }
            }
            else if (parameter.Argument is not ScriptBlockExpressionAst)
            {
                return false;
            }
        }

        return true;
    }
}
