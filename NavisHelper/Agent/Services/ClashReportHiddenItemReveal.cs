using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal static class ClashReportHiddenItemReveal
    {
        public static ModelItemCollection Reveal(Document document, IEnumerable<ClashResult> results)
        {
            if (document == null || results == null)
                return null;

            var revealed = new ModelItemCollection();
            var visited = new HashSet<ModelItem>();
            foreach (var result in results)
            {
                if (result == null)
                    continue;

                foreach (var endpoint in new[] { result.Item1, result.Item2 })
                {
                    for (var item = endpoint; item != null; item = item.Parent)
                    {
                        if (!visited.Add(item))
                            break;
                        try
                        {
                            if (item.IsHidden)
                                revealed.Add(item);
                        }
                        catch (InvalidOperationException)
                        {
                            // Detached items have no readable hidden flag.
                        }
                    }
                }
            }

            if (revealed.Count == 0)
                return null;

            document.Models.SetHidden(revealed, false);
            return revealed;
        }

        // Returns false when the revealed items could not be hidden again; the caller reports it.
        public static bool Restore(Document document, ModelItemCollection revealed)
        {
            try
            {
                if (document == null || revealed == null || revealed.Count == 0)
                    return true;

                document.Models.SetHidden(revealed, true);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not restore hidden clash items after report artifacts: " + ex.Message, "ClashMcp");
                return false;
            }
        }
    }
}
