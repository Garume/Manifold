using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Manifold.Generated;

namespace Manifold.Cli.Tests;

public sealed class CliScalarTests
{
    [Fact]
    public void Generated_commands_defer_help_tables_but_custom_lists_are_snapshotted()
    {
        GeneratedCliInvoker invoker = new();
        List<OperationDescriptor> operations = [.. GeneratedOperationRegistry.Operations];
        CliApplication custom = new(operations, invoker);
        operations.Clear();
        string expected = custom.GetUsage();
        Assert.Contains("math add", expected, StringComparison.Ordinal);

        _ = new CliApplication(GeneratedOperationRegistry.Operations, invoker);
        long before = GC.GetAllocatedBytesForCurrentThread();
        CliApplication generated = new(GeneratedOperationRegistry.Operations, invoker);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.InRange(bytes, 1, 128);
        Parallel.For(0, 16, _ => Assert.Equal(expected, generated.GetUsage()));
    }

    [Fact]
    [SuppressMessage("xUnit", "xUnit1031:Test methods should not use blocking task operations",
        Justification = "The tested commands must complete synchronously on the measured thread.")]
    public void Scalar_commands_do_not_allocate_after_warmup()
    {
        CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        CancellationToken token = TestContext.Current.CancellationToken;
        string[][] commands =
        [
            ["number", "sum", "123", "4500"],
            ["NuMbEr", "add", "-215", "+11", "--JSON"],
            ["--json", "number", "positive", "10.50"],
            ["number", "value", "--days=10", "--discount=3.50", "--cost=5000.75", "--duration=-4", "--enabled=true", "--mode=Friday"],
            ["number", "value", "--mode", "3", "--duration", "-7", "--discount", "5", "--enabled", "true", "--cost", "500", "--d", "23"],
            ["number", "wait", "--n=2048", "--day=fRIDay"],
            ["number", "wait", "--count=10", "--day=Friday", "--n=broken"],
            ["number", "wait"],
            ["number", "id", "--identifier=12345678-1234-1234-1234-123456789abc", "--date=2026-01-02T03:04:05Z"]
        ];

        foreach (string[] command in commands)
        {
            Assert.Equal(0, Run(command));
            long before = GC.GetAllocatedBytesForCurrentThread();
            int errors = Run(command);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, errors);
            Assert.True(bytes == 0, $"{string.Join(' ', command)} allocated {bytes} bytes.");
        }

