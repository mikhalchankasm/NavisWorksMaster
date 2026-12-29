using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1249: many views from position, target and up in one call, without quaternions computed by hand.
public sealed class ViewpointBatchTests
{
    private static ViewpointBatchView View(string name, string folder = null) => new()
    {
        Name = name, FolderPath = folder, Position = new Point3Info { X = 10 }, Target = new Point3Info(),
    };

    private static List<ViewpointBatchPlanItem> Plan(params ViewpointBatchView[] views) =>
        ViewpointBatchRules.Plan(new CreateViewpointsBatchRequest { Views = views.ToList(), FolderPath = "Общая" }, path => (path ?? "").Trim('/'));

    private static string Error(params ViewpointBatchView[] views) => Assert.Throws<ArgumentException>(() => Plan(views)).Message;

    [Fact]
    public void Defaults_AreALevelPerspectiveCameraInTheCommonFolder()
    {
        var own = View(" B ", "/Своя/");
        own.Projection = "ortho";
        own.HeightField = 5;
        own.IsolateHandles = new List<string> { "mh_1" };

        var plan = Plan(View("A"), own);

        Assert.Equal(new[] { "A", "B" }, plan.Select(item => item.Name));
        Assert.Equal(new[] { "Общая", "Своя" }, plan.Select(item => item.FolderPath));
        Assert.Equal(1, plan[0].Camera.Up.Z);
        Assert.Equal(-10, plan[0].Camera.Direction.X);
        Assert.Equal(new[] { "perspective", "orthographic" }, plan.Select(item => item.Camera.Projection));
        Assert.Equal(5, plan[1].Camera.HeightField);
        Assert.Empty(plan[0].IsolateHandles);
        Assert.Equal("mh_1", Assert.Single(plan[1].IsolateHandles));
    }

