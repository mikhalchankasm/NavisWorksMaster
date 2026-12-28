using System.Text.Json;
using System.Runtime.CompilerServices;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class McpToolTimingFilterTests
{
    [Fact]
    public async Task StructuredRefusal_ReportsToolOkFalseAndErrorCodeInBothCopies()
    {
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = """{"ok":false,"applied":false,"errorCode":"scenario_id_invalid","message":"no such scenario"}""" },
            },
        });

        var timing = MetaTiming(result);
        Assert.Equal("ok", timing.GetProperty("status").GetString());
        Assert.False(timing.GetProperty("tool_ok").GetBoolean());
        Assert.Equal("scenario_id_invalid", timing.GetProperty("tool_error_code").GetString());

        var userMessage = timing.GetProperty("user_message").GetString();
        Assert.Contains("refused", userMessage);
        Assert.Contains("scenario_id_invalid", userMessage);
        Assert.DoesNotContain("completed", userMessage);

        var payload = JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text).RootElement;
        Assert.False(payload.GetProperty("ok").GetBoolean());
        Assert.Equal("scenario_id_invalid", payload.GetProperty("errorCode").GetString());

        var inlineTiming = payload.GetProperty("navishelper_timing");
        Assert.False(inlineTiming.GetProperty("tool_ok").GetBoolean());
        Assert.Equal("scenario_id_invalid", inlineTiming.GetProperty("tool_error_code").GetString());
        Assert.Equal(timing.GetProperty("user_message").GetString(), inlineTiming.GetProperty("user_message").GetString());
    }

    [Fact]
    public async Task PayloadOkTrue_ReportsToolOkTrueWithoutErrorCode()
    {
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = """{"ok":true,"scenarioId":"abc"}""" },
            },
        });

        var timing = MetaTiming(result);
        Assert.Equal("ok", timing.GetProperty("status").GetString());
        Assert.True(timing.GetProperty("tool_ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_error_code").ValueKind);
        Assert.Contains("completed", timing.GetProperty("user_message").GetString());
    }

    [Fact]
    public async Task PayloadWithoutOk_LeavesToolVerdictNull()
    {
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = """{"capabilities":["search","clash"]}""" },
            },
        });

        var timing = MetaTiming(result);
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_ok").ValueKind);
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_error_code").ValueKind);
        Assert.Contains("completed", timing.GetProperty("user_message").GetString());

        var payload = JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text).RootElement;
        Assert.Equal(new[] { "elapsed_ms", "response_bytes" }, FieldNames(payload.GetProperty("navishelper_timing")));
    }

    // #1233: the block was 11% of all response bytes in a working session.
    [Fact]
    public async Task RoutineCall_CarriesAShortBlockInTheTextAndEveryFieldInMeta()
    {
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = """{"ok":true,"count":3}""" },
            },
        });

        var text = ((TextContentBlock)result.Content[0]).Text;
        var inline = JsonDocument.Parse(text).RootElement.GetProperty("navishelper_timing");
        Assert.Equal(new[] { "elapsed_ms", "response_bytes" }, FieldNames(inline));
        Assert.True(text.Length < 100, text);

        Assert.Equal(
            new[]
            {
                "agent_instruction", "completed_at_utc", "elapsed_human", "elapsed_ms", "error_type", "response_bytes",
                "should_report_to_user", "started_at_utc", "status", "tool_error_code", "tool_name", "tool_ok", "user_message",
            },
            FieldNames(MetaTiming(result)));
    }

    [Fact]
    public void SlowFailedAndRefusedCalls_AreNotRoutine()
    {
        const long threshold = ElapsedTimeFormatter.ReportThresholdMs;
        Assert.True(McpToolTimingFilter.IsRoutine(false, null, null, threshold - 1));
        Assert.True(McpToolTimingFilter.IsRoutine(false, true, null, 0));

        Assert.False(McpToolTimingFilter.IsRoutine(false, true, null, threshold));
        Assert.False(McpToolTimingFilter.IsRoutine(true, null, null, 0));
        Assert.False(McpToolTimingFilter.IsRoutine(false, false, null, 0));
        Assert.False(McpToolTimingFilter.IsRoutine(false, true, "scenario_id_invalid", 0));
    }

    [Fact]
    public async Task NonJsonText_AppendsSeparateTimingBlockAndLeavesToolVerdictNull()
    {
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = "host log excerpt, not json" },
            },
        });

        Assert.Equal("host log excerpt, not json", ((TextContentBlock)result.Content[0]).Text);
        var appended = Assert.IsType<TextContentBlock>(result.Content[1]);
        Assert.StartsWith("NavisHelper timing: {\"elapsed_ms\":", appended.Text);
        Assert.DoesNotContain("user_message", appended.Text, StringComparison.Ordinal);

        var timing = MetaTiming(result);
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_ok").ValueKind);
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_error_code").ValueKind);
    }

    [Fact]
    public async Task ExceptionFromTool_ReturnsErrorTimingWithNullToolVerdict()
    {
        var handler = McpToolTimingFilter.Create(
            (context, cancellationToken) => ValueTask.FromException<CallToolResult>(new InvalidOperationException("boom")));

        var result = await handler(Context("failing_tool"), CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Equal("command_failed: boom", ((TextContentBlock)result.Content[0]).Text);

        var timing = MetaTiming(result);
        Assert.Equal("error", timing.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_ok").ValueKind);
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_error_code").ValueKind);
        Assert.Equal("InvalidOperationException", timing.GetProperty("error_type").GetString());
        Assert.Contains("user_message", ((TextContentBlock)result.Content[1]).Text, StringComparison.Ordinal);
        Assert.Contains("failed", timing.GetProperty("user_message").GetString());
    }

    // A tool exception that does not come from the host reaches the client with an
    // error-contract code, and ArgumentException does not leak its C# parameter name.
    [Fact]
    public async Task ArgumentException_BecomesSchemaViolationWithoutParameterSuffix()
    {
        var text = await ErrorTextAsync(new ArgumentException("outputPath must be absolute.", "outputPath"));

        Assert.Equal("schema_violation: outputPath must be absolute.", text);
    }

    [Fact]
    public async Task PrefixedArgumentException_KeepsItsCodeAndLosesTheParameterSuffix()
    {
        var text = await ErrorTextAsync(new ArgumentException("no_selection: select items first.", "request"));

        Assert.Equal("no_selection: select items first.", text);
    }

    [Theory]
    [InlineData(typeof(FileNotFoundException))]
    [InlineData(typeof(DirectoryNotFoundException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task IoAndInvalidOperationExceptions_BecomeCommandFailed(Type exceptionType)
    {
        var exception = (Exception)Activator.CreateInstance(exceptionType, @"C:\work\model.nwd: not available.");

        var text = await ErrorTextAsync(exception);

        Assert.Equal(@"command_failed: C:\work\model.nwd: not available.", text);
    }

    [Fact]
    public async Task JsonException_BecomesSchemaViolation()
    {
        var text = await ErrorTextAsync(new JsonException("bad json"));

        Assert.Equal("schema_violation: bad json", text);
    }

    [Fact]
    public async Task MessagesWithAKnownCodeAndHostErrors_AreLeftAsTheyAre()
    {
        Assert.Equal(
            "no_active_document: No active document.",
            await ErrorTextAsync(new InvalidOperationException("no_active_document: No active document.")));
        Assert.Equal(
            "host_busy: busy with find_items.",
            await ErrorTextAsync(new HostCallException("host_busy", "busy with find_items.")));
    }

    [Fact]
    public async Task OperationCanceledException_IsNotWrapped()
    {
        var text = await ErrorTextAsync(new OperationCanceledException("The host did not answer in time."));

        Assert.Equal("The host did not answer in time.", text);
    }

    [Fact]
    public async Task ErrorCodeOfNonStringType_IsNotReported()
    {
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = """{"ok":false,"errorCode":42}""" },
            },
        });

        var timing = MetaTiming(result);
        Assert.False(timing.GetProperty("tool_ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_error_code").ValueKind);
        var userMessage = timing.GetProperty("user_message").GetString();
        Assert.Contains("ok: false", userMessage);
        Assert.DoesNotContain("refused", userMessage);
        Assert.DoesNotContain("42", userMessage);
    }

    [Fact]
    public async Task BareOkFalseWithoutErrorCode_IsNotCalledARefusal()
    {
        // mcp_health_check answers ok=false with verdict=degraded when a check fails or the
        // server and plugin versions differ. That is a diagnostic verdict, not a refusal.
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = """{"ok":false,"verdict":"degraded","checks":[]}""" },
            },
        });

        var timing = MetaTiming(result);
        Assert.Equal("ok", timing.GetProperty("status").GetString());
        Assert.False(timing.GetProperty("tool_ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_error_code").ValueKind);
        var userMessage = timing.GetProperty("user_message").GetString();
        Assert.DoesNotContain("refused", userMessage);
        Assert.Contains("ok: false", userMessage);
    }

    [Fact]
    public async Task NullToolResult_StillGetsTimingEnvelope()
    {
        var result = await InvokeAsync(null);

        Assert.NotNull(result.Content);
        var timing = MetaTiming(result);
        Assert.Equal("ok", timing.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("tool_ok").ValueKind);
        Assert.Equal("sample_tool", timing.GetProperty("tool_name").GetString());
    }

    // #427: the default encoder wrote every Cyrillic letter of a model name as a six-byte \uXXXX escape.
    [Fact]
    public async Task NonAsciiText_StaysReadableAndItsBytesAreReported()
    {
        const string payload = """{"items":[{"name":"ЗОНА 1 /6501.5-S.АМ","note":"a + b's"}]}""";
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = payload },
            },
        });

        var text = ((TextContentBlock)result.Content[0]).Text;
        Assert.Contains("ЗОНА 1 /6501.5-S.АМ", text, StringComparison.Ordinal);
        Assert.Contains("a + b's", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u", text, StringComparison.Ordinal);

        var bytes = System.Text.Encoding.UTF8.GetByteCount(payload);
        Assert.Equal(bytes, MetaTiming(result).GetProperty("response_bytes").GetInt32());
        var inline = JsonDocument.Parse(text).RootElement.GetProperty("navishelper_timing");
        Assert.Equal(bytes, inline.GetProperty("response_bytes").GetInt32());
    }

    // The host pages by counting every non-ASCII character as a six-byte escape. That holds
    // only while this filter never writes a string longer than that (#427 review).
    [Fact]
    public async Task NoStringIsWrittenLongerThanItsAsciiEscapedForm()
    {
        const string value = "ЗОНА\u3000东京 😀 \u2028 tab\t del\u007f \"q\" \\ <a&b>";
        var payload = JsonSerializer.Serialize(new { name = value });
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = payload },
            },
        });

        var escapedBound = 0;
        foreach (var c in value)
            escapedBound += c == '"' || c == '\\' ? 2 : c >= 0x20 && c < 0x7f ? 1 : 6;
        var written = MetaTiming(result).GetProperty("response_bytes").GetInt32();
        Assert.True(written <= escapedBound + """{"name":""}""".Length,
            $"The filter wrote {written} bytes; the host's bound is {escapedBound} for the string.");
    }

    [Fact]
    public async Task NonJsonText_ReportsItsBytesToo()
    {
        var result = await InvokeAsync(new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = "журнал" },
            },
        });

        Assert.Equal(12, MetaTiming(result).GetProperty("response_bytes").GetInt32());
    }

    private static async Task<string> ErrorTextAsync(Exception exception)
    {
        var handler = McpToolTimingFilter.Create(
            (context, cancellationToken) => ValueTask.FromException<CallToolResult>(exception));
        var result = await handler(Context("failing_tool"), CancellationToken.None);
        Assert.True(result.IsError);
        return ((TextContentBlock)result.Content[0]).Text;
    }

    private static async Task<CallToolResult> InvokeAsync(CallToolResult inner)
    {
        var handler = McpToolTimingFilter.Create(
            (context, cancellationToken) => ValueTask.FromResult(inner));
        return await handler(Context("sample_tool"), CancellationToken.None);
    }

    private static RequestContext<CallToolRequestParams> Context(string toolName)
    {
        var context = (RequestContext<CallToolRequestParams>)RuntimeHelpers.GetUninitializedObject(
            typeof(RequestContext<CallToolRequestParams>));
        context.Params = new CallToolRequestParams { Name = toolName };
        return context;
    }

    private static string[] FieldNames(JsonElement element)
    {
        var names = new List<string>();
        foreach (var property in element.EnumerateObject())
            names.Add(property.Name);
        names.Sort(StringComparer.Ordinal);
        return names.ToArray();
    }

    private static JsonElement MetaTiming(CallToolResult result)
    {
        Assert.NotNull(result.Meta);
        return JsonSerializer.Deserialize<JsonElement>(result.Meta["navishelper_timing"]);
    }
}
