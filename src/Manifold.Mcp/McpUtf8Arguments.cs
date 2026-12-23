using System.Buffers.Text;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Manifold.Mcp;

/// <summary>
/// A single-pass reader for the generated UTF-8 invoker. The generated code
/// records slices first, so duplicate keys use the last value and malformed
/// JSON never reaches an operation.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct McpUtf8Arguments
{
    private Utf8JsonReader reader;
    private readonly ReadOnlySpan<byte> source;

    public McpUtf8Arguments(ReadOnlySpan<byte> arguments)
    {
        source = arguments;
        reader = new Utf8JsonReader(arguments);
        if (!reader.Read() || reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.Null))
            throw new ArgumentException("MCP arguments must be a JSON object.");
    }

    public bool ReadProperty()
    {
        if (reader.TokenType != JsonTokenType.Null || reader.CurrentDepth != 0)
        {
            if (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                return true;
        }

        // Also reject extra data after a complete object or a top-level null.
        if (reader.Read())
            throw new JsonException();

        return false;
    }

    public readonly bool NameEquals(ReadOnlySpan<byte> utf8Name) => reader.ValueTextEquals(utf8Name);

    public ReadOnlySpan<byte> ReadValue()
    {
        if (!reader.Read())
            throw new JsonException();

        int start = (int)reader.TokenStartIndex;
        reader.Skip();
        return source[start..(int)reader.BytesConsumed];
    }

    public static bool IsNull(ReadOnlySpan<byte> token) => token.SequenceEqual("null"u8);

    public static int ParseInt32(ReadOnlySpan<byte> token, string displayName)
    {
        if (Utf8Parser.TryParse(token, out int value, out int consumed) && consumed == token.Length)
            return value;

        return McpBinding.ParseInt32(JsonElement.Parse(token), displayName);
    }

    public static long ParseInt64(ReadOnlySpan<byte> token, string displayName)
    {
        if (Utf8Parser.TryParse(token, out long value, out int consumed) && consumed == token.Length)
            return value;

        return McpBinding.ParseInt64(JsonElement.Parse(token), displayName);
    }

    public static double ParseDouble(ReadOnlySpan<byte> token, string displayName)
    {
        if (Utf8Parser.TryParse(token, out double value, out int consumed) && consumed == token.Length)
            return value;

        return McpBinding.ParseDouble(JsonElement.Parse(token), displayName);
    }

    public static decimal ParseDecimal(ReadOnlySpan<byte> token, string displayName)
    {
        if (Utf8Parser.TryParse(token, out decimal value, out int consumed) && consumed == token.Length)
            return value;

        return McpBinding.ParseDecimal(JsonElement.Parse(token), displayName);
    }

    /// <summary>Bind a complete, already validated JSON token from ReadValue or JsonElement.</summary>
    public static T[]? ParseNumberArray<T>(ReadOnlySpan<byte> token) where T : struct, INumber<T>
    {
        if (token.Length < 2 || token[0] != '[' || token[^1] != ']')
            return JsonSerializer.Deserialize<T[]>(token);

        ReadOnlySpan<byte> items = token[1..^1];
        if (items.IsEmpty || items.Trim(" \r\n\t"u8).IsEmpty)
            return [];

        // Only flat, unquoted numbers can use commas as element boundaries.
        // Leave malformed values and their JSON path diagnostics to the serializer.
        if (items.IndexOfAny((byte)'"', (byte)'[', (byte)'{') >= 0)
            return JsonSerializer.Deserialize<T[]>(token);

        NumberStyles style = typeof(T) == typeof(int) || typeof(T) == typeof(long)
            ? NumberStyles.Integer : NumberStyles.Float;
        T[] result = new T[items.Count((byte)',') + 1];
        int index = 0;
        while (true)
        {
            int comma = items.IndexOf((byte)',');
            ReadOnlySpan<byte> item = comma < 0 ? items : items[..comma];
            if (!T.TryParse(item, style, CultureInfo.InvariantCulture, out result[index++]))
                return JsonSerializer.Deserialize<T[]>(token);
            if (comma < 0)
                return result;

            items = items[(comma + 1)..];
        }
    }

    public static bool ParseBoolean(ReadOnlySpan<byte> token, string displayName)
    {
        if (token.SequenceEqual("true"u8))
            return true;
        if (token.SequenceEqual("false"u8))
            return false;

        throw InvalidValue(displayName);
    }

    public static string ParseString(ReadOnlySpan<byte> token, string displayName)
    {
        Utf8JsonReader reader = new(token);
        if (reader.Read() && reader.TokenType == JsonTokenType.String)
            return reader.GetString() ?? string.Empty;

        throw InvalidValue(displayName);
    }

    public static Guid ParseGuid(ReadOnlySpan<byte> token, string displayName)
    {
        if (!token.IsEmpty && token[0] == '"')
        {
            if (token.Length == 38 && Utf8Parser.TryParse(token[1..^1], out Guid parsed, out int consumed) && consumed == 36)
                return parsed;

            Span<char> buffer = stackalloc char[128];
            if (Guid.TryParse(McpBinding.GetScalarText(token, buffer), out parsed))
                return parsed;
        }

        throw InvalidValue(displayName);
    }

    public static DateTimeOffset ParseDateTimeOffset(ReadOnlySpan<byte> token, string displayName)
    {
        if (!token.IsEmpty && token[0] == '"')
        {
            if (McpBinding.CanReadIsoTimestamp(token))
            {
                Utf8JsonReader timestamp = new(token);
                if (timestamp.Read() && timestamp.TryGetDateTimeOffset(out DateTimeOffset iso))
                    return iso;
            }

            Span<char> buffer = stackalloc char[128];
            if (DateTimeOffset.TryParse(McpBinding.GetScalarText(token, buffer),
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset parsed))
                return parsed;
        }

        throw InvalidValue(displayName);
    }

    public static Uri ParseUri(ReadOnlySpan<byte> token, string displayName)
    {
        if (Uri.TryCreate(ParseString(token, displayName), UriKind.RelativeOrAbsolute, out Uri? parsed))
            return parsed;

        throw InvalidValue(displayName);
    }

    public static TEnum ParseEnum<TEnum>(ReadOnlySpan<byte> token, string displayName)
        where TEnum : struct, Enum
    {
        Span<char> buffer = stackalloc char[128];
        if (Enum.TryParse(McpBinding.GetScalarText(token, buffer), ignoreCase: true, out TEnum parsed))
            return parsed;

        throw InvalidValue(displayName);
    }

    private static ArgumentException InvalidValue(string name) => new($"The value is not valid for '{name}'.");
}
