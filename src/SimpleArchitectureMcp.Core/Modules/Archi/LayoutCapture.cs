using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace SimpleArchitectureMcp.Server.Modules.Archi;

/// <summary>
/// Copies a diagram layout that someone adjusted by hand in Archi back into the compact model JSON, as x/y/w/h and
/// nesting per view. The JSON stays the source: running archi_create_model on it again reproduces the adjusted
/// layout instead of discarding it, and elements added to the JSON later are placed below the positioned ones.
/// </summary>
public static class LayoutCapture
{
    private static readonly XNamespace A = ExchangeModelBuilder.Namespace;
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    /// <param name="Views">Views whose layout was taken over, with their node counts.</param>
    /// <param name="Skipped">What could not be expressed in the JSON (notes, visual groups, elements it doesn't define).</param>
    public sealed record Result(ArchiModelSpec Spec, IReadOnlyList<string> Views, IReadOnlyList<string> Skipped);

    /// <summary>
    /// Takes the layout of every view in <paramref name="exchangeXml"/> (an Open Exchange export of the edited model)
    /// into a copy of <paramref name="spec"/>. Views are matched by name; a view only in the edited model is added.
    /// Elements are matched by the identifier archi_create_model gave them (<c>id-&lt;key&gt;</c>), else by type and name.
    /// </summary>
    public static Result Capture(ArchiModelSpec spec, string exchangeXml)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var doc = Load(exchangeXml);

        var byXid = new Dictionary<string, string>(StringComparer.Ordinal);
        var byTypeAndName = new Dictionary<(string, string), string?>();
        foreach (var e in spec.Elements ?? [])
        {
            if (string.IsNullOrWhiteSpace(e.Id))
            {
                continue;
            }

            byXid.TryAdd(ExchangeModelBuilder.Xid(e.Id), e.Id);
            var k = (Normalize(e.Type), e.Name.Trim());
            byTypeAndName[k] = byTypeAndName.ContainsKey(k) ? null : e.Id;   // ambiguous names don't match
        }

        // Edited element identifier -> the JSON's key
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var e in doc.Root!.Element(A + "elements")?.Elements(A + "element") ?? [])
        {
            var id = (string?)e.Attribute("identifier") ?? "";
            var name = e.Element(A + "name")?.Value.Trim() ?? "";
            var key = byXid.GetValueOrDefault(id)
                      ?? byTypeAndName.GetValueOrDefault((Normalize((string?)e.Attribute(Xsi + "type")), name));
            if (key is not null)
            {
                keys[id] = key;
            }
            else
            {
                unknown.Add(name.Length > 0 ? name : id);
            }
        }

        var copy = Clone(spec);
        var views = copy.Views is { Count: > 0 } ? copy.Views : null;
        var defaultName = string.IsNullOrWhiteSpace(spec.Name) ? "Default View" : spec.Name;
        var taken = new List<string>();
        var skipped = new List<string>();
        var notes = 0;

        foreach (var view in doc.Root.Element(A + "views")?.Element(A + "diagrams")?.Elements(A + "view") ?? [])
        {
            var name = view.Element(A + "name")?.Value.Trim() ?? "";
            var nodes = new List<NodeSpec>();
            foreach (var n in view.Elements(A + "node"))
            {
                Collect(n, 0, 0, nodes, keys, ref notes);
            }

            if (nodes.Count == 0)
            {
                continue;
            }

            if (views is null)
            {
                // The JSON had no views: its implicit one is named after the model.
                views = [];
                copy.Views = views;
                if (!name.Equals(defaultName, StringComparison.OrdinalIgnoreCase))
                {
                    views.Add(new ViewSpec { Name = defaultName });   // keep the implicit view (all elements, auto layout)
                }
            }

            var target = views.FirstOrDefault(v => v.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                target = new ViewSpec { Name = name };
                views.Add(target);
            }

            target.Elements = null;
            target.Nodes = nodes;
            taken.Add($"{name} ({Count(nodes)} nodes)");
        }

        if (unknown.Count > 0)
        {
            skipped.Add($"elements not in the JSON (add them to elements, then capture again): {string.Join(", ", unknown.Take(10))}{(unknown.Count > 10 ? $" and {unknown.Count - 10} more" : "")}");
        }

        if (notes > 0)
        {
            skipped.Add($"{notes} notes or visual groups (the JSON has no such objects)");
        }

        return new Result(copy, taken, skipped);
    }

    /// <summary>Exchange coordinates are absolute; the JSON's are relative to the parent node.</summary>
    private static void Collect(XElement node, int parentX, int parentY, List<NodeSpec> into, Dictionary<string, string> keys, ref int notes)
    {
        var x = Int(node, "x");
        var y = Int(node, "y");
        var isElement = ((string?)node.Attribute(Xsi + "type") ?? "Element") == "Element";
        if (isElement && (string?)node.Attribute("elementRef") is { } elementRef && keys.TryGetValue(elementRef, out var key))
        {
            var spec = new NodeSpec { Ref = key, X = x - parentX, Y = y - parentY, W = Int(node, "w"), H = Int(node, "h") };
            var children = new List<NodeSpec>();
            foreach (var c in node.Elements(A + "node"))
            {
                Collect(c, x, y, children, keys, ref notes);
            }

            spec.Nodes = children.Count > 0 ? children : null;
            into.Add(spec);
            return;
        }

        // A note, a visual group or an element the JSON doesn't define: its children move up to the enclosing node,
        // keeping their place on the diagram.
        if (!isElement)
        {
            notes++;
        }

        foreach (var c in node.Elements(A + "node"))
        {
            Collect(c, parentX, parentY, into, keys, ref notes);
        }
    }

    private static int Count(IEnumerable<NodeSpec> nodes) => nodes.Sum(n => 1 + Count(n.Nodes ?? []));

    private static int Int(XElement e, string name) =>
        int.TryParse((string?)e.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static string Normalize(string? type) =>
        (type ?? "").Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();

    private static ArchiModelSpec Clone(ArchiModelSpec spec) => System.Text.Json.JsonSerializer.Deserialize(
        System.Text.Json.JsonSerializer.Serialize(spec, ArchiJsonContext.Default.ArchiModelSpec), ArchiJsonContext.Default.ArchiModelSpec)!;

    private static XDocument Load(string exchangeXml)
    {
        XDocument doc;
        try
        {
            // No DTDs: an entity-expansion bomb in a model file must not eat memory, and nothing external is resolved.
            using var reader = XmlReader.Create(new StringReader(exchangeXml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true,
            });
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new ArgumentException($"Not an XML document: {ex.Message}", ex);
        }

        return doc.Root?.Name == A + "model"
            ? doc
            : throw new ArgumentException("Not an ArchiMate 3.x Open Exchange Format file (expected <model> in " + A.NamespaceName + ").");
    }
}
