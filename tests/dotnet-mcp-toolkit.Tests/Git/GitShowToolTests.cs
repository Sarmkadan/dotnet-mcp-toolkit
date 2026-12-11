using System.Text.Json;
using DotnetMcpToolkit.Git;

namespace DotnetMcpToolkit.Tests.Git;

public sealed class GitShowToolTests : IDisposable
{
    private readonly GitTestRepository _repo = new();

    public void Dispose()
    {
        _repo.Dispose();
    }

    [Fact]
    public async Task InvokeAsync_ModifiedFile_ReturnsMetadataAndDiff()
    {
        _repo.WriteFile("a.txt", "one\n");
        _repo.CommitAll("initial");
        _repo.WriteFile("a.txt", "one\ntwo\n");
        _repo.CommitAll("add two");
        var expectedSha = _repo.Run("rev-parse", "HEAD").Trim();
        var tool = new GitShowTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(JsonSerializer.SerializeToElement(new { @ref = "HEAD" }));

        var json = ParseJson(result);
        Assert.False(result.IsError);
        Assert.Equal(expectedSha, json.GetProperty("sha").GetString());
        Assert.Equal("Test Author", json.GetProperty("author").GetString());
        Assert.Equal("add two", json.GetProperty("message").GetString());
        Assert.Contains("+two", json.GetProperty("diff").GetString());
    }

    [Fact]
    public async Task InvokeAsync_RefStartingWithDash_ReturnsErrorWithoutRunningGit()
    {
        _repo.WriteFile("a.txt", "one\n");
        _repo.CommitAll("initial");
        var tool = new GitShowTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(JsonSerializer.SerializeToElement(new { @ref = "--output=/tmp/x" }));

        Assert.True(result.IsError);
        Assert.Contains("Invalid ref", result.Content[0].Text);
    }

    [Fact]
    public async Task InvokeAsync_UnknownRef_ReturnsError()
    {
        _repo.WriteFile("a.txt", "one\n");
        _repo.CommitAll("initial");
        var tool = new GitShowTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(JsonSerializer.SerializeToElement(new { @ref = "no-such-ref" }));

        Assert.True(result.IsError);
    }

    private static JsonElement ParseJson(McpToolResult result)
    {
        using var document = JsonDocument.Parse(result.Content[0].Text!);
        return document.RootElement.Clone();
    }
}
