using System.Text.Json;
using DotnetMcpToolkit.Git;

namespace DotnetMcpToolkit.Tests.Git;

public sealed class GitStatusToolTests : IDisposable
{
    private readonly GitTestRepository _repo = new();
    private readonly GitRepoFixture _fixture = new();

    public void Dispose()
    {
        _repo.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task InvokeAsync_CleanRepository_ReportsBranchWithNoEntries()
    {
        _repo.WriteFile("a.txt", "one");
        _repo.CommitAll("initial");
        var tool = new GitStatusTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(null);

        var root = ParseJson(result);
        Assert.False(result.IsError);
        Assert.Equal("main", root.GetProperty("branch").GetString());
        Assert.Empty(root.GetProperty("entries").EnumerateArray());
    }

    [Fact]
    public async Task InvokeAsync_ModifiedAndUntrackedFiles_ListsBothEntries()
    {
        _repo.WriteFile("a.txt", "one");
        _repo.CommitAll("initial");
        _repo.WriteFile("a.txt", "changed");
        _repo.WriteFile("new.txt", "fresh");
        var tool = new GitStatusTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(null);

        var entries = ParseJson(result).GetProperty("entries").EnumerateArray()
            .Select(e => (Status: e.GetProperty("status").GetString(), Path: e.GetProperty("path").GetString()))
            .ToList();
        Assert.Contains((" M", "a.txt"), entries);
        Assert.Contains(("??", "new.txt"), entries);
    }

    [Fact]
    public async Task InvokeAsync_BranchAheadOfUpstream_ReportsAheadCount()
    {
        _repo.WriteFile("a.txt", "one");
        _repo.CommitAll("initial");
        _repo.Run("init", "-q", "--bare", _repo.BareRemote);
        _repo.Run("remote", "add", "origin", _repo.BareRemote);
        _repo.Run("push", "-q", "-u", "origin", "main");
        _repo.WriteFile("a.txt", "two");
        _repo.CommitAll("second");
        var tool = new GitStatusTool(new GitCommandRunner(_repo.Root));

        var root = ParseJson(await tool.InvokeAsync(null));

        Assert.Equal(1, root.GetProperty("ahead").GetInt32());
        Assert.Equal(0, root.GetProperty("behind").GetInt32());
    }

    [Fact]
    public async Task InvokeAsync_DirtyTree_ReportsModifiedAndUntracked()
    {
        var tool = new GitStatusTool(new GitCommandRunner(_fixture.Root));

        var result = await tool.InvokeAsync(null);

        var entries = ParseJson(result).GetProperty("entries").EnumerateArray()
            .Select(e => (Status: e.GetProperty("status").GetString(), Path: e.GetProperty("path").GetString()))
            .ToList();
        Assert.False(result.IsError);
        Assert.Contains((" M", "b.txt"), entries);
        Assert.Contains(("??", "c.txt"), entries);
    }

    [Fact]
    public async Task InvokeAsync_UntrackedNonAsciiName_ReturnsUnquotedUtf8Path()
    {
        _repo.WriteFile("a.txt", "one");
        _repo.CommitAll("initial");
        _repo.WriteFile("café.txt", "fresh");
        var tool = new GitStatusTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(null);

        var entries = ParseJson(result).GetProperty("entries").EnumerateArray()
            .Select(e => (Status: e.GetProperty("status").GetString(), Path: e.GetProperty("path").GetString()))
            .ToList();
        Assert.False(result.IsError);
        Assert.Contains(("??", "café.txt"), entries);
    }

    [Fact]
    public async Task InvokeAsync_UntrackedNameWithDoubleQuote_ReturnsUnescapedPath()
    {
        _repo.WriteFile("a.txt", "one");
        _repo.CommitAll("initial");
        _repo.WriteFile("say \"hi\".txt", "fresh");
        var tool = new GitStatusTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(null);

        var entries = ParseJson(result).GetProperty("entries").EnumerateArray()
            .Select(e => (Status: e.GetProperty("status").GetString(), Path: e.GetProperty("path").GetString()))
            .ToList();
        Assert.False(result.IsError);
        Assert.Contains(("??", "say \"hi\".txt"), entries);
    }

    [Fact]
    public async Task InvokeAsync_StagedRename_ReportsNewPathAndOrigPath()
    {
        _repo.WriteFile("a.txt", "one");
        _repo.CommitAll("initial");
        _repo.Run("mv", "a.txt", "b.txt");
        var tool = new GitStatusTool(new GitCommandRunner(_repo.Root));

        var result = await tool.InvokeAsync(null);

        var entry = ParseJson(result).GetProperty("entries").EnumerateArray().Single();
        Assert.False(result.IsError);
        Assert.Equal("R ", entry.GetProperty("status").GetString());
        Assert.Equal("b.txt", entry.GetProperty("path").GetString());
        Assert.Equal("a.txt", entry.GetProperty("origPath").GetString());
    }

    [Fact]
    public async Task InvokeAsync_ReportsBranchMain()
    {
        var tool = new GitStatusTool(new GitCommandRunner(_fixture.Root));

        var root = ParseJson(await tool.InvokeAsync(null));

        Assert.Equal("main", root.GetProperty("branch").GetString());
    }

    [Fact]
    public async Task InvokeAsync_FsmonitorConfigured_DoesNotRunIt()
    {
        // The probe is a POSIX shell script. xunit 2.9 has no conditional skip, so the test returns early on Windows.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var scratch = Path.Combine(Path.GetTempPath(), "fsmonitor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var marker = Path.Combine(scratch, "marker");
            var script = Path.Combine(scratch, "fsmonitor.sh");
            File.WriteAllText(script, $"#!/bin/sh\ntouch '{marker}'\n");

            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            _repo.WriteFile("a.txt", "one");
            _repo.CommitAll("initial");
            _repo.Run("config", "core.fsmonitor", script);
            var tool = new GitStatusTool(new GitCommandRunner(_repo.Root));

            var result = await tool.InvokeAsync(null);

            Assert.False(result.IsError);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static JsonElement ParseJson(DotnetMcpToolkit.McpToolResult result)
    {
        using var document = JsonDocument.Parse(result.Content[0].Text!);
        return document.RootElement.Clone();
    }
}
