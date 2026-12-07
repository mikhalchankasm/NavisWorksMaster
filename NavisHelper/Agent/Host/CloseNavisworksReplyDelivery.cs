using System;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Host
{
    internal static class CloseNavisworksReplyDelivery
    {
        internal static bool IsCommittedClose(object payload)
        {
            return payload is CloseNavisworksResponse response && response.ExitScheduled;
        }

        internal static void Deliver(Action writeReply, Action drainReply, Action scheduleExit)
        {
            try
            {
                writeReply();
                drainReply();
            }
            finally
            {
                // Close preparation already succeeded; a disconnected client cannot undo it.
                scheduleExit();
            }
        }
    }
}
