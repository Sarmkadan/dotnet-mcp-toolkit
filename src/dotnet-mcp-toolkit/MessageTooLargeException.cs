namespace DotnetMcpToolkit;

/// <summary>
/// Thrown by <see cref="IMcpTransport.ReadMessageAsync"/> when an inbound message is longer than the transport's limit.
/// The oversized input is consumed through its line terminator before this is thrown, so the next read starts at the following message.
/// </summary>
public sealed class MessageTooLargeException : Exception
{
    /// <summary>
    /// Creates the exception for a message that exceeded <paramref name="maxMessageBytes"/>.
    /// </summary>
    /// <param name="maxMessageBytes">The limit, in UTF-8 bytes, that was exceeded.</param>
    public MessageTooLargeException(int maxMessageBytes)
        : base($"Message exceeds the maximum size of {maxMessageBytes} bytes.")
    {
    }
}
