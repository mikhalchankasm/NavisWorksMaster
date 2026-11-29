using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ModelRootCandidate
    {
        public string RootName { get; set; }
        public string SourceFile { get; set; }
        // Navisworks also accepts Model.FileName as an exact source selector.
        public string FileName { get; set; }
        public List<string> ChildNames { get; set; } = new List<string>();
        // Reading child names costs one native call per child, so the plugin fills them on first use:
        // a lookup in the recorded model never reads the other models' children.
        public Func<List<string>> LoadChildNames { get; set; }

        internal List<string> Children()
        {
            if (LoadChildNames != null)
            {
                ChildNames = LoadChildNames() ?? new List<string>();
                LoadChildNames = null;
            }
            return ChildNames;
        }
    }

    public enum ModelRootChildMatchKind { Child, Root, NotFound, Ambiguous }

    public sealed class ModelRootChildMatch
    {
        public ModelRootChildMatchKind Kind { get; set; }
        public int ModelIndex { get; set; } = -1;
        public int ChildIndex { get; set; } = -1;
    }

    public static class ModelRootChildLocator
    {
        public static bool IsDocumentRoot(string rootName, string documentFileName)
        {
            return !string.IsNullOrWhiteSpace(rootName) && !string.IsNullOrWhiteSpace(documentFileName) &&
                   SameName(rootName, Path.GetFileName(documentFileName.Trim()));
        }

        public static ModelRootChildMatch Locate(IList<ModelRootCandidate> models, string rootName, string sourceFile, string childName)
        {
            if (models == null)
                throw new ArgumentNullException(nameof(models));
            if (string.IsNullOrWhiteSpace(childName))
                return new ModelRootChildMatch { Kind = ModelRootChildMatchKind.NotFound };
            // With no recorded model, children and model roots are searched together, so a file loaded as a
            // model root and a same-named child of another model refuse as ambiguous.
            var recorded = !string.IsNullOrWhiteSpace(rootName) || !string.IsNullOrWhiteSpace(sourceFile);
            if (!recorded)
                return Find(models, null, childName, true);
            // The recorded model, when it is here, is the only place to look: a recorded model without the
            // child is a miss, and two models that fit the record (same file name in two folders) refuse as
            // ambiguous, as model-root references always have. Other models are searched only when the
            // recorded one is absent (another revision, or an NWF where the file is a model root).
            var recordedModels = RecordedModels(models, rootName, sourceFile);
            if (recordedModels.Count > 1)
                return new ModelRootChildMatch { Kind = ModelRootChildMatchKind.Ambiguous };
            if (recordedModels.Count == 1)
                return Find(models, recordedModels, childName, false);
            return Find(models, null, childName, true);
        }

        private static List<int> RecordedModels(IList<ModelRootCandidate> models, string rootName, string sourceFile)
        {
            var matched = Enumerable.Range(0, models.Count)
                .Where(index => models[index] != null && MatchesRoot(models[index], rootName, sourceFile))
                .ToList();
            if (matched.Count <= 1 || string.IsNullOrWhiteSpace(sourceFile))
                return matched;
            // Several models fit by file name; an exact path match decides, otherwise all stay (ambiguous).
            var exact = matched.Where(index =>
                string.Equals((models[index].SourceFile ?? string.Empty).Trim(), sourceFile.Trim(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals((models[index].FileName ?? string.Empty).Trim(), sourceFile.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            return exact.Count == 1 ? exact : matched;
        }

        private static ModelRootChildMatch Find(IList<ModelRootCandidate> models, IList<int> only, string childName, bool fallback)
        {
            ModelRootChildMatch result = null;
            for (var modelIndex = 0; modelIndex < models.Count; modelIndex++)
            {
                var model = models[modelIndex];
                if (model == null || (only != null && !only.Contains(modelIndex)))
                    continue;
                var children = model.Children();
                for (var childIndex = 0; children != null && childIndex < children.Count; childIndex++)
                {
                    if (!SameName(children[childIndex], childName))
                        continue;
                    if (result != null)
                        return new ModelRootChildMatch { Kind = ModelRootChildMatchKind.Ambiguous };
                    result = new ModelRootChildMatch { Kind = ModelRootChildMatchKind.Child, ModelIndex = modelIndex, ChildIndex = childIndex };
                }
                if (fallback && (SameName(model.RootName, childName) || SameName(FileNameOf(model.SourceFile), childName) ||
                                 SameName(FileNameOf(model.FileName), childName)))
                {
                    if (result != null)
                        return new ModelRootChildMatch { Kind = ModelRootChildMatchKind.Ambiguous };
                    result = new ModelRootChildMatch { Kind = ModelRootChildMatchKind.Root, ModelIndex = modelIndex };
                }
            }
            return result ?? new ModelRootChildMatch { Kind = ModelRootChildMatchKind.NotFound };
        }

        private static bool MatchesRoot(ModelRootCandidate model, string rootName, string sourceFile)
        {
            return (string.IsNullOrWhiteSpace(rootName) || string.Equals(model.RootName, rootName.Trim(), StringComparison.OrdinalIgnoreCase)) &&
                   (string.IsNullOrWhiteSpace(sourceFile) ||
                    string.Equals(model.SourceFile, sourceFile.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(model.FileName, sourceFile.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(model.SourceFile), Path.GetFileName(sourceFile.Trim()), StringComparison.OrdinalIgnoreCase));
        }

        private static string FileNameOf(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFileName(path.Trim());
        }

        public static bool HasConflictingModelPathSelectors(SelectionSetReference reference)
        {
            if (reference == null || string.IsNullOrWhiteSpace(reference.ModelPath))
                return false;
            return !string.IsNullOrWhiteSpace(reference.ItemId) ||
                   !string.IsNullOrWhiteSpace(reference.Path) ||
                   !string.IsNullOrWhiteSpace(reference.Name) ||
                   !string.IsNullOrWhiteSpace(reference.RootName) ||
                   !string.IsNullOrWhiteSpace(reference.SourceFile) ||
                   !string.IsNullOrWhiteSpace(reference.ChildName) ||
                   reference.Occurrence.HasValue;
        }

        public static string BuildChildMatchHint(IList<ModelRootCandidate> models, string requestedRootName)
        {
            if (models == null || string.IsNullOrWhiteSpace(requestedRootName))
                return string.Empty;
            var requested = requestedRootName.Trim();
            if (models.Any(model => model != null && SameName(model.RootName, requested)))
                return string.Empty;

            var hits = new List<Tuple<string, string>>();
            foreach (var model in models)
            {
                if (model == null || string.IsNullOrWhiteSpace(model.RootName))
                    continue;
                var children = model.Children();
                if (children == null)
                    continue;
                for (var i = 0; i < children.Count; i++)
                {
                    if (!SameName(children[i], requested))
                        continue;
                    hits.Add(Tuple.Create(model.RootName.Trim(), children[i].Trim()));
                    break;
                }
            }

            if (hits.Count == 0)
                return string.Empty;
            if (hits.Count == 1)
            {
                var root = hits[0].Item1;
                var child = hits[0].Item2;
                return " '" + requested + "' is a child under model root '" + root + "': pass modelPath='" +
                       root + " / " + child + "' (or rootName='" + root + "' with childName='" + child + "').";
            }

            var examples = string.Join(", ", hits.Take(3).Select(hit => "'" + hit.Item1 + " / " + hit.Item2 + "'"));
            return " '" + requested + "' appears as a child under multiple model roots (" + examples +
                   "): pass an exact modelPath (or rootName with childName).";
        }

        private static bool SameName(string left, string right)
        {
            return !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
                   string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
