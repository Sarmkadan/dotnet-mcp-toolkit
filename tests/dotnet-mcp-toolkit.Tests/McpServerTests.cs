using System.Text.Json;
using DotnetMcpToolkit.Tests.TestDoubles;

namespace DotnetMcpToolkit.Tests;

public class McpServerTests
{
    private const string _serverName = "test-server";
    private const string _serverVersion = "1.2.3";

    private static IMcpServer CreateServer(params IMcpTool[] tools)
    {
        var builder = new McpServerBuilder(_serverName, _serverVersion);

        foreach (var tool in tools)
        {
            builder.AddTool(tool);
        }

        return builder.Build();
    }

    private static async Task<InMemoryTransport> RunWithMessagesAsync(IMcpServer server, params string[] messages)
    {
        var transport = new InMemoryTransport(new Queue<string>(messages));

        await server.RunAsync(transport);

        return transport;
    }

    private static JsonDocument ParseWritten(InMemoryTransport transport, int index = 0)
    {
        return JsonDocument.Parse(transport.Written[index]);
    }

    private static JsonDocument ParseWrittenById(InMemoryTransport transport, int id)
    {
        foreach (var json in transport.Written)
        {
            var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("id", out var idElement) &&
                idElement.ValueKind == JsonValueKind.Number &&
                idElement.GetInt32() == id)
            {
                return document;
            }

            document.Dispose();
        }

