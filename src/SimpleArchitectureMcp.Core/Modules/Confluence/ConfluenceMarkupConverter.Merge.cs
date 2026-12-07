using System.Text;
using System.Xml.Linq;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Puts an edited Markdown file back into a page while keeping everything that was not edited exactly as it was.
/// The page is cut into blocks (a paragraph, heading, table, list, macro, ... and the same inside layouts and other
/// containers); each block is rendered as Markdown the way the file was exported, and a line diff against the edited
/// file tells which blocks are untouched. Those keep their original storage XHTML (macros, layouts, colours, table
/// styles); only edited and new text is converted from Markdown.
/// </summary>
public static partial class ConfluenceMarkupConverter
{
    /// <summary>Above this many lines × lines in the edited middle part, the middle is taken as changed as a whole.</summary>
    private const long MaxDiffCells = 4_000_000;

    /// <param name="Changed">Blocks replaced by converted Markdown.</param>
    /// <param name="Added">Places where new text was inserted between untouched blocks.</param>
    /// <param name="Removed">Blocks deleted (or merged into a changed one).</param>
    /// <param name="Kept">Blocks left exactly as they were.</param>
    internal sealed record MergeResult(string Storage, int Changed, int Added, int Removed, int Kept)
    {
        public bool Unchanged => Changed == 0 && Added == 0 && Removed == 0;
    }

    /// <summary>
    /// The blocks of a parsed storage tree, in document order: a block element, or a run of inline content (a
    /// paragraph without <c>&lt;p&gt;</c>). Containers (layouts, divs, a <c>p</c> holding blocks) are entered, as
    /// <see cref="RenderBlockParts"/> does, so a change inside one column leaves the layout alone.
    /// </summary>
    internal static List<List<XNode>> Blocks(XElement root)
    {
        var blocks = new List<List<XNode>>();
        Collect(root.Nodes().ToList(), blocks);
        return blocks;

        static void Collect(List<XNode> nodes, List<List<XNode>> blocks)
        {
            List<XNode>? run = null;
            foreach (var node in nodes)
            {
                if (node is XElement e && IsBlock(e))
                {
                    Flush(ref run, blocks);
                    if (IsContainer(e))
                    {
                        Collect(e.Nodes().ToList(), blocks);
                    }
                    else
                    {
                        blocks.Add([e]);
                    }
                }
                else
                {
                    (run ??= []).Add(node);
                }
            }

            Flush(ref run, blocks);
        }

        static void Flush(ref List<XNode>? run, List<List<XNode>> blocks)
        {
            if (run is { Count: > 0 } && run.Any(n => n is not XText t || !string.IsNullOrWhiteSpace(t.Value)))
            {
                blocks.Add(run);
            }

            run = null;
        }
    }

    /// <summary>One block as Markdown, as the whole-page render shows it (empty for blocks that render as nothing).</summary>
    internal static string BlockMarkdown(IEnumerable<XNode> nodes) =>
        ToMarkdown(new XElement("root", nodes), new StringBuilder()).ToString();

