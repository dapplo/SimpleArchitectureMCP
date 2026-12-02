using System.Xml.Linq;
using SimpleArchitectureMcp.Server.Modules.Archi;

namespace SimpleArchitectureMcp.Tests.Archi;

public class LayoutCaptureTests
{
    private static readonly XNamespace A = ExchangeModelBuilder.Namespace;
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private static ArchiModelSpec Spec() => new()
    {
        Name = "Shop",
        Elements =
        [
            new() { Id = "customer", Type = "BusinessActor", Name = "Customer" },
            new() { Id = "shop", Type = "ApplicationComponent", Name = "Web shop" },
            new() { Id = "srv", Type = "Node", Name = "Server" },
        ],
        Relationships = [new() { Type = "Serving", Source = "shop", Target = "customer" }],
        Views =
        [
            new() { Name = "Overview", Elements = ["customer", "shop"] },
            new() { Name = "Deployment", Nodes = [new() { Ref = "srv", Nodes = [new() { Ref = "shop" }] }] },
        ],
    };

    /// <summary>What Archi exports after someone moved and resized nodes: absolute coordinates.</summary>
    private static string Adjusted(ArchiModelSpec spec, Action<XDocument> edit)
    {
        var doc = XDocument.Parse(ExchangeModelBuilder.Build(spec).Xml);
        edit(doc);
        return doc.ToString();
    }

    private static XElement Node(XDocument doc, string view, string key) =>
        doc.Descendants(A + "view").Single(v => v.Element(A + "name")!.Value == view)
            .Descendants(A + "node").Single(n => (string?)n.Attribute("elementRef") == ExchangeModelBuilder.Xid(key));

    private static void Place(XElement node, int x, int y, int w, int h)
    {
        node.SetAttributeValue("x", x);
        node.SetAttributeValue("y", y);
        node.SetAttributeValue("w", w);
        node.SetAttributeValue("h", h);
    }

    [Fact]
    public void Captured_layout_is_reproduced_by_create_model()
    {
        var xml = Adjusted(Spec(), doc =>
        {
            Place(Node(doc, "Overview", "customer"), 400, 30, 150, 60);
            Place(Node(doc, "Overview", "shop"), 50, 200, 120, 55);
            Place(Node(doc, "Deployment", "srv"), 100, 100, 300, 200);
            Place(Node(doc, "Deployment", "shop"), 150, 160, 140, 60);   // absolute, inside srv
        });

        var result = LayoutCapture.Capture(Spec(), xml);

        Assert.Equal(["Overview (2 nodes)", "Deployment (2 nodes)"], result.Views);
        Assert.Empty(result.Skipped);
        var srv = result.Spec.Views![1].Nodes!.Single();
        Assert.Equal((100, 100, 300, 200), (srv.X, srv.Y, srv.W, srv.H));
        var shop = srv.Nodes!.Single();
        Assert.Equal(("shop", 50, 60, 140, 60), (shop.Ref, shop.X, shop.Y, shop.W, shop.H));   // relative to srv
        Assert.Null(result.Spec.Views[0].Elements);

        // Regenerating puts every node exactly where it was in Archi.
        var again = XDocument.Parse(ExchangeModelBuilder.Build(result.Spec).Xml);
        foreach (var (view, key, expected) in new[]
                 {
                     ("Overview", "customer", "400,30,150,60"), ("Overview", "shop", "50,200,120,55"),
                     ("Deployment", "srv", "100,100,300,200"), ("Deployment", "shop", "150,160,140,60"),
                 })
        {
            var n = Node(again, view, key);
            Assert.Equal(expected, $"{n.Attribute("x")!.Value},{n.Attribute("y")!.Value},{n.Attribute("w")!.Value},{n.Attribute("h")!.Value}");
        }
    }

    [Fact]
    public void Elements_with_new_identifiers_match_by_type_and_name_and_unknown_ones_are_reported()
    {
        var xml = Adjusted(Spec(), doc =>
        {
            foreach (var e in doc.Descendants(A + "element").Where(e => (string?)e.Attribute("identifier") == "id-shop"))
            {
                e.SetAttributeValue("identifier", "id-1234abcd");
            }

            foreach (var n in doc.Descendants(A + "node").Where(n => (string?)n.Attribute("elementRef") == "id-shop"))
            {
                n.SetAttributeValue("elementRef", "id-1234abcd");
            }

            doc.Root!.Element(A + "elements")!.Add(new XElement(A + "element", new XAttribute("identifier", "id-extra"),
                new XAttribute(Xsi + "type", "Node"), new XElement(A + "name", "Added in Archi")));
            var overview = doc.Descendants(A + "view").First();
            overview.Add(new XElement(A + "node", new XAttribute("identifier", "n-extra"), new XAttribute("elementRef", "id-extra"),
                new XAttribute(Xsi + "type", "Element"), new XAttribute("x", 10), new XAttribute("y", 10), new XAttribute("w", 120), new XAttribute("h", 55)));
            overview.Add(new XElement(A + "node", new XAttribute("identifier", "n-note"), new XAttribute(Xsi + "type", "Label"),
                new XAttribute("x", 10), new XAttribute("y", 300), new XAttribute("w", 185), new XAttribute("h", 80)));
        });

        var result = LayoutCapture.Capture(Spec(), xml);

        Assert.Contains(result.Spec.Views![0].Nodes!, n => n.Ref == "shop");
        Assert.DoesNotContain(result.Spec.Views[0].Nodes!, n => n.Ref.Length == 0);
        Assert.Equal(2, result.Spec.Views[0].Nodes!.Count);
        Assert.Contains(result.Skipped, s => s.Contains("Added in Archi", StringComparison.Ordinal));
        Assert.Contains(result.Skipped, s => s.StartsWith("1 notes", StringComparison.Ordinal));
    }

    [Fact]
    public void Implicit_view_and_new_views_are_kept()
    {
        var spec = Spec();
        spec.Views = null;   // one implicit view named after the model
        var xml = Adjusted(spec, doc => Place(Node(doc, "Shop", "srv"), 500, 20, 120, 55));

        var result = LayoutCapture.Capture(spec, xml);

        var view = Assert.Single(result.Spec.Views!);
        Assert.Equal("Shop", view.Name);
        Assert.Equal(3, view.Nodes!.Count);
        Assert.Null(spec.Views);   // the input is not modified
    }

    [Fact]
    public void Elements_added_after_a_capture_go_below_the_positioned_ones()
    {
        var spec = Spec();
        spec.Views = [new() { Name = "Overview", Nodes = [new() { Ref = "customer", X = 20, Y = 20, W = 120, H = 300 }, new() { Ref = "shop" }] }];

        var doc = XDocument.Parse(ExchangeModelBuilder.Build(spec).Xml);

        var shop = Node(doc, "Overview", "shop");
        Assert.True(int.Parse(shop.Attribute("y")!.Value) >= 320, "auto-placed node overlaps a positioned one");
    }
}
