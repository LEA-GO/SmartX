namespace SmartX.Core.Collections;

// A self-balancing binary search tree. Timestamps arrive in order, which would turn a plain BST
// into a list, so AVL rotations keep the height near log2(n). A range query skips the subtrees
// outside the range, so it costs O(log n + k).
public sealed class AvlTree<TKey, TValue>
    where TKey : IComparable<TKey>
{
    private sealed class Node(TKey key, TValue value)
    {
        public readonly TKey Key = key;
        public TValue Value = value;
        public Node? Left;
        public Node? Right;
        public int Height = 1;
    }

    private Node? _root;

    public int Count { get; private set; }

    public bool IsEmpty => _root is null;

    public int Height => HeightOf(_root);

    public void Clear()
    {
        _root = null;
        Count = 0;
    }

    // False if the key is already there, in which case nothing changes.
    public bool TryAdd(TKey key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);

        bool added = false;
        _root = Insert(_root, key, value, ref added);
        return added;
    }

    public bool TryGetValue(TKey key, out TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);

        Node? node = _root;

        while (node is not null)
        {
            int cmp = key.CompareTo(node.Key);

            if (cmp == 0)
            {
                value = node.Value;
                return true;
            }

            node = cmp < 0 ? node.Left : node.Right;
        }

        value = default!;
        return false;
    }

    public bool ContainsKey(TKey key) => TryGetValue(key, out _);

    public bool Remove(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        bool removed = false;
        _root = Delete(_root, key, ref removed);
        return removed;
    }

    public bool TryMin(out TKey key, out TValue value) => TryEdge(leftmost: true, out key, out value);

    public bool TryMax(out TKey key, out TValue value) => TryEdge(leftmost: false, out key, out value);

    // Every pair with a key in [from, to], both ends included, in ascending order.
    public IReadOnlyList<KeyValuePair<TKey, TValue>> Range(TKey from, TKey to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        var matches = new List<KeyValuePair<TKey, TValue>>();

        if (from.CompareTo(to) <= 0)
        {
            RangeInto(_root, from, to, matches);
        }

        return matches;
    }

    public IReadOnlyList<KeyValuePair<TKey, TValue>> InOrder()
    {
        var all = new List<KeyValuePair<TKey, TValue>>(Count);
        InOrderInto(_root, all);
        return all;
    }

    // The highest keys, still in ascending order.
    public IReadOnlyList<KeyValuePair<TKey, TValue>> Last(int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(take);

        var newestFirst = new List<KeyValuePair<TKey, TValue>>(Math.Min(take, Count));
        DescendingInto(_root, take, newestFirst);
        newestFirst.Reverse();
        return newestFirst;
    }

    private bool TryEdge(bool leftmost, out TKey key, out TValue value)
    {
        Node? node = _root;

        if (node is null)
        {
            key = default!;
            value = default!;
            return false;
        }

        while (true)
        {
            Node? next = leftmost ? node.Left : node.Right;

            if (next is null)
            {
                key = node.Key;
                value = node.Value;
                return true;
            }

            node = next;
        }
    }

    private Node Insert(Node? node, TKey key, TValue value, ref bool added)
    {
        if (node is null)
        {
            added = true;
            Count++;
            return new Node(key, value);
        }

        int cmp = key.CompareTo(node.Key);

        if (cmp == 0)
        {
            return node;
        }

        if (cmp < 0)
        {
            node.Left = Insert(node.Left, key, value, ref added);
        }
        else
        {
            node.Right = Insert(node.Right, key, value, ref added);
        }

        // Nothing was added, so no subtree changed height.
        return added ? Rebalance(node) : node;
    }

    private Node? Delete(Node? node, TKey key, ref bool removed)
    {
        if (node is null)
        {
            return null;
        }

        int cmp = key.CompareTo(node.Key);

        if (cmp < 0)
        {
            node.Left = Delete(node.Left, key, ref removed);
        }
        else if (cmp > 0)
        {
            node.Right = Delete(node.Right, key, ref removed);
        }
        else
        {
            removed = true;
            Count--;

            if (node.Left is null)
            {
                return node.Right;
            }

            if (node.Right is null)
            {
                return node.Left;
            }

            // Two children: put the smallest key on the right in this node's place. It
            // keeps the ordering and has no left child, so removing it is the easy case.
            Node successor = node.Right;

            while (successor.Left is not null)
            {
                successor = successor.Left;
            }

            var replacement = new Node(successor.Key, successor.Value)
            {
                Left = node.Left,
                Right = DeleteMin(node.Right),
                Height = node.Height,
            };

            return Rebalance(replacement);
        }

        return removed ? Rebalance(node) : node;
    }

    private static Node? DeleteMin(Node node)
    {
        if (node.Left is null)
        {
            return node.Right;
        }

        node.Left = DeleteMin(node.Left);
        return Rebalance(node);
    }

    // Skips the left child once this key is at or below the lower bound, and the right
    // child once it is at or above the upper one.
    private static void RangeInto(Node? node, TKey from, TKey to, List<KeyValuePair<TKey, TValue>> into)
    {
        if (node is null)
        {
            return;
        }

        int fromCmp = node.Key.CompareTo(from);
        int toCmp = node.Key.CompareTo(to);

        if (fromCmp > 0)
        {
            RangeInto(node.Left, from, to, into);
        }

        if (fromCmp >= 0 && toCmp <= 0)
        {
            into.Add(new KeyValuePair<TKey, TValue>(node.Key, node.Value));
        }

        if (toCmp < 0)
        {
            RangeInto(node.Right, from, to, into);
        }
    }

    private static void InOrderInto(Node? node, List<KeyValuePair<TKey, TValue>> into)
    {
        if (node is null)
        {
            return;
        }

        InOrderInto(node.Left, into);
        into.Add(new KeyValuePair<TKey, TValue>(node.Key, node.Value));
        InOrderInto(node.Right, into);
    }

    private static void DescendingInto(Node? node, int take, List<KeyValuePair<TKey, TValue>> into)
    {
        if (node is null || into.Count >= take)
        {
            return;
        }

        DescendingInto(node.Right, take, into);

        if (into.Count >= take)
        {
            return;
        }

        into.Add(new KeyValuePair<TKey, TValue>(node.Key, node.Value));
        DescendingInto(node.Left, take, into);
    }

    private static int HeightOf(Node? node) => node?.Height ?? 0;

    private static int BalanceOf(Node node) => HeightOf(node.Left) - HeightOf(node.Right);

    private static void Restack(Node node) =>
        node.Height = 1 + Math.Max(HeightOf(node.Left), HeightOf(node.Right));

    // Four shapes can break the invariant. The two inner ones need the child rotated first
    // so the deeper grandchild ends up on the outside, where one rotation can lift it.
    private static Node Rebalance(Node node)
    {
        Restack(node);
        int balance = BalanceOf(node);

        if (balance > 1)
        {
            if (BalanceOf(node.Left!) < 0)
            {
                node.Left = RotateLeft(node.Left!);
            }

            return RotateRight(node);
        }

        if (balance < -1)
        {
            if (BalanceOf(node.Right!) > 0)
            {
                node.Right = RotateRight(node.Right!);
            }

            return RotateLeft(node);
        }

        return node;
    }

    private static Node RotateRight(Node pivot)
    {
        Node lifted = pivot.Left!;
        pivot.Left = lifted.Right;
        lifted.Right = pivot;

        // Lowered node first: the lifted one is measured against its new height.
        Restack(pivot);
        Restack(lifted);
        return lifted;
    }

    private static Node RotateLeft(Node pivot)
    {
        Node lifted = pivot.Right!;
        pivot.Right = lifted.Left;
        lifted.Left = pivot;

        Restack(pivot);
        Restack(lifted);
        return lifted;
    }
}
