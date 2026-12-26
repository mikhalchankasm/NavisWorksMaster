using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;

namespace NavisHelper.Agent.Host
{
    internal static class TimelinerSimulationHandler
    {
        internal static TimelinerSimulationResponse Execute(Document document, TimelinerSimulationRequest request)
        {
            throw new AgentCommandException(ErrorCodes.CommandFailed, "Native TimeLiner animation simulation requires Navisworks 2026 or 2027.");
        }
    }
    internal static class TimelinerAnimationHandler
    {
        internal static TimelinerAnimationResponse Execute(Document document, TimelinerAnimationRequest request)
        {
            return new TimelinerAnimationResponse { Reason = "TimeLiner animation binding requires Navisworks Manage 2026 or 2027." };
        }
    }
    // Included instead of the native writer in SDK targets without the Animator assembly.
    internal static class AnimatorCreateHandler
    {
        internal static AnimatorCreateResponse Execute(Document document, AnimatorCreateRequest request)
        {
            throw new AgentCommandException(ErrorCodes.CommandFailed, "animator_create_scene requires Navisworks 2026 or 2027.");
        }
    }
    internal static class AnimatorPlayHandler
    {
        internal static AnimatorPlayResponse Execute(Document document, AnimatorPlayRequest request)
        {
            throw new AgentCommandException(ErrorCodes.CommandFailed, "animator_play_scene requires Navisworks 2026 or 2027.");
        }
    }
}
