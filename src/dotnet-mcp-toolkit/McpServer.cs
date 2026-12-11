using System.Collections.Concurrent;
using System.Text.Json;
using DotnetMcpToolkit.Protocol;

namespace DotnetMcpToolkit;

/// <summary>
/// Default <see cref="IMcpServer"/>: answers the MCP lifecycle (<c>initialize</c>, <c>ping</c>),
/// tool discovery (<c>tools/list</c>) and tool execution (<c>tools/call</c>) over JSON-RPC.
/// </summary>
internal sealed class McpServer : IMcpServer
{
    private const string _protocolVersion = "2025-06-18";
    private const string _cancelledMethod = "notifications/cancelled";
    private const int _maxConcurrentRequests = 16;

    /// <summary>
    /// Protocol versions the server accepts from clients, newest first. The tools features used here are
    /// identical across all of them.
    /// </summary>
    private static readonly HashSet<string> _supportedProtocolVersions = new(StringComparer.Ordinal)
    {
        _protocolVersion,
        "2025-03-26",
        "2024-11-05",
    };

    private int _running;

    /// <summary>
    /// Creates a server with the given identity and tools.
    /// </summary>
    /// <param name="name">Server name reported to the client.</param>
    /// <param name="version">Server version reported to the client.</param>
    /// <param name="tools">Tools exposed by the server.</param>
    public McpServer(string name, string version, IReadOnlyList<IMcpTool> tools)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(tools);

        Name = name;
        Version = version;
        Tools = tools;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public string Version { get; }

    /// <inheritdoc />
    public IReadOnlyList<IMcpTool> Tools { get; }

    /// <inheritdoc />
    public async Task RunAsync(IMcpTransport transport, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            throw new InvalidOperationException("Server is already running");
        }

        var inFlight = new ConcurrentDictionary<string, InFlightRequest>();
        using var concurrency = new SemaphoreSlim(_maxConcurrentRequests);

