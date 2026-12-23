using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Manifold.Generators.Tests;

public sealed class OperationDescriptorGeneratorDiagnosticsTests
{
    [Fact]
    public void Run_generates_diagnostic_for_conflicting_visibility()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator("""
            using Manifold;

            public static class SampleOperations
            {
                [Operation("sample.conflict")]
                [CliOnly]
                [McpOnly]
                public static string Conflict([Argument(0)] string name)
                {
                    return name;
                }
            }
            """);

        Diagnostic diagnostic = Assert.Single(diagnostics, static candidate => candidate.Id == "DMCF001");
        Assert.Contains("both [CliOnly] and [McpOnly]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_generates_diagnostic_for_conflicting_parameter_binding()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator("""
            using Manifold;

            public static class SampleOperations
            {
                [Operation("sample.conflict-parameter")]
                public static string Conflict([Option("name")][Argument(0)] string name)
                {
                    return name;
                }
            }
            """);

        Diagnostic diagnostic = Assert.Single(diagnostics, static candidate => candidate.Id == "DMCF002");
        Assert.Contains("both [Option] and [Argument]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_generates_diagnostic_for_unbound_parameter()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator("""
            using Manifold;

            public static class SampleOperations
            {
                [Operation("sample.unbound")]
                public static string Unbound(string name)
                {
                    return name;
                }
            }
            """);

        Diagnostic diagnostic = Assert.Single(diagnostics, static candidate => candidate.Id == "DMCF003");
        Assert.Contains("must be bound", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_generates_diagnostic_for_invalid_operation_class_shape()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator("""
            using Manifold;

            [Operation("sample.invalid-class")]
            public sealed class InvalidOperation
            {
            }
            """);

        Diagnostic diagnostic = Assert.Single(diagnostics, static candidate => candidate.Id == "DMCF004");
        Assert.Contains("must implement IOperation", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_generates_diagnostic_for_read_only_request_property()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator("""
            using Manifold;

            [Operation("sample.invalid-request")]
            public sealed class InvalidRequestOperation : IOperation<InvalidRequestOperation.Request, string>
            {
                public ValueTask<string> ExecuteAsync(Request request, OperationContext context)
                {
                    return ValueTask.FromResult(request.Name);
                }

                public sealed class Request
                {
                    [Option("name")]
                    public string Name => "blocked";
                }
            }
            """);

        Diagnostic diagnostic = Assert.Single(diagnostics, static candidate => candidate.Id == "DMCF005");
        Assert.Contains("must be writable", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Generated_invokers_only_use_features_available_in_each_runtime(bool cli11, bool mcp11)
    {
        // Model the type markers exposed by the two independently updated runtime packages.
        string source = $$"""
            using Manifold;
            namespace Manifold.Cli
            {
                public interface ICliInvoker { }
                public struct CliInvocationResult { }
                {{(cli11 ? "public interface IGeneratedCliInvoker { }" : "")}}
            }
            namespace Manifold.Mcp
            {
                public interface IMcpToolInvoker { }
                public interface IFastMcpToolInvoker { }
                public interface IFastSyncMcpToolInvoker { }
                public struct FastMcpInvocationResult { }
                {{(mcp11 ? "public ref struct McpUtf8Arguments { }" : "")}}
            }
            public static class Commands
            {
                [Operation("test"), CliCommand("test"), McpTool("test")]
                public static int Run([Option("value")] int value, [Option("day")] System.DayOfWeek day,
                    [Option("numbers")] int[] numbers) => value + (int)day + numbers.Length;
            }
            """;
        GeneratorDriverRunResult result = Generate(source);
        Assert.Empty(result.Diagnostics);
        var generated = Assert.Single(result.Results).GeneratedSources;
        string cli = Assert.Single(generated, static s => s.HintName == "GeneratedCliInvoker.g.cs").SourceText.ToString();
        string mcp = Assert.Single(generated, static s => s.HintName == "GeneratedMcpInvoker.g.cs").SourceText.ToString();
        Assert.Equal(cli11, cli.Contains("IGeneratedCliInvoker", StringComparison.Ordinal));
        Assert.Equal(cli11, cli.Contains("ParseInt32Span", StringComparison.Ordinal));
        Assert.Equal(cli11, cli.Contains("CliBinding.ParseArray", StringComparison.Ordinal));
        Assert.Equal(cli11, cli.Contains("CliBinding.ParseEnum", StringComparison.Ordinal));
        Assert.Equal(mcp11, mcp.Contains("TryInvokeFastSyncUtf8", StringComparison.Ordinal));
        Assert.Equal(mcp11, mcp.Contains("McpUtf8Arguments", StringComparison.Ordinal));
        Assert.Equal(mcp11, mcp.Contains("McpBinding.ParseEnum", StringComparison.Ordinal));
    }

    private static ImmutableArray<Diagnostic> RunGenerator(string source) => Generate(source).Diagnostics;

    private static GeneratorDriverRunResult Generate(string source)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: "Manifold.Generators.Diagnostics.Tests",
            syntaxTrees: [CSharpSyntaxTree.ParseText(source)],
            references: GetMetadataReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new global::Manifold.Generators.OperationDescriptorGenerator());
        return driver.RunGenerators(compilation).GetRunResult();
    }

    private static IEnumerable<MetadataReference> GetMetadataReferences()
    {
        string trustedPlatformAssemblies = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
                                         ?? throw new InvalidOperationException("Could not resolve trusted platform assemblies.");
        HashSet<string> paths = trustedPlatformAssemblies
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        paths.Add(typeof(OperationAttribute).Assembly.Location);

        foreach (string path in paths)
            yield return MetadataReference.CreateFromFile(path);
    }
}



