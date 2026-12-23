using System;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal static class RequiredItemsService
    {
        public static RequiredItemsResponse Execute(Document document, RequiredItemsRequest request)
        {
            var selection = document.CurrentSelection.SelectedItems;
            var count = selection.Count;
            bool writing = false;

            void Apply(Action write)
            {
                writing = true;
                using (var transaction = document.BeginTransaction("NavisHelper MCP required_items"))
                {
                    if (HostRequestDeadline.Current?.ShouldStop == true)
                        throw new OperationCanceledException();
                    write();
                    transaction.Commit();
                }
            }

            try
            {
                return RequiredItemsCommand.Execute(request, count, () => HostRequestDeadline.Current?.ShouldStop == true,
                    required => Apply(() => document.Models.SetRequired(selection, required)),
                    () => Apply(document.Models.ResetAllRequired));
            }
            catch (ArgumentException ex) when (!writing)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }
            catch (InvalidOperationException ex) when (!writing)
            {
                throw new AgentCommandException(ErrorCodes.NoSelection, ex.Message);
            }
        }
    }
}
