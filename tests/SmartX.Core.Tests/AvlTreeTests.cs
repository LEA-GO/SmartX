using SmartX.Core.Collections;

namespace SmartX.Core.Tests;

public class AvlTreeTests
{
    // An AVL tree of n nodes is never taller than this. Checking against the bound rather
    // than a fixed number proves the rebalancing works at every size, not just one.
    private static double MaxAvlHeight(int count) =>
        count == 0 ? 0 : (1.4405d * Math.Log2(count + 2)) - 0.3277d;

    private static AvlTree<int, string> TreeOf(IEnumerable<int> keys)
    {
        var tree = new AvlTree<int, string>();

        foreach (int key in keys)
        {
            tree.TryAdd(key, $"v{key}");
        }

        return tree;
    }

    [Fact]
    public void AnEmptyTreeHasNothingInIt()
    {
        var tree = new AvlTree<int, string>();

        Assert.True(tree.IsEmpty);
        Assert.Equal(0, tree.Count);
        Assert.Equal(0, tree.Height);
        Assert.Empty(tree.InOrder());
        Assert.Empty(tree.Range(0, 100));
        Assert.False(tree.TryMin(out _, out _));
        Assert.False(tree.TryMax(out _, out _));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(1_000)]
    [InlineData(10_000)]
    public void AscendingKeysStayBalanced(int count)
    {
        // Timestamps climb, so this is the order the tree actually sees. An unbalanced
        // binary search tree would reach a height of exactly count here.
        AvlTree<int, string> tree = TreeOf(Enumerable.Range(0, count));

        Assert.Equal(count, tree.Count);
        Assert.True(
            tree.Height <= MaxAvlHeight(count),
            $"height {tree.Height} exceeded the AVL bound {MaxAvlHeight(count):N2} for {count} keys");
    }

    [Fact]
    public void DescendingKeysStayBalanced()
    {
        AvlTree<int, string> tree = TreeOf(Enumerable.Range(0, 5_000).Reverse());

        Assert.Equal(5_000, tree.Count);
        Assert.True(tree.Height <= MaxAvlHeight(5_000));
    }

    [Fact]
    public void ShuffledKeysComeBackSorted()
    {
        var random = new Random(20260913);
        int[] keys = [.. Enumerable.Range(0, 2_000).OrderBy(_ => random.Next())];

        AvlTree<int, string> tree = TreeOf(keys);

        Assert.Equal(2_000, tree.Count);
        Assert.True(tree.Height <= MaxAvlHeight(2_000));
        Assert.Equal(Enumerable.Range(0, 2_000), tree.InOrder().Select(entry => entry.Key));
    }

    [Fact]
    public void AddingTheSameKeyTwiceIsRefused()
    {
        var tree = new AvlTree<int, string>();

        Assert.True(tree.TryAdd(5, "first"));
        Assert.False(tree.TryAdd(5, "second"));
        Assert.Equal(1, tree.Count);

        Assert.True(tree.TryGetValue(5, out string? held));
        Assert.Equal("first", held);
    }

    [Fact]
    public void LookupFindsWhatWasStoredAndMissesWhatWasNot()
    {
        AvlTree<int, string> tree = TreeOf([10, 20, 30, 40, 50]);

        Assert.True(tree.TryGetValue(30, out string? found));
        Assert.Equal("v30", found);
        Assert.True(tree.ContainsKey(10));
        Assert.False(tree.ContainsKey(35));
        Assert.False(tree.TryGetValue(35, out _));
    }

    [Fact]
    public void RangeReturnsOnlyTheKeysInsideTheBoundsInOrder()
    {
        AvlTree<int, string> tree = TreeOf(Enumerable.Range(0, 100));

        int[] inRange = [.. tree.Range(40, 60).Select(entry => entry.Key)];

        Assert.Equal(Enumerable.Range(40, 21), inRange);
    }

    [Fact]
    public void RangeIncludesBothBounds()
    {
        AvlTree<int, string> tree = TreeOf([1, 2, 3, 4, 5]);

        Assert.Equal([2, 3, 4], tree.Range(2, 4).Select(entry => entry.Key));
    }

    [Fact]
    public void RangeOverBoundsThatMatchNothingIsEmpty()
    {
        AvlTree<int, string> tree = TreeOf([10, 20, 30]);

        Assert.Empty(tree.Range(11, 19));
        Assert.Empty(tree.Range(31, 40));
        Assert.Empty(tree.Range(0, 9));
    }

    [Fact]
    public void RangeWithTheBoundsTheWrongWayRoundIsEmpty()
    {
        AvlTree<int, string> tree = TreeOf(Enumerable.Range(0, 20));

        Assert.Empty(tree.Range(15, 5));
    }

    [Fact]
    public void RangeOverASingleKeyReturnsJustThatOne()
    {
        AvlTree<int, string> tree = TreeOf(Enumerable.Range(0, 50));

        KeyValuePair<int, string> only = Assert.Single(tree.Range(25, 25));
        Assert.Equal(25, only.Key);
    }

