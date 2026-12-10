namespace DnsFix.Core;

/// <summary>
/// Append-only log buffer for the 0.4.0 GUI scrolling log. The form shows
/// exactly these lines, in order; it never clears and refills the box on
/// an update (that clear-and-refill was one of the 0.3.0 flicker causes).
/// The buffer caps itself: past MaxLines it drops lines from the TOP in
/// one bulk step down to TrimToLines, and reports what it dropped so the
/// form can drop the same lines from the TextBox once — never per line.
/// Total size is bounded (500 lines), so the window cannot grow a log
/// without limit in a long session.
/// </summary>
public sealed class LogBuffer
{
    public const int MaxLines = 500;
    public const int TrimToLines = 400;

    private readonly List<string> _lines = [];

    public IReadOnlyList<string> Lines => _lines;
    public int Count => _lines.Count;

    /// <summary>Append one line. Returns the lines dropped from the top
    /// (empty in the common case — a drop only happens when the cap is
    /// crossed, roughly once per 100 appended lines).</summary>
    public IReadOnlyList<string> Append(string line)
    {
        _lines.Add(line);
        if (_lines.Count <= MaxLines) return [];
        var drop = _lines.Count - TrimToLines;
        var dropped = _lines.Take(drop).ToList();
        _lines.RemoveRange(0, drop);
        return dropped;
    }

    public IReadOnlyList<string> AppendRange(IEnumerable<string> lines)
    {
        IReadOnlyList<string> dropped = [];
        foreach (var line in lines) dropped = Append(line);
        return dropped;
    }
}
