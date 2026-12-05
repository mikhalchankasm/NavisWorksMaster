using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Store robustness cases kept apart from ScenarioLibraryServiceTests.cs, which is close
// to the 80 KB file limit; the partial class shares its fixture and draft helpers.
public sealed partial class ScenarioLibraryServiceTests
{
    [Fact]
    public void StoredScenarioWithStaleContractAndRenamedArgument_StaysReadableForReview()
    {
        var saved = Save(CreateTemplateDraft());
        var node = JsonNode.Parse(File.ReadAllText(saved.FilePath))!.AsObject();
        var currentContract = node["steps"]![0]!["scenarioContractVersion"]!.GetValue<int>();
        node["steps"]![0]!["scenarioContractVersion"] = 99;
        node["steps"]![0]!["arguments"]!["argumentRemovedByNewContract"] = 5;
        File.WriteAllText(saved.FilePath, node.ToJsonString());
        var fetched = _service.Get(saved.ScenarioId);
        Assert.True(fetched.Ok, fetched.ErrorMessage);
        Assert.True(fetched.NeedsReview);
        Assert.Contains(fetched.ReviewReasons, reason => reason.Contains("argumentRemovedByNewContract", StringComparison.Ordinal));

        node["steps"]![0]!["scenarioContractVersion"] = currentContract;
        File.WriteAllText(saved.FilePath, node.ToJsonString());
        Assert.Equal("scenario_invalid", _service.Get(saved.ScenarioId).ErrorCode);

        // A stale step's unknown argument still has to pass the content safety checks.
        foreach (var unsafeValue in new[] { "{\"nested\":{\"apiKey\":\"x\"}}", "\"line\\nbreak\"" })
        {
            node["steps"]![0]!["scenarioContractVersion"] = 99;
            node["steps"]![0]!["arguments"]!["argumentRemovedByNewContract"] = JsonNode.Parse(unsafeValue);
            File.WriteAllText(saved.FilePath, node.ToJsonString());
            Assert.Equal("scenario_invalid", _service.Get(saved.ScenarioId).ErrorCode);
        }

        // A renamed stale argument that carries the only reference to a declared parameter.
        var arguments = node["steps"]![0]!["arguments"]!.AsObject();
        arguments.Remove("argumentRemovedByNewContract");
        var referencing = arguments.First(pair => pair.Value?.ToJsonString().Contains("$parameter") == true);
        arguments.Remove(referencing.Key, out var reference);
        arguments["renamedByNewContract"] = reference;
        File.WriteAllText(saved.FilePath, node.ToJsonString());
        var renamed = _service.Get(saved.ScenarioId);
        Assert.True(renamed.Ok, renamed.ErrorMessage);
        Assert.True(renamed.NeedsReview);
    }

    [Fact]
    public void DeletePreview_OfUnvalidatedFile_StripsControlAndBidiCharactersFromTheName()
    {
        var saved = Save(CreateExactDraft(), exact: true);
        var node = JsonNode.Parse(File.ReadAllText(saved.FilePath))!.AsObject();
        node["name"] = "Safe\nname" + (char)0x202E;
        File.WriteAllText(saved.FilePath, node.ToJsonString());
        var preview = _service.Delete(saved.ScenarioId, "", false, false);
        Assert.True(preview.Ok, preview.ErrorMessage);
        Assert.Equal("Safename", preview.ScenarioName);
    }

    [Fact]
    public void StoredScenarioWithStaleToolContract_LoadsAsNeedsReviewAndResolvesAsContractChanged()
    {
        var saved = Save(CreateTemplateDraft());
        var node = JsonNode.Parse(File.ReadAllText(saved.FilePath))!.AsObject();
        node["steps"]![0]!["scenarioContractVersion"] = 99;
        File.WriteAllText(saved.FilePath, node.ToJsonString());
        var parameters = new Dictionary<string, JsonElement> { ["outputPath"] = Element(@"D:\Reports\selection.csv") };

        var fetched = _service.Get(saved.ScenarioId);
        var listed = _service.List("", "2027", Array.Empty<string>(), "", 20);
        var preview = _service.Resolve(saved.ScenarioId, parameters, "preview", "2027", null, "");

        Assert.True(fetched.Ok, fetched.ErrorMessage);
        Assert.True(fetched.NeedsReview);
        Assert.Contains(fetched.ReviewReasons, reason => reason.Contains("scenarioContractVersion is stale", StringComparison.Ordinal));
        Assert.True(Assert.Single(listed.Scenarios).NeedsReview);
        Assert.False(preview.Ok);
        Assert.Equal("scenario_tool_contract_changed", preview.ErrorCode);
        Assert.True(preview.NeedsReview);
        Assert.Empty(preview.Steps);

        // The stale file can be fixed in place through save_scenario.
        var resaved = _service.Save(CreateTemplateDraft(), saved.ScenarioId, fetched.Sha256, true, true, false);
        Assert.True(resaved.Applied, resaved.ErrorMessage + " " + string.Join("; ", resaved.Errors));
        Assert.False(_service.Get(saved.ScenarioId).NeedsReview);
    }

