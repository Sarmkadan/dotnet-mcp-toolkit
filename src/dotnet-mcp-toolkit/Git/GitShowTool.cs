using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using DotnetMcpToolkit.FileSystem;

namespace DotnetMcpToolkit.Git;

/// <summary>
/// MCP tool <c>git_show</c>: shows one commit's sha, author, date and message together with its diff.
/// </summary>
public sealed class GitShowTool : GitToolBase
{
    private const int _defaultContextLines = 3;
    private const int _maxContextLines = 20;
    private const char _fieldSeparator = '\u001f';
    private const char _recordSeparator = '\u001e';

    private static readonly JsonElement _inputSchema = JsonDocument.Parse("""
        {
            "type": "object",
            "required": ["ref"],
            "properties": {
                "ref": {
                    "type": "string",
                    "description": "Commit to show, e.g. HEAD, HEAD~1 or a tag name"
                },
                "path": {
                    "type": "string",
                    "description": "Limit the diff to this path"
                },
                "contextLines": {
                    "type": "integer",
                    "description": "Lines of context around each change (0-20, default 3)"
                }
            }
        }
        """).RootElement.Clone();

    /// <summary>
    /// Creates the tool bound to the given <paramref name="runner"/>.
    /// </summary>
    /// <param name="runner">Runner for the repository to inspect.</param>
    public GitShowTool(GitCommandRunner runner)
        : base(runner, "git_show", "Shows a commit's sha, author, date and message, with its unified diff.", _inputSchema)
    {
    }

    /// <inheritdoc />
    protected override bool TryBuildArguments(
        JsonElement? arguments,
        [NotNullWhen(true)] out IReadOnlyList<string>? gitArguments,
        [NotNullWhen(false)] out string? message)
    {
        if (ToolArguments.GetString(arguments, "ref") is not { Length: > 0 } revision)
        {
            gitArguments = null;
            message = "Missing required argument: ref";

            return false;
        }

        var contextLines = ToolArguments.GetInt32(arguments, "contextLines", _defaultContextLines) ?? _defaultContextLines;

        if (contextLines is < 0 or > _maxContextLines)
        {
            gitArguments = null;
            message = $"contextLines must be between 0 and {_maxContextLines}";

            return false;
        }

        // A leading '-' would be read as an option, so it is rejected together with any other unexpected character.
        if (revision.StartsWith('-') || !RefPattern.IsMatch(revision))
        {
            gitArguments = null;
            message = $"Invalid ref: {revision}";

            return false;
        }

        var args = new List<string>
        {
            "show",
            "--no-color",
            // Stops a diff.external setting in the repository from running an arbitrary program.
            "--no-ext-diff",
            // Stops a diff.<driver>.textconv setting in .gitattributes from running an arbitrary program.
            "--no-textconv",
            "--format=%H%x1f%an%x1f%aI%x1f%B%x1e",
            $"--unified={contextLines.ToString(CultureInfo.InvariantCulture)}",
            revision,
        };

        if (ToolArguments.GetString(arguments, "path") is { Length: > 0 } path)
        {
            args.Add("--");
            args.Add(path);
        }

        gitArguments = args;
        message = null;

        return true;
    }

    /// <inheritdoc />
    protected override McpToolResult CreateResult(string standardOutput)
    {
        // The metadata record ends at the first record separator; the diff follows it.
        var recordEnd = standardOutput.IndexOf(_recordSeparator);

        if (recordEnd < 0)
        {
            return McpToolResult.Error("git show did not return commit metadata");
        }

        var fields = standardOutput[..recordEnd].Split(_fieldSeparator, 4);

        if (fields.Length != 4)
        {
            return McpToolResult.Error("git show did not return commit metadata");
        }

        // An annotated tag prints its own header before the commit record; the sha is the last line before the first separator.
        var sha = fields[0][(fields[0].LastIndexOf('\n') + 1)..];
        var diff = standardOutput[(recordEnd + 1)..].TrimStart('\n');

        return McpToolResult.Json(new { sha, author = fields[1], date = fields[2], message = fields[3].TrimEnd(), diff });
    }
}
