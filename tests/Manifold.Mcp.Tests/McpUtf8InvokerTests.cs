using System.Globalization;
using System.Text;
using System.Text.Json;
using Manifold.Generated;
using Manifold.Mcp.Tests.Samples;
using Microsoft.Extensions.DependencyInjection;

namespace Manifold.Mcp.Tests;

public sealed class McpUtf8InvokerTests
{
    private const string Values = """
        {"day":"Friday","quantity":20,"price":3.95,"ratio":2e0,"id":"11111111-2222-3333-4444-555555555555",
         "date":"2026-01-02T03:04:05.1234567+09:00","enabled":true,"count":7}
        """;

    [Fact]
    public void Numeric_array_invokers_allocate_only_the_result()
    {
        GeneratedMcpInvoker invoker = new();
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        byte[] input = """{"values":[ 1,-2,3,4,5,6,7,8 ]}"""u8.ToArray();
        JsonElement dom = JsonElement.Parse(input);
        int[] expected = [1, -2, 3, 4, 5, 6, 7, 8];
        long before = GC.GetAllocatedBytesForCurrentThread();
        int[] control = new int[expected.Length];
        long size = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(control);
        Assert.True(size > 0);

        foreach (bool utf8 in new[] { false, true })
        {
            Assert.Equal(expected, Run(utf8));
            before = GC.GetAllocatedBytesForCurrentThread();
            int[] result = Run(utf8);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(expected, result);
            Assert.Equal(512 * size, bytes);
        }

        int[] Run(bool utf8)
        {
            FastMcpInvocationResult result = default;
            for (int i = 0; i < 512; i++)
            {
                bool found = utf8
                    ? invoker.TryInvokeFastSyncUtf8("vector_echo", input, null, cancellation, out result)
                    : invoker.TryInvokeFastSync("vector_echo", dom, null, cancellation, out result);
                if (!found)
                    throw new InvalidOperationException();
            }

            return (int[])result.StructuredValue!;
        }
    }

    [Fact]
    public void Number_arrays_match_system_text_json()
    {
        Verify<int>("[]");
        Verify<int>(" [\r\n \t ] ");
        Verify<int>("null");
        Verify<int>("[0,-1,2147483647,\n-2147483648]");
        Verify<long>("[-9223372036854775808,9223372036854775807]");
        Verify<double>("[0,-0.0,1e-310,1.234567890123456e+50,-2e999]");
        Verify<decimal>("[ 1.23, -0.001, 5e-6, 79228162514264337593543950335 ]");

        static void Verify<T>(string input) where T : struct, System.Numerics.INumber<T>
        {
            JsonElement element = JsonElement.Parse(input);
            T[]? expected = JsonSerializer.Deserialize<T[]>(element);
            var actual = (T[]?)McpBinding.ConvertValue(typeof(T[]), element, "values");
            Assert.Equal(expected, actual);
            Assert.Equal(expected, McpUtf8Arguments.ParseNumberArray<T>(Encoding.UTF8.GetBytes(input.Trim())));
        }
    }

