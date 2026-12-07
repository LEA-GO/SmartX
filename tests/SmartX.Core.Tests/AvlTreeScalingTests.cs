using SmartX.Core.Collections;
using Xunit.Abstractions;

namespace SmartX.Core.Tests;

// Counts the comparisons a range query makes as the tree grows, for the README's scaling
// table. To see the figures:
//   dotnet test --filter AvlTreeScalingTests --logger "console;verbosity=detailed"
public class AvlTreeScalingTests(ITestOutputHelper output)
{
    private static int _comparisons;

    private readonly record struct CountedKey(int Value) : IComparable<CountedKey>
    {
        public int CompareTo(CountedKey other)
        {
            _comparisons++;
            return Value.CompareTo(other.Value);
        }
    }

    [Theory]
    [InlineData(3_600)]
    [InlineData(100_000)]
    [InlineData(1_000_000)]
    public void ARangeQueryOnlyTouchesThePathToTheRangeAndWhatItReturns(int stored)
    {
        // Ascending keys, the order timestamps arrive in.
        var tree = new AvlTree<CountedKey, int>();

        for (int i = 0; i < stored; i++)
        {
            tree.TryAdd(new CountedKey(i), i);
        }

        // The newest 240 keys, like asking for the last minute of a node's readings.
        const int window = 240;

        _comparisons = 0;
        IReadOnlyList<KeyValuePair<CountedKey, int>> matches =
            tree.Range(new CountedKey(stored - window), new CountedKey(stored - 1));
        int comparisons = _comparisons;

        output.WriteLine(
            $"{stored:N0} stored, height {tree.Height}: {comparisons:N0} comparisons to return {matches.Count}");

        Assert.Equal(window, matches.Count);

        // Two comparisons per node visited, and the nodes visited are the matches plus at
        // most the two paths down to the bounds. Walking from the first key, as the old
        // SortedDictionary version did, costs at least one comparison per stored key.
        Assert.True(
            comparisons <= (2 * (window + (2 * tree.Height))) + 1,
            $"{comparisons} comparisons for {window} matches at height {tree.Height}");
    }
}
