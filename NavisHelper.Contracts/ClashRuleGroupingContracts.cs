using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ClashRuleStatusAction
    {
        public string NamePattern { get; set; }
        public string MatchTarget { get; set; }
        public string Status { get; set; }
        public string Comment { get; set; }
        public string AssignedTo { get; set; }
        public bool? ExcludeFromGrouping { get; set; }
    }

    public sealed class ClashGroupByRulesRequest
    {
        public string TestName { get; set; }
        public List<string> TestNames { get; set; } = new List<string>();
        public List<string> StatusFilters { get; set; } = new List<string>();
        public bool? IncludeAllStatuses { get; set; }
        public bool? IncludeIgnored { get; set; }
        public bool? UngroupedOnly { get; set; }
        public double? AlwaysMergeDistanceMm { get; set; }
        public double? SharedElementMergeDistanceMm { get; set; }
        public bool? MergeSamePairAnyDistance { get; set; }
        public bool? MergeSameCompactElementAnyDistance { get; set; }
        public List<string> CompactElementPatterns { get; set; } = new List<string>();
        public List<string> ExcludeCompactElementPatterns { get; set; } = new List<string>();
        public List<string> StripElementNameSuffixes { get; set; } = new List<string>();
        public string InsulationDuplicateAction { get; set; }
        public List<string> ExcludeNameContains { get; set; } = new List<string>();
        public string DuplicateStatus { get; set; }
        public string DuplicateComment { get; set; }
        public string SortBy { get; set; }
        public string GroupNameTemplate { get; set; }
        public int? StartIndex { get; set; }
        public int? MinGroupSize { get; set; }
        public List<ClashRuleStatusAction> StatusRules { get; set; } = new List<ClashRuleStatusAction>();
        public int? MaxResults { get; set; }
        public int? PreviewLimit { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class ClashRulePlannedGroup
    {
        public int Index { get; set; }
        public string TestName { get; set; }
        public string GroupName { get; set; }
        public int ClashCount { get; set; }
        public double? MaxDepthMm { get; set; }
        public string PrimaryItem1 { get; set; }
        public string PrimaryItem2 { get; set; }
        public Point3Info Centroid { get; set; }
        public int StatusRuleHitCount { get; set; }
        public List<string> SampleResultNames { get; set; } = new List<string>();
    }

    public sealed class ClashGroupByRulesResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public string Message { get; set; }
        public int MatchedTestCount { get; set; }
        public int ExaminedResultCount { get; set; }
        public int GroupedResultCount { get; set; }
        public int SingletonsSkippedCount { get; set; }
        public int PlannedGroupCount { get; set; }
        public int CreatedGroupCount { get; set; }
        public int MovedResultCount { get; set; }
        public int StatusRuleHitCount { get; set; }
        public int StatusUpdatedCount { get; set; }
        public int DeduplicatedCount { get; set; }
        public int ExcludedByNameCount { get; set; }
        public bool ResultsTruncated { get; set; }
        public bool GroupsTruncated { get; set; }
        public List<ClashRulePlannedGroup> Groups { get; set; } = new List<ClashRulePlannedGroup>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ClashRuleInputRow
    {
        public int Index { get; set; }
        public string TestName { get; set; }
        public string ResultName { get; set; }
        public string Status { get; set; }
        public string GroupPath { get; set; }
        public string Item1Name { get; set; }
        public string Item2Name { get; set; }
        public string Item1Path { get; set; }
        public string Item2Path { get; set; }
        public double? XMm { get; set; }
        public double? YMm { get; set; }
        public double? ZMm { get; set; }
        public double? DistanceMm { get; set; }
    }

    public sealed class ClashRulePlanGroupInternal
    {
        public int SequenceIndex { get; set; }
        public string TestName { get; set; }
        public string GroupName { get; set; }
        public List<int> RowIndices { get; } = new List<int>();
        public double? MaxDepthMm { get; set; }
        public string PrimaryItem1 { get; set; }
        public string PrimaryItem2 { get; set; }
        public Point3Info Centroid { get; set; }
        public int StatusRuleHitCount { get; set; }
    }

    public sealed class ClashRuleStatusAssignment
    {
        public int RowIndex { get; set; }
        public string Status { get; set; }
        public string Comment { get; set; }
        public string AssignedTo { get; set; }
        public bool ExcludeFromGrouping { get; set; }
    }

    public sealed class ClashRuleTestPlan
    {
        public List<ClashRulePlanGroupInternal> Groups { get; } = new List<ClashRulePlanGroupInternal>();
        public List<ClashRuleStatusAssignment> StatusAssignments { get; } = new List<ClashRuleStatusAssignment>();
        public int SingletonsSkippedCount { get; set; }
        public int DeduplicatedCount { get; set; }
        public int ExcludedByNameCount { get; set; }
    }
}
