using System;

namespace NavisHelper.Core
{
    internal static class PanelCleanupGuard
    {
        public static void Run(
            Action action,
            string operationName,
            string logCategory,
            Action<string, string> warn = null)
        {
            if (action == null)
                return;

            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (ex is OutOfMemoryException || ex is StackOverflowException)
                    throw;

                var message = "Failed to " + operationName + ": " + ex.Message;
                if (warn != null)
                    warn(message, logCategory);
                else
                    Logger.Warn(message, logCategory);
            }
        }

        public static void Dispose(
            IDisposable resource,
            string resourceName,
            string logCategory,
            Action<string, string> warn = null)
        {
            if (resource == null)
                return;

            Run(resource.Dispose, "dispose " + resourceName, logCategory, warn);
        }
    }
}
