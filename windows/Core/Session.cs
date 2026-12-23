using System.Globalization;

namespace ImagePrinter.Core;

public sealed record Group(int Id, string Name, string Color);

/// <summary>The images, their order, the selection and the groups: everything the window shows and changes.</summary>
public sealed class Session
{
    public static readonly string[] GroupColors = ["#2563eb", "#db2777", "#16a34a", "#ea580c", "#7c3aed", "#0891b2", "#ca8a04", "#dc2626"];

    public PageSettings Settings { get; }
    public List<Item> Items { get; private set; } = [];
    public List<Group> Groups { get; private set; } = [];
    public HashSet<int> Selected { get; private set; } = [];
    /// <summary>The image the side panel shows, and where a Shift-click starts. 0 = none.</summary>
    public int Primary { get; set; }

    private int _nextId = 1, _nextGroup = 1;

    public Session(PageSettings? settings = null) => Settings = (settings ?? new PageSettings()).Normalise();

    // ---------------------------------------------------------------- names

    /// <summary>Natural order: page2 before page10, capitals and accents ignored.</summary>
    public static int CompareNames(string? a, string? b) => CultureInfo.CurrentCulture.CompareInfo.Compare(a, b,
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.NumericOrdering);

    public static List<T> SortByName<T>(IEnumerable<T> list, Func<T, string> name) =>
        list.OrderBy(name, Comparer<string>.Create(CompareNames)).ToList();

    // ---------------------------------------------------------------- pages

    /// <summary>The images as they are placed: each one as often as it has copies.</summary>
    public List<Item> Slots()
    {
        var res = new List<Item>();
        foreach (var it in Items) for (int k = 0; k < Math.Max(1, it.Copies); k++) res.Add(it);
        return res;
    }

    public int SlotCount => Items.Sum(i => Math.Max(1, i.Copies));
    public int PageCount => (SlotCount + Settings.PerPage - 1) / Settings.PerPage;

    /// <summary>Call after any change: updates "All on 1 page" and drops selections that no longer exist.</summary>
    public void Refresh()
    {
        if (Settings.AutoGrid) Layout.ApplyAutoGrid(Settings, Slots());
        Selected.RemoveWhere(id => !Items.Any(i => i.Id == id));
        FixPrimary();
    }

    private void FixPrimary()
    {
        if (!Selected.Contains(Primary)) Primary = SelectedItems.LastOrDefault()?.Id ?? 0;
    }

    // ---------------------------------------------------------------- images

    public void Add(Item it)
    {
        it.Id = _nextId++;
        Items.Add(it);
    }

    public void Remove(IReadOnlyCollection<int> ids)
    {
        var kill = ids.ToHashSet();
        int first = Items.FindIndex(i => kill.Contains(i.Id));
        if (first < 0) return;
        Items = Items.Where(i => !kill.Contains(i.Id)).ToList();
        bool had = Selected.Overlaps(kill);
        Selected.ExceptWith(kill);
        if (had && Selected.Count == 0 && Items.Count > 0) Selected.Add(Items[Math.Min(first, Items.Count - 1)].Id);
        FixPrimary();
        PruneGroups();
    }

    public void Clear()
    {
        Items = [];
        Groups = [];
        Selected = [];
        Primary = 0;
    }

    public void Sort() => Items = SortByName(Items, i => i.Name);
    public void Reverse() => Items.Reverse();

    // ---------------------------------------------------------------- selection

    public List<Item> SelectedItems => Items.Where(i => Selected.Contains(i.Id)).ToList();
    public Item? PrimaryItem => Items.FirstOrDefault(i => i.Id == Primary && Selected.Contains(i.Id)) ?? SelectedItems.FirstOrDefault();
    public Item? ById(int id) => Items.FirstOrDefault(i => i.Id == id);

    public void Select(IEnumerable<int> ids, int? primary = null)
    {
        var list = ids.ToList();
        Selected = list.ToHashSet();
        Primary = primary is int p && p != 0 ? p : list.LastOrDefault();
        FixPrimary();
    }

    public void SelectNone() => Select([]);
    public void SelectAll() => Select(Items.Select(i => i.Id), Primary);

    /// <summary>A click: Ctrl adds or removes, Shift selects a range, a plain click selects one.</summary>
    public void Click(int id, bool ctrl, bool shift)
    {
        if (ctrl)
        {
            if (Selected.Remove(id)) FixPrimary();
            else { Selected.Add(id); Primary = id; }
            return;
        }
        int a = Items.FindIndex(i => i.Id == Primary), b = Items.FindIndex(i => i.Id == id);
        if (shift && a >= 0 && b >= 0)
            Select(Items.GetRange(Math.Min(a, b), Math.Abs(a - b) + 1).Select(i => i.Id), Primary);
        else Select([id], id);
    }

