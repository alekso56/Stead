using System.Management.Automation.Language;

namespace Rmb.Host.Presentation;

/// <summary>Lays out a Terminal command one step per line, for display only (M3h-C4 §4).</summary>
public static class CommandLayout
{
    public static string Format(string command)
    {
        var script = Parser.ParseInput(command, out var tokens, out var errors);
        if (errors.Length > 0 || ContainsComment(tokens)
            || script.ParamBlock is not null || script.BeginBlock is not null
            || script.ProcessBlock is not null || script.DynamicParamBlock is not null
            || script.EndBlock is null || script.EndBlock.Traps is { Count: > 0 })
        {
            return command;
        }

        var statements = script.EndBlock.Statements;
        if (statements.Count == 0 || (statements.Count == 1 && StepPipeline(statements[0]) is null))
        {
            return command;
        }

        return string.Join("\n", statements.Select(FormatStatement));
    }

    private static bool ContainsComment(IEnumerable<Token> tokens) => tokens.Any(token =>
        token.Kind == TokenKind.Comment
        || token is StringExpandableToken { NestedTokens: { } nested } && ContainsComment(nested));

    private static PipelineAst? StepPipeline(StatementAst statement) => statement switch
    {
        PipelineAst { PipelineElements.Count: >= 2 } pipeline => pipeline,
        AssignmentStatementAst { Operator: TokenKind.Equals, Right: PipelineAst { PipelineElements.Count: >= 2 } pipeline } => pipeline,
        _ => null,
    };

    private static string FormatStatement(StatementAst statement)
    {
        if (StepPipeline(statement) is not { } pipeline)
        {
            return statement.Extent.Text.Trim();
        }

        var prefix = statement is AssignmentStatementAst assignment ? $"{assignment.Left.Extent.Text.Trim()} = " : string.Empty;
        return prefix + string.Join("\n  | ", pipeline.PipelineElements.Select(element => element.Extent.Text.Trim()));
    }
}
