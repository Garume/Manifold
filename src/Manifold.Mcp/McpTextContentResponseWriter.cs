using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Manifold.Mcp;

public static class McpTextContentResponseWriter
{
    private static ReadOnlySpan<byte> ResponsePrefix => "{\"isError\":false,\"content\":[{\"type\":\"text\",\"text\":\""u8;
    private static ReadOnlySpan<byte> ResponseSuffix => "\"}]}"u8;

    [ThreadStatic]
    private static SerializationBuffer? cachedBuffer;

    public static void WriteCallToolResponse(IBufferWriter<byte> writer, in FastMcpInvocationResult invocation)
    {
        ArgumentNullException.ThrowIfNull(writer);

        switch (invocation.Kind)
        {
            case FastMcpInvocationKind.None:
                WriteLiteral(writer, ""u8);
                break;
            case FastMcpInvocationKind.Boolean:
                WriteLiteral(writer, invocation.Boolean ? "true"u8 : "false"u8);
                break;
            case FastMcpInvocationKind.Number:
                WriteFormatted(writer, invocation.Number, 11);
                break;
            case FastMcpInvocationKind.LargeNumber:
                WriteFormatted(writer, invocation.LargeNumber, 20);
                break;
            case FastMcpInvocationKind.Identifier:
                WriteFormatted(writer, invocation.Identifier, 36);
                break;
            case FastMcpInvocationKind.PreciseNumber:
                WriteFormatted(writer, invocation.PreciseNumber, 31);
                break;
            case FastMcpInvocationKind.RealNumber:
                WriteFormatted(writer, invocation.RealNumber, 32, escapePlus: true);
                break;
            case FastMcpInvocationKind.Timestamp:
                WriteFormatted(writer, invocation.Timestamp, 33, "O", escapePlus: true);
                break;
            case FastMcpInvocationKind.Text:
                WriteText(writer, invocation.Text);
                break;
            case FastMcpInvocationKind.Structured:
                WriteStructured(writer, invocation.StructuredValue, invocation.StructuredValueType);
                break;
            default:
                throw new InvalidOperationException($"Unsupported MCP invocation result kind '{invocation.Kind}'.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteLiteral(IBufferWriter<byte> writer, ReadOnlySpan<byte> text)
    {
        int length = ResponsePrefix.Length + text.Length + ResponseSuffix.Length;
        Span<byte> destination = writer.GetSpan(length);
        ResponsePrefix.CopyTo(destination);
        text.CopyTo(destination[ResponsePrefix.Length..]);
        ResponseSuffix.CopyTo(destination[(ResponsePrefix.Length + text.Length)..]);
        writer.Advance(length);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteFormatted<T>(
        IBufferWriter<byte> writer, T value, int maxLength, ReadOnlySpan<char> format = default, bool escapePlus = false)
        where T : IUtf8SpanFormattable
    {
        Span<byte> destination = writer.GetSpan(ResponsePrefix.Length + maxLength + (escapePlus ? 5 : 0) + ResponseSuffix.Length);
        ResponsePrefix.CopyTo(destination);
        Span<byte> text = destination[ResponsePrefix.Length..];
        if (!value.TryFormat(text, out int written, format, CultureInfo.InvariantCulture))
            throw new InvalidOperationException("Failed to format MCP text response.");

        // The default JSON encoder escapes '+' in an exponent or a UTC offset.
        if (escapePlus)
        {
            int plus = text[..written].IndexOf((byte)'+');
            if (plus >= 0)
            {
                text[(plus + 1)..written].CopyTo(text[(plus + 6)..]);
                "\\u002B"u8.CopyTo(text[plus..]);
                written += 5;
            }
        }

        ResponseSuffix.CopyTo(text[written..]);
        writer.Advance(ResponsePrefix.Length + written + ResponseSuffix.Length);
    }

    private static void WriteText(IBufferWriter<byte> writer, ReadOnlySpan<char> text)
    {
        if (text.Length <= 4096 && !text.ContainsAnyExcept(PlainText.Characters))
        {
            int length = ResponsePrefix.Length + text.Length + ResponseSuffix.Length;
            Span<byte> destination = writer.GetSpan(length);
            ResponsePrefix.CopyTo(destination);
            Ascii.FromUtf16(text, destination[ResponsePrefix.Length..], out _);
            ResponseSuffix.CopyTo(destination[(ResponsePrefix.Length + text.Length)..]);
            writer.Advance(length);
            return;
        }

        WriteEscapedText(writer, text);
    }

    private static class PlainText
    {
        public static readonly SearchValues<char> Characters = Create();

        private static SearchValues<char> Create()
        {
            Span<char> characters = stackalloc char[128];
            int count = 0;
            for (int i = 0; i < characters.Length; i++)
            {
                if (!JavaScriptEncoder.Default.WillEncode(i))
                    characters[count++] = (char)i;
            }

            return SearchValues.Create(characters[..count]);
        }
    }

    private static void WriteEscapedText(IBufferWriter<byte> writer, ReadOnlySpan<char> text)
    {
        // Keep stack use bounded even for very large tool results. The default
        // encoder emits only ASCII and never splits a surrogate pair across chunks.
        Span<char> escaped = stackalloc char[256];
        ReadOnlySpan<byte> prefix = ResponsePrefix;
        do
        {
            OperationStatus status = JavaScriptEncoder.Default.Encode(text, escaped, out int consumed, out int written);
            bool done = status == OperationStatus.Done;
            if (!done && (status != OperationStatus.DestinationTooSmall || consumed == 0))
                throw new InvalidOperationException("Failed to escape MCP text response.");

            int length = prefix.Length + written + (done ? ResponseSuffix.Length : 0);
            Span<byte> destination = writer.GetSpan(length);
            prefix.CopyTo(destination);
            Ascii.FromUtf16(escaped[..written], destination[prefix.Length..], out _);
            if (done)
                ResponseSuffix.CopyTo(destination[(prefix.Length + written)..]);
            writer.Advance(length);
            text = text[consumed..];
            prefix = default;
        }
        while (!text.IsEmpty);
    }

    private static void WriteStructured(IBufferWriter<byte> writer, object? value, Type? type)
    {
        if (value is null)
        {
            WriteLiteral(writer, ""u8);
            return;
        }

        // A converter or a destination writer may invoke another tool on this thread.
        // Lease the buffer exclusively and only recycle it after successful serialization.
        SerializationBuffer buffer = cachedBuffer ?? new SerializationBuffer();
        cachedBuffer = null;
        JsonSerializer.Serialize(buffer.Json, value, type ?? value.GetType());
        buffer.Json.Flush();
        WriteEscapedUtf8(writer, buffer.Bytes.WrittenSpan);
        if (buffer.Bytes.Capacity <= 16 * 1024)
        {
            buffer.Json.Reset();
            buffer.Bytes.Clear();
            cachedBuffer = buffer;
        }
    }

    private static void WriteEscapedUtf8(IBufferWriter<byte> writer, ReadOnlySpan<byte> json)
    {
        ReadOnlySpan<byte> prefix = ResponsePrefix;
        do
        {
            // Leave space for at least one escaped Unicode scalar and the suffix.
            Span<byte> destination = writer.GetSpan(prefix.Length + Math.Clamp(json.Length, 12, 4096) + ResponseSuffix.Length);
            prefix.CopyTo(destination);
            OperationStatus status = JavaScriptEncoder.Default.EncodeUtf8(
                json, destination[prefix.Length..^ResponseSuffix.Length], out int consumed, out int written);
            bool done = status == OperationStatus.Done;
            if (!done && (status != OperationStatus.DestinationTooSmall || consumed == 0))
                throw new InvalidOperationException("Failed to escape MCP JSON response.");

            if (done)
                ResponseSuffix.CopyTo(destination[(prefix.Length + written)..]);
            writer.Advance(prefix.Length + written + (done ? ResponseSuffix.Length : 0));
            json = json[consumed..];
            prefix = default;
        }
        while (!json.IsEmpty);
    }

    private sealed class SerializationBuffer
    {
        public SerializationBuffer()
        {
            Json = new Utf8JsonWriter(Bytes);
        }

        public ArrayBufferWriter<byte> Bytes { get; } = new(512);
        public Utf8JsonWriter Json { get; }
    }
}
