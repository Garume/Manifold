# Allocations and execution time

The tables compare the same workloads on `b5c03aa` and the optimized implementation.
Each time is the arithmetic mean in nanoseconds per operation. Each allocation
is the mean number of managed bytes per operation after warmup. The new UTF-8
entry point has no corresponding method on `b5c03aa`.

## Existing suites

The CLI inputs are `math add 4 5` and `weather preview --city Tokyo --days 3`.
Both use the existing benchmark sink. The MCP invocation and call scenarios
start with an existing `JsonElement`. The latter includes writing the response.
The list benchmark uses the benchmark project's own serialization loop.

| Benchmark | Before (ns) | After (ns) | Before (B) | After (B) |
| --- | ---: | ---: | ---: | ---: |
| `CliOption` | 33.93 | 27.86 | 0 | 0 |
| `CliPositional` | 26.44 | 11.84 | 0 | 0 |
| `McpCallToolRoundtrip` | 95.44 | 72.66 | 0 | 0 |
| `McpDiscovery` | 1.305 | 1.359 | 0 | 0 |
| `McpInvocation` | 44.61 | 30.76 | 0 | 0 |
| `McpListToolsRoundtrip` | 944.2 | 920.3 | 0 | 0 |

The discovery difference is smaller than one standard deviation of the second
run. This short run establishes no speedup for discovery or listing tools.

## CLI construction and binding

| Benchmark | Before (ns) | After (ns) | Before (B) | After (B) |
| --- | ---: | ---: | ---: | ---: |
| `CreateAndExecute` | 3764.39 | 45.55 | 6616 | 104 |
| `BindArray` | 503.44 | 192.43 | 672 | 56 |
| `CliInline` | 52.30 | 27.49 | 32 | 0 |
| `CliNullable` | 302.69 | 21.81 | 464 | 0 |
| `CliEnum` | 256.29 | 50.35 | 448 | 0 |
| `CliValueTask` | 89.88 | 57.54 | 32 | 0 |
| `CliJson` | 286.53 | 50.44 | 384 | 0 |

`CreateAndExecute` creates an invoker and application per call with the generated
descriptor list already initialized. Help and fallback tables are built on first
use. This measurement excludes process startup and JIT compilation.
`BindArray` returns an owned eight-element `int[]`. All 56 bytes in this run belong
to that array. The other CLI cases reuse the application, a `string[]` input and
`TextWriter.Null`. `CliValueTask` completes synchronously.

## MCP inputs and responses

| Benchmark | Before (ns) | After (ns) | Before (B) | After (B) |
| --- | ---: | ---: | ---: | ---: |
| `CallFromJsonElement` | 276.96 | 233.06 | 216 | 216 |
| `CallFromUtf8` | — | 164.87 | — | 0 |
| `McpEnum` | 103.68 | 67.81 | 64 | 0 |
| `BindGuid` | 65.15 | 39.31 | 96 | 0 |
| `BindTimestamp` | 248.63 | 51.53 | 88 | 0 |
| `BindNumbers` | 297.4 | 189.8 | 184 | 56 |
| `BindNumbersFromUtf8` | 555.0 | 242.7 | 448 | 56 |
| `WriteText` | 187.64 | 19.87 | 136 | 0 |
| `WriteEscapedText` | 344.07 | 126.57 | 136 | 0 |
| `WriteGuid` | 211.98 | 14.43 | 232 | 0 |
| `WriteTimestamp` | 279.51 | 45.89 | 224 | 0 |
| `WriteDecimal` | 241.51 | 51.12 | 184 | 0 |
| `WriteStructured` | 582.24 | 189.89 | 216 | 0 |

`CallFromJsonElement` and `CallFromUtf8` start from the same bytes
(`{"x":123,"y":456}`), invoke the same operation and write to a reusable buffer.
The first calls `JsonElement.Parse` for every request. The second passes the
arguments object to `TryInvokeFastSyncUtf8`. Callers with an existing element
can keep using `TryInvokeFastSync`. The enum, GUID and timestamp binding
benchmarks use existing elements. The writer benchmarks start with an existing
result. The structured example serializes a small record.

Both array cases produce the same eight-element `int[]`. `BindNumbers` takes
an existing `JsonElement`. `BindNumbersFromUtf8` includes validating the input
bytes. Its baseline calls `JsonElement.Parse` and `McpBinding.ConvertValue`.
The new version scans the array with `Utf8JsonReader` and allocates only the
result array.

## Limits of the measurements

- BenchmarkDotNet 0.15.8, `ShortRun`, one launch, three warmup and three measured iterations.
- Windows 11 x64, AMD Ryzen AI 9 HX 370, .NET SDK 10.0.101, .NET 10.0.1, Release.
- These are local in-memory measurements. Terminal output, JSON-RPC framing,
  transport, application startup and network latency are outside the measured work.
  Small differences can be run-to-run noise.
- Cold caches, help, errors, arbitrary serializers, owned strings, arrays, buffer growth,
  suspended tasks and user operations can allocate. Structured response buffers are
  reused per thread up to 16 KiB capacity.
- The tests in [CliScalarTests](../tests/Manifold.Cli.Tests/CliScalarTests.cs),
  [McpUtf8InvokerTests](../tests/Manifold.Mcp.Tests/McpUtf8InvokerTests.cs) and
  [McpResponsePerformanceTests](../tests/Manifold.Mcp.Tests/McpResponsePerformanceTests.cs)
  also check allocation deltas directly on the executing thread after warmup.

## Reproduction

Run from the repository root in PowerShell with the .NET 10 SDK.

```powershell
./build/benchmark.ps1 -Target cli -BenchmarkArguments @('--filter', '*.Manifold')
./build/benchmark.ps1 -Target mcp -BenchmarkArguments @('--filter', '*.Manifold')
./build/benchmark.ps1 -Target values
```

For the baseline, use a separate checkout of `b5c03aa`. The two existing suites
run unchanged. Copy the [values project](Manifold.Values.Benchmarks) into its
`benchmarks` directory and omit the `CallFromUtf8` method in `ValueBenchmarks`.
For `ArrayBenchmarks.BindNumbersFromUtf8`, use the baseline implementation below.

```csharp
[Benchmark]
public object BindNumbersFromUtf8() =>
    McpBinding.ConvertValue(typeof(int[]), JsonElement.Parse(input), "values")!;
```

Run `dotnet run -c Release --project benchmarks/Manifold.Values.Benchmarks -- --filter '*'`.
