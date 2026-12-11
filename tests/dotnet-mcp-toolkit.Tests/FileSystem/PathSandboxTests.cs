using DotnetMcpToolkit.FileSystem;

namespace DotnetMcpToolkit.Tests.FileSystem;

public sealed class PathSandboxTests : IDisposable
{
    private readonly SandboxFixture _fixture = new();

    public void Dispose()
    {
        _fixture.Dispose();
    }

    [Fact]
    public void Constructor_NonExistentRoot_ThrowsDirectoryNotFoundException()
    {
        var missing = Path.Combine(_fixture.Base, "missing");

        Assert.Throws<DirectoryNotFoundException>(() => new PathSandbox(missing));
    }

    [Fact]
    public void Constructor_Whitespace_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new PathSandbox("   "));
    }

    [Fact]
    public void Resolve_RelativeFileInsideRoot_ReturnsFullPath()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var resolved = sandbox.Resolve(Path.Combine("a", "b.txt"));

        Assert.Equal(Path.Combine(sandbox.Root, "a", "b.txt"), resolved);
    }

    [Fact]
    public void Resolve_DotPath_ReturnsRoot()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var resolved = sandbox.Resolve(".");

        Assert.Equal(sandbox.Root, resolved);
    }

    [Fact]
    public void Resolve_ParentTraversal_ThrowsUnauthorizedAccessException()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        Assert.Throws<UnauthorizedAccessException>(() => sandbox.Resolve(Path.Combine("..", "outside", "secret.txt")));
    }

    [Fact]
    public void Resolve_NestedTraversalBackInside_IsAllowed()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var resolved = sandbox.Resolve(Path.Combine("a", "..", "a", "b.txt"));

        Assert.Equal(Path.Combine(sandbox.Root, "a", "b.txt"), resolved);
    }

    [Fact]
    public void Resolve_AbsolutePathInsideRoot_IsAllowed()
    {
        var sandbox = new PathSandbox(_fixture.Root);
        var absolute = Path.Combine(sandbox.Root, "a", "b.txt");

        var resolved = sandbox.Resolve(absolute);

        Assert.Equal(absolute, resolved);
    }

    [Fact]
    public void Resolve_AbsolutePathOutsideRoot_ThrowsUnauthorizedAccessException()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        Assert.Throws<UnauthorizedAccessException>(() => sandbox.Resolve(Path.Combine(_fixture.Outside, "secret.txt")));
    }

    [Fact]
    public void Resolve_RootPrefixTrick_ThrowsUnauthorizedAccessException()
    {
        // "root2" starts with "root" as a string, but it is a different directory and must not pass the containment check.
        var sandbox = new PathSandbox(_fixture.Root);

        Assert.Throws<UnauthorizedAccessException>(() => sandbox.Resolve(Path.Combine("..", "root2", "file.txt")));
    }

    [Fact]
    public void Resolve_SymlinkPointingOutside_ThrowsUnauthorizedAccessException()
    {
        if (!_fixture.SymlinksSupported)
        {
            // Symlinks could not be created on this (non-Linux) platform, so there is nothing to check.
            return;
        }

        var sandbox = new PathSandbox(_fixture.Root);

        Assert.Throws<UnauthorizedAccessException>(() => sandbox.Resolve(Path.Combine("link-out", "secret.txt")));
    }

    [Fact]
    public void Resolve_SymlinkPointingInside_IsAllowed()
    {
        if (!_fixture.SymlinksSupported)
        {
            // Symlinks could not be created on this (non-Linux) platform, so there is nothing to check.
            return;
        }

        var sandbox = new PathSandbox(_fixture.Root);

        var resolved = sandbox.Resolve(Path.Combine("link-in", "b.txt"));

        Assert.Equal(Path.Combine(sandbox.Root, "link-in", "b.txt"), resolved);
    }

    [Fact]
    public void Resolve_NonExistentFileInsideRoot_IsAllowed()
    {
        // Write tools need to resolve paths that do not exist yet.
        var sandbox = new PathSandbox(_fixture.Root);

        var resolved = sandbox.Resolve(Path.Combine("a", "new.txt"));

        Assert.Equal(Path.Combine(sandbox.Root, "a", "new.txt"), resolved);
    }

    [Fact]
    public void TryResolve_Escape_ReturnsFalse()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var ok = sandbox.TryResolve(Path.Combine("..", "outside", "secret.txt"), out var fullPath);

        Assert.False(ok);
        Assert.Null(fullPath);
    }

    [Fact]
    public void TryResolve_Valid_ReturnsTrueAndPath()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var ok = sandbox.TryResolve(Path.Combine("a", "b.txt"), out var fullPath);

        Assert.True(ok);
        Assert.Equal(Path.Combine(sandbox.Root, "a", "b.txt"), fullPath);
    }

    [Fact]
    public void ToRelative_NestedPath_UsesForwardSlashes()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var relative = sandbox.ToRelative(Path.Combine(sandbox.Root, "a", "b.txt"));

        Assert.Equal("a/b.txt", relative);
    }

    [Fact]
    public void ToRelative_Root_ReturnsDot()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var relative = sandbox.ToRelative(sandbox.Root);

        Assert.Equal(".", relative);
    }

    [Fact]
    public void TryResolve_EmbeddedNul_ReturnsFalse()
    {
        var sandbox = new PathSandbox(_fixture.Root);

        var ok = sandbox.TryResolve("a\0b.txt", out var fullPath);

        Assert.False(ok);
        Assert.Null(fullPath);
    }

    [Fact]
    public void Resolve_SymlinkChainInside_IsAllowed()
    {
        if (!_fixture.SymlinksSupported)
        {
            // Symlinks could not be created on this (non-Linux) platform, so there is nothing to check.
            return;
        }

        File.CreateSymbolicLink(Path.Combine(_fixture.Root, "chain-1"), "chain-2");
        File.CreateSymbolicLink(Path.Combine(_fixture.Root, "chain-2"), "chain-3");
        File.CreateSymbolicLink(Path.Combine(_fixture.Root, "chain-3"), Path.Combine("a", "b.txt"));

        var sandbox = new PathSandbox(_fixture.Root);

        var resolved = sandbox.Resolve("chain-1");

        Assert.Equal(Path.Combine(sandbox.Root, "chain-1"), resolved);
    }

    [Fact]
    public void Resolve_SymlinkChainEscapingOnLastHop_ThrowsUnauthorizedAccessException()
    {
        if (!_fixture.SymlinksSupported)
        {
            // Symlinks could not be created on this (non-Linux) platform, so there is nothing to check.
            return;
        }

        File.CreateSymbolicLink(Path.Combine(_fixture.Root, "hop-1"), "hop-2");
        File.CreateSymbolicLink(Path.Combine(_fixture.Root, "hop-2"), "hop-3");
        File.CreateSymbolicLink(Path.Combine(_fixture.Root, "hop-3"), Path.Combine("..", "outside", "secret.txt"));

        var sandbox = new PathSandbox(_fixture.Root);

        Assert.Throws<UnauthorizedAccessException>(() => sandbox.Resolve("hop-1"));
    }

    [Fact]
    public void Resolve_EscapingDirectorySymlinkWithMissingTrailingSegments_ThrowsUnauthorizedAccessException()
    {
        if (!_fixture.SymlinksSupported)
        {
            // Symlinks could not be created on this (non-Linux) platform, so there is nothing to check.
            return;
        }

        var sandbox = new PathSandbox(_fixture.Root);

        // "link-out" is an existing directory link to Outside, and "new/file.txt" does not exist yet.
        Assert.Throws<UnauthorizedAccessException>(() => sandbox.Resolve(Path.Combine("link-out", "new", "file.txt")));
    }

    [Fact]
    public void Resolve_DanglingDirectorySymlinkEscapingWithMissingTrailingSegments_ThrowsUnauthorizedAccessException()
    {
        if (!_fixture.SymlinksSupported)
        {
            // Symlinks could not be created on this (non-Linux) platform, so there is nothing to check.
            return;
        }

        // The link target does not exist, so the link itself looks like a missing segment to the sandbox.
        Directory.CreateSymbolicLink(Path.Combine(_fixture.Root, "dangling-out"), Path.Combine("..", "outside", "missing"));

        var sandbox = new PathSandbox(_fixture.Root);

        Assert.Throws<UnauthorizedAccessException>(() => sandbox.Resolve(Path.Combine("dangling-out", "new", "file.txt")));
    }

    [Fact]
    public void Resolve_SandboxRootIsSymbolicLink_UsesResolvedRootForRelativePaths()
    {
        if (!_fixture.SymlinksSupported)
        {
            // Symlinks could not be created on this (non-Linux) platform, so there is nothing to check.
            return;
        }

        var realRoot = Path.Combine(_fixture.Base, "real-root");
        Directory.CreateDirectory(Path.Combine(realRoot, "a"));
        File.WriteAllText(Path.Combine(realRoot, "a", "b.txt"), "hello");

        var linkRoot = Path.Combine(_fixture.Base, "link-root");
        Directory.CreateSymbolicLink(linkRoot, realRoot);

        var sandbox = new PathSandbox(linkRoot);

        var resolved = sandbox.Resolve(Path.Combine("a", "b.txt"));

        Assert.Equal(realRoot, sandbox.Root);
        Assert.Equal(Path.Combine(realRoot, "a", "b.txt"), resolved);
        Assert.Equal("a/b.txt", sandbox.ToRelative(resolved));
    }
}
