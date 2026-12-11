using System.Text;
using System.Text.Json;

namespace DotnetMcpToolkit.FileSystem;

/// <summary>
/// MCP tool <c>fs_write_file</c>: writes a UTF-8 text file inside the sandbox.
/// </summary>
public sealed class FsWriteFileTool : IMcpTool
{
    private static readonly JsonElement _inputSchema = JsonDocument.Parse("""
        {
            "type": "object",
            "required": ["path", "content"],
            "properties": {
                "path": {
                    "type": "string",
                    "description": "Relative path to the file to write"
                },
                "content": {
                    "type": "string",
                    "description": "Full text content to write, encoded as UTF-8 without BOM"
                },
                "createDirectories": {
                    "type": "boolean",
                    "description": "Whether to create missing parent directories (default true)"
                },
                "overwrite": {
                    "type": "boolean",
                    "description": "Whether to replace an existing file (default true)"
                }
            }
        }
        """).RootElement.Clone();

    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly PathSandbox _sandbox;
    private readonly long _maxContentBytes;

    /// <summary>
    /// Creates the tool bound to the given <paramref name="sandbox"/>.
    /// </summary>
    /// <param name="sandbox">The sandbox that constrains accessible paths.</param>
    /// <param name="maxContentBytes">Largest accepted <c>content</c>, in UTF-8 bytes, checked before anything is written. Defaults to 10 MB.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sandbox"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxContentBytes"/> is less than 1.</exception>
    public FsWriteFileTool(PathSandbox sandbox, long maxContentBytes = 10L * 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxContentBytes, 1);
        _sandbox = sandbox;
        _maxContentBytes = maxContentBytes;
    }

    /// <inheritdoc />
    public string Name => "fs_write_file";

    /// <inheritdoc />
    public string Description => "Writes a UTF-8 text file inside the sandbox, optionally creating parent directories and overwriting existing files.";

    /// <inheritdoc />
    public JsonElement InputSchema => _inputSchema;

    /// <inheritdoc />
    public async Task<McpToolResult> InvokeAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        if (ToolArgumentValidation.RequireObjectArguments(arguments) is { } argumentError)
        {
            return argumentError;
        }

        if (ToolArgumentValidation.RequirePath(arguments, "path", out var path) is { } pathError)
        {
            return pathError;
        }

        if (path.EndsWith('/') || path.EndsWith('\\'))
        {
            return McpToolResult.Error("Argument 'path' must be a file, not a directory path (it ends with '/' or '\\')");
        }

        if (ToolArgumentValidation.RequireString(arguments, "content", out var content, allowEmpty: true) is { } contentError)
        {
            return contentError;
        }

        var contentBytes = _utf8NoBom.GetByteCount(content);

        if (contentBytes > _maxContentBytes)
        {
            return McpToolResult.Error($"Content is {contentBytes} bytes, over the limit of {_maxContentBytes} bytes");
        }

        if (ToolArgumentValidation.OptionalBoolean(arguments, "createDirectories", true, out var createDirectories) is { } createError)
        {
            return createError;
        }

        if (ToolArgumentValidation.OptionalBoolean(arguments, "overwrite", true, out var overwrite) is { } overwriteError)
        {
            return overwriteError;
        }

        try
        {
            string resolved;
            try
            {
                resolved = _sandbox.Resolve(path);
            }
            catch (UnauthorizedAccessException ex)
            {
                return McpToolResult.Error(ex.Message);
            }

            if (Directory.Exists(resolved))
            {
                return McpToolResult.Error($"Path is a directory: {path}");
            }

            if (File.Exists(resolved) && !overwrite)
            {
                return McpToolResult.Error($"File already exists and overwrite is false: {path}");
            }

            var parent = Path.GetDirectoryName(resolved);

            if (parent is not null && !Directory.Exists(parent))
            {
                if (!createDirectories)
                {
                    return McpToolResult.Error($"Parent directory does not exist: {path}");
                }

                Directory.CreateDirectory(parent);
            }

            cancellationToken.ThrowIfCancellationRequested();

            var bytes = _utf8NoBom.GetBytes(content);

            if (overwrite)
            {
                await ReplaceAsync(resolved, bytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await CreateNewAsync(resolved, bytes, cancellationToken).ConfigureAwait(false);
            }

            return McpToolResult.Json(new
            {
                path = _sandbox.ToRelative(resolved),
                bytesWritten = bytes.Length,
            });
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Covers a parent that is a file, a read-only target, and similar failures of the write itself.
            return McpToolResult.Error($"Cannot write '{path}': {ex.Message}");
        }
    }

    /// <summary>
    /// Replaces the file at <paramref name="target"/> through a temp file in the same directory, so a failed or
    /// cancelled write leaves the previous content in place. If <paramref name="target"/> is a symbolic link, its
    /// final target is replaced, which keeps the link as it was.
    /// </summary>
    private static async Task ReplaceAsync(string target, byte[] bytes, CancellationToken cancellationToken)
    {
        var finalTarget = File.Exists(target)
            ? new FileInfo(target).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? target
            : target;
        var directory = Path.GetDirectoryName(finalTarget)!;
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(finalTarget)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, finalTarget, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    /// <summary>
    /// Creates <paramref name="target"/> and writes <paramref name="bytes"/> into it. <see cref="FileMode.CreateNew"/>
    /// makes the existence check atomic, so a file created by another process is never overwritten. If the write
    /// fails or is cancelled, the partly written file this call created is removed.
    /// </summary>
    private static async Task CreateNewAsync(string target, byte[] bytes, CancellationToken cancellationToken)
    {
        var created = false;

        try
        {
            await using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true);
            created = true;
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (created && File.Exists(target))
            {
                File.Delete(target);
            }

            throw;
        }
    }
}