        throw new InvalidOperationException($"No response was written for id {id}.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
        }
    }

    [Fact]
    public async Task RunAsync_Initialize_ReturnsServerInfoAndProtocolVersion()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        var result = response.RootElement.GetProperty("result");
        Assert.Equal(1, response.RootElement.GetProperty("id").GetInt32());
        Assert.Equal(_serverName, result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal(_serverVersion, result.GetProperty("serverInfo").GetProperty("version").GetString());
        Assert.False(string.IsNullOrEmpty(result.GetProperty("protocolVersion").GetString()));
    }

    [Fact]
    public async Task RunAsync_InitializeWithOlderSupportedVersion_EchoesClientVersion()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal("2024-11-05", response.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public async Task RunAsync_InitializeWithUnknownVersion_ReturnsLatestSupportedVersion()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2099-01-01"}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal("2025-06-18", response.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public async Task RunAsync_InitializeWithoutParams_ReturnsLatestSupportedVersion()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":1,"method":"initialize"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal("2025-06-18", response.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public async Task RunAsync_InitializeWithNonObjectParams_ReturnsInvalidParams()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":["2024-11-05"]}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal(-32602, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(response.RootElement.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task RunAsync_Ping_ReturnsEmptyObjectResult()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":2,"method":"ping"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal(2, response.RootElement.GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.Object, response.RootElement.GetProperty("result").ValueKind);
        Assert.Empty(response.RootElement.GetProperty("result").EnumerateObject());
    }

    [Fact]
    public async Task RunAsync_ToolsList_ReturnsRegisteredToolsWithSchema()
    {
        // Arrange
        var server = CreateServer(
            new FakeTool("alpha", _ => McpToolResult.Empty, "First tool"),
            new FakeTool("beta", _ => McpToolResult.Empty, "Second tool"));
        var request = """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        var tools = response.RootElement.GetProperty("result").GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        Assert.Equal("alpha", tools[0].GetProperty("name").GetString());
        Assert.Equal("First tool", tools[0].GetProperty("description").GetString());
        Assert.Equal("object", tools[0].GetProperty("inputSchema").GetProperty("type").GetString());
        Assert.Equal("beta", tools[1].GetProperty("name").GetString());
        Assert.Equal("Second tool", tools[1].GetProperty("description").GetString());
        Assert.Equal("object", tools[1].GetProperty("inputSchema").GetProperty("type").GetString());
    }

    [Fact]
    public async Task RunAsync_ToolsCall_InvokesToolAndReturnsContent()
    {
        // Arrange
        var tool = new FakeTool("echo", args => McpToolResult.Text($"x={args!.Value.GetProperty("x").GetInt32()}"));
        var server = CreateServer(tool);
        var request = """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"echo","arguments":{"x":5}}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        Assert.Equal(5, tool.LastArguments!.Value.GetProperty("x").GetInt32());
        using var response = ParseWritten(transport);
        var result = response.RootElement.GetProperty("result");
        Assert.Equal("x=5", result.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.False(result.GetProperty("isError").GetBoolean());
    }

    [Fact]
    public async Task RunAsync_ToolsCallWithErrorResult_SetsIsErrorTrue()
    {
        // Arrange
        var tool = new FakeTool("fails", _ => McpToolResult.Error("bad input"));
        var server = CreateServer(tool);
        var request = """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"fails","arguments":{}}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        var result = response.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal("bad input", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task RunAsync_ToolsCallUnknownTool_ReturnsInvalidParamsError()
    {
        // Arrange
        var server = CreateServer(new FakeTool("known", _ => McpToolResult.Empty));
        var request = """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"missing"}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal(-32602, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(response.RootElement.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task RunAsync_ToolsCallToolThrows_ReturnsIsErrorNotProtocolError()
    {
        // Arrange
        var tool = new FakeTool("boom", _ => throw new InvalidOperationException("kaboom"));
        var server = CreateServer(tool);
        var request = """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"boom","arguments":{}}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.False(response.RootElement.TryGetProperty("error", out _));
        var result = response.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal("kaboom", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task RunAsync_UnknownMethod_ReturnsMethodNotFound()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":8,"method":"resources/list"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal(8, response.RootElement.GetProperty("id").GetInt32());
        Assert.Equal(-32601, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task RunAsync_MalformedJson_ReturnsParseErrorWithNullId()
    {
        // Arrange
        var server = CreateServer();

        // Act
        var transport = await RunWithMessagesAsync(server, "{not json");

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal(JsonValueKind.Null, response.RootElement.GetProperty("id").ValueKind);
        Assert.Equal(-32700, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task RunAsync_Notification_ProducesNoResponse()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        Assert.Empty(transport.Written);
    }

    [Fact]
    public async Task RunAsync_StringId_IsEchoedAsString()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":"abc","method":"ping"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal(JsonValueKind.String, response.RootElement.GetProperty("id").ValueKind);
        Assert.Equal("abc", response.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public async Task RunAsync_TransportCloses_Completes()
    {
        // Arrange
        var server = CreateServer();
        var transport = new InMemoryTransport(new Queue<string>());

        // Act
        var exception = await Record.ExceptionAsync(() => server.RunAsync(transport));

        // Assert
        Assert.Null(exception);
        Assert.Empty(transport.Written);
    }

    [Fact]
    public async Task RunAsync_CancelledToken_StopsLoop()
    {
        // Arrange
        var server = CreateServer();
        var transport = new BlockingTransport();
        using var cts = new CancellationTokenSource();
        var run = server.RunAsync(transport, cts.Token);
        await transport.ReadStarted.WaitAsync(TimeSpan.FromSeconds(5));

        // Act
        await cts.CancelAsync();
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));

        // Assert
        // Cancellation is the documented way to stop the loop: RunAsync returns normally instead of throwing.
        Assert.Same(run, finished);
        await run;
        Assert.Empty(transport.Written);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":10,"method":"tools/call"}""")]
    [InlineData("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":[]}""")]
    [InlineData("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":42}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":""}}""")]
    public async Task RunAsync_ToolsCallWithoutValidName_ReturnsMissingNameInvalidParams(string request)
    {
        // Arrange
        var server = CreateServer(new FakeTool("known", _ => McpToolResult.Empty));

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        var error = response.RootElement.GetProperty("error");
        Assert.Equal(10, response.RootElement.GetProperty("id").GetInt32());
        Assert.Equal(-32602, error.GetProperty("code").GetInt32());
        Assert.Equal("Missing required parameter: name", error.GetProperty("message").GetString());
        Assert.False(response.RootElement.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task RunAsync_ToolsCallWithoutArguments_PassesNullToTool()
    {
        // Arrange
        var tool = new FakeTool("echo", _ => McpToolResult.Empty);
        var server = CreateServer(tool);
        var request = """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"echo"}}""";

        // Act
        await RunWithMessagesAsync(server, request);

        // Assert
        Assert.Equal(1, tool.InvocationCount);
        Assert.Null(tool.LastArguments);
    }

    [Fact]
    public async Task RunAsync_ToolThrowsOperationCanceledWithoutServerCancellation_ReturnsIsErrorAndKeepsServing()
    {
        // Arrange
        var tool = new FakeTool("gives-up", _ => throw new OperationCanceledException("tool gave up"));
        var server = CreateServer(tool);
        var call = """{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"gives-up"}}""";
        var ping = """{"jsonrpc":"2.0","id":13,"method":"ping"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, call, ping);

        // Assert
        Assert.Equal(2, transport.Written.Count);
        using var callResponse = ParseWrittenById(transport, 12);
        var result = callResponse.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal("tool gave up", result.GetProperty("content")[0].GetProperty("text").GetString());
        using var pingResponse = ParseWrittenById(transport, 13);
        Assert.Equal(13, pingResponse.RootElement.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task RunAsync_ToolReturnsMultipleBlocks_SerialisesAllBlocksInOrder()
    {
        // Arrange
        var tool = new FakeTool("multi", _ => new McpToolResult(
        [
            new McpContent(McpContent.TextType, "first"),
            new McpContent(McpContent.TextType, "second"),
            new McpContent(McpContent.TextType, "third"),
        ]));
        var server = CreateServer(tool);
        var request = """{"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"multi"}}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        var content = response.RootElement.GetProperty("result").GetProperty("content");
        Assert.Equal(3, content.GetArrayLength());
        Assert.Equal("first", content[0].GetProperty("text").GetString());
        Assert.Equal("second", content[1].GetProperty("text").GetString());
        Assert.Equal("third", content[2].GetProperty("text").GetString());
        Assert.All(content.EnumerateArray(), block => Assert.Equal("text", block.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task RunAsync_ZeroId_EchoesIdAsZero()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":0,"method":"ping"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal("0", response.RootElement.GetProperty("id").GetRawText());
    }

    [Fact]
    public async Task RunAsync_LargeNumericId_EchoesIdExactly()
    {
        // Arrange
        var server = CreateServer();
        var request = """{"jsonrpc":"2.0","id":9007199254740993,"method":"ping"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, request);

        // Assert
        using var response = ParseWritten(transport);
        Assert.Equal("9007199254740993", response.RootElement.GetProperty("id").GetRawText());
    }

    [Fact]
    public async Task RunAsync_BatchArray_ReturnsSingleInvalidRequestError()
    {
        // Arrange
        var server = CreateServer();
        var batch = """[{"jsonrpc":"2.0","id":1,"method":"ping"},{"jsonrpc":"2.0","id":2,"method":"ping"}]""";

        // Act
        var transport = await RunWithMessagesAsync(server, batch);

        // Assert
        Assert.Single(transport.Written);
        using var response = ParseWritten(transport);
        Assert.Equal(JsonValueKind.Null, response.RootElement.GetProperty("id").ValueKind);
        Assert.Equal(-32600, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task RunAsync_CalledWhileAlreadyRunning_ThrowsInvalidOperationException()
    {
        // Arrange
        var server = CreateServer();
        var blocking = new BlockingTransport();
        using var cts = new CancellationTokenSource();
        var first = server.RunAsync(blocking, cts.Token);
        await blocking.ReadStarted.WaitAsync(TimeSpan.FromSeconds(5));

        // Act
        var exception = await Record.ExceptionAsync(() => server.RunAsync(new InMemoryTransport(new Queue<string>())));
        await cts.CancelAsync();
        await first;

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
    }

    [Fact]
    public async Task RunAsync_CalledAfterPreviousRunCompleted_ServesRequests()
    {
        // Arrange
        var server = CreateServer();
        await RunWithMessagesAsync(server);
        var ping = """{"jsonrpc":"2.0","id":15,"method":"ping"}""";

        // Act
        var transport = await RunWithMessagesAsync(server, ping);

        // Assert
        Assert.Single(transport.Written);
        using var response = ParseWritten(transport);
        Assert.Equal(15, response.RootElement.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task RunAsync_PingWhileToolCallInFlight_AnswersPingBeforeCallCompletes()
    {
        // Arrange
        var tool = new BlockingTool("slow");
        var server = CreateServer(tool);
        var transport = new InMemoryTransport(new Queue<string>(
        [
            """{"jsonrpc":"2.0","id":20,"method":"tools/call","params":{"name":"slow"}}""",
            """{"jsonrpc":"2.0","id":21,"method":"ping"}""",
        ]));

        // Act
        var run = server.RunAsync(transport);
        try
        {
            await WaitUntilAsync(() => transport.Written.Count > 0);

            // Assert
            Assert.Single(transport.Written);
            using var pong = ParseWrittenById(transport, 21);
            Assert.Equal(JsonValueKind.Object, pong.RootElement.GetProperty("result").ValueKind);
            Assert.False(tool.Completed);
        }
        finally
        {
            tool.Release();
            await run;
        }

        using var callResponse = ParseWrittenById(transport, 20);
        Assert.Equal("released", callResponse.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task RunAsync_CancelledNotification_CancelsToolTokenAndSendsNoResponse()
    {
        // Arrange
        var tool = new BlockingTool("slow");
        var server = CreateServer(tool);
        var inner = new InMemoryTransport(new Queue<string>(
        [
            """{"jsonrpc":"2.0","id":30,"method":"tools/call","params":{"name":"slow"}}""",
            """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":30,"reason":"user aborted"}}""",
            """{"jsonrpc":"2.0","id":31,"method":"ping"}""",
        ]));
        var transport = new GatedTransport(inner, tool.Started);

        // Act
        var run = server.RunAsync(transport);
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));
        tool.Release(); // Fallback only: if cancellation worked, the tool has already exited.

        // Assert
        Assert.Same(run, finished);
        await run;
        Assert.True(tool.ReceivedToken.IsCancellationRequested);
        Assert.False(tool.Completed);
        Assert.Single(inner.Written);
        using var pong = ParseWrittenById(inner, 31);
        Assert.Equal(31, pong.RootElement.GetProperty("id").GetInt32());
    }

    /// <summary>
    /// Transport whose read never completes until the token passed to it is cancelled.
    /// </summary>
    private sealed class BlockingTransport : IMcpTransport
    {
        private readonly TaskCompletionSource<string?> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Completes once the server has entered <see cref="ReadMessageAsync"/>.
        /// </summary>
        public Task ReadStarted => _readStarted.Task;

        /// <summary>
        /// Messages written by the server; always empty for this transport.
        /// </summary>
        public List<string> Written { get; } = [];

        public async ValueTask<string?> ReadMessageAsync(CancellationToken cancellationToken = default)
        {
            _readStarted.TrySetResult();
            return await _gate.Task.WaitAsync(cancellationToken);
        }

        public ValueTask WriteMessageAsync(string json, CancellationToken cancellationToken = default)
        {
            Written.Add(json);
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// Tool that stays in flight until <see cref="Release"/> is called or its token is cancelled.
    /// </summary>
    private sealed class BlockingTool : IMcpTool
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingTool(string name)
        {
            Name = name;

            using var document = JsonDocument.Parse("""{"type":"object"}""");
            InputSchema = document.RootElement.Clone();
        }

        /// <summary>
        /// Completes once <see cref="InvokeAsync"/> has been entered.
        /// </summary>
        public Task Started => _started.Task;

        /// <summary>
        /// Token the most recent invocation was given.
        /// </summary>
        public CancellationToken ReceivedToken { get; private set; }

        /// <summary>
        /// Whether an invocation ran to completion without being cancelled.
        /// </summary>
        public bool Completed { get; private set; }

        public string Name { get; }

        public string Description => "Blocks until released or cancelled";

        public JsonElement InputSchema { get; }

        public async Task<McpToolResult> InvokeAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
        {
            ReceivedToken = cancellationToken;
            _started.TrySetResult();

            await _gate.Task.WaitAsync(cancellationToken);
            Completed = true;
            return McpToolResult.Text("released");
        }

        /// <summary>
        /// Lets a blocked invocation complete normally.
        /// </summary>
        public void Release() => _gate.TrySetResult();
    }

    /// <summary>
    /// Delegates to an in-memory transport, but holds the second read until <paramref name="gate"/> completes
    /// (or five seconds pass), so the second message arrives while the first request is running.
    /// </summary>
    private sealed class GatedTransport(InMemoryTransport inner, Task gate) : IMcpTransport
    {
        private int _reads;

        public async ValueTask<string?> ReadMessageAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _reads) == 2)
            {
                await Task.WhenAny(gate, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken));
            }

            return await inner.ReadMessageAsync(cancellationToken);
        }

        public ValueTask WriteMessageAsync(string json, CancellationToken cancellationToken = default) =>
            inner.WriteMessageAsync(json, cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