    /// <summary>
    /// Applies <paramref name="edited"/> to <paramref name="original"/> (changed in place) and returns the new storage.
    /// </summary>
    /// <param name="blocks"><see cref="Blocks"/> of <paramref name="original"/>.</param>
    /// <param name="markdown">Each block as the file showed it before editing (same order and count as <paramref name="blocks"/>).</param>
    /// <param name="edited">The edited Markdown body, without front matter.</param>
    /// <param name="toStorage">Converts edited or new Markdown text to storage XHTML.</param>
    internal static MergeResult Merge(XElement original, List<List<XNode>> blocks, IReadOnlyList<string> markdown, string edited, Func<string, string> toStorage)
    {
        // The text before editing: the non-empty blocks joined by blank lines, as the export wrote them.
        var baseLines = new List<string>();
        var owner = new List<int>();   // block of each base line, -1 for the blank line between blocks
        for (var b = 0; b < blocks.Count; b++)
        {
            if (markdown[b].Length == 0)
            {
                continue;
            }

            if (baseLines.Count > 0)
            {
                baseLines.Add(string.Empty);
                owner.Add(-1);
            }

            foreach (var line in markdown[b].Split('\n'))
            {
                baseLines.Add(line);
                owner.Add(b);
            }
        }

        var editedLines = edited.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n').Split('\n');
        var match = Align(baseLines, editedLines);   // edited line of each base line, or -1

        // A block is untouched when all its lines are still there, in one piece.
        var first = new int[blocks.Count];
        var last = new int[blocks.Count];
        Array.Fill(first, -1);
        for (var i = 0; i < baseLines.Count; i++)
        {
            if (owner[i] is var b and >= 0)
            {
                if (first[b] < 0)
                {
                    first[b] = i;
                }

                last[b] = i;
            }
        }

        bool Untouched(int b) => first[b] < 0
            || (Enumerable.Range(first[b], last[b] - first[b] + 1).All(i => match[i] >= 0) && match[last[b]] - match[first[b]] == last[b] - first[b]);

        // Walk the untouched blocks in order; what lies between two of them in the edited text replaces the blocks
        // between them in the page.
        var inserts = new List<string>();
        int changed = 0, added = 0, removed = 0, kept = 0;
        var pending = new List<int>();
        int? previous = null;
        var from = 0;   // first edited line not yet placed
        for (var b = 0; b <= blocks.Count; b++)
        {
            var end = b < blocks.Count && first[b] >= 0 && Untouched(b);
            if (b < blocks.Count && first[b] < 0)
            {
                kept++;   // renders as nothing: nothing to compare, nothing to lose
                continue;
            }

            if (b < blocks.Count && !end)
            {
                pending.Add(b);
                continue;
            }

            var to = b < blocks.Count ? match[first[b]] : editedLines.Length;
            var text = string.Join('\n', editedLines[from..to]).Trim('\n');
            Place(text, b < blocks.Count ? b : null);
            if (b < blocks.Count)
            {
                kept++;
                previous = b;
                from = match[last[b]] + 1;
            }
        }

        var storage = Serialize(original);
        for (var k = 0; k < inserts.Count; k++)
        {
            storage = storage.Replace(Marker(k), inserts[k], StringComparison.Ordinal);
        }

        return new MergeResult(storage, changed, added, removed, kept);

        void Place(string text, int? next)
        {
            if (text.Trim().Length == 0)
            {
                foreach (var p in pending)
                {
                    Remove(blocks[p]);
                }

                removed += pending.Count;
            }
            else
            {
                var marker = new XComment(MarkerText(inserts.Count));
                inserts.Add(toStorage(text));
                if (pending.Count > 0)
                {
                    blocks[pending[0]][0].AddBeforeSelf(marker);
                    foreach (var p in pending)
                    {
                        Remove(blocks[p]);
                    }

                    changed++;
                    removed += pending.Count - 1;
                }
                else
                {
                    if (previous is { } p)
                    {
                        blocks[p][^1].AddAfterSelf(marker);
                    }
                    else if (next is { } n)
                    {
                        blocks[n][0].AddBeforeSelf(marker);
                    }
                    else
                    {
                        original.Add(marker);
                    }

                    added++;
                }
            }

            pending.Clear();
        }
    }

    private static void Remove(List<XNode> block)
    {
        foreach (var node in block)
        {
            node.Remove();
        }
    }

    private const string MarkerPrefix = "simple-architecture-merge-";

    private static string MarkerText(int k) => MarkerPrefix + k;

    private static string Marker(int k) => "<!--" + MarkerText(k) + "-->";

    /// <summary>The tree as storage XHTML: <c>ac:</c>/<c>ri:</c> prefixes without namespace declarations.</summary>
    internal static string Serialize(XElement root)
    {
        // Declared on a wrapper, the prefixes are written as ac:/ri: on every element; the wrapper is cut off after.
        XNamespace at = "http://atlassian.com/template";
        var wrapper = new XElement("root",
            new XAttribute(XNamespace.Xmlns + "ac", Ac.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "ri", Ri.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "at", at.NamespaceName),
            root.Nodes());
        var xml = wrapper.ToString(SaveOptions.DisableFormatting);
        var open = xml.IndexOf('>', StringComparison.Ordinal);
        return xml.EndsWith("/>", StringComparison.Ordinal) && open == xml.Length - 1
            ? string.Empty
            : xml[(open + 1)..^"</root>".Length];
    }

    /// <summary>
    /// Longest common subsequence of lines (trailing spaces ignored): for each base line, the edited line it matches,
    /// or -1. The common start and end are matched first, so a small edit in a long page costs little.
    /// </summary>
    private static int[] Align(List<string> a, string[] b)
    {
        var match = new int[a.Count];
        Array.Fill(match, -1);
        static bool Same(string x, string y) => x.AsSpan().TrimEnd().SequenceEqual(y.AsSpan().TrimEnd());

        var start = 0;
        while (start < a.Count && start < b.Length && Same(a[start], b[start]))
        {
            match[start] = start;
            start++;
        }

        int endA = a.Count, endB = b.Length;
        while (endA > start && endB > start && Same(a[endA - 1], b[endB - 1]))
        {
            endA--;
            endB--;
            match[endA] = endB;
        }

        int n = endA - start, m = endB - start;
        if (n == 0 || m == 0 || (long)n * m > MaxDiffCells)
        {
            return match;   // the middle is all changed (or all inserted / deleted)
        }

        // lengths[i, j]: LCS of a[start+i..endA) and b[start+j..endB)
        var lengths = new int[(n + 1) * (m + 1)];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                lengths[i * (m + 1) + j] = Same(a[start + i], b[start + j])
                    ? lengths[(i + 1) * (m + 1) + j + 1] + 1
                    : Math.Max(lengths[(i + 1) * (m + 1) + j], lengths[i * (m + 1) + j + 1]);
            }
        }

        for (int i = 0, j = 0; i < n && j < m;)
        {
            if (Same(a[start + i], b[start + j]))
            {
                match[start + i] = start + j;
                i++;
                j++;
            }
            else if (lengths[(i + 1) * (m + 1) + j] >= lengths[i * (m + 1) + j + 1])
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return match;
    }
}
