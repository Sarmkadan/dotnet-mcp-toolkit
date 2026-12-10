using System.Text.Json;
using DotnetMcpToolkit.FileSystem;

namespace DotnetMcpToolkit.Tests.FileSystem;

public sealed class FsReadFileToolTests : IClassFixture<TempTreeFixture>
{
    private readonly TempTreeFixture _tree;
    private readonly FsReadFileTool _tool;

    public FsReadFileToolTests(TempTreeFixture tree)
    {
        _tree = tree;
        _tool = new FsReadFileTool(new PathSandbox(tree.Root));
    }

    [Fact]
    public async Task InvokeAsync_ExistingFile_ReturnsContent()
    {
        var result = await _tool.InvokeAsync(Args("""{ "path": "readme.md" }"""));

        Assert.False(result.IsError);
        Assert.Equal(string.Join('\n', TempTreeFixture.ReadmeLines), result.Content[0].Text);
    }

    [Fact]
    public async Task InvokeAsync_OffsetAndLimit_ReturnsRequestedLines()
    {
        var result = await _tool.InvokeAsync(Args("""{ "path": "src/Program.cs", "offset": 4, "limit": 1 }"""));

        Assert.False(result.IsError);
        Assert.Equal(TempTreeFixture.HelloLine, result.Content[0].Text);
    }

    [Fact]
    public async Task InvokeAsync_MissingPathArgument_ReturnsError()
    {
        var result = await _tool.InvokeAsync(Args("{}"));

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task InvokeAsync_BinaryFile_ReturnsError()
    {
        var result = await _tool.InvokeAsync(Args("""{ "path": "src/bin/app.dll" }"""));

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task InvokeAsync_NonExistentFile_ReturnsError()
    {
        var result = await _tool.InvokeAsync(Args("""{ "path": "missing.txt" }"""));

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task InvokeAsync_RangedReadOfSingleLongLine_TruncatesLine()
    {
        var root = Path.Combine(_tree.Root, "long-lines");
        Directory.CreateDirectory(root);

        try
        {
            File.WriteAllText(Path.Combine(root, "minified.js"), new string('x', 50_000) + "needle" + new string('y', 50_000) + "\n");

            var result = await _tool.InvokeAsync(Args("""{ "path": "long-lines/minified.js", "offset": 1, "limit": 1 }"""));

            Assert.False(result.IsError);
            var text = result.Content[0].Text!;
            Assert.Equal(2000 + " [line truncated]".Length, text.Length);
            Assert.EndsWith(" [line truncated]", text, StringComparison.Ordinal);
            Assert.StartsWith(new string('x', 2000), text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvokeAsync_RangedReadExceedingTotalCap_StopsWithNotice()
    {
        var root = Path.Combine(_tree.Root, "wide-lines");
        Directory.CreateDirectory(root);

        try
        {
            // 1000 lines of 1500 characters is about 1.5 MB, more than the 1 MB total cap.
            var line = new string('z', 1500);
            File.WriteAllText(Path.Combine(root, "wide.txt"), string.Join('\n', Enumerable.Repeat(line, 1000)) + "\n");

            var result = await _tool.InvokeAsync(Args("""{ "path": "wide-lines/wide.txt", "offset": 1, "limit": 5000 }"""));

            Assert.False(result.IsError);
            var text = result.Content[0].Text!;
            Assert.True(text.Length <= 1024 * 1024 + 100, $"Output is {text.Length} characters.");
            Assert.Contains("[output truncated at 1 MB; continue with offset ", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
