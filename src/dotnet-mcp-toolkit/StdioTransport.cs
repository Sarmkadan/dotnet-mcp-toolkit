using System.Buffers;
using System.Text;

namespace DotnetMcpToolkit;

/// <summary>
/// <see cref="IMcpTransport"/> over the process's standard input and output.
/// One JSON-RPC message per line; nothing else may be written to stdout while the server runs.
/// </summary>
public sealed class StdioTransport : IMcpTransport
{
    private const int _defaultMaxMessageBytes = 4 * 1024 * 1024;
    private const int _readBufferBytes = 64 * 1024;

    private static readonly UTF8Encoding _utf8 = new(false);

    private readonly Stream _input;
    private readonly int _maxMessageBytes;
    private readonly byte[] _readBuffer = new byte[_readBufferBytes];
    private readonly ArrayBufferWriter<byte> _line = new();
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _readOffset;
    private int _readLength;
    private bool _disposed;

    /// <summary>
    /// Creates a transport over the given streams, limiting each inbound message to 4 MiB.
    /// </summary>
    /// <param name="input">Stream to read client messages from (normally <c>Console.OpenStandardInput()</c>).</param>
    /// <param name="output">Stream to write responses to (normally <c>Console.OpenStandardOutput()</c>).</param>
    public StdioTransport(Stream input, Stream output)
        : this(input, output, _defaultMaxMessageBytes)
    {
    }

    /// <summary>
    /// Creates a transport over the given streams with a custom inbound message limit.
    /// </summary>
    /// <param name="input">Stream to read client messages from (normally <c>Console.OpenStandardInput()</c>).</param>
    /// <param name="output">Stream to write responses to (normally <c>Console.OpenStandardOutput()</c>).</param>
    /// <param name="maxMessageBytes">Largest accepted message in UTF-8 bytes, excluding its line terminator. Must be greater than zero.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxMessageBytes"/> is zero or negative.</exception>
    public StdioTransport(Stream input, Stream output, int maxMessageBytes)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessageBytes);

        _input = input;
        _maxMessageBytes = maxMessageBytes;

        _writer = new StreamWriter(
            output,
            new UTF8Encoding(false),
            leaveOpen: true)
        {
            AutoFlush = false,
            NewLine = "\n",
        };
    }

    /// <inheritdoc />
    /// <exception cref="MessageTooLargeException">
    /// The message exceeded the configured limit. The input is consumed through its line terminator, so the next call reads the following message.
    /// </exception>
    public async ValueTask<string?> ReadMessageAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        while (true)
        {
            var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);

            if (line is null)
            {
                return null;
            }

            var trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                continue;
            }

            return trimmed;
        }
    }

    /// <summary>
    /// Reads one line terminated by <c>\n</c>, <c>\r</c> or <c>\r\n</c>, as <c>StreamReader.ReadLine</c> does.
    /// Bytes beyond the limit are discarded without being stored; the exception is thrown only after the line ends.
    /// </summary>
    /// <returns>The decoded line without its terminator, or <see langword="null"/> at end of stream when no bytes remain.</returns>
    private async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        _line.ResetWrittenCount();

        var oversized = false;
        var consumedAny = false;

        while (true)
        {
            if (_readOffset == _readLength)
            {
                _readLength = await _input.ReadAsync(_readBuffer, cancellationToken).ConfigureAwait(false);
                _readOffset = 0;

                if (_readLength == 0)
                {
                    if (oversized)
                    {
                        throw new MessageTooLargeException(_maxMessageBytes);
                    }

                    return consumedAny ? _utf8.GetString(_line.WrittenSpan) : null;
                }
            }

            var pending = _readBuffer.AsSpan(_readOffset, _readLength - _readOffset);
            var terminator = pending.IndexOfAny((byte)'\n', (byte)'\r');
            var chunk = terminator < 0 ? pending : pending[..terminator];

            if (chunk.Length > 0)
            {
                consumedAny = true;

                if (!oversized)
                {
                    if (_line.WrittenCount + chunk.Length > _maxMessageBytes)
                    {
                        oversized = true;
                        _line.ResetWrittenCount();
                    }
                    else
                    {
                        _line.Write(chunk);
                    }
                }
            }

            if (terminator < 0)
            {
                _readOffset = _readLength;
                continue;
            }

            _readOffset += terminator + 1;

            if (oversized)
            {
                throw new MessageTooLargeException(_maxMessageBytes);
            }

            return _utf8.GetString(_line.WrittenSpan);
        }
    }

    /// <inheritdoc />
    public async ValueTask WriteMessageAsync(string json, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        if (json.Contains('\n') || json.Contains('\r'))
        {
            throw new ArgumentException("A JSON-RPC message must be a single line.", nameof(json));
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        await _writer.FlushAsync().ConfigureAwait(false);
        await _writer.DisposeAsync().ConfigureAwait(false);

        _writeLock.Dispose();
    }
}
