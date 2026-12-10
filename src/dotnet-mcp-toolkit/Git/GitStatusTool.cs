using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace DotnetMcpToolkit.Git;

/// <summary>
/// MCP tool <c>git_status</c>: reports the current branch, its distance from the upstream and the changed files.
/// </summary>
public sealed class GitStatusTool : GitToolBase
{
    private static readonly JsonElement _inputSchema = JsonDocument.Parse("""
        {
            "type": "object",
            "properties": {}
        }
        """).RootElement.Clone();

    /// <summary>
    /// Creates the tool bound to the given <paramref name="runner"/>.
    /// </summary>
    /// <param name="runner">Runner for the repository to inspect.</param>
    public GitStatusTool(GitCommandRunner runner)
        : base(runner, "git_status", "Shows the current branch, commits ahead/behind its upstream, and changed files.", _inputSchema)
    {
    }

    /// <inheritdoc />
    protected override bool TryBuildArguments(
        JsonElement? arguments,
        [NotNullWhen(true)] out IReadOnlyList<string>? gitArguments,
        [NotNullWhen(false)] out string? message)
    {
        gitArguments = ["status", "--porcelain=v1", "--branch"];
        message = null;

        return true;
    }

    /// <inheritdoc />
    protected override McpToolResult CreateResult(string standardOutput)
    {
        string? branch = null;
        var ahead = 0;
        var behind = 0;
        var entries = new List<object>();

        foreach (var line in standardOutput.Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                (branch, ahead, behind) = ParseBranchLine(line["## ".Length..]);
            }
            else if (line.Length >= 4)
            {
                var status = line[..2];
                string path;
                string? origPath = null;

                if (status.Contains('R') || status.Contains('C'))
                {
                    (origPath, path) = SplitRename(line[3..]);
                }
                else
                {
                    path = Unquote(line[3..]);
                }

                entries.Add(new { status, path, origPath });
            }
        }

        return McpToolResult.Json(new { branch, ahead, behind, entries });
    }

    // Examples: "main...origin/main [ahead 1, behind 2]", "main", "No commits yet on main", "HEAD (no branch)".
    private static (string? Branch, int Ahead, int Behind) ParseBranchLine(string text)
    {
        const string noCommitsPrefix = "No commits yet on ";

        if (text.StartsWith(noCommitsPrefix, StringComparison.Ordinal))
        {
            return (text[noCommitsPrefix.Length..], 0, 0);
        }

        var ahead = 0;
        var behind = 0;
        var trackingStart = text.IndexOf(" [", StringComparison.Ordinal);

        if (trackingStart >= 0)
        {
            foreach (var part in text[(trackingStart + 2)..].TrimEnd(']').Split(", "))
            {
                if (part.StartsWith("ahead ", StringComparison.Ordinal) && int.TryParse(part["ahead ".Length..], out var a))
                {
                    ahead = a;
                }
                else if (part.StartsWith("behind ", StringComparison.Ordinal) && int.TryParse(part["behind ".Length..], out var b))
                {
                    behind = b;
                }
            }

            text = text[..trackingStart];
        }

        var upstreamSeparator = text.IndexOf("...", StringComparison.Ordinal);
        var local = upstreamSeparator >= 0 ? text[..upstreamSeparator] : text;

        return (local == "HEAD (no branch)" ? null : local, ahead, behind);
    }

    // Rename and copy entries read "old -> new". Each side is C-quoted on its own when needed.
    // Returns the source as origPath (null if the text has no separator) and the destination as path.
    private static (string? OrigPath, string Path) SplitRename(string text)
    {
        const string separator = " -> ";

        var separatorIndex = text.StartsWith('"') ? FindClosingQuote(text) + 1 : text.IndexOf(separator, StringComparison.Ordinal);
        if (separatorIndex <= 0 || !text.AsSpan(separatorIndex).StartsWith(separator, StringComparison.Ordinal))
        {
            return (null, Unquote(text));
        }

        return (Unquote(text[..separatorIndex]), Unquote(text[(separatorIndex + separator.Length)..]));
    }

    // Index of the quote that closes the C-quoted token starting at index 0, or -1 if there is none.
    private static int FindClosingQuote(string text)
    {
        for (var i = 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '"')
            {
                return i;
            }
        }

        return -1;
    }

    // git C-quotes paths that contain special characters, e.g. "dir/with \"quote\".txt" or "caf\303\251.txt"
    // (core.quotepath is on by default, so non-ASCII bytes come out as 3-digit octal). Escaped bytes are collected
    // and decoded as UTF-8; unknown escapes keep their backslash.
    private static string Unquote(string path)
    {
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"')
        {
            return path;
        }

        var end = path.Length - 1;
        var result = new StringBuilder(path.Length);
        var pendingBytes = new List<byte>();

        for (var i = 1; i < end; i++)
        {
            var c = path[i];

            if (c == '\\' && i + 1 < end)
            {
                var next = path[i + 1];

                if (next is >= '0' and <= '3' && i + 3 < end && IsOctalDigit(path[i + 2]) && IsOctalDigit(path[i + 3]))
                {
                    pendingBytes.Add((byte)((next - '0') * 64 + (path[i + 2] - '0') * 8 + (path[i + 3] - '0')));
                    i += 3;
                    continue;
                }

                var escaped = UnquoteEscape(next);
                if (escaped is not null)
                {
                    FlushBytes(result, pendingBytes);
                    result.Append(escaped.Value);
                    i++;
                    continue;
                }
            }

            FlushBytes(result, pendingBytes);
            result.Append(c);
        }

        FlushBytes(result, pendingBytes);
        return result.ToString();
    }

    private static char? UnquoteEscape(char c) => c switch
    {
        'a' => '\a',
        'b' => '\b',
        't' => '\t',
        'n' => '\n',
        'v' => '\v',
        'f' => '\f',
        'r' => '\r',
        '"' => '"',
        '\\' => '\\',
        _ => null,
    };

    private static bool IsOctalDigit(char c) => c is >= '0' and <= '7';

    private static void FlushBytes(StringBuilder result, List<byte> bytes)
    {
        if (bytes.Count > 0)
        {
            result.Append(Encoding.UTF8.GetString(bytes.ToArray()));
            bytes.Clear();
        }
    }
}