    [Fact]
    public void Delete_RemovesStoredScenarioThatNoLongerValidates_ButNotCorruptOrMismatchedFiles()
    {
        var invalid = Save(CreateExactDraft(), exact: true);
        var node = JsonNode.Parse(File.ReadAllText(invalid.FilePath))!.AsObject();
        node["steps"]![0]!["arguments"]!["format"] = "xlsx";
        File.WriteAllText(invalid.FilePath, node.ToJsonString());
        var corrupt = Save(CreateTemplateDraft());
        File.WriteAllText(corrupt.FilePath, "{ not json");
        var mismatched = Save(CreateTemplateDraft());
        var mismatchedNode = JsonNode.Parse(File.ReadAllText(mismatched.FilePath))!.AsObject();
        mismatchedNode["scenarioId"] = Guid.NewGuid().ToString("D");
        File.WriteAllText(mismatched.FilePath, mismatchedNode.ToJsonString());

        Assert.Equal("scenario_invalid", _service.Get(invalid.ScenarioId).ErrorCode);
        var preview = _service.Delete(invalid.ScenarioId, "", false, false);
        Assert.True(preview.Ok, preview.ErrorMessage);
        Assert.Contains(preview.Warnings, warning => warning.Contains("previewFingerprint", StringComparison.Ordinal));
        Assert.True(_service.Delete(invalid.ScenarioId, preview.Sha256, true, true).Applied);
        Assert.False(File.Exists(invalid.FilePath));
        foreach (var refused in new[] { corrupt, mismatched })
        {
            Assert.Equal("scenario_invalid", _service.Delete(refused.ScenarioId, "", false, false).ErrorCode);
            Assert.True(File.Exists(refused.FilePath));
        }
    }

    [Fact]
    public void ExactReplayForeachBody_IsClampedBySafetyEnvelope()
    {
        var draft = CreateForeachDraft();
        draft.ExecutionMode = "exactReplay";
        draft.Parameters.Clear();
        draft.Steps[1].Body[0].Arguments["scope"] = Element("whole_model");
        draft.Steps[1].Body[0].Arguments["maxMatchedItems"] = Element(5000);
        draft.ExactReplay = new ScenarioExactReplayDefinition
        {
            ContextPolicy = "strict",
            WritePolicy = "repeatReviewedWrites",
            SafetyEnvelope = new ScenarioSafetyEnvelope
            {
                PreviewFingerprint = "sha256:" + new string('a', 64),
                StepLimits = new Dictionary<string, ScenarioStepSafetyLimit>
                {
                    ["select_marks"] = new() { MaxMatchedItems = 100 },
                    ["loop"] = new(),
                    ["select_one"] = new() { MaxMatchedItems = 10 },
                },
            },
        };
        var saved = Save(draft, exact: true);

        var resolved = _service.Resolve(saved.ScenarioId, null, "exact_replay", "2027", null, "");

        Assert.True(resolved.Ok, resolved.ErrorMessage);
        Assert.Equal(100, resolved.Steps[0].PreviewArguments["maxMatchedItems"].GetInt32());
        var body = Assert.Single(Assert.Single(resolved.Steps, step => step.Control == "foreach").Body);
        Assert.Equal(10, body.PreviewArguments["maxMatchedItems"].GetInt32());
    }

    [Fact]
    public void ForeachBody_MissingOptionalParameterFailsLikeTopLevelStep()
    {
        var saved = Save(CreateForeachDraft());
        var supplied = new Dictionary<string, JsonElement> { ["scope"] = Element("whole_model") };

        var missing = _service.Resolve(saved.ScenarioId, null, "preview", "2027", null, "");
        var resolved = _service.Resolve(saved.ScenarioId, supplied, "preview", "2027", null, "");

        Assert.False(missing.Ok);
        Assert.Equal("scenario_parameter_missing", missing.ErrorCode);
        Assert.True(resolved.Ok, resolved.ErrorMessage);
        var body = Assert.Single(Assert.Single(resolved.Steps, step => step.Control == "foreach").Body);
        Assert.Equal("whole_model", body.PreviewArguments["scope"].GetString());
    }

    [Fact]
    public void ErrorContract_ListsEveryScenarioCodeEmittedByTheService()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var emitted = Directory.GetFiles(Path.Combine(repoRoot, "NavisHelper.McpServer", "Services"), "ScenarioLibraryService*.cs")
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), "\"(scenario_[a-z_]+)\"").Select(match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var contract = HostBridgeClient.GetErrorContract().Errors.Select(item => item.ErrorCode).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("scenario_parameter_missing", emitted);
        Assert.All(emitted, code => Assert.True(contract.Contains(code), "missing from mcp_error_contract: " + code));
    }

    // select_marks -> foreach loop whose body step references an optional parameter.
    private static ScenarioDraft CreateForeachDraft()
    {
        var draft = CreateMatrixScenarioV2();
        draft.Steps.RemoveAt(1);
        draft.Parameters = new List<ScenarioParameterDefinition> { new() { Name = "scope", Type = "string" } };
        draft.Steps.Add(new ScenarioStepDefinition
        {
            StepId = "loop",
            Control = "foreach",
            Over = Element(new Dictionary<string, string> { ["$stepResult"] = "select_marks.preview" }),
            As = "item",
            MaxIterations = 10,
            Body = new List<ScenarioStepDefinition>
            {
                new()
                {
                    StepId = "select_one",
                    Tool = "select_by_search",
                    Arguments = new Dictionary<string, JsonElement>
                    {
                        ["conditions"] = draft.Steps[0].Arguments["conditions"],
                        ["scope"] = ParameterReference("scope"),
                    },
                },
            },
        });
        return draft;
    }
}
