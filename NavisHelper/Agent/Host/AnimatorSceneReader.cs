using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Interop;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;

namespace NavisHelper.Agent.Host
{
    internal static class AnimatorSceneReader
    {
        private static readonly HashSet<string> Issued = new HashSet<string>(StringComparer.Ordinal);
        private static Func<bool> _binding;
        private static string _scope = Guid.NewGuid().ToString("N");
        internal static AnimatorScenesResponse List(Document document, AnimatorScenesRequest request)
        {
            if (document == null || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Animator requires an active document.");
            try
            {
                if (_binding == null || !_binding())
                {
                    Issued.Clear();
                    _scope = Guid.NewGuid().ToString("N");
                }
                var identity = ClashIsolationDocumentIdentity.Capture(document);
                var models = document.Models.RootItems.ToArray();
                _binding = () => !document.IsDisposed && ReferenceEquals(document, Application.ActiveDocument) &&
                    identity.Matches(document) && models.SequenceEqual(document.Models.RootItems);
                var result = AnimatorSceneQuery.List(request, () => Read(document));
                foreach (var row in result.Scenes) Issued.Add(row.SceneId);
                return result;
            }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
        }

        internal static SavedItem Resolve(Document document, string sceneId)
        {
            if (!ReferenceEquals(document, Application.ActiveDocument) || _binding == null || !_binding() || !Issued.Contains(sceneId))
                throw new ArgumentException("List Animator scenes in this host/document before playback.");
            var api = LcOpAnimatorInterface.GetAnimatorInterface();
            if (api == null) throw new NotSupportedException();
            using (var paths = new LcOpElementItemPathVector())
            {
                api.DescribeAvailableAnimations(paths, (uint)LcOpAnimatorInterfaceAnimationChoice.eDESCRIBE_ANIM_SCENE);
                if (paths.Size() > 1000) throw new InvalidDataException();
                for (var i = 0; i < paths.Size(); i++)
                {
                    AnimatorSceneQuery.CheckDeadline();
                    using (var path = paths.ItemAt(i))
                        if (string.Equals(sceneId, Identity(path, i), StringComparison.Ordinal))
                            return document.ResolveReference(path) ?? throw new InvalidDataException();
                }
            }
            throw new ArgumentException("Animator scene identity is stale; list scenes again.");
        }

        private static List<AnimatorSceneRow> Read(Document document)
        {
            AnimatorSceneQuery.CheckDeadline();
            var api = LcOpAnimatorInterface.GetAnimatorInterface();
            if (api == null) throw new NotSupportedException();
            var rows = new List<AnimatorSceneRow>();
            var items = new IList<SavedItem>[4];
            var flags = new[] { LcOpAnimatorInterfaceAnimationChoice.eDESCRIBE_ANIM_SCENE, LcOpAnimatorInterfaceAnimationChoice.eDESCRIBE_ANIM_SELECTION_AN,
                LcOpAnimatorInterfaceAnimationChoice.eDESCRIBE_ANIM_CAMERA_AN, LcOpAnimatorInterfaceAnimationChoice.eDESCRIBE_ANIM_SECTION_AN };
            for (var kind = 0; kind < flags.Length; kind++)
            {
                items[kind] = new List<SavedItem>();
                using (var paths = new LcOpElementItemPathVector())
                {
                    api.DescribeAvailableAnimations(paths, (uint)flags[kind]);
                    if (paths.Size() > (kind == 0 ? 1000 : 10000)) throw new InvalidDataException();
                    for (var i = 0; i < paths.Size(); i++)
                    {
                        AnimatorSceneQuery.CheckDeadline();
                        using (var path = paths.ItemAt(i))
                        {
                            var item = document.ResolveReference(path);
                            if (item == null) throw new InvalidDataException();
                            items[kind].Add(item);
                            if (kind == 0)
                            {
                                string name;
                                if (!api.GetDisplayName(path, out name) || string.IsNullOrEmpty(name)) name = item.DisplayName;
                                rows.Add(new AnimatorSceneRow { Name = name, SceneId = Identity(path, i) });
                            }
                        }
                    }
                }
            }
            AnimatorSceneSnapshot.Read(items[0], new[] { items[1], items[2], items[3] }, rows,
                item => item.Parent, item => (item as GroupItem)?.Children, item => item is FolderItem);
            Issued.IntersectWith(rows.Select(row => row.SceneId));
            return rows;
        }

        internal static string Identity(SavedItemReference path, int index)
        {
            var part = path.DocumentPartId;
            var id = path.SavedItemId;
            if (part == null || id == null || part.Length > 4096 || id.Length > 4096) throw new InvalidDataException();
            var value = _scope + ":" + part.Length.ToString(CultureInfo.InvariantCulture) + ":" + part + id + ":" + index.ToString(CultureInfo.InvariantCulture);
            using (var hash = SHA256.Create())
                return "REF:" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
        }
    }
}