        try
        {
            while (true)
            {
                PruneCompleted(inFlight);

                string? json;

                try
                {
                    json = await transport.ReadMessageAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (MessageTooLargeException ex)
                {
                    // The transport has already skipped the oversized input; report it and keep serving.
                    var failure = JsonRpcMessages.Failure(null, JsonRpcErrorCodes.InvalidRequest, ex.Message);
                    await transport.WriteMessageAsync(JsonRpcMessages.Serialize(failure), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (json is null)
                {
                    return;
                }

                if (!JsonRpcMessages.TryParseRequest(json, out var request, out var error))
                {
                    var failure = JsonRpcMessages.Failure(null, error!.Code, error.Message);
                    await transport.WriteMessageAsync(JsonRpcMessages.Serialize(failure), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // Notifications (requests without an id) never receive a response.
                if (request!.Id is null)
                {
                    if (request.Method == _cancelledMethod)
                    {
                        await CancelInFlightAsync(inFlight, request.Params).ConfigureAwait(false);
                    }
                    else
                    {
                        await DispatchAsync(request, cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                // Requests run as tasks so a slow tools/call does not block ping or cancellation notifications.
                var key = request.Id.Value.GetRawText();
                var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var call = new InFlightRequest(source);

                if (!inFlight.TryAdd(key, call))
                {
                    source.Dispose();
                    var duplicate = JsonRpcMessages.Failure(request.Id, JsonRpcErrorCodes.InvalidRequest, "Request id is already in use");
                    await transport.WriteMessageAsync(JsonRpcMessages.Serialize(duplicate), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // The request token is passed explicitly: a cancelled request must still run to completion so it can unwind.
                call.Task = Task.Run(
                    () => HandleRequestAsync(request, transport, concurrency, cancellationToken, source.Token),
                    CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancellation is the normal way to stop the loop.
        }
        finally
        {
            try
            {
                // After client EOF, in-flight requests finish and still respond. On server cancellation their
                // linked tokens are already cancelled, so they unwind promptly.
                await Task.WhenAll(inFlight.Values.Select(call => call.Task)).ConfigureAwait(false);
            }
            finally
            {
                foreach (var call in inFlight.Values)
                {
                    call.Source.Dispose();
                }

                inFlight.Clear();
                Interlocked.Exchange(ref _running, 0);
            }
        }
    }

    private async Task HandleRequestAsync(
        JsonRpcRequest request,
        IMcpTransport transport,
        SemaphoreSlim concurrency,
        CancellationToken serverToken,
        CancellationToken requestToken)
    {
        try
        {
            await concurrency.WaitAsync(requestToken).ConfigureAwait(false);

            JsonRpcResponse? response;
            try
            {
                response = await DispatchAsync(request, requestToken).ConfigureAwait(false);
            }
            finally
            {
                concurrency.Release();
            }

            // A cancelled request gets no response, even if the tool returned a result anyway.
            if (response is not null && !requestToken.IsCancellationRequested)
            {
                await transport.WriteMessageAsync(JsonRpcMessages.Serialize(response), serverToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (requestToken.IsCancellationRequested)
        {
            // Cancelled by notifications/cancelled or by server shutdown: no response is sent.
        }
    }

    private static async Task CancelInFlightAsync(ConcurrentDictionary<string, InFlightRequest> inFlight, JsonElement? parameters)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } notification ||
            !notification.TryGetProperty("requestId", out var requestId))
        {
            return;
        }

        if (inFlight.TryGetValue(requestId.GetRawText(), out var call))
        {
            await call.Source.CancelAsync().ConfigureAwait(false);
        }
    }

    private static void PruneCompleted(ConcurrentDictionary<string, InFlightRequest> inFlight)
    {
        foreach (var (key, call) in inFlight)
        {
            if (call.Task.IsCompleted && inFlight.TryRemove(key, out _))
            {
                call.Source.Dispose();
            }
        }
    }

    private async Task<JsonRpcResponse?> DispatchAsync(JsonRpcRequest request, CancellationToken cancellationToken)
    {
        var id = request.Id;

        switch (request.Method)
        {
            case "initialize":
                return Initialize(id, request.Params);

            case "ping":
                return JsonRpcMessages.Success(id, JsonSerializer.SerializeToElement(new { }));

            case "tools/list":
                return JsonRpcMessages.Success(id, JsonSerializer.SerializeToElement(new
                {
                    tools = Tools.Select(tool => new
                    {
                        name = tool.Name,
                        description = tool.Description,
                        inputSchema = tool.InputSchema,
                    }),
                }));

            case "tools/call":
                return await CallToolAsync(request, cancellationToken).ConfigureAwait(false);

            default:
                if (request.Method.StartsWith("notifications/", StringComparison.Ordinal))
                {
                    return null;
                }

                return JsonRpcMessages.Failure(id, JsonRpcErrorCodes.MethodNotFound, $"Method not found: {request.Method}");
        }
    }

    /// <summary>
    /// Answers <c>initialize</c> by echoing the client's protocol version when supported, otherwise the latest one.
    /// </summary>
    /// <param name="id">Request id to echo.</param>
    /// <param name="parameters">Request params; <see langword="null"/> when omitted.</param>
    /// <returns>The initialize result, or an InvalidParams failure when params is not a JSON object.</returns>
    private JsonRpcResponse Initialize(JsonElement? id, JsonElement? parameters)
    {
        if (parameters is { ValueKind: not JsonValueKind.Object })
        {
            return JsonRpcMessages.Failure(id, JsonRpcErrorCodes.InvalidParams, "initialize params must be an object");
        }

        var protocolVersion = _protocolVersion;

        if (parameters is { } clientParameters &&
            clientParameters.TryGetProperty("protocolVersion", out var requested) &&
            requested.ValueKind == JsonValueKind.String &&
            requested.GetString() is { } requestedVersion &&
            _supportedProtocolVersions.Contains(requestedVersion))
        {
            protocolVersion = requestedVersion;
        }

        return JsonRpcMessages.Success(id, JsonSerializer.SerializeToElement(new
        {
            protocolVersion,
            capabilities = new { tools = new { listChanged = false } },
            serverInfo = new { name = Name, version = Version },
        }));
    }

    private async Task<JsonRpcResponse> CallToolAsync(JsonRpcRequest request, CancellationToken cancellationToken)
    {
        var id = request.Id;

        if (request.Params is not { ValueKind: JsonValueKind.Object } parameters ||
            !parameters.TryGetProperty("name", out var nameElement) ||
            nameElement.ValueKind != JsonValueKind.String ||
            nameElement.GetString() is not { Length: > 0 } toolName)
        {
            return JsonRpcMessages.Failure(id, JsonRpcErrorCodes.InvalidParams, "Missing required parameter: name");
        }

        var tool = Tools.FirstOrDefault(t => t.Name == toolName);

        if (tool is null)
        {
            return JsonRpcMessages.Failure(id, JsonRpcErrorCodes.InvalidParams, $"Unknown tool: {toolName}");
        }

        JsonElement? arguments = parameters.TryGetProperty("arguments", out var argumentsElement)
            ? argumentsElement
            : null;

        McpToolResult result;
        try
        {
            result = await tool.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Tool failures are domain errors for the model, not protocol errors.
            result = McpToolResult.Error(ex.Message);
        }

        return JsonRpcMessages.Success(id, JsonSerializer.SerializeToElement(new
        {
            content = result.Content.Select(block => new { type = block.Type, text = block.Text }),
            isError = result.IsError,
        }));
    }

    /// <summary>
    /// A request that is running or waiting for a concurrency slot. Owned by the read loop.
    /// </summary>
    private sealed class InFlightRequest(CancellationTokenSource source)
    {
        /// <summary>
        /// Source linked to the server token; cancelled by <c>notifications/cancelled</c>.
        /// </summary>
        public CancellationTokenSource Source { get; } = source;

        /// <summary>
        /// Task that dispatches the request and writes its response.
        /// </summary>
        public Task Task { get; set; } = Task.CompletedTask;
    }
}
