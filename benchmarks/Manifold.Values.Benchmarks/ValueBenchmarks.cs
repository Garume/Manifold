using System.Buffers;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Manifold.Cli;
using Manifold.Generated;
using Manifold.Mcp;

namespace Manifold.Values.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class ValueBenchmarks
{
    private readonly string arrayInput = "  ,, -12, \t22,  ,33,4,5,6,7,8, ";
    private readonly string[] inline = ["scale", "--factor=1234"];
    private static readonly string[] Nullable = ["delay", "--days=28"];
    private static readonly string[] Enum = ["weekday", "--day=Friday"];
    private static readonly string[] Async = ["async", "--value=1024"];
    private static readonly string[] Json = ["sum", "123", "456", "--json"];
    private static readonly byte[] Arguments = """{"x":123,"y":456}"""u8.ToArray();

    private readonly CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
    private readonly GeneratedMcpInvoker mcp = new();
    private readonly ArrayBufferWriter<byte> buffer = new(4096);
    private readonly JsonElement day = JsonElement.Parse("""{"day":"Friday"}"""u8);
    private readonly JsonElement id = JsonElement.Parse("\"12345678-1234-1234-1234-123456789abc\""u8);
    private readonly JsonElement date = JsonElement.Parse("\"2026-01-02T03:04:05.1234567+09:00\""u8);
    private readonly FastMcpInvocationResult text = FastMcpInvocationResult.FromText("Tokyo next train");
    private readonly FastMcpInvocationResult escaped = FastMcpInvocationResult.FromText("東京 🚃 \"Main\" + 3 < 7\n");
    private readonly FastMcpInvocationResult identifier = FastMcpInvocationResult.FromIdentifier(Guid.Empty);
    private readonly FastMcpInvocationResult timestamp = FastMcpInvocationResult.FromTimestamp(DateTimeOffset.UnixEpoch);
    private readonly FastMcpInvocationResult number = FastMcpInvocationResult.FromPreciseNumber(1223456.75m);
    private readonly FastMcpInvocationResult structured = FastMcpInvocationResult.FromStructured(new Payload(123, "Tokyo"), typeof(Payload));

    [Benchmark]
    public int CreateAndExecute()
    {
        CliApplication application = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        return application.ExecuteAsync(inline, TextWriter.Null, TextWriter.Null).GetAwaiter().GetResult();
    }

    [Benchmark]
    public object BindArray()
        => CliBinding.ConvertValue(typeof(int[]), arrayInput, "items")!;

    [Benchmark]
    public int CliInline() => Execute(inline);

    [Benchmark]
    public int CliNullable() => Execute(Nullable);

    [Benchmark]
    public int CliEnum() => Execute(Enum);

    [Benchmark]
    public int CliValueTask() => Execute(Async);

    [Benchmark]
    public int CliJson() => Execute(Json);

    [Benchmark]
    public int CallFromJsonElement()
    {
        // Include decoding from the same bytes in both complete call benchmarks.
        if (!mcp.TryInvokeFastSync("sum", JsonElement.Parse(Arguments), null, default, out var result))
            throw new InvalidOperationException();

        return Write(in result);
    }

    [Benchmark]
    public int CallFromUtf8()
    {
        if (!mcp.TryInvokeFastSyncUtf8("sum", Arguments, null, default, out var result))
            throw new InvalidOperationException();

        return Write(in result);
    }

    [Benchmark]
    public int McpEnum()
    {
        if (!mcp.TryInvokeFastSync("weekday", day, null, default, out var result))
            throw new InvalidOperationException();

        return result.Number;
    }

    [Benchmark]
    public Guid BindGuid() => McpBinding.ParseGuid(id, "id");

    [Benchmark]
    public DateTimeOffset BindTimestamp() => McpBinding.ParseDateTimeOffset(date, "date");

    [Benchmark]
    public int WriteText() => Write(in text);

    [Benchmark]
    public int WriteEscapedText() => Write(in escaped);

    [Benchmark]
    public int WriteGuid() => Write(in identifier);

    [Benchmark]
    public int WriteTimestamp() => Write(in timestamp);

    [Benchmark]
    public int WriteDecimal() => Write(in number);

    [Benchmark]
    public int WriteStructured() => Write(in structured);

    private int Execute(string[] args)
        => cli.ExecuteAsync(args, TextWriter.Null, TextWriter.Null).GetAwaiter().GetResult();

    private int Write(in FastMcpInvocationResult result)
    {
        buffer.ResetWrittenCount();
        McpTextContentResponseWriter.WriteCallToolResponse(buffer, in result);
        return buffer.WrittenCount;
    }

    private sealed record Payload(int Number, string City);
}

internal static class ValueOperations
{
    [Operation("scale"), CliCommand("scale"), CliOnly]
    public static int Scale([Option("factor")] int factor) => factor * 2;

    [Operation("delay"), CliCommand("delay"), CliOnly]
    public static int Delay([Option("days", Required = false)] int? days) => days ?? 1;

    [Operation("weekday"), CliCommand("weekday"), McpTool("weekday")]
    public static int Weekday([Option("day")] DayOfWeek day) => (int)day;

    [Operation("async"), CliCommand("async"), CliOnly]
    public static ValueTask<int> EchoAsync([Option("value")] int value) => ValueTask.FromResult(value);

    [Operation("sum"), CliCommand("sum"), McpTool("sum")]
    public static int Add([Argument(0)] int x, [Argument(1)] int y) => x + y;
}
