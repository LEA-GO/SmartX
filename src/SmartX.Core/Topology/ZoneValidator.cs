using SmartX.Core.Telemetry;

namespace SmartX.Core.Topology;

// Recursively checks a deployment tree, confirming that each device sits correctly inside its
// Facility / Zone / Sub-Zone hierarchy.
public static class ZoneValidator
{
    // Depth limit for the walk. Well beyond any real hierarchy, but low enough that a malformed
    // tree produces a report instead of a StackOverflowException, which cannot be caught.
    public const int DefaultMaxDepth = 32;

    public static ValidationReport Validate(DeploymentNode root, int maxDepth = DefaultMaxDepth)
    {
        ArgumentNullException.ThrowIfNull(root);

        var context = new WalkContext(maxDepth > 0 ? maxDepth : DefaultMaxDepth);
        Walk(root, depth: 1, context);

        return new ValidationReport(
            context.Issues,
            context.NodeCount,
            context.MaxDepthReached,
            context.DeviceCount);
    }

    private static void Walk(DeploymentNode node, int depth, WalkContext context)
    {
        context.NodeCount++;
        context.MaxDepthReached = Math.Max(context.MaxDepthReached, depth);
        context.Enter(node);

        try
        {
            CheckElement(node, context);

            // Base case: a leaf has no children, so the recursion stops here.
            if (node.IsLeaf)
            {
                CheckLeaf(node, context);
                return;
            }

            // Checked before descending so the over-deep frame is never created.
            if (depth >= context.MaxDepth)
            {
                context.Report(
                    ValidationSeverity.Error,
                    "DEPTH_EXCEEDED",
                    context.CurrentPath,
                    $"Hierarchy is deeper than the {context.MaxDepth} tier limit, so this branch was not followed.");
                return;
            }

            foreach (DeploymentNode child in node.Children)
            {
                // Compared by reference, so a repeated element is a real cycle rather
                // than two different elements that happen to share an id.
                if (context.IsAncestor(child))
                {
                    context.Report(
                        ValidationSeverity.Error,
                        "CYCLE",
                        context.CurrentPath,
                        $"'{child.Name}' contains itself, so the profile is not a tree.");
                    continue;
                }

                Walk(child, depth + 1, context);
            }
        }
        finally
        {
            context.Exit(node);
        }
    }

    private static void CheckElement(DeploymentNode node, WalkContext context)
    {
        if (!context.TryRegisterId(node.Id))
        {
            context.Report(
                ValidationSeverity.Error,
                "DUPLICATE_ID",
                context.CurrentPath,
                $"Identifier '{node.Id}' is used more than once.");
        }

        // Tiers ascend with depth, so containment order is a single comparison.
        if (context.ParentTier is { } parentTier && node.Tier <= parentTier)
        {
            context.Report(
                ValidationSeverity.Error,
                "TIER_INVERSION",
                context.CurrentPath,
                $"A {node.Tier} cannot sit inside a {parentTier}.");
        }
    }

    private static void CheckLeaf(DeploymentNode node, WalkContext context)
    {
        if (node.Tier != DeploymentTier.Node)
        {
            context.Report(
                ValidationSeverity.Warning,
                "EMPTY_CONTAINER",
                context.CurrentPath,
                $"'{node.Name}' has no devices in it.");
            return;
        }

        if (node.Device is not { } device || device.IsEmpty)
        {
            context.Report(
                ValidationSeverity.Error,
                "UNBOUND_NODE",
                context.CurrentPath,
                $"Node '{node.Name}' has no device assigned.");
            return;
        }

        context.DeviceCount++;

        if (!context.TryRegisterDevice(device))
        {
            context.Report(
                ValidationSeverity.Error,
                "DUPLICATE_DEVICE",
                context.CurrentPath,
                $"{device} is assigned in more than one place.");
        }
    }

    // State carried through the recursion.
    private sealed class WalkContext(int maxDepth)
    {
        private readonly List<ValidationIssue> _issues = [];
        private readonly List<string> _path = [];
        private readonly List<DeploymentTier> _tiers = [];
        private readonly HashSet<DeploymentNode> _ancestors = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<MacAddress> _devices = [];

        public int MaxDepth { get; } = maxDepth;

        public IReadOnlyList<ValidationIssue> Issues => _issues;

        public int NodeCount { get; set; }

        public int MaxDepthReached { get; set; }

        public int DeviceCount { get; set; }

        public DeploymentTier? ParentTier => _tiers.Count >= 2 ? _tiers[^2] : null;

        public string CurrentPath => _path.Count == 0 ? "(root)" : string.Join(" / ", _path);

        public void Enter(DeploymentNode node)
        {
            _path.Add(string.IsNullOrWhiteSpace(node.Name) ? "(unnamed)" : node.Name);
            _tiers.Add(node.Tier);
            _ancestors.Add(node);
        }

        public void Exit(DeploymentNode node)
        {
            _path.RemoveAt(_path.Count - 1);
            _tiers.RemoveAt(_tiers.Count - 1);
            _ancestors.Remove(node);
        }

        public bool IsAncestor(DeploymentNode node) => _ancestors.Contains(node);

        public bool TryRegisterId(string id) => _ids.Add(id);

        public bool TryRegisterDevice(MacAddress device) => _devices.Add(device);

        public void Report(ValidationSeverity severity, string code, string path, string message) =>
            _issues.Add(new ValidationIssue(severity, code, path, message));
    }
}