    [Fact]
    public void EveryBadView_IsNamedByItsIndex_BeforeAnythingIsSaved()
    {
        var down = View("down");
        down.Position = new Point3Info { Z = 10 };
        var blankHandle = View("blank");
        blankHandle.IsolateHandles = new List<string> { " " };

        var error = Error(View("ok"), View(" "), down, blankHandle, null);

        Assert.DoesNotContain("views[0]", error, StringComparison.Ordinal);
        Assert.Contains("views[1]: name is required.", error, StringComparison.Ordinal);
        Assert.Contains("views[2]: up must not be parallel", error, StringComparison.Ordinal);
        Assert.Contains("views[3]: isolateHandles", error, StringComparison.Ordinal);
        Assert.Contains("views[4]", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter", error, StringComparison.Ordinal);
        Assert.EndsWith("And 2 more.", Error(Enumerable.Repeat(View(""), 7).ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void ARepeatedName_IsRefusedOnlyInTheSameFolder()
    {
        Assert.Contains("views[1]: the same name and folder as views[0]", Error(View("A", "x"), View("a", "/X")), StringComparison.Ordinal);
        Assert.Equal(2, Plan(View("A", "x"), View("A", "y")).Count);
        Assert.Equal(2, Plan(View("B\nC", "A"), View("C", "A\nB")).Count);
        Assert.Equal(new[] { "Общая", "" }, Plan(View("A"), View("A", "")).Select(item => item.FolderPath));
    }

    [Fact]
    public void AViewNamedLikeAFolderOfTheSameBatch_IsRefusedBeforeTheSave()
    {
        Assert.Contains("'Pumps' is also a folder", Error(View("A", "Site/Pumps/North"), View("pumps", "Site")).Replace("pumps", "Pumps"), StringComparison.Ordinal);
        Assert.Contains("'Site' is also a folder", Error(View("Site", ""), View("A", "Site/Pumps")), StringComparison.Ordinal);
        Assert.Equal(2, Plan(View("North", "Site"), View("A", "Site/Pumps")).Count);
    }

    [Fact]
    public void ChangingTheProjection_ConvertsTheFieldOfView_InsteadOfReadingALengthAsAnAngle()
    {
        var planned = Plan(View("A"))[0].Camera;
        var current = new ViewpointCameraPlan { Projection = "orthographic", HeightField = 40, FocalDistance = 20 };

        Assert.Equal(Math.PI / 2, ViewpointBatchRules.ResolveHeightField(planned, current).Value, 9);
        current.FocalDistance = 0;
        Assert.Contains("heightField is required", Assert.Throws<ArgumentException>(
            () => ViewpointBatchRules.ResolveHeightField(planned, current)).Message, StringComparison.Ordinal);
        planned.HeightField = 1;
        Assert.Equal(1, ViewpointBatchRules.ResolveHeightField(planned, current));
        current.Projection = "perspective";
        planned.HeightField = null;
        Assert.Null(ViewpointBatchRules.ResolveHeightField(planned, current));
    }

    [Fact]
    public void TheBatch_HoldsOneToTwoHundredViews()
    {
        Assert.Contains("at least one", Error(), StringComparison.Ordinal);
        Assert.Equal(200, Plan(Enumerable.Range(0, 200).Select(index => View("v" + index)).ToArray()).Count);
        Assert.Contains("limit is 200", Error(Enumerable.Range(0, 201).Select(index => View("v" + index)).ToArray()), StringComparison.Ordinal);
    }

    // Root holds the assembly A and the pipe D; A holds the subassembly B and the part X; B holds the part C and its neighbour N.
    [Theory]
    [InlineData("A", "", "D")]
    [InlineData("C", "", "D,N,X")]
    [InlineData("A,C", "", "D")]
    [InlineData("A,C", "B", "D,N")]
    [InlineData("A,B,C", "B", "D")]
    [InlineData("C", "D", "N,X")]
    public void Isolation_HidesTheRest_AndTheNeighboursInAHiddenSubassembly(string kept, string hiddenBefore, string expected)
    {
        var parents = new Dictionary<string, string> { ["A"] = "Root", ["D"] = "Root", ["B"] = "A", ["X"] = "A", ["C"] = "B", ["N"] = "B" };
        var keep = kept.Split(',').ToHashSet();
        var path = new HashSet<string>();
        foreach (var item in keep)
            for (var parent = parents[item]; parent != null && path.Add(parent); parent = parents.GetValueOrDefault(parent)) { }
        var before = hiddenBefore.Split(',').ToHashSet();
        var wasHidden = before.Where(item => keep.Contains(item) || path.Contains(item)).ToHashSet();
        var hidden = new List<string>();

        ViewpointIsolationRules.CollectOutside("Root", item => parents.Where(pair => pair.Value == item).Select(pair => pair.Key),
            item => before.Contains(item) && !wasHidden.Contains(item), keep, path, wasHidden, hidden.Add, () => { });

        Assert.Equal(expected, string.Join(",", hidden.Order()));
        Assert.Throws<OperationCanceledException>(() => ViewpointIsolationRules.CollectOutside("Root", _ => Array.Empty<string>(),
            _ => false, keep, path, wasHidden, hidden.Add, () => throw new OperationCanceledException()));
    }

    [Fact]
    public void TheHost_ReadsHandlesAndConflictsBeforeSaving_AndRestoresAfterwards()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ViewpointBatchService.cs"));
        var save = source.IndexOf("            Save(document, plan, isolated, response);", StringComparison.Ordinal);
        Assert.True(save > 0);
        Assert.InRange(source.IndexOf("ResolveIsolation(plan, sessionStore)", StringComparison.Ordinal), 0, save);
        Assert.InRange(source.IndexOf("ErrorCodes.ViewpointNameConflict", StringComparison.Ordinal), 0, save);

        var restore = source[source.IndexOf("                finally", StringComparison.Ordinal)..];
        foreach (var state in new[] { "isolation.TryRestore", "\"camera\"", "\"redlines\"", "\"selection\"" })
            Assert.Contains(state, restore, StringComparison.Ordinal);
    }
}
