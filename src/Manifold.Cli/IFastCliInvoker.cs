namespace Manifold.Cli;

public interface IFastSyncCliInvoker
{
    public bool TryInvokeFastSync(
        string[] commandTokens,
        IServiceProvider? services,
        CancellationToken cancellationToken,
        out FastCliInvocationResult invocation);
}

public interface IFastCliInvoker
{
    public bool TryInvokeFast(
        string[] commandTokens,
        IServiceProvider? services,
        CancellationToken cancellationToken,
        out ValueTask<FastCliInvocationResult> invocation);
}

/// <summary>
/// A generated invoker and its stable descriptor list. The application builds
/// its help and fallback tables lazily when given this exact list.
/// </summary>
public interface IGeneratedCliInvoker : ICliInvoker, IFastCliInvoker, IFastSyncCliInvoker
{
    public IReadOnlyList<OperationDescriptor> Operations { get; }

    /// <summary>Bind an unformatted numeric or boolean result after removing the JSON flag.</summary>
    public bool TryInvokeFastJson(
        ReadOnlySpan<string> commandTokens,
        IServiceProvider? services,
        CancellationToken cancellationToken,
        out FastCliInvocationResult invocation);
}
