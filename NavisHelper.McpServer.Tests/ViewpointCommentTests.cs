using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Newtonsoft.Json;
using System.Text;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ViewpointCommentTests
{
    [Fact]
    public void OlderCyrillicLiteralMatchAndInt64IdRemainVisibleBeyondPreviewBounds()
    {
        var comments = Enumerable.Range(0, 80).Select(i => new Comment
            { Id = 5000000000L + i, Body = i == 0 ? new string('x', 1600) + "СТАРЫЙ [.*] комментарий" : "newer" }).ToList();
        comments.Add(new() { Body = ClashIgnoreRulePayloadRules.PayloadPrefix + "СТАРЫЙ [.*]" });
        comments.Add(new() { Body = "[NavisHelper Ignore] СТАРЫЙ [.*]" });
        foreach (var author in new object[] { "Автор", new { DisplayName = "Автор" } })
        {
            comments[0].Author = author;
            var request = new ListSavedViewpointsRequest { CommentContains = "старый [.*]", CommentId = "5000000000" };
            var review = SavedViewpointAuditReader.ReadComments(new { Comments = comments }, request);
            Assert.Equal((80, 1, 1), (review.TotalCount, review.MatchedCount, review.ReturnedCount));
            var match = Assert.Single(review.Items);
            Assert.Equal("5000000000", match.Id);
            Assert.Equal("Автор", match.Author);
            Assert.Equal("New", match.Status);
            Assert.Contains("СТАРЫЙ [.*]", match.Body);
            Assert.True(match.Truncated);
            Assert.True(review.Truncated);
            request.CommentId = "5000000001";
            Assert.Empty(SavedViewpointAuditReader.ReadComments(new { Comments = comments }, request).Items);
        }
        var idOnly = SavedViewpointAuditReader.ReadComments(new { Comments = comments }, new() { CommentId = "5000000001" });
        Assert.Equal("newer", Assert.Single(idOnly.Items).Body);
        var unsigned = new { Comments = new[] { new Comment { Id = ulong.MaxValue } } };
        var unsignedRequest = new ListSavedViewpointsRequest { CommentId = "18446744073709551615" };
        SavedViewpointAuditReader.ValidateCommentFilters(unsignedRequest);
        Assert.Equal(unsignedRequest.CommentId, Assert.Single(SavedViewpointAuditReader.ReadComments(unsigned, unsignedRequest).Items).Id);
        Assert.Empty(SavedViewpointAuditReader.ReadComments(new { Comments = comments }, new() { CommentContains = "Ignore" }).Items);
    }

    [Fact]
    public void FilteredPagesKeepOriginalDuplicateTreeIdentityAndAuditAssociation()
    {
        var rows = Enumerable.Range(0, 6).Select(i => new SavedViewpointItemInfo
            { ItemId = "sv:" + i, StableItemId = "guid:" + i, Name = "duplicate", Path = "duplicate/duplicate",
                Index = i, Type = i == 3 ? "FolderItem" : "SavedViewpoint" }).ToList();
        var request = new ListSavedViewpointsRequest { CommentContains = "match", IncludeComments = false, IncludeAudit = true, Limit = 1 };
        var ids = new List<string>();
        do
        {
            var page = SavedViewpointAuditReader.Page(rows, request,
                i => new() { Position = new() { X = i } },
                i => SavedViewpointAuditReader.ReadComments(new { Comments = new[] { new Comment { Body = i % 2 == 1 ? "match" : "skip" } } }, request));
            Assert.Equal(6, page.TotalItemCount);
            Assert.Equal(3, page.MatchedItemCount);
            var row = Assert.Single(page.Items);
            ids.Add(row.ItemId);
            Assert.Equal("guid:" + row.Index, row.StableItemId);
            Assert.Equal(rows[row.Index].Path, row.Path);
            Assert.Single(row.Comments.Items);
            if (row.Type == "FolderItem") Assert.Null(row.Audit);
            else Assert.Equal((double)row.Index, row.Audit.Position.X);
            Assert.Equal(page.NextOffset.HasValue, page.Truncated);
            request.Offset = page.NextOffset;
        } while (request.Offset.HasValue);
        Assert.Equal(new[] { "sv:1", "sv:3", "sv:5" }, ids);
    }

    [Fact]
    public void ExactIdFilterIncludesFolderAndDefaultListingDoesNotReadComments()
    {
        var rows = Enumerable.Range(0, 3).Select(i => new SavedViewpointItemInfo
            { ItemId = "sv:" + i, Type = i == 2 ? "FolderItem" : "SavedViewpoint" }).ToList();
        var defaults = SavedViewpointAuditReader.Page(rows, new(), _ => throw new Exception("No audit"),
            _ => throw new Exception("No comments requested"));
        Assert.Equal(3, defaults.ReturnedItemCount);
        Assert.Null(defaults.MatchedItemCount);
        Assert.All(defaults.Items, row => Assert.Null(row.Comments));
        var request = new ListSavedViewpointsRequest { CommentId = "18446744073709551615", IncludeComments = false };
        var page = SavedViewpointAuditReader.Page(rows, request, _ => throw new Exception("No audit"),
            i => SavedViewpointAuditReader.ReadComments(new { Comments = new[] { new Comment { Id = i == 2 ? ulong.MaxValue : (ulong)i } } }, request));
        Assert.Equal("sv:2", Assert.Single(page.Items).ItemId);
        Assert.Equal("FolderItem", page.Items[0].Type);
        Assert.Equal(request.CommentId, Assert.Single(page.Items[0].Comments.Items).Id);
        Assert.Equal(1, page.MatchedItemCount);
        Assert.False(page.Truncated);
    }

    [Fact]
    public void EscapedResponsesStayByteBoundedAndResumeWithoutLosingRows()
    {
        var comments = Enumerable.Range(0, 25).Select(i => new Comment
            { Id = i, Body = new string('\0', 5000), Author = new string('\0', 500), Status = new string('\0', 500) }).ToArray();
        var rows = Enumerable.Range(0, 12).Select(i => new SavedViewpointItemInfo { ItemId = "sv:" + i }).ToList();
        var request = new ListSavedViewpointsRequest { IncludeComments = true };
        var seen = new List<string>();
        do
        {
            var page = SavedViewpointAuditReader.Page(rows, request, _ => throw new Exception("No audit requested"),
                _ => SavedViewpointAuditReader.ReadComments(new { Comments = comments }, request));
            Assert.InRange(page.ReturnedItemCount, 1, 11);
            Assert.InRange(Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(page)), 1, 512 * 1024 + 1024);
            Assert.All(page.Items, row =>
            {
                Assert.Equal((25, 25, 20), (row.Comments.TotalCount, row.Comments.MatchedCount, row.Comments.ReturnedCount));
                Assert.True(row.Comments.Truncated);
                Assert.All(row.Comments.Items, c => Assert.True(c.Body.Length <= 1000 && c.Author.Length <= 256 && c.Status.Length <= 128 && c.Truncated));
            });
            seen.AddRange(page.Items.Select(row => row.ItemId));
            request.Offset = page.NextOffset;
        } while (request.Offset.HasValue);
        Assert.Equal(rows.Select(row => row.ItemId), seen);
        var empty = new { Comments = Array.Empty<Comment>() };
        Assert.Equal(100, SavedViewpointAuditReader.Page(Enumerable.Range(0, 101).Select(_ => new SavedViewpointItemInfo()).ToList(),
            request = new() { IncludeComments = true, Limit = 1000 }, _ => new(), _ => SavedViewpointAuditReader.ReadComments(empty, request)).ReturnedItemCount);
    }

    [Fact]
    public void InvalidFiltersAndUnreadableCommentsFailExplicitly()
    {
        foreach (var body in new[] { "", " ", new string('x', 257) })
            Assert.Throws<ArgumentException>(() => SavedViewpointAuditReader.Page(Array.Empty<SavedViewpointItemInfo>(), new() { CommentContains = body }, _ => new()));
        foreach (var id in new[] { "", " ", "-1", "+1", "01", "1.0", "18446744073709551616" })
            Assert.Throws<ArgumentException>(() => SavedViewpointAuditReader.ValidateCommentFilters(new() { CommentId = id }));
        Assert.Throws<InvalidOperationException>(() => SavedViewpointAuditReader.ReadComments(new ThrowingComments(), new()));
        var lateFailure = Enumerable.Repeat<object>(new Comment(), 20).Concat(new object[] { new ThrowingBody() });
        Assert.Throws<InvalidOperationException>(() => SavedViewpointAuditReader.ReadComments(new { Comments = lateFailure }, new()));
        Assert.Throws<InvalidOperationException>(() => SavedViewpointAuditReader.ReadComments(new { Comments = new object[] { new { Body = "readable" } } }, new()));
        Assert.Throws<InvalidOperationException>(() => SavedViewpointAuditReader.ReadComments(new { Comments = new[] { new Comment { Author = new ThrowingAuthor() } } }, new()));
    }

    [Fact]
    public void ExcerptsStayValidUnicodeAndLateMetadataErrorsSurface()
    {
        var note = new Comment { Body = new string('x', 999) + "😀", Author = new string('x', 255) + "🌍" };
        var row = Assert.Single(SavedViewpointAuditReader.ReadComments(new { Comments = new[] { note } }, new()).Items);
        Assert.Equal(999, row.Body.Length);
        Assert.Equal(255, row.Author.Length);
        var late = Enumerable.Repeat(note, 20).Append(new Comment { Author = new ThrowingAuthor() });
        Assert.Throws<InvalidOperationException>(() => SavedViewpointAuditReader.ReadComments(new { Comments = late }, new()));
    }

    private sealed class Comment
    {
        public object Id { get; set; } = 0L;
        public string Body { get; set; } = "";
        public object Author { get; set; } = "author";
        public string Status { get; set; } = "New";
    }
    private sealed class ThrowingComments { public object Comments => throw new InvalidOperationException("SDK read failed"); }
    private sealed class ThrowingBody { public string Body => throw new InvalidOperationException("SDK body read failed"); }
    private sealed class ThrowingAuthor { public string DisplayName => throw new InvalidOperationException("SDK author read failed"); }
}
