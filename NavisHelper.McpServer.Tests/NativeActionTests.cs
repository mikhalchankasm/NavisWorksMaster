using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class NativeActionTests
{
    private static NativeActionTools.ActionInfo[] Find(string query, string profile = "all", bool readOnly = false)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var active = McpToolProfile.Resolve(profile, methods.Select(McpReadOnlyMode.ToolName).ToList());
        Assert.Contains("find_navisworks_action", active.ToolNames);
        return NativeActionTools.Search(query, active.ToolNames, new McpReadOnlyMode(readOnly, methods));
    }

    [Theory]
    [InlineData("Сбросить временную раскраску")]
    [InlineData("reset temporary appearance")]
    [InlineData("Убери временную окраску, оставь постоянную")]
    public void TemporaryAppearanceIsNotAPermanentReset(string text)
    {
        var entry = Assert.Single(Find(text));
        Assert.Equal("available", entry.Status);
        Assert.Equal("reset_appearance", entry.Tool);
        Assert.Contains("resetAllTemporary=true", entry.Parameters);
        Assert.Contains("apply=false", entry.Parameters);
    }

    [Theory]
    [InlineData("core", false, "profile_excluded")]
    [InlineData("all", true, "read_only")]
    [InlineData("clash,-meta", true, "read_only")]
    public void HiddenActionsDoNotSupplyArguments(string profile, bool readOnly, string status)
    {
        var entry = Assert.Single(Find("temporary appearance", profile, readOnly));
        Assert.Equal("reports", entry.Group);
        Assert.Equal(status, entry.Status);
        Assert.Null(entry.Parameters);
    }

    [Fact]
    public void UnknownAndAmbiguousQueriesDoNotChooseOneAction()
    {
        Assert.Empty(Find("unmapped action"));
        Assert.Empty(Find("Reset camera"));
        Assert.Contains("operation=set", Assert.Single(Find("Create section box")).Parameters);
        Assert.Contains("operation=set", Assert.Single(Find("section box")).Parameters);
        Assert.Equal(2, Find("сбросить изоляцию").Length);
        Assert.Equal("show_all", Assert.Single(Find("сними скрытие")).Tool);
        Assert.Equal("required_items", Assert.Single(Find("сделай все необязательными")).Tool);
        Assert.Empty(Find("do not reset temporary appearance"));
        Assert.Contains("operation=clear", Assert.Single(Find("Make selected items unrequired")).Parameters);
        Assert.Contains("useSelection", Assert.Single(Find("Reset permanent appearance, keep temporary appearance")).Parameters);
        Assert.Equal(2, Find("Reset transparency").Length);
        Assert.Empty(Find("refreshing page"));
        Assert.Empty(Find("blink"));
        Assert.Equal("Set required", Assert.Single(Find("Set required")).Action);
        Assert.Equal("Clear selection", Assert.Single(Find("Deselect all")).Action);
        Assert.True(Find("сбросить всё").Length > 1);
        Assert.Throws<ArgumentException>(() => Find(" "));
        Assert.Throws<ArgumentException>(() => Find(new string('x', 257)));
        Assert.Equal("show_all", Assert.Single(Find("Показать всё")).Tool);
        Assert.Equal("required_items", Assert.Single(Find("Сделать все необязательными")).Tool);
    }

    [Fact]
    public void MappedToolsAreRegistered()
    {
        var names = McpReadOnlyMode.RegisteredToolMethods().Select(McpReadOnlyMode.ToolName).ToHashSet();
        foreach (var entry in NativeActionTools.Entries.Where(e => e.Tool != null))
            Assert.Contains(entry.Tool, names);
    }
}