        int Run(string[] command)
        {
            int errors = 0;
            for (int i = 0; i < 512; i++)
            {
                Task<int> result = cli.ExecuteAsync(command, TextWriter.Null, TextWriter.Null, token);
                if (!result.IsCompletedSuccessfully)
                    throw new InvalidOperationException("Expected a completed task.");

                errors += result.GetAwaiter().GetResult();
            }

            return errors;
        }
    }

    [Theory]
    [InlineData("number sum 1 2", "3")]
    [InlineData("NUMBER PlUs 1200 456", "1656")]
    [InlineData("number sum 000007 0 --json", "7")]
    [InlineData("--JSON number positive -1", "false")]
    [InlineData("number positive 1 --json", "true")]
    [InlineData("number positive 1", "True")]
    [InlineData("number double 1e+42 --json", "1E+42")]
    [InlineData("number wait --n=15 --day=Friday", "20")]
    [InlineData("number wait --_N=12", "12")]
    [InlineData("number wait --É=7", "7")]
    [InlineData("number wait --数 9", "9")]
    [InlineData("number wait --'=4", "4")]
    [InlineData("number wait --count= --day=", "-1")]
    [InlineData("number wait --count=5 --count=10", "10")]
    [InlineData("number wait --count=bad --COUNT 21 --day=Friday --n=100", "26")]
    [InlineData("number wait --_n=100 --n 21 --day=Friday --数=bad", "26")]
    [InlineData("number total --items=bad --items=7,6,5", "18")]
    [InlineData("number value --days=5 --d=100 --duration=0 --mode=Friday --discount=1 --enabled=true --cost=2", "13")]
    [InlineData("prefix detail 45", "45")]
    [InlineData("number total --items=7,,-3,15,", "19")]
    [InlineData("number total --items=", "0")]
    [InlineData("prefix short", "short")]
    [InlineData("number value --MODE=Friday --d=20 --duration=50 --discount=0.1 --enabled=true --cost=2,000.50 --other=2", "2077")]
    [InlineData("number id --date=2026-01-02T03:04:05Z --identifier=12345678-1234-1234-1234-123456789abc", "2")]
    public async Task Scalar_values_preserve_formatting_aliases_and_longest_command(string input, string expected)
    {
        CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        using StringWriter output = new(CultureInfo.InvariantCulture);
        using StringWriter error = new(CultureInfo.InvariantCulture);
        int code = await cli.ExecuteAsync(input.Split(' '), output, error, TestContext.Current.CancellationToken);
        Assert.Equal("", error.ToString());
        Assert.Equal(CliExitCodes.Success, code);
        Assert.Equal(expected + Environment.NewLine, output.ToString());
    }

    [Theory]
    [InlineData("number sum 1", "Missing required argument 'y'")]
    [InlineData("number sum 1 2 3", "Unexpected argument '3'")]
    [InlineData("number wait --n=2147483648", "'2147483648' is not valid for 'count'")]
    [InlineData("number wait --day=not-a-day", "'not-a-day' is not valid for 'day'")]
    [InlineData("number id --date=", "--date option requires a non-empty value")]
    [InlineData("number wait --invalid=1", "Unknown option")]
    [InlineData("number total --items=1,abc,5", "'abc' is not valid for 'items'")]
    public async Task Invalid_input_produces_usage_error(string input, string fragment)
    {
        CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        using StringWriter error = new(CultureInfo.InvariantCulture);
        int code = await cli.ExecuteAsync(input.Split(' '), TextWriter.Null, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliExitCodes.UsageError, code);
        Assert.Contains(fragment, error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task List_inputs_keep_alias_precedence_and_inline_value_semantics()
    {
        CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        using StringWriter output = new(CultureInfo.InvariantCulture);
        using StringWriter error = new(CultureInfo.InvariantCulture);
        List<string> input = ["number", "wait", "--COUNT=21", "--day=Friday", "--n=100"];
        int code = await cli.ExecuteAsync(input, output, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliExitCodes.Success, code);
        Assert.Equal("26" + Environment.NewLine, output.ToString());
        Assert.Equal("", error.ToString());
    }

    [Theory]
    [InlineData("number sum 1 2 --unknown=3 --json", "Unknown option '--unknown'")]
    [InlineData("number wait --notAName=3 --json", "Unknown option '--notAName'")]
    [InlineData("number wait --day --json", "requires a non-empty value")]
    [InlineData("number wait --=abc --json", "empty option name")]
    public async Task Json_fallback_validates_options(string input, string expected)
    {
        CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        using StringWriter error = new(CultureInfo.InvariantCulture);
        int code = await cli.ExecuteAsync(input.Split(' '), TextWriter.Null, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliExitCodes.UsageError, code);
        Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Non_finite_values_report_the_default_serializer_error()
    {
        CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        using StringWriter error = new(CultureInfo.InvariantCulture);
        int code = await cli.ExecuteAsync(["number", "double", "NaN", "--json"], TextWriter.Null, error, TestContext.Current.CancellationToken);
        Assert.Equal(CliExitCodes.UsageError, code);
        ArgumentException expected = Assert.Throws<ArgumentException>(() => JsonSerializer.Serialize(double.NaN));
        Assert.Equal(expected.Message + Environment.NewLine, error.ToString());
    }

    [Fact]
    public async Task Custom_serialization_and_help_stay_on_the_regular_path()
    {
        CliApplication cli = new(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker(),
            jsonSerializerOptions: new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString });
        using StringWriter output = new(CultureInfo.InvariantCulture);
        Assert.Equal(0, await cli.ExecuteAsync(["number", "sum", "--json", "1", "2"], output, TextWriter.Null, TestContext.Current.CancellationToken));
        Assert.Equal(0, await cli.ExecuteAsync(["number", "sum", "1", "2", "--json"], output, TextWriter.Null, TestContext.Current.CancellationToken));
        Assert.Equal($"\"3\"{Environment.NewLine}\"3\"{Environment.NewLine}", output.ToString());
        cli = new CliApplication(GeneratedOperationRegistry.Operations, new GeneratedCliInvoker());
        Assert.Equal(0, await cli.ExecuteAsync(["number", "sum", "--help", "--json"], output, TextWriter.Null, TestContext.Current.CancellationToken));
        Assert.Contains("Usage: app number sum", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Numeric_array_binding_allocates_only_the_result_array()
    {
        const string input = "  ,, -12, \t22,  ,33,4,5,6,7,8, ";
        string[] tokens = ["number", "total", "--items=" + input];
        GeneratedCliInvoker invoker = new();
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        int[] expected = [-12, 22, 33, 4, 5, 6, 7, 8];
        Assert.Equal(expected, CliBinding.ParseArray<int>(input, "items"));
        Assert.Equal(expected, Assert.IsType<int[]>(CliBinding.ConvertValue(typeof(int[]), input, "items")));
        Assert.Empty(CliBinding.ParseArray<int>(",  ,", "items"));
        Assert.True(invoker.TryInvokeFastSync(tokens, null, cancellation, out var warmup));
        Assert.Equal(expected.Sum(), warmup.Number);

        long before = GC.GetAllocatedBytesForCurrentThread();
        int[] control = new int[expected.Length];
        long size = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(control);
        Assert.True(size > 0);

        int sum = 0;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 512; index++)
        {
            invoker.TryInvokeFastSync(tokens, null, cancellation, out var invocation);
            sum += invocation.Number;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(expected.Sum() * 512, sum);
        Assert.Equal(size * 512, allocated);
    }

    [Fact]
    public void Int32_parser_matches_invariant_integer_syntax()
    {
        // Preserve delegate type inference for consumers of the 1.0 string API.
        var parse = CliBinding.ParseInt32;
        foreach (string token in new[]
        {
            "0", "999999999", "1000000000", "0000100", "+401", "-1", "2147483647", "-2147483648",
            " 5 ", "2\0", "\t7\n", "2147483648", "-2147483649", "", "x", "123.4", "1_234", "４２", "12O"
        })
        {
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int expected))
            {
                Assert.Equal(expected, parse(token, "item"));
                Assert.Equal(expected, CliBinding.ParseInt32Span(token.AsSpan(), "item"));
            }
            else
            {
                Assert.Throws<ArgumentException>(() => parse(token, "item"));
            }
        }
    }
}
