using System.Xml.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class LinkedPluginCSharp73CheckTests
{
    [Fact]
    public void LinkedPluginSources_AreSharedWithCSharp73CheckProjectAndBuiltInCi()
    {
        var testsProject = XDocument.Load(Path.Combine(RepositoryPaths.Root, "NavisHelper.McpServer.Tests", "NavisHelper.McpServer.Tests.csproj"));
        var directPluginLinks = testsProject.Descendants()
            .Where(e => e.Name.LocalName is "Compile" or "EmbeddedResource")
            .Select(e => (string)e.Attribute("Include"))
            .Where(include =>
            {
                if (string.IsNullOrEmpty(include))
                    return false;
                var normalized = include.Replace('/', '\\');
                return normalized.Contains(@"\NavisHelper\", StringComparison.OrdinalIgnoreCase) ||
                       normalized.StartsWith(@"NavisHelper\", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();
        Assert.Empty(directPluginLinks);

        Assert.Contains(testsProject.Descendants().Where(e => e.Name.LocalName == "Import"),
            e => string.Equals((string)e.Attribute("Project"), "LinkedPluginSources.props", StringComparison.OrdinalIgnoreCase));

        var props = XDocument.Load(Path.Combine(RepositoryPaths.Root, "NavisHelper.McpServer.Tests", "LinkedPluginSources.props"));
        var linkedFiles = props.Descendants()
            .Where(e => e.Name.LocalName == "Compile")
            .Select(e => (string)e.Attribute("Include"))
            .Where(include => !string.IsNullOrEmpty(include))
            .ToList();
        Assert.True(linkedFiles.Count >= 40, $"Expected linked plugin sources in LinkedPluginSources.props, found {linkedFiles.Count}.");

        var checkProject = XDocument.Load(Path.Combine(RepositoryPaths.Root, "NavisHelper.PluginSharedCompileCheck", "NavisHelper.PluginSharedCompileCheck.csproj"));
        Assert.Equal("7.3", checkProject.Descendants().First(e => e.Name.LocalName == "LangVersion").Value.Trim());
        Assert.Equal("disable", checkProject.Descendants().First(e => e.Name.LocalName == "ImplicitUsings").Value.Trim());
        Assert.Contains(checkProject.Descendants().Where(e => e.Name.LocalName == "Import"),
            e => string.Equals((string)e.Attribute("Project"), @"..\NavisHelper.McpServer.Tests\LinkedPluginSources.props", StringComparison.OrdinalIgnoreCase));

        var ci = File.ReadAllText(Path.Combine(RepositoryPaths.Root, ".github", "workflows", "ci.yml"));
        Assert.Contains("NavisHelper.PluginSharedCompileCheck/NavisHelper.PluginSharedCompileCheck.csproj", ci, StringComparison.Ordinal);
    }
}
