using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CodeCompare.Core.Folders;

namespace CodeCompare.App.Services;

/// <summary>
/// ObservableCollection with bulk operations. Large changes raise a single Reset notification
/// (cheap for a virtualizing ListView), small ones raise per item events so the scroll position is preserved.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    private const int FineGrainedLimit = 400;

    public void ReplaceAll(List<T> items)
    {
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        Reset();
    }

    public void InsertRange(int index, List<T> items)
    {
        if (items.Count == 0) return;
        if (items.Count <= FineGrainedLimit)
        {
            for (int i = 0; i < items.Count; i++) Insert(index + i, items[i]);
            return;
        }

        if (Items is List<T> list) list.InsertRange(index, items);
        else for (int i = 0; i < items.Count; i++) Items.Insert(index + i, items[i]);
        Reset();
    }

    public void RemoveRange(int index, int count)
    {
        if (count <= 0) return;
        if (count <= FineGrainedLimit)
        {
            for (int i = 0; i < count; i++) RemoveAt(index);
            return;
        }

        if (Items is List<T> list) list.RemoveRange(index, count);
        else for (int i = 0; i < count; i++) Items.RemoveAt(index);
        Reset();
    }

    private void Reset()
    {
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>
/// Flattens the merged folder tree into the list of visible rows, honouring expanded state,
/// the status filter and the name filter. Only visible rows are materialized, so trees with
/// millions of nodes stay responsive.
/// </summary>
public sealed class FolderTreeModel
{
    private const int AutoExpandBudget = 60_000;

    private HashSet<FolderNode>? _textMatches;

    public FolderTreeModel(FolderNode root)
    {
        Root = root;
    }

    public FolderNode Root { get; }
    public RangeObservableCollection<FolderNode> Rows { get; } = new();
    public int StatusMask { get; private set; } = StatusMasks.Differences;
    public string? NameFilter { get; private set; }

    public void SetFilter(int statusMask, string? nameFilter, bool autoExpand)
    {
        StatusMask = statusMask;
        NameFilter = string.IsNullOrWhiteSpace(nameFilter) ? null : nameFilter.Trim();
        Rebuild(autoExpand);
    }

    public void Rebuild(bool autoExpand)
    {
        _textMatches = NameFilter is null ? null : BuildTextMatches();

        if (autoExpand)
        {
            int budget = AutoExpandBudget;
            AutoExpand(Root, ref budget);
        }

        var rows = new List<FolderNode>();
        Collect(Root, rows);
        Rows.ReplaceAll(rows);
    }

    public void ExpandAll(bool expand)
    {
        SetExpanded(Root, expand);
        Root.IsExpanded = true;
        Rebuild(false);
    }

    /// <summary>Expands or collapses one node, updating only the rows below it.</summary>
    public void Toggle(FolderNode node, bool? expand = null)
    {
        if (!node.IsDirectory || !node.HasChildren) return;
        bool target = expand ?? !node.IsExpanded;
        if (target == node.IsExpanded) return;

        int index = Rows.IndexOf(node);
        node.IsExpanded = target;
        if (index < 0) return;

        if (target)
        {
            var rows = new List<FolderNode>();
            Collect(node, rows);
            Rows.InsertRange(index + 1, rows);
        }
        else
        {
            int end = index + 1;
            while (end < Rows.Count && Rows[end].Depth > node.Depth) end++;
            Rows.RemoveRange(index + 1, end - index - 1);
        }
    }

    private void Collect(FolderNode parent, List<FolderNode> into)
    {
        if (parent.Children is null) return;
        foreach (var child in parent.Children)
        {
            if (!IsVisible(child)) continue;
            into.Add(child);
            if (child.IsDirectory && child.IsExpanded) Collect(child, into);
        }
    }

    private bool IsVisible(FolderNode node)
    {
        if ((node.Mask & StatusMask) == 0) return false;
        return _textMatches is null || _textMatches.Contains(node);
    }

    private HashSet<FolderNode> BuildTextMatches()
    {
        var set = new HashSet<FolderNode>();
        var filter = NameFilter!;

        bool Visit(FolderNode n)
        {
            bool any = n.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (n.Children is not null)
            {
                foreach (var c in n.Children)
                {
                    if (Visit(c)) any = true;
                }
            }

            if (any) set.Add(n);
            return any;
        }

        Visit(Root);
        return set;
    }

    private void AutoExpand(FolderNode node, ref int budget)
    {
        if (node.Children is null) return;
        foreach (var child in node.Children)
        {
            if (!child.IsDirectory || !child.HasChildren) continue;

            bool wantsOpen = (child.Mask & StatusMask & StatusMasks.Differences) != 0 && budget > 0;
            child.IsExpanded = wantsOpen;
            if (!wantsOpen) continue;

            budget -= child.Children!.Count;
            AutoExpand(child, ref budget);
        }
    }

    private static void SetExpanded(FolderNode node, bool expanded)
    {
        if (node.Children is null) return;
        foreach (var c in node.Children)
        {
            if (!c.IsDirectory) continue;
            c.IsExpanded = expanded;
            SetExpanded(c, expanded);
        }
    }
}
