using System;
using System.Threading;
using Autodesk.Navisworks.Api;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal static class ModelItemHierarchyHelper
    {
        private static int _disposeFailureLogged;

        internal static bool IsAncestorOrDescendant(ModelItem a, ModelItem b)
        {
            if (a == null || b == null || a.Equals(b))
                return false;

            return IsStrictAncestorOf(a, b) || IsStrictAncestorOf(b, a);
        }

        internal static bool IsAncestorOf(ModelItem ancestor, ModelItem item)
        {
            if (ancestor == null || item == null || ancestor.Equals(item))
                return false;

            return IsStrictAncestorOf(ancestor, item);
        }

        private static bool IsStrictAncestorOf(ModelItem ancestor, ModelItem item)
        {
            var current = item.Parent;
            while (current != null)
            {
                ModelItem next = null;
                try
                {
                    if (current.Equals(ancestor))
                        return true;

                    next = current.Parent;
                }
                finally
                {
                    DisposeQuietly(current);
                }

                current = next;
            }

            return false;
        }

        private static void DisposeQuietly(ModelItem item)
        {
            if (item == null)
                return;

            try
            {
                item.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Expected when a wrapper has already been disposed before walk cleanup runs.
            }
            catch (Exception ex)
            {
                // Log only the first unexpected failure per process so cleanup never masks the caller's result.
                if (Interlocked.Exchange(ref _disposeFailureLogged, 1) == 0)
                    Logger.Warn("Could not dispose walked ModelItem parent wrapper: " + ex.Message, "ModelItemHierarchy");
            }
        }
    }
}