    [Theory]
    [InlineData("[1,2,null]")]
    [InlineData("[1,2,2147483648]")]
    [InlineData("[1,1e1]")]
    [InlineData("[0,\"2,3\"]")]
    [InlineData("[[1,2]]")]
    [InlineData("[1,{\"x\":2}]")]
    [InlineData("true")]
    public void Invalid_arrays_preserve_serializer_diagnostics(string input)
    {
        GeneratedMcpInvoker invoker = new();
        byte[] raw = Encoding.UTF8.GetBytes("{\"values\":" + input + "}");
        JsonElement element = JsonElement.Parse(raw);
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonException expected = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<int[]>(input));
        JsonException domError = Assert.Throws<JsonException>(() =>
            invoker.TryInvokeFastSync("vector_echo", element, null, cancellation, out _));
        JsonException utf8Error = Assert.Throws<JsonException>(() =>
            invoker.TryInvokeFastSyncUtf8("vector_echo", raw, null, cancellation, out _));
        Assert.Equal(expected.Message, domError.Message);
        Assert.Equal(expected.Message, utf8Error.Message);
    }

    [Fact]
    public void Scalar_bindings_and_responses_do_not_allocate_after_warmup()
    {
        GeneratedMcpInvoker invoker = new();
        var writer = new System.Buffers.ArrayBufferWriter<byte>(256);
        CancellationToken token = TestContext.Current.CancellationToken;
        byte[] utf8 = Encoding.UTF8.GetBytes(Values);
        JsonElement element = JsonElement.Parse(utf8);
        foreach (bool raw in new[] { false, true })
        {
            Assert.Equal(39 * 512, Run(raw));
            long start = GC.GetAllocatedBytesForCurrentThread();
            long sum = Run(raw);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Equal(39 * 512, sum);
            Assert.Equal(0, bytes);
        }

        long Run(bool raw)
        {
            long sum = 0;
            for (int i = 0; i < 512; i++)
            {
                bool found = raw
                    ? invoker.TryInvokeFastSyncUtf8("typed_values", utf8, null, token, out FastMcpInvocationResult value)
                    : invoker.TryInvokeFastSync("typed_values", element, null, token, out value);
                if (!found)
                    throw new InvalidOperationException();

                writer.ResetWrittenCount();
                McpTextContentResponseWriter.WriteCallToolResponse(writer, in value);
                sum += value.LargeNumber;
            }

            return sum;
        }
    }

    [Theory]
    [InlineData("""{"x":2,"y":3}""", 5)]
    [InlineData("""{"unrelated":[{"x":0}],"y":-15,"x":42}""", 27)]
    [InlineData("""{"x":"wrong","y":2,"\u0078":3}""", 5)]
    [InlineData("""{"X":9,"y":0,"x":-2147483648,"other":null}""", int.MinValue)]
    public async Task Utf8_and_dom_honor_the_same_names_order_and_last_value(string json, int expected)
    {
        GeneratedMcpInvoker invoker = new();
        byte[] arguments = Encoding.UTF8.GetBytes(json);
        Assert.False(invoker.TryInvokeFastSyncUtf8("math.sum", arguments, null, TestContext.Current.CancellationToken, out _));
        Assert.True(invoker.TryInvokeFastUtf8("math.sum", arguments, null, TestContext.Current.CancellationToken, out var raw));
        Assert.True(invoker.TryInvokeFast("math.sum", JsonElement.Parse(arguments), null, TestContext.Current.CancellationToken, out var dom));
        Assert.Equal(expected, (await raw).Number);
        Assert.Equal(expected, (await dom).Number);
    }

    [Fact]
    public async Task A_suspended_call_owns_its_bound_values_and_preserves_cancellation()
    {
        GeneratedMcpInvoker invoker = new();
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ServiceProvider services = new ServiceCollection().AddSingleton(gate).BuildServiceProvider();
        using CancellationTokenSource cancellation = new();
        byte[] arguments = """{"value":123}"""u8.ToArray();
        Assert.True(invoker.TryInvokeFastUtf8("typed_wait", arguments, services, cancellation.Token, out var canceled));
        Assert.True(invoker.TryInvokeFastUtf8("typed_wait", arguments, services, TestContext.Current.CancellationToken, out var success));
        Array.Clear(arguments);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceled);
        gate.SetResult();
        Assert.Equal(123, (await success).Number);
    }

    [Fact]
    public async Task Unicode_and_services_are_bound_before_calling_static_and_class_operations()
    {
        GeneratedMcpInvoker invoker = new();
        using ServiceProvider services = new ServiceCollection()
            .AddSingleton<IGreetingPrefixProvider>(new ConstantGreetingPrefixProvider("Hello "))
            .AddTransient<SampleClassHelloOperation>().BuildServiceProvider();
        byte[] arguments = """{"target\u004Eame":"東京\n🚃"}"""u8.ToArray();
        Assert.True(invoker.TryInvokeFastSyncUtf8("sample_hello", arguments, services, TestContext.Current.CancellationToken, out var first));
        Assert.Equal("Hello 東京\n🚃:True", first.Text);
        Assert.True(invoker.TryInvokeFastUtf8("sample_class_hello_instance", arguments, services, TestContext.Current.CancellationToken, out var pending));
        Assert.Equal("Hello 東京\n🚃:Mcp", (await pending).Text);
        Assert.False(invoker.TryInvokeFastSyncUtf8("unknown", "?"u8, null, TestContext.Current.CancellationToken, out _));
        Assert.False(invoker.TryInvokeFastUtf8("unknown", "?"u8, null, TestContext.Current.CancellationToken, out _));
    }

    [Fact]
    public void Nullable_and_alternative_scalar_representations_match_the_dom_invoker()
    {
        GeneratedMcpInvoker invoker = new();
        foreach (string text in new[]
        {
            Values.Replace("\"count\":7", "\"count\":null", StringComparison.Ordinal),
            Values.Replace(",\"count\":7", "", StringComparison.Ordinal),
            Values.Replace("Friday", "fRiDaY", StringComparison.Ordinal),
            Values.Replace("\"Friday\"", "5", StringComparison.Ordinal),
            Values.Replace("Friday", @"Fri\u0064ay", StringComparison.Ordinal),
            Values.Replace("11111111-2222-3333-4444-555555555555", "{11111111-2222-3333-4444-555555555555}", StringComparison.Ordinal)
        })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            Assert.True(invoker.TryInvokeFastSyncUtf8("typed_values", bytes, null, TestContext.Current.CancellationToken, out var raw));
            Assert.True(invoker.TryInvokeFastSync("typed_values", JsonElement.Parse(bytes), null, TestContext.Current.CancellationToken, out var dom));
            Assert.Equal(text.Contains("\"count\":7", StringComparison.Ordinal) ? 39 : 31, raw.LargeNumber);
            Assert.Equal(dom.LargeNumber, raw.LargeNumber);
        }
    }

    [Theory]
    [InlineData("2026-01-02T03:04:05.123456789Z")]
    [InlineData("2026-01-02T03:04:05.1234567+09:00")]
    [InlineData("2026-01-02T03:04:05-02:00")]
    [InlineData("01/02/2026 03:04:05 +09:00")]
    public void Timestamp_conversion_preserves_the_original_precision_and_offset(string input)
    {
        DateTimeOffset expected = DateTimeOffset.Parse(input, CultureInfo.InvariantCulture);
        byte[] bytes = Encoding.UTF8.GetBytes($"\"{input}\"");
        Assert.True(expected.EqualsExact(McpBinding.ParseDateTimeOffset(JsonElement.Parse(bytes), "date")));
        Assert.True(expected.EqualsExact(McpUtf8Arguments.ParseDateTimeOffset(bytes, "date")));
        bytes = JsonSerializer.SerializeToUtf8Bytes(input);
        Assert.True(expected.EqualsExact(McpBinding.ParseDateTimeOffset(JsonElement.Parse(bytes), "date")));
        Assert.True(expected.EqualsExact(McpUtf8Arguments.ParseDateTimeOffset(bytes, "date")));
    }

    [Theory]
    [InlineData("""{"x":3,"y":4""")]
    [InlineData("""{"x":3,"y":4}{}""")]
    [InlineData("""{"x":3,"y":4,"other":[}""")]
    [InlineData("null 1")]
    public async Task Rejects_invalid_json_before_invocation(string json)
    {
        GeneratedMcpInvoker invoker = new();
        await Assert.ThrowsAnyAsync<JsonException>(async () =>
        {
            invoker.TryInvokeFastUtf8("math.sum", Encoding.UTF8.GetBytes(json), null, TestContext.Current.CancellationToken, out var pending);
            await pending;
        });
    }

    [Theory]
    [InlineData("""{"x":1}""")]
    [InlineData("""{"x":2147483648,"y":1}""")]
    [InlineData("""{"x":1.5,"y":1}""")]
    [InlineData("""{"x":"1","y":1}""")]
    [InlineData("""{"x":null,"y":1}""")]
    [InlineData("null")]
    [InlineData("[]")]
    public async Task Binding_failures_preserve_type_and_message(string json)
    {
        GeneratedMcpInvoker invoker = new();
        byte[] arguments = Encoding.UTF8.GetBytes(json);
        Exception? raw = await Record.ExceptionAsync(async () =>
        {
            invoker.TryInvokeFastUtf8("math.sum", arguments, null, TestContext.Current.CancellationToken, out var pending);
            await pending;
        });
        Exception? dom = await Record.ExceptionAsync(async () =>
        {
            invoker.TryInvokeFast("math.sum", JsonElement.Parse(arguments), null, TestContext.Current.CancellationToken, out var pending);
            await pending;
        });
        Assert.NotNull(raw);
        Assert.NotNull(dom);
        Assert.Equal(dom.GetType(), raw.GetType());
        Assert.Equal(dom.Message, raw.Message);
    }
}
