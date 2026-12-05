using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal static class ClashSavedViewpointCreationService
    {
        public static ClashSavedViewpointTarget ResolveTargetFolder(Document document, string folderPath, out string warning)
        {
            warning = string.Empty;
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            GroupItem targetFolder;
            if (!DocumentCommandService.TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, true, out targetFolder, out _, out _))
            {
                warning = "Target Saved Viewpoints folder could not be created; using root.";
                return new ClashSavedViewpointTarget
                {
                    Folder = document.SavedViewpoints.RootItem,
                    FolderPath = string.Empty,
                };
            }

            return new ClashSavedViewpointTarget
            {
                Folder = targetFolder,
                FolderPath = folderPath ?? string.Empty,
            };
        }

        public static ClashSavedViewpointCreationResult SaveResetViewpoint(Document document, ClashSavedViewpointTarget target)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (target == null || target.Folder == null)
                return new ClashSavedViewpointCreationResult();

            var resetName = MakeUniqueSavedItemName(target, "0000 Базовый вид");
            SectionBoxHelper.Disable();
            SavedViewpointAppearanceHelper.SaveCurrentResetViewpointAtStart(document, target.Folder, target.FolderPath, resetName);
            target.ReserveName(resetName);
            RefreshTargetFolder(document, target);
            return new ClashSavedViewpointCreationResult
            {
                ViewpointName = resetName,
                ViewpointPath = BuildViewpointPath(target.FolderPath, resetName),
                Created = true,
            };
        }

        public static ClashSavedViewpointCreationResult SaveCurrentViewpointWithAppearance(Document document, ClashSavedViewpointTarget target, string baseName)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (target == null || target.Folder == null)
                return new ClashSavedViewpointCreationResult();

            var viewpointName = MakeUniqueSavedItemName(target, baseName);
            SavedViewpointAppearanceHelper.SaveCurrentViewWithAppearanceOverrides(document, target.Folder, target.FolderPath, viewpointName);
            target.ReserveName(viewpointName);
            return new ClashSavedViewpointCreationResult
            {
                ViewpointName = viewpointName,
                ViewpointPath = BuildViewpointPath(target.FolderPath, viewpointName),
                Created = true,
            };
        }

        private static void RefreshTargetFolder(Document document, ClashSavedViewpointTarget target)
        {
            if (document == null || target == null)
                return;

            if (string.IsNullOrEmpty(target.FolderPath))
            {
                target.Folder = document.SavedViewpoints.RootItem;
                return;
            }

            GroupItem refreshedFolder;
            if (DocumentCommandService.TryResolveSavedViewpointFolder(
                document.SavedViewpoints,
                target.FolderPath,
                false,
                out refreshedFolder,
                out _,
                out _))
            {
                target.Folder = refreshedFolder;
            }
        }

        private static string MakeUniqueSavedItemName(ClashSavedViewpointTarget target, string baseName)
        {
            // One read of the folder per batch instead of a full Children scan per candidate.
            var existingNames = target.GetExistingNames();
            var name = string.IsNullOrWhiteSpace(baseName) ? "Clash" : baseName;
            if (!existingNames.Contains(name))
                return name;

            for (var i = 2; i < 10000; i++)
            {
                var candidate = name + " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
                if (!existingNames.Contains(candidate))
                    return candidate;
            }

            return name + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static string BuildViewpointPath(string folderPath, string viewpointName)
        {
            return string.IsNullOrWhiteSpace(folderPath)
                ? viewpointName ?? string.Empty
                : folderPath + "/" + (viewpointName ?? string.Empty);
        }
    }

    internal sealed class ClashSavedViewpointTarget
    {
        private HashSet<string> _existingNames;
        private string _existingNamesFolderPath;

        public GroupItem Folder { get; set; }
        public string FolderPath { get; set; }

        // Names of the folder's direct children, read once per batch on first use and kept
        // current through ReserveName, because only this batch inserts into the folder.
        // Folder is re-resolved (fresh wrapper) after the reset save, so the cache is tied to
        // FolderPath and re-read if the target is pointed at another folder.
        internal HashSet<string> GetExistingNames()
        {
            var folderPath = FolderPath ?? string.Empty;
            if (_existingNames != null && string.Equals(_existingNamesFolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
                return _existingNames;

            _existingNamesFolderPath = folderPath;
            _existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Folder != null && Folder.Children != null)
            {
                foreach (var item in Folder.Children.OfType<SavedItem>())
                    _existingNames.Add(item.DisplayName ?? string.Empty);
            }

            return _existingNames;
        }

        internal void ReserveName(string name)
        {
            if (!string.IsNullOrEmpty(name))
                GetExistingNames().Add(name);
        }
    }

    internal sealed class ClashSavedViewpointCreationResult
    {
        public string ViewpointName { get; set; }
        public string ViewpointPath { get; set; }
        public bool Created { get; set; }
    }
}
