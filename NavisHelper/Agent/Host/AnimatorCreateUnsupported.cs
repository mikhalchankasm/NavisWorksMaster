using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;

namespace NavisHelper.Agent.Host
{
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
