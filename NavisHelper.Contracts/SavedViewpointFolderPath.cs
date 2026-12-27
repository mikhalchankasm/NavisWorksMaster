using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Folder names from the root down. A folder named after a clash test may hold a slash
    /// ("HVAC / Steel"), so a name is one segment and only a path typed by a user is split (#1188).
    /// </summary>
    public sealed class SavedViewpointFolderPath
    {
        private SavedViewpointFolderPath(IReadOnlyList<string> segments) => Segments = segments;

        public IReadOnlyList<string> Segments { get; }

        /// <summary>One folder directly under the root, whatever characters its name has.</summary>
        public static SavedViewpointFolderPath FromName(string name) =>
            new SavedViewpointFolderPath(string.IsNullOrEmpty(name) ? new string[0] : new[] { name });

        /// <summary>A path whose parts are separated by "/" or "\"; blank is the root.</summary>
        public static SavedViewpointFolderPath Parse(string path) =>
            new SavedViewpointFolderPath((path ?? string.Empty)
                .Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(segment => segment.Trim())
                .Where(segment => segment.Length > 0)
                .ToArray());

        public override string ToString() => string.Join("/", Segments);
    }
}
