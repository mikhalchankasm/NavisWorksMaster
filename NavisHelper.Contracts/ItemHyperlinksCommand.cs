using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ItemHyperlinksRequest
    {
        public string Operation { get; set; }
        public string MatchHandle { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public int Index { get; set; } = -1;
        public string ExpectedName { get; set; }
        public string ExpectedUrl { get; set; }
        public bool Apply { get; set; }
    }

    public sealed class ItemLink
    {
        public string Name { get; set; }
        public string Url { get; set; }
    }

    public sealed class ItemHyperlinksResponse
    {
        public List<ItemLink> Before { get; set; }
        public List<ItemLink> Proposed { get; set; }
        public List<ItemLink> After { get; set; }
        public bool Applied { get; set; }
    }

    public static class ItemHyperlinksCommand
    {
        public static bool IsSingleTarget<T>(IList<T> items) where T : class =>
            items != null && items.Count == 1 && items[0] != null;

        public static void CheckDeadline(bool expired)
        {
            if (expired) throw new OperationCanceledException();
        }

        private static bool UnsafeAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address) || address.Length > 2048 || address.Any(char.IsControl))
                return true;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo))
                return true;
            var parameters = Uri.UnescapeDataString(uri.Query + uri.Fragment);
            foreach (var field in parameters.Split('?', '&', '#', ';'))
            {
                var key = field.Split('=')[0].Trim().Replace("_", "").Replace("-", "").ToLowerInvariant();
                if (key.EndsWith("token", StringComparison.Ordinal) || key.EndsWith("signature", StringComparison.Ordinal) ||
                    key == "sig" || key == "auth" || key == "password" || key == "pwd" || key == "apikey" ||
                    key == "key" || key == "clientsecret" || key == "secret" || key == "authorization")
                    return true;
            }
            return false;
        }

        public static ItemHyperlinksResponse Plan(ItemHyperlinksRequest request, List<ItemLink> before)
        {
            if (string.IsNullOrWhiteSpace(request?.MatchHandle) || before == null || before.Count > 100)
                throw new ArgumentException("Use a handle resolving to one item with at most 100 links.");
            if (before.Any(item => UnsafeAddress(item.Url)))
                throw new ArgumentException("Item contains an unsupported or sensitive URL. Link details withheld.");
            var response = new ItemHyperlinksResponse { Before = before, Proposed = new List<ItemLink>(before) };
            bool edit = request.Operation == "edit";
            if (!edit && (request.Index != -1 || !string.IsNullOrEmpty(request.ExpectedName) || !string.IsNullOrEmpty(request.ExpectedUrl)))
                throw new ArgumentException("Only edit accepts index and expected values.");
            if (request.Operation == "list")
            {
                if (request.Apply || !string.IsNullOrEmpty(request.Name) || !string.IsNullOrEmpty(request.Url))
                    throw new ArgumentException("List does not accept changes.");
                return response;
            }
            if (!edit && (request.Operation != "add" || before.Count == 100))
                throw new ArgumentException("Choose list, add or edit. At most 100 links allowed.");
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 256 || request.Name.Any(char.IsControl))
                throw new ArgumentException("Supply a link name up to 256 characters.");
            var address = request.Url;
            if (UnsafeAddress(address) ||
                !Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
                (uri.Scheme != "https" && uri.Scheme != "http" && uri.Scheme != "file") || !string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("Supply a well-formed absolute HTTP, HTTPS or file URI without credentials.");
            if (edit && (request.Index < 0 || request.Index >= before.Count ||
                before[request.Index].Name != request.ExpectedName || before[request.Index].Url != request.ExpectedUrl))
                throw new ArgumentException("Expected link at index does not match. List links again.");
            if (before.Where((item, i) => i != request.Index).Any(item =>
                string.Equals(item.Name, request.Name, StringComparison.OrdinalIgnoreCase) ||
                (Uri.TryCreate(item.Url, UriKind.Absolute, out var other) && uri.AbsoluteUri == other.AbsoluteUri)))
                throw new ArgumentException("Duplicate name or URL.");
            var link = new ItemLink { Name = request.Name, Url = address };
            if (edit) response.Proposed[request.Index] = link;
            else response.Proposed.Add(link);
            return response;
        }

        public static void Verify(List<ItemLink> expected, List<ItemLink> actual)
        {
            if (actual == null || actual.Count != expected.Count ||
                expected.Where((item, i) => item.Name != actual[i].Name || item.Url != actual[i].Url).Any())
                throw new InvalidOperationException("Link readback mismatch.");
        }
    }
}