    // ---------------------------------------------------------------- order

    private (List<Item> Chosen, List<Item> Others) Split() =>
        (SelectedItems, Items.Where(i => !Selected.Contains(i.Id)).ToList());

    public void MoveFirst() { var (c, r) = Split(); Items = [.. c, .. r]; }
    public void MoveLast() { var (c, r) = Split(); Items = [.. r, .. c]; }

    public void MoveUp()
    {
        for (int i = 1; i < Items.Count; i++)
            if (Selected.Contains(Items[i].Id) && !Selected.Contains(Items[i - 1].Id)) (Items[i - 1], Items[i]) = (Items[i], Items[i - 1]);
    }

    public void MoveDown()
    {
        for (int i = Items.Count - 2; i >= 0; i--)
            if (Selected.Contains(Items[i].Id) && !Selected.Contains(Items[i + 1].Id)) (Items[i], Items[i + 1]) = (Items[i + 1], Items[i]);
    }

    /// <summary>Moves the selection so that its first image lands at this position (from 1).</summary>
    public void MoveTo(int position)
    {
        if (Selected.Count == 0) return;
        var (chosen, rest) = Split();
        rest.InsertRange(Math.Clamp(position - 1, 0, rest.Count), chosen);
        Items = rest;
    }

    /// <summary>
    /// Drops a dragged image before or after another; target 0 = the end of the list. Dragging a
    /// selected image takes the whole selection along.
    /// </summary>
    public void Drop(int dragged, int target, bool after)
    {
        var moving = Selected.Contains(dragged) ? SelectedItems : Items.Where(i => i.Id == dragged).ToList();
        if (moving.Count == 0 || moving.Any(i => i.Id == target)) return;
        var rest = Items.Except(moving).ToList();
        int to = rest.FindIndex(i => i.Id == target);
        rest.InsertRange(to < 0 ? rest.Count : to + (after ? 1 : 0), moving);
        Items = rest;
    }

    // ---------------------------------------------------------------- one image or several

    public void Rotate(int delta)
    {
        var area = Layout.ImageArea(Layout.Cells(Settings)[0], Settings);
        foreach (var it in SelectedItems)
        {
            it.Rot = (Layout.EffectiveRot(it, area, Settings) + delta + 360) % 360;
            it.ManualRot = true;
        }
    }

    public void RotateAuto()
    {
        foreach (var it in SelectedItems) (it.Rot, it.ManualRot) = (0, false);
    }

    public static void ZoomBy(IEnumerable<Item> items, double factor)
    {
        foreach (var it in items) it.Zoom = Math.Clamp(it.Zoom * factor, 0.1, 10);
    }

    public void SetCopies(int n)
    {
        foreach (var it in SelectedItems) it.Copies = Math.Clamp(n, 1, 999);
    }

    /// <summary>Copies the shown image's zoom and position to every image.</summary>
    public void ApplyPositionToAll()
    {
        if (PrimaryItem is not { } p) return;
        foreach (var it in Items) (it.Zoom, it.PanX, it.PanY) = (p.Zoom, p.PanX, p.PanY);
    }

    // ---------------------------------------------------------------- groups

    public Group? GroupById(int id) => Groups.FirstOrDefault(g => g.Id == id);
    public List<Item> Members(int groupId) => Items.Where(i => i.GroupId == groupId).ToList();

    private void PruneGroups()
    {
        foreach (var g in Groups)
        {
            var m = Members(g.Id);
            if (m.Count < 2) m.ForEach(i => i.GroupId = 0);
        }
        Groups = Groups.Where(g => Items.Any(i => i.GroupId == g.Id)).ToList();
    }

    /// <summary>Images adjusted together become a group, unless they already are exactly one.</summary>
    public bool EnsureGroup(IReadOnlyList<Item> items)
    {
        if (items.Count < 2) return false;
        int gid = items[0].GroupId;
        if (gid != 0 && items.All(i => i.GroupId == gid) && Members(gid).Count == items.Count) return false;
        int id = _nextGroup++;
        Groups.Add(new Group(id, $"Group {id}", GroupColors[(id - 1) % GroupColors.Length]));
        foreach (var it in items) it.GroupId = id;
        PruneGroups();
        return true;
    }

    public void Ungroup(int id)
    {
        Members(id).ForEach(i => i.GroupId = 0);
        PruneGroups();
    }
}
