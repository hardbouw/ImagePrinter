namespace ImagePrinter.Core;

public static class PageRange
{
    /// <summary>Reads "1-3, 5" into page indexes from 0, in order. Empty = all pages. Null when it makes no sense.</summary>
    public static int[]? Parse(string? text, int count)
    {
        if (string.IsNullOrWhiteSpace(text)) return Enumerable.Range(0, count).ToArray();
        var res = new SortedSet<int>();
        foreach (var part in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split(['-', '–'], StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || !int.TryParse(ends[0], out int a) || !int.TryParse(ends[^1], out int b)) return null;
            if (a < 1 || b < a || a > count) return null;
            for (int p = a; p <= Math.Min(b, count); p++) res.Add(p - 1);
        }
        return res.Count == 0 ? null : [.. res];
    }
}
