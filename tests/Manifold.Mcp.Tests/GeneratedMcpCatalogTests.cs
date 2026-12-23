using Manifold.Generated;

namespace Manifold.Mcp.Tests;

public sealed class GeneratedMcpCatalogTests
{
    [Fact]
    public void Tools_exposes_generated_mcp_metadata()
    {
        Assert.Equal(7, GeneratedMcpCatalog.Tools.Count);
        Assert.Collection(
            GeneratedMcpCatalog.Tools.Select(static tool => tool.Name),
            static name => Assert.Equal("forecast_preview", name),
            static name => Assert.Equal("math.sum", name),
            static name => Assert.Equal("sample_class_hello_instance", name),
            static name => Assert.Equal("sample_hello", name),
            static name => Assert.Equal("typed_values", name),
            static name => Assert.Equal("typed_wait", name),
            static name => Assert.Equal("vector_echo", name));
    }

    [Fact]
    public void TryFind_returns_parameter_and_result_metadata()
    {
        Assert.False(GeneratedMcpCatalog.TryFind("SAMPLE_HELLO", out _));
        Assert.False(GeneratedMcpCatalog.TryFind("unknown", out _));
        Assert.Throws<ArgumentNullException>(() => GeneratedMcpCatalog.TryFind(null!, out _));
        foreach (McpToolDescriptor expected in GeneratedMcpCatalog.Tools)
        {
            Assert.True(GeneratedMcpCatalog.TryFind(expected.Name, out var actual));
            Assert.Equal(expected, actual);
        }

        bool found = GeneratedMcpCatalog.TryFind("sample_hello", out McpToolDescriptor descriptor);

        Assert.True(found);
        Assert.Equal("Say hello.", descriptor.Description);

        McpParameterDescriptor parameter = Assert.Single(descriptor.Parameters);
        Assert.Equal("targetName", parameter.Name);
        Assert.Equal(typeof(string), parameter.ParameterType);
        Assert.True(parameter.Required);
        Assert.Equal("User name", parameter.Description);
    }

    [Fact]
    public void AsSpan_returns_same_tools_without_additional_projection()
    {
        ReadOnlySpan<McpToolDescriptor> tools = GeneratedMcpCatalog.AsSpan();

        Assert.Equal(7, tools.Length);
        Assert.Equal("forecast_preview", tools[0].Name);
        Assert.Equal("math.sum", tools[1].Name);
        Assert.Equal("sample_class_hello_instance", tools[2].Name);
        Assert.Equal("sample_hello", tools[3].Name);
        Assert.Equal("typed_values", tools[4].Name);
        Assert.Equal("typed_wait", tools[5].Name);
        Assert.Equal("vector_echo", tools[6].Name);
    }
}
