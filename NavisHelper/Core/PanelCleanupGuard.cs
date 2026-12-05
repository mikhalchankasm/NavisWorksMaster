using System;

namespace NavisHelper.Core
{
    internal static class PanelCleanupGuard
    {
        public static bool Run(
            Action action,
            string operationName,
            string logCategory,
            Action<string, string> warn = null)
        {
            if (action == null)
                return true;

            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                if (ex is OutOfMemoryException || ex is StackOverflowException)
                    throw;

                try
                {
                    var message = "Failed to " + operationName + ": " + ex.Message + " [" + ex.GetType().Name + "]";
                    if (warn != null)
                        warn(message, logCategory);
                    else
                        Logger.Warn(message, logCategory);
                }
                catch (Exception logEx)
                {
                    if (logEx is OutOfMemoryException || logEx is StackOverflowException)
                        throw;
                }

                return false;
            }
        }

        public static bool Dispose(
            IDisposable resource,
            string resourceName,
            string logCategory,
            Action<string, string> warn = null)
        {
            if (resource == null)
                return true;

            return Run(resource.Dispose, "dispose " + resourceName, logCategory, warn);
        }
    }
}
