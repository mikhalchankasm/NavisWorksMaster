using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public sealed class BcfImportViewpointPlan
    {
        public Guid TopicGuid { get; set; }
        public string Name { get; set; }
        public string Title { get; set; }
        public string TopicStatus { get; set; }
        public string ClashStatus { get; set; }
        public SavedViewpointTransferCamera Camera { get; set; }
        public BoundingBoxInfo SectionBox { get; set; }
        public List<string> CommentLines { get; set; } = new List<string>();
    }

    public sealed class BcfImportPlan
    {
        public List<BcfImportViewpointPlan> Viewpoints { get; set; } = new List<BcfImportViewpointPlan>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class BcfImportPlanner
    {
        public static BcfImportPlan Plan(BcfDocument document, double metresPerModelUnit)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (double.IsNaN(metresPerModelUnit) || double.IsInfinity(metresPerModelUnit) || metresPerModelUnit <= 0)
                throw new ArgumentOutOfRangeException(nameof(metresPerModelUnit));

            var plan = new BcfImportPlan();
            if (document.Topics == null) return plan;
            foreach (var topic in document.Topics)
            {
                if (topic == null) continue;
                var item = new BcfImportViewpointPlan
                {
                    TopicGuid = topic.Guid,
                    Title = topic.Title ?? string.Empty,
                    TopicStatus = topic.TopicStatus,
                    Name = (plan.Viewpoints.Count + 1).ToString("000", CultureInfo.InvariantCulture) + " " + CleanTitle(topic.Title),
                };
                item.ClashStatus = MapStatus(item, plan.Warnings);
                AddView(topic.Viewpoint, metresPerModelUnit, item, plan.Warnings);
                AddComments(topic, item.CommentLines);
                plan.Viewpoints.Add(item);
            }
            return plan;
        }

        private static string CleanTitle(string title)
        {
            var cleaned = new StringBuilder(120);
            title = title ?? string.Empty;
            for (int i = 0; i < title.Length && cleaned.Length < 120; i++)
            {
                char character = title[i];
                if (character < 0x20 || character == 0x7f) continue;
                if (char.IsHighSurrogate(character) && !char.IsSurrogatePair(title, i)) continue;
                if (char.IsLowSurrogate(character) && (i == 0 || !char.IsHighSurrogate(title[i - 1]))) continue;
                char next = character == '/' || character == '\\' ? '-' : character;
                if (cleaned.Length == 0 && char.IsWhiteSpace(next)) continue;
                if (next == ' ' && cleaned.Length > 0 && cleaned[cleaned.Length - 1] == ' ') continue;
                cleaned.Append(next);
            }
            if (cleaned.Length > 0 && char.IsHighSurrogate(cleaned[cleaned.Length - 1])) cleaned.Length--;
            string result = cleaned.ToString().Trim();
            if (result.Length == 0) return "Topic";
            return result;
        }

        private static string MapStatus(BcfImportViewpointPlan item, List<string> warnings)
        {
            string status = (item.TopicStatus ?? string.Empty).Trim().Replace(" ", string.Empty).ToUpperInvariant();
            switch (status)
            {
                case "": return null;
                case "NEW": return "New";
                case "ACTIVE":
                case "OPEN":
                case "INPROGRESS":
                case "REOPENED": return "Active";
                case "REVIEWED": return "Reviewed";
                case "APPROVED": return "Approved";
                case "RESOLVED":
                case "CLOSED":
                case "DONE":
                case "FIXED": return "Resolved";
                default:
                    warnings.Add(item.Title + ": Unknown topic status '" + item.TopicStatus + "'.");
                    return null;
            }
        }

        private static void AddView(BcfViewpoint viewpoint, double factor, BcfImportViewpointPlan item, List<string> warnings)
        {
            if (viewpoint == null || (viewpoint.PerspectiveCamera == null && viewpoint.OrthogonalCamera == null)) return;
            try
            {
                var view = BcfViewpointConversion.FromBcf(viewpoint, factor);
                item.Camera = view.Camera;
                item.SectionBox = view.SectionBox;
                if (viewpoint.ClippingPlanes != null && viewpoint.ClippingPlanes.Count > 0 && item.SectionBox == null)
                    warnings.Add(item.Title + ": clipping planes not imported (only a six-plane axis-aligned box is supported).");
            }
            catch (ArgumentException exception)
            {
                warnings.Add(item.Title + ": " + exception.Message);
            }
        }

        private static void AddComments(BcfTopic topic, List<string> lines)
        {
            if (!string.IsNullOrEmpty(topic.Description)) lines.Add(topic.Description);
            if (topic.Comments == null) return;
            foreach (var comment in topic.Comments)
            {
                if (comment == null) continue;
                string author = string.IsNullOrEmpty(comment.Author) ? "unknown" : comment.Author;
                string date = comment.Date == default(DateTimeOffset) ? string.Empty
                    : " (" + comment.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + ")";
                lines.Add(author + date + ": " + comment.Text);
            }
        }
    }
}
