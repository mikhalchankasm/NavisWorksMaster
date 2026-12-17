using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class CustomPropertiesSetRequest
    {
        public List<CustomPropertiesSetRow> Rows { get; set; }
        public string KeyCategory { get; set; }
        public string KeyProperty { get; set; }
        public bool Apply { get; set; }
    }
    public sealed class CustomPropertiesSetRow
    {
        public string Key { get; set; }
        public string Tab { get; set; }
        public string Property { get; set; }
        public string Value { get; set; }
    }
    public sealed class CustomPropertiesSetResponse
    {
        public bool CanApply { get; set; }
        public bool Applied { get; set; }
        public int UniqueTargets { get; set; }
        public int CreatedTabs { get; set; }
        public int UpdatedTabs { get; set; }
        public int UnchangedTabs { get; set; }
        public int AttemptedTabs { get; set; }
        public int WrittenTabs { get; set; }
        public int VerifiedTabs { get; set; }
        public int DiagnosticCount { get; set; }
        public List<CustomPropertiesSetDiagnostic> Diagnostics { get; set; } = new List<CustomPropertiesSetDiagnostic>();
    }
    public sealed class CustomPropertiesSetDiagnostic
    {
        public string Code { get; set; }
        public int RecordCount { get; set; }
        public List<int> RecordNumbers { get; set; }
    }
}
