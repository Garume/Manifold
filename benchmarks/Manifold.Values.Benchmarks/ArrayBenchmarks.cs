using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Manifold.Mcp;

namespace Manifold.Values.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class ArrayBenchmarks
{
    private readonly byte[] input = "[1,2,3,4,5,6,7,8]"u8.ToArray();
    private readonly JsonElement values = JsonElement.Parse("[1,2,3,4,5,6,7,8]"u8);

    [Benchmark]
    public object BindNumbers() => McpBinding.ConvertValue(typeof(int[]), values, "values")!;

    [Benchmark]
    public object BindNumbersFromUtf8()
    {
        // Include the token scan performed by the generated UTF-8 invoker.
        Utf8JsonReader reader = new(input);
        reader.Read();
        reader.Skip();
        return McpUtf8Arguments.ParseNumberArray<int>(input.AsSpan(0, (int)reader.BytesConsumed))!;
    }
}