    [Fact]
    public void RangeAgreesWithAFullScanOnRandomData()
    {
        var random = new Random(7312);
        int[] keys = [.. Enumerable.Range(0, 1_500).OrderBy(_ => random.Next())];
        AvlTree<int, string> tree = TreeOf(keys);

        for (int probe = 0; probe < 50; probe++)
        {
            int low = random.Next(0, 1_500);
            int high = random.Next(low, 1_500);

            int[] expected = [.. keys.Where(key => key >= low && key <= high).Order()];
            int[] actual = [.. tree.Range(low, high).Select(entry => entry.Key)];

            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void TheSmallestAndLargestKeysAreReported()
    {
        AvlTree<int, string> tree = TreeOf([42, 7, 99, 13]);

        Assert.True(tree.TryMin(out int min, out string? minValue));
        Assert.Equal(7, min);
        Assert.Equal("v7", minValue);

        Assert.True(tree.TryMax(out int max, out string? maxValue));
        Assert.Equal(99, max);
        Assert.Equal("v99", maxValue);
    }

    [Fact]
    public void LastReturnsTheHighestKeysStillInAscendingOrder()
    {
        AvlTree<int, string> tree = TreeOf(Enumerable.Range(0, 100));

        Assert.Equal([97, 98, 99], tree.Last(3).Select(entry => entry.Key));
    }

    [Fact]
    public void LastWillNotReturnMoreThanTheTreeHolds()
    {
        AvlTree<int, string> tree = TreeOf([1, 2, 3]);

        Assert.Equal([1, 2, 3], tree.Last(10).Select(entry => entry.Key));
        Assert.Empty(tree.Last(0));
    }

    [Fact]
    public void RemovingALeafLeavesTheRestOrdered()
    {
        AvlTree<int, string> tree = TreeOf([20, 10, 30]);

        Assert.True(tree.Remove(10));
        Assert.Equal(2, tree.Count);
        Assert.Equal([20, 30], tree.InOrder().Select(entry => entry.Key));
    }

    [Fact]
    public void RemovingANodeWithOneChildLiftsThatChild()
    {
        AvlTree<int, string> tree = TreeOf([20, 10, 30, 25]);

        Assert.True(tree.Remove(30));
        Assert.Equal([10, 20, 25], tree.InOrder().Select(entry => entry.Key));
    }

    [Fact]
    public void RemovingANodeWithTwoChildrenKeepsTheOrdering()
    {
        AvlTree<int, string> tree = TreeOf([50, 30, 70, 20, 40, 60, 80]);

        Assert.True(tree.Remove(30));
        Assert.Equal([20, 40, 50, 60, 70, 80], tree.InOrder().Select(entry => entry.Key));
        Assert.True(tree.TryGetValue(40, out string? kept));
        Assert.Equal("v40", kept);
    }

    [Fact]
    public void RemovingAKeyThatIsNotThereChangesNothing()
    {
        AvlTree<int, string> tree = TreeOf([1, 2, 3]);

        Assert.False(tree.Remove(99));
        Assert.Equal(3, tree.Count);
    }

    [Fact]
    public void TheTreeStaysBalancedAndOrderedWhileItIsBeingEmptied()
    {
        var random = new Random(991);
        int[] keys = [.. Enumerable.Range(0, 1_000).OrderBy(_ => random.Next())];
        AvlTree<int, string> tree = TreeOf(keys);

        int remaining = keys.Length;

        foreach (int key in keys)
        {
            Assert.True(tree.Remove(key));
            remaining--;

            Assert.Equal(remaining, tree.Count);
            Assert.True(
                tree.Height <= MaxAvlHeight(remaining),
                $"height {tree.Height} exceeded the AVL bound at {remaining} keys");
        }

        Assert.True(tree.IsEmpty);
        Assert.Equal(0, tree.Height);
    }

    [Fact]
    public void TrimmingTheOldestRepeatedlyKeepsTheTreeShallow()
    {
        // What the timeline does: append a new reading, drop the oldest, forever.
        var tree = new AvlTree<int, string>();

        for (int key = 0; key < 5_000; key++)
        {
            tree.TryAdd(key, $"v{key}");

            if (tree.Count > 500 && tree.TryMin(out int oldest, out _))
            {
                tree.Remove(oldest);
            }
        }

        Assert.Equal(500, tree.Count);
        Assert.True(tree.Height <= MaxAvlHeight(500));
        Assert.Equal(Enumerable.Range(4_500, 500), tree.InOrder().Select(entry => entry.Key));
    }

    [Fact]
    public void ClearEmptiesTheTree()
    {
        AvlTree<int, string> tree = TreeOf(Enumerable.Range(0, 100));
        tree.Clear();

        Assert.True(tree.IsEmpty);
        Assert.Equal(0, tree.Count);
        Assert.Equal(0, tree.Height);
        Assert.Empty(tree.InOrder());
    }

    [Fact]
    public void TimestampKeysWorkTheSameWay()
    {
        var tree = new AvlTree<DateTimeOffset, double>();
        var start = new DateTimeOffset(2026, 9, 13, 14, 0, 0, TimeSpan.Zero);

        for (int minute = 0; minute < 180; minute++)
        {
            tree.TryAdd(start.AddMinutes(minute), minute);
        }

        IReadOnlyList<KeyValuePair<DateTimeOffset, double>> window =
            tree.Range(start.AddHours(1), start.AddHours(2));

        Assert.Equal(61, window.Count);
        Assert.Equal(start.AddHours(1), window[0].Key);
        Assert.Equal(start.AddHours(2), window[^1].Key);
    }
}
