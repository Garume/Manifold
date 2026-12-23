using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Manifold.Mcp.Tests;

public sealed class McpResponsePerformanceTests
{
    [Fact]
    public void Scalar_responses_match_the_default_json_encoder_byte_for_byte()
    {
        AssertResponse(FastMcpInvocationResult.None, string.Empty);
        AssertResponse(FastMcpInvocationResult.FromBoolean(true), "true");
        AssertResponse(FastMcpInvocationResult.FromBoolean(false), "false");
        AssertResponse(FastMcpInvocationResult.FromNumber(int.MinValue), "-2147483648");
        AssertResponse(FastMcpInvocationResult.FromLargeNumber(long.MinValue), "-9223372036854775808");
        Guid guid = Guid.Parse("ACE2C10B-B214-47F1-8845-A4F11538A5FB");
        AssertResponse(FastMcpInvocationResult.FromIdentifier(guid), guid.ToString());

        foreach (double number in new[] { 0.0, -0.0, 1e30, 1e-40, double.Epsilon, double.MinValue, double.MaxValue, double.NaN, double.NegativeInfinity, double.PositiveInfinity })
            AssertResponse(FastMcpInvocationResult.FromRealNumber(number), number.ToString(CultureInfo.InvariantCulture));

        foreach (decimal value in new[] { 1.2300m, decimal.MinValue, decimal.MaxValue, -0.0000000000000000000000000001m })
            AssertResponse(FastMcpInvocationResult.FromPreciseNumber(value), value.ToString(CultureInfo.InvariantCulture));

        DateTimeOffset timestamp = new(2026, 1, 2, 12, 34, 56, TimeSpan.Zero);
        foreach (int offset in new[] { -8, 0, 9 })
        {
            DateTimeOffset value = timestamp.AddTicks(1234567).ToOffset(TimeSpan.FromHours(offset));
            AssertResponse(FastMcpInvocationResult.FromTimestamp(value), value.ToString("O", CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void Text_handles_controls_surrogates_and_chunk_boundaries()
    {
        foreach (string text in new[]
        {
            "", "simple ASCII", "東京 🚃 \"hello\" + <>&'\\ \t\n", "\uD800", "\uDC00", "\uD800-\uDC00",
            new(Enumerable.Range(0, 128).Select(static i => (char)i).ToArray()),
            new string('X', 256), new string('Y', 255) + "😃", new string('Z', 254) + "\u001f",
            string.Concat(Enumerable.Repeat("日本語+😃\n", 2048))
        })
        {
            AssertResponse(FastMcpInvocationResult.FromText(text), text);
        }
    }

    [Fact]
    public void Structured_responses_support_nested_calls_and_recover_after_converter_failures()
    {
        AssertResponse(FastMcpInvocationResult.FromStructured(null, typeof(object)), "");
        Payload data = new("東京 + \"quote\"", 42);
        AssertResponse(FastMcpInvocationResult.FromStructured(data, typeof(Payload)), JsonSerializer.Serialize(data));
        Payload large = new(new string('あ', 10000), 123);
        AssertResponse(FastMcpInvocationResult.FromStructured(large, typeof(Payload)), JsonSerializer.Serialize(large));

        ReentrantValue nested = new();
        AssertResponse(FastMcpInvocationResult.FromStructured(nested, typeof(ReentrantValue)), "{\"nested\":\"done\"}");
        Assert.Throws<InvalidOperationException>(() => McpTextContentResponseWriter.WriteCallToolResponse(
            new ArrayBufferWriter<byte>(), FastMcpInvocationResult.FromStructured(new FailingValue(), typeof(FailingValue))));
        AssertResponse(FastMcpInvocationResult.FromStructured(data, typeof(Payload)), JsonSerializer.Serialize(data));
    }

    [Fact]
    public void Writing_into_reusable_storage_does_not_allocate_after_warmup()
    {
        FastMcpInvocationResult[] cases =
        [
            FastMcpInvocationResult.None, FastMcpInvocationResult.FromBoolean(false),
            FastMcpInvocationResult.FromNumber(-123), FastMcpInvocationResult.FromLargeNumber(long.MaxValue),
            FastMcpInvocationResult.FromRealNumber(3.14e70), FastMcpInvocationResult.FromPreciseNumber(3.1415m),
            FastMcpInvocationResult.FromIdentifier(Guid.Empty), FastMcpInvocationResult.FromTimestamp(DateTimeOffset.UnixEpoch),
            FastMcpInvocationResult.FromText("Tokyo"), FastMcpInvocationResult.FromText("東京\n + ☃"),
            FastMcpInvocationResult.FromStructured(new Payload("東京", 123), typeof(Payload))
        ];
        ArrayBufferWriter<byte> writer = new(4096);
        foreach (FastMcpInvocationResult value in cases)
        {
            WriteRepeatedly(writer, value);
            long before = GC.GetAllocatedBytesForCurrentThread();
            WriteRepeatedly(writer, value);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(bytes == 0, $"{value.Kind} allocated {bytes} bytes.");
        }

        static void WriteRepeatedly(ArrayBufferWriter<byte> writer, FastMcpInvocationResult value)
        {
            for (int i = 0; i < 256; i++)
            {
                writer.ResetWrittenCount();
                McpTextContentResponseWriter.WriteCallToolResponse(writer, in value);
            }
        }
    }

    private static void AssertResponse(FastMcpInvocationResult invocation, string text)
    {
        byte[] expected = JsonSerializer.SerializeToUtf8Bytes(new { isError = false, content = new[] { new { type = "text", text } } });
        ExactSizeWriter bytes = new();
        McpTextContentResponseWriter.WriteCallToolResponse(bytes, invocation);
        Assert.Equal(expected, bytes.Written);
    }

    private sealed record Payload(string Text, int Number);

    private sealed class FailingValue
    {
        public string Text => throw new InvalidOperationException(GetType().Name);
    }

    [JsonConverter(typeof(ReentrantConverter))]
    private sealed class ReentrantValue;

    private sealed class ReentrantConverter : JsonConverter<ReentrantValue>
    {
        public override ReentrantValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, ReentrantValue value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            Payload data = new("inner", 456);
            AssertResponse(FastMcpInvocationResult.FromStructured(data, typeof(Payload)), JsonSerializer.Serialize(data));
            writer.WriteString("nested", "done");
            writer.WriteEndObject();
        }
    }

    private sealed class ExactSizeWriter : IBufferWriter<byte>
    {
        private readonly ArrayBufferWriter<byte> buffer = new();

        public byte[] Written => buffer.WrittenSpan.ToArray();

        public void Advance(int count) => buffer.Advance(count);

        public Memory<byte> GetMemory(int sizeHint = 0) => buffer.GetMemory(sizeHint)[..sizeHint];

        public Span<byte> GetSpan(int sizeHint = 0) => buffer.GetSpan(sizeHint)[..sizeHint];
    }
}
