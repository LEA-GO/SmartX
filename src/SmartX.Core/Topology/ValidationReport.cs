namespace SmartX.Core.Topology;

public enum ValidationSeverity
{
    Warning = 0,
    Error = 1,
}

// One problem found while walking a deployment tree. Path is a breadcrumb to the element,
// for example Facility A / Zone 1.
public sealed record ValidationIssue(
    ValidationSeverity Severity,
    string Code,
    string Path,
    string Message);

// The result of walking one deployment tree.
public sealed record ValidationReport(
    IReadOnlyList<ValidationIssue> Issues,
    int NodeCount,
    int MaxDepth,
    int DeviceCount)
{
    // Warnings do not make a tree invalid.
    public bool IsValid => ErrorCount == 0;

    public int ErrorCount => Issues.Count(issue => issue.Severity == ValidationSeverity.Error);

    public int WarningCount => Issues.Count(issue => issue.Severity == ValidationSeverity.Warning);
}
