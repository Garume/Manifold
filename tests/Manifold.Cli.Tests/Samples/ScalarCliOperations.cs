namespace Manifold.Cli.Tests.Samples;

internal static class ScalarCliOperations
{
    [Operation("number.sum", Hidden = true)]
    [CliCommand("number", "sum")]
    [Alias("add", "plus")]
    public static int Sum([Argument(0)] int x, [Argument(1)] int y) => x + y;

    [Operation("number.positive", Hidden = true)]
    [CliCommand("number", "positive")]
    public static bool Positive([Argument(0)] decimal value) => value > 0;

    [Operation("number.double", Hidden = true)]
    [CliCommand("number", "double")]
    public static double Echo([Argument(0)] double value) => value;

    [Operation("number.value", Hidden = true)]
    [CliCommand("number", "value")]
    public static long Pick(
        [Option("days"), Alias("d")] int? days,
        [Option("discount")] double discount,
        [Option("cost")] decimal cost,
        [Option("duration")] long duration,
        [Option("enabled")] bool enabled,
        [Option("mode")] DayOfWeek mode,
        [Option("other", Required = false)] DayOfWeek? other = null)
    {
        return enabled ? (days ?? -1) + (long)discount + (long)cost + duration + (int)mode + (int)(other ?? 0) : -1;
    }

    [Operation("number.wait", Hidden = true)]
    [CliCommand("number", "wait")]
    public static ValueTask<int> WaitAsync(
        [Option("count", Required = false), Alias("n", "_n", "é", "数", "'")] int? count,
        [Option("day", Required = false)] DayOfWeek? day)
    {
        return ValueTask.FromResult((count ?? -1) + (int)(day ?? 0));
    }

    [Operation("number.identity", Hidden = true)]
    [CliCommand("number", "id")]
    public static int Identity([Option("identifier")] Guid id, [Option("date")] DateTimeOffset date)
    {
        return id != Guid.Empty ? date.Day : 0;
    }

    [Operation("prefix.short", Hidden = true)]
    [CliCommand("prefix")]
    public static string Prefix([Argument(0)] string value) => value;

    [Operation("prefix.long", Hidden = true)]
    [CliCommand("prefix", "detail")]
    public static ValueTask<int> DetailAsync([Argument(0)] int number) => ValueTask.FromResult(number);

    [Operation("number.total", Hidden = true)]
    [CliCommand("number", "total")]
    public static int Total([Option("items")] int[] items) => items.Sum();

    [Operation("completion.task", Hidden = true)]
    [CliCommand("completion", "task")]
    public static Task RunAsync([FromServices] TaskCompletionSource gate) => gate.Task;

    [Operation("completion.value", Hidden = true)]
    [CliCommand("completion", "value")]
    public static ValueTask RunValueAsync([FromServices] System.Threading.Tasks.Sources.IValueTaskSource source)
        => new(source, 0);

    [Operation("completion.cancel", Hidden = true)]
    [CliCommand("completion", "cancel")]
    public static ValueTask<int> CancelAsync(CancellationToken token) => throw new OperationCanceledException(token);
}
