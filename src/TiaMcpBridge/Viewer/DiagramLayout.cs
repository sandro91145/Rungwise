using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    // ------------------------------------------------------------------ drawing primitives

    internal enum TextStyle { Operand, Pin, BoxTitle, Header, Comment, Code, Muted, Symbol }
    internal enum Align { Left, Center, Right }

    internal abstract class Prim { }
    internal sealed class LinePrim : Prim { public float X1, Y1, X2, Y2; public bool Thick; }
    internal sealed class RectPrim : Prim { public float X, Y, W, H; public bool Fill; }
    internal sealed class ArcPrim : Prim { public float X, Y, W, H, Start, Sweep; }
    internal sealed class CirclePrim : Prim { public float CX, CY, R; }
    internal sealed class TextPrim : Prim { public float X, Y, W; public string Text; public TextStyle Style; public Align Align; }

    /// <summary>A laid-out network (or block header): primitives in pixels at 96 DPI, origin top-left.</summary>
    internal sealed class Diagram
    {
        public List<Prim> Items { get; } = new List<Prim>();
        public float Width { get; set; }
        public float Height { get; set; }

        /// <summary>How the network was drawn: "LAD", "FBD", "LAD (as boxes)" when the rung could not be built, "Code" or "Empty".</summary>
        public string Kind { get; set; }

        /// <summary>Which part of the block this is: "HEAD", "N3" (network 3), GRAPH "S2", "T4", "PRE", "CHART1"... (change marks, compare).</summary>
        public string Key { get; set; }

        public void Line(float x1, float y1, float x2, float y2, bool thick = false) => Items.Add(new LinePrim { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Thick = thick });
        public void Rect(float x, float y, float w, float h, bool fill = false) => Items.Add(new RectPrim { X = x, Y = y, W = w, H = h, Fill = fill });
        public void Text(float x, float y, float w, string text, TextStyle style, Align align = Align.Left)
        {
            if (!string.IsNullOrEmpty(text)) Items.Add(new TextPrim { X = x, Y = y, W = w, Text = text, Style = style, Align = align });
        }
    }

    /// <summary>Lays out networks as TIA Portal draws them: LAD rungs from the power rail, FBD as box columns.</summary>
    internal static class NetworkLayout
    {
        public const float MinWidth = 720;

        /// <summary>Approximate text width in pixels (Segoe UI 8.25pt / Consolas 9pt). The painter clips, so this only needs to be close.</summary>
        internal static float TextWidth(string text, TextStyle style = TextStyle.Operand)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var perChar = style == TextStyle.Code ? 7.2f : style == TextStyle.Header ? 7.4f : style == TextStyle.BoxTitle ? 7.0f : 6.3f;
            return text.Length * perChar + 4;
        }

        public static Diagram Build(Network network, string blockLanguage, bool headerless = false)
        {
            var d = new Diagram();
            var title = "Network " + network.Index + (string.IsNullOrWhiteSpace(network.Title) ? "" : ":  " + network.Title);
            float y = 0;
            if (!headerless)
            {
                d.Text(0, 0, 2000, title, TextStyle.Header);
                y = 22;
                foreach (var line in Wrap(network.Comment, 130))
                {
                    d.Text(0, y, 2000, line, TextStyle.Comment);
                    y += 16;
                }
                y += 6;
            }
            else title = "";

            var language = network.Language ?? blockLanguage ?? "";
            Diagram body;
            if (network.Graph != null && network.Graph.Elements.Count > 0)
            {
                if (language.Contains("FBD")) { body = Fbd(network.Graph); body.Kind = "FBD"; }
                else
                {
                    body = Lad(network.Graph);
                    if (body != null) body.Kind = "LAD";
                    else { body = Fbd(network.Graph); body.Kind = "LAD (as boxes)"; }
                }
            }
            else if (!string.IsNullOrEmpty(network.Text))
            {
                body = Code(network.Text);
                body.Kind = "Code";
            }
            else
            {
                body = new Diagram { Width = 200, Height = 18, Kind = "Empty" };
                body.Text(0, 0, 300, "(empty network)", TextStyle.Muted);
            }

            foreach (var item in body.Items) d.Items.Add(Offset(item, 8, y));
            d.Width = Math.Max(body.Width + 8, TextWidth(title, TextStyle.Header));
            d.Height = y + body.Height + 18;
            d.Kind = body.Kind;
            return d;
        }

        static IEnumerable<string> Wrap(string text, int max)
        {
            if (string.IsNullOrWhiteSpace(text)) yield break;
            foreach (var raw in text.Replace("\r", "").Split('\n'))
            {
                var line = raw;
                while (line.Length > max)
                {
                    var cut = line.LastIndexOf(' ', max);
                    if (cut <= 0) cut = max;
                    yield return line.Substring(0, cut);
                    line = line.Substring(cut).TrimStart();
                }
                yield return line;
            }
        }

        static Prim Offset(Prim p, float dx, float dy)
        {
            switch (p)
            {
                case LinePrim l: return new LinePrim { X1 = l.X1 + dx, Y1 = l.Y1 + dy, X2 = l.X2 + dx, Y2 = l.Y2 + dy, Thick = l.Thick };
                case RectPrim r: return new RectPrim { X = r.X + dx, Y = r.Y + dy, W = r.W, H = r.H, Fill = r.Fill };
                case ArcPrim a: return new ArcPrim { X = a.X + dx, Y = a.Y + dy, W = a.W, H = a.H, Start = a.Start, Sweep = a.Sweep };
                case CirclePrim c: return new CirclePrim { CX = c.CX + dx, CY = c.CY + dy, R = c.R };
                case TextPrim t: return new TextPrim { X = t.X + dx, Y = t.Y + dy, W = t.W, Text = t.Text, Style = t.Style, Align = t.Align };
                default: return p;
            }
        }

        static Diagram Code(string text)
        {
            var d = new Diagram();
            var lines = text.Replace("\r", "").Split('\n');
            const float lineH = 15;
            var width = Math.Max(400, lines.Max(l => TextWidth(l, TextStyle.Code)) + 16);
            d.Rect(0, 0, width, lines.Length * lineH + 10, fill: true);
            for (var i = 0; i < lines.Length; i++) d.Text(8, 5 + i * lineH, width, lines[i], TextStyle.Code);
            d.Width = width;
            d.Height = lines.Length * lineH + 10;
            return d;
        }

        // ================================================================== netlist helpers

        /// <summary>Pins of an element with what they connect to, derived from the wires.</summary>
        sealed class Pins
        {
            public readonly Dictionary<string, Wire> In = new Dictionary<string, Wire>(StringComparer.Ordinal);   // pin is a wire target
            public readonly Dictionary<string, Wire> Out = new Dictionary<string, Wire>(StringComparer.Ordinal);  // pin is the wire source
            public readonly List<string> InOrder = new List<string>();
            public readonly List<string> OutOrder = new List<string>();
        }

        static Dictionary<string, Pins> CollectPins(FlgNet net)
        {
            var pins = net.Elements.Keys.ToDictionary(k => k, k => new Pins());
            foreach (var w in net.Wires)
            {
                if (w.Source.Kind == EndpointKind.Pin && pins.TryGetValue(w.Source.UId, out var src) && !src.Out.ContainsKey(w.Source.Pin))
                {
                    src.Out[w.Source.Pin] = w;
                    src.OutOrder.Add(w.Source.Pin);
                }
                foreach (var t in w.Targets)
                    if (t.Kind == EndpointKind.Pin && pins.TryGetValue(t.UId, out var dst) && !dst.In.ContainsKey(t.Pin))
                    {
                        dst.In[t.Pin] = w;
                        dst.InOrder.Add(t.Pin);
                    }
            }
            return pins;
        }

        /// <summary>Text for what drives an input pin (or receives an output): operand, another element's pin, or the rail.</summary>
        static string Describe(FlgNet net, Wire wire, bool input, string selfUId)
        {
            if (wire == null) return "";
            IEnumerable<Endpoint> others = input ? new[] { wire.Source } : wire.Targets;
            var texts = new List<string>();
            foreach (var e in others)
            {
                if (e.Kind == EndpointKind.Operand && net.Operands.TryGetValue(e.UId, out var op)) texts.Add(op.Text);
                else if (e.Kind == EndpointKind.Pin && e.UId != selfUId && net.Elements.TryGetValue(e.UId, out var el)) texts.Add("(" + DisplayName(el) + "." + e.Pin + ")");
            }
            return string.Join(", ", texts);
        }

        /// <summary>Pins known for common instructions, shown even when unconnected (TIA shows them as "...").</summary>
        static readonly Dictionary<string, (string[] inputs, string[] outputs)> KnownPins = new Dictionary<string, (string[], string[])>(StringComparer.Ordinal)
        {
            ["TON"] = (new[] { "IN", "PT" }, new[] { "Q", "ET" }),
            ["TOF"] = (new[] { "IN", "PT" }, new[] { "Q", "ET" }),
            ["TP"] = (new[] { "IN", "PT" }, new[] { "Q", "ET" }),
            ["TONR"] = (new[] { "IN", "R", "PT" }, new[] { "Q", "ET" }),
            ["CTU"] = (new[] { "CU", "R", "PV" }, new[] { "Q", "CV" }),
            ["CTD"] = (new[] { "CD", "LD", "PV" }, new[] { "Q", "CV" }),
            ["CTUD"] = (new[] { "CU", "CD", "R", "LD", "PV" }, new[] { "QU", "QD", "CV" }),
            ["Move"] = (new[] { "en", "in" }, new[] { "eno", "out1" }),
            ["Add"] = (new[] { "en", "in1", "in2" }, new[] { "eno", "out" }),
            ["Sub"] = (new[] { "en", "in1", "in2" }, new[] { "eno", "out" }),
            ["Mul"] = (new[] { "en", "in1", "in2" }, new[] { "eno", "out" }),
            ["Div"] = (new[] { "en", "in1", "in2" }, new[] { "eno", "out" }),
            ["Rs"] = (new[] { "r", "s1" }, new[] { "Q" }),
            ["Sr"] = (new[] { "s", "r1" }, new[] { "Q" }),
        };

        static readonly string[] PowerInPreference = { "in", "pre", "en", "IN", "s1", "s", "r", "r1", "CU", "CD" };
        static readonly string[] PowerOutPreference = { "out", "eno", "q", "Q", "QU", "out1" };

        static bool IsPowerSource(FlgNet net, Endpoint source) =>
            source.Kind == EndpointKind.Powerrail || (source.Kind == EndpointKind.Pin && net.Elements.ContainsKey(source.UId));

        static bool FeedsElements(FlgNet net, Wire w) => w.Targets.Any(t => t.Kind == EndpointKind.Pin && net.Elements.ContainsKey(t.UId));

        // ================================================================== element classification

        enum Shape { Contact, Coil, Compare, Junction, Box }

        static readonly HashSet<string> CoilNames = new HashSet<string>(StringComparer.Ordinal)
            { "Coil", "SCoil", "RCoil", "TrCoil", "SvCoil", "IlCoil", "SetCoil", "ResetCoil", "PCoil", "NCoil" };
        static readonly Dictionary<string, string> CompareOps = new Dictionary<string, string>(StringComparer.Ordinal)
            { ["Eq"] = "==", ["Ne"] = "<>", ["Gt"] = ">", ["Ge"] = ">=", ["Lt"] = "<", ["Le"] = "<=" };

        static Shape ShapeOf(Element e)
        {
            if (e.IsCall) return Shape.Box;
            if (e.Name == "Contact" || e.Name == "PContact" || e.Name == "NContact") return Shape.Contact;
            if (CoilNames.Contains(e.Name)) return Shape.Coil;
            if (CompareOps.ContainsKey(e.Name)) return Shape.Compare;
            if (e.Name == "O") return Shape.Junction;
            return Shape.Box;
        }

        static string DisplayName(Element e)
        {
            if (e.IsCall) return e.Name;
            switch (e.Name)
            {
                case "Move": return "MOVE";
                case "Add": return "ADD";
                case "Sub": return "SUB";
                case "Mul": return "MUL";
                case "Div": return "DIV";
                case "Inc": return "INC";
                case "Dec": return "DEC";
                case "Rs": return "RS";
                case "Sr": return "SR";
                case "PBox": return "P_TRIG";
                case "NBox": return "N_TRIG";
                case "Calculate": return "CALCULATE";
                default: return e.Name;
            }
        }

        // ================================================================== LAD

        abstract class Expr { }
        sealed class ElemExpr : Expr { public Element E; public bool Terminal; }
        sealed class EmptyExpr : Expr { }
        sealed class SeriesExpr : Expr { public List<Expr> Items = new List<Expr>(); }
        sealed class ParallelExpr : Expr { public List<Expr> Items = new List<Expr>(); }

        sealed class Edge { public string From, To; public Expr E; }

        sealed class LadContext
        {
            public FlgNet Net;
            public Dictionary<string, Pins> Pins;
            public Dictionary<string, string> PowerIn = new Dictionary<string, string>();   // element -> pin
            public Dictionary<string, string> PowerOut = new Dictionary<string, string>();  // element -> pin
            public HashSet<string> SecondaryPins = new HashSet<string>();                  // "uid.pin" fed by its own branch
            public Dictionary<string, string> PendingSinks = new Dictionary<string, string>();
            public Dictionary<string, (float x, float y)> PinPositions = new Dictionary<string, (float, float)>();
        }

        /// <summary>Series-parallel layout from the power rail; null when the network is not series-parallel.</summary>
        static Diagram Lad(FlgNet net)
        {
            var ctx = new LadContext { Net = net, Pins = CollectPins(net) };
            var edges = new List<Edge>();
            string Junction(Wire w) => w == null || w.Source.Kind == EndpointKind.Powerrail ? "S" : "W" + w.UId;
            var secondary = new List<(Element e, string pin, string sink)>();

            foreach (var e in net.Elements.Values)
            {
                var pins = ctx.Pins[e.UId];
                if (ShapeOf(e) == Shape.Junction)
                {
                    var outWire = pins.Out.TryGetValue("out", out var ow) && FeedsElements(net, ow) ? ow : null;
                    var to = outWire == null ? "T" : Junction(outWire);
                    foreach (var p in pins.InOrder) edges.Add(new Edge { From = Junction(pins.In[p]), To = to, E = new EmptyExpr() });
                    continue;
                }

                bool PowerFed(string p) => pins.In.TryGetValue(p, out var w) && IsPowerSource(net, w.Source);
                // flip-flops and timers: the top input carries the rung (R of RS, S of SR, IN of TON)
                var powerIn = KnownPins.TryGetValue(e.Name, out var known) && !e.IsCall && PowerFed(known.inputs[0]) ? known.inputs[0] : null;
                powerIn = powerIn ?? PowerInPreference.FirstOrDefault(PowerFed)
                          ?? pins.InOrder.FirstOrDefault(p => PowerFed(p));
                var powerOut = PowerOutPreference.FirstOrDefault(p => pins.Out.TryGetValue(p, out var w) && FeedsElements(net, w));
                if (powerIn != null) ctx.PowerIn[e.UId] = powerIn;
                if (powerOut != null) ctx.PowerOut[e.UId] = powerOut;

                edges.Add(new Edge
                {
                    From = powerIn == null ? "S" : Junction(pins.In[powerIn]),
                    To = powerOut == null ? "T" : Junction(pins.Out[powerOut]),
                    E = new ElemExpr { E = e, Terminal = powerOut == null },
                });

                // further inputs driven by logic (e.g. S1 of an RS flip-flop) are drawn as their own branch from the rail
                foreach (var p in pins.InOrder.Where(p => p != powerIn && pins.In[p].Source.Kind == EndpointKind.Pin && net.Elements.ContainsKey(pins.In[p].Source.UId)))
                {
                    var sink = "K" + e.UId + "." + p;
                    var junction = Junction(pins.In[p]);
                    secondary.Add((e, p, sink));
                    ctx.SecondaryPins.Add(e.UId + "." + p);
                    foreach (var edge in edges.Where(x => x.To == junction)) edge.To = sink;
                    ctx.PendingSinks[junction] = sink;
                }
            }
            // edges added after a secondary junction was renamed
            foreach (var edge in edges) if (ctx.PendingSinks.TryGetValue(edge.To, out var renamed)) edge.To = renamed;
            if (edges.Any(x => ctx.PendingSinks.ContainsKey(x.From))) return null; // a secondary input that also feeds the rung

            var sinks = new HashSet<string>(secondary.Select(x => x.sink)) { "T" };
            var reduced = Reduce(edges, sinks);
            if (reduced == null) return null;
            reduced.TryGetValue("T", out var root);
            if (root == null && secondary.Count == 0) return null;

            var d = new Diagram();
            const float rail = 2;
            float height = 0, width = MinWidth;
            if (root != null)
            {
                var size = Measure(ctx, root);
                width = Math.Max(size.W, MinWidth);
                Draw(ctx, d, root, rail, 0, width);
                height = size.H;
            }

            foreach (var (e, pin, sink) in secondary)
            {
                if (!reduced.TryGetValue(sink, out var branch)) return null;
                var size = Measure(ctx, branch);
                var top = height + 4;
                Draw(ctx, d, branch, rail, top, size.W);
                var lineY = top + size.LineY;
                if (ctx.PinPositions.TryGetValue(e.UId + "." + pin, out var target))
                {
                    var end = rail + size.W;
                    if (end + 8 <= target.x - 8)
                    {
                        // fits in front of the box: right, up, right
                        d.Line(end, lineY, target.x - 8, lineY);
                        d.Line(target.x - 8, lineY, target.x - 8, target.y);
                        d.Line(target.x - 8, target.y, target.x, target.y);
                    }
                    else
                    {
                        // branch is wider than the space in front of the box: go round underneath it
                        var under = top - 2;
                        d.Line(end, lineY, end + 8, lineY);
                        d.Line(end + 8, lineY, end + 8, under);
                        d.Line(end + 8, under, target.x - 8, under);
                        d.Line(target.x - 8, under, target.x - 8, target.y);
                        d.Line(target.x - 8, target.y, target.x, target.y);
                    }
                }
                height = top + size.H;
                width = Math.Max(width, size.W);
            }

            d.Line(rail, -4, rail, height + 2, thick: true);
            d.Width = width + rail;
            d.Height = height;
            return d;
        }

        /// <summary>Series/parallel reduction. Returns the expression from the rail (S) to each sink, or null if not series-parallel.</summary>
        static Dictionary<string, Expr> Reduce(List<Edge> edges, HashSet<string> sinks)
        {
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var g in edges.GroupBy(e => e.From + "\u0001" + e.To).Where(g => g.Count() > 1).ToList())
                {
                    var p = new ParallelExpr();
                    foreach (var e in g) { if (e.E is ParallelExpr inner) p.Items.AddRange(inner.Items); else p.Items.Add(e.E); edges.Remove(e); }
                    var first = g.First();
                    edges.Add(new Edge { From = first.From, To = first.To, E = p });
                    changed = true;
                }

                foreach (var node in edges.Select(e => e.To).Where(n => !sinks.Contains(n)).Distinct().ToList())
                {
                    var ins = edges.Where(e => e.To == node).ToList();
                    var outs = edges.Where(e => e.From == node).ToList();
                    if (ins.Count != 1 || outs.Count != 1) continue;
                    var s = new SeriesExpr();
                    foreach (var part in new[] { ins[0].E, outs[0].E })
                        if (part is SeriesExpr inner) s.Items.AddRange(inner.Items);
                        else if (!(part is EmptyExpr) || s.Items.Count == 0) s.Items.Add(part);
                    edges.Remove(ins[0]);
                    edges.Remove(outs[0]);
                    edges.Add(new Edge { From = ins[0].From, To = outs[0].To, E = s });
                    changed = true;
                    break;
                }
            }
            if (edges.Any(e => e.From != "S" || !sinks.Contains(e.To))) return null;
            return edges.ToDictionary(e => e.To, e => e.E);
        }

        // ---------------------------------------------------------------- measuring

        struct Size { public float W, H, LineY; }

        const float BranchPad = 16;
        const float ContactH = 72, ContactLine = 34;
        const float PinH = 20, TitleH = 20, StubW = 14;

        static Size Measure(LadContext ctx, Expr expr)
        {
            switch (expr)
            {
                case EmptyExpr _: return new Size { W = 24, H = 28, LineY = 14 };
                case ElemExpr el: return MeasureElement(ctx, el.E);
                case SeriesExpr s:
                {
                    var sizes = s.Items.Select(i => Measure(ctx, i)).ToList();
                    var line = sizes.Max(z => z.LineY);
                    var below = sizes.Max(z => z.H - z.LineY);
                    return new Size { W = sizes.Sum(z => z.W), H = line + below, LineY = line };
                }
                case ParallelExpr p:
                {
                    var sizes = p.Items.Select(i => Measure(ctx, i)).ToList();
                    return new Size { W = sizes.Max(z => z.W) + 2 * BranchPad, H = sizes.Sum(z => z.H) + 4 * (sizes.Count - 1), LineY = sizes[0].LineY };
                }
                default: return new Size();
            }
        }

        sealed class BoxPins
        {
            public List<(string pin, string label, bool negated)> Inputs = new List<(string, string, bool)>();
            public List<(string pin, string label, bool negated)> Outputs = new List<(string, string, bool)>();
            public string PowerIn, PowerOut;
            public float LeftW, RightW, BoxW;
        }

        static BoxPins BoxLayout(FlgNet net, Element e, Pins pins, string powerIn, string powerOut, HashSet<string> secondaryPins = null)
        {
            var b = new BoxPins { PowerIn = powerIn, PowerOut = powerOut };
            var inputs = new List<string>();
            var outputs = new List<string>();
            if (e.IsCall)
            {
                inputs.AddRange(e.Parameters.Where(p => p.Section == "Input" || p.Section == "InOut").Select(p => p.Name));
                outputs.AddRange(e.Parameters.Where(p => p.Section == "Output").Select(p => p.Name));
            }
            else if (KnownPins.TryGetValue(e.Name, out var known))
            {
                inputs.AddRange(known.inputs);
                outputs.AddRange(known.outputs);
            }
            if (e.DisabledEno) outputs.Remove("eno");
            foreach (var p in pins.InOrder) if (!inputs.Contains(p) && !outputs.Contains(p)) inputs.Add(p);
            if (e.Name == "Rs" || e.Name == "Sr") inputs.Remove("operand"); // shown above the box
            foreach (var p in pins.OutOrder) if (!outputs.Contains(p) && !inputs.Contains(p)) outputs.Add(p);
            // InOut parameters wired as outputs too
            foreach (var p in pins.OutOrder) if (inputs.Contains(p) && !outputs.Contains(p) && e.IsCall) outputs.Add(p);

            // EN/ENO only for elements that have them (calls, MOVE, ADD ...), not for RS/SR or IEC timers
            var hasEn = e.IsCall || inputs.Contains("en") || pins.In.ContainsKey("en") || !KnownPins.ContainsKey(e.Name) && pins.In.Count == 0;
            var hasEno = !e.DisabledEno && (e.IsCall || outputs.Contains("eno") || pins.Out.ContainsKey("eno"));

            // the power pins come first: EN / ENO, or the top pins (R of RS, IN / Q of TON)
            var powerInPin = powerIn ?? (hasEn ? "en" : null);
            var powerOutPin = powerOut ?? (hasEno ? "eno" : null);
            if (powerInPin != null) { inputs.Remove(powerInPin); inputs.Insert(0, powerInPin); }
            if (powerOutPin != null) { outputs.Remove(powerOutPin); outputs.Insert(0, powerOutPin); }
            if (inputs.Count == 0) inputs.Add("en");
            b.PowerIn = inputs[0];
            b.PowerOut = outputs.Count > 0 ? outputs[0] : null;

            foreach (var p in inputs)
                b.Inputs.Add((p, p == b.PowerIn || (secondaryPins?.Contains(e.UId + "." + p) ?? false) ? ""
                    : (pins.In.TryGetValue(p, out var w) ? Describe(net, w, true, e.UId) : "..."), e.Negated.Contains(p)));
            foreach (var p in outputs)
                b.Outputs.Add((p, p == b.PowerOut ? "" : (pins.Out.TryGetValue(p, out var w) ? Describe(net, w, false, e.UId) : ""), e.Negated.Contains(p)));

            // flip-flops / INC / DEC: the operand is shown as an input row right below the power row
            var operandIndex = b.Inputs.FindIndex(i => i.pin == "operand");
            if (operandIndex > 1)
            {
                var operand = b.Inputs[operandIndex];
                b.Inputs.RemoveAt(operandIndex);
                b.Inputs.Insert(1, operand);
            }
            var title = DisplayName(e);
            var pinNamesW = b.Inputs.Select(i => TextWidth(PinName(i.pin), TextStyle.Pin)).DefaultIfEmpty(0).Max()
                            + b.Outputs.Select(o => TextWidth(PinName(o.pin), TextStyle.Pin)).DefaultIfEmpty(0).Max();
            b.BoxW = new[] { 96f, TextWidth(title, TextStyle.BoxTitle) + 20, pinNamesW + 24, TextWidth(e.TypeInfo, TextStyle.Pin) + 16 }.Max();
            b.LeftW = b.Inputs.Select(i => TextWidth(i.label)).DefaultIfEmpty(0).Max() + StubW + 6;
            b.RightW = b.Outputs.Select(o => TextWidth(o.label)).DefaultIfEmpty(0).Max() + StubW + 6;
            return b;
        }

        static string PinName(string pin) => pin == "operand" ? "IN/OUT" : pin.ToUpperInvariant();

        /// <summary>Instruction pins are shown upper-case like TIA Portal; block parameters keep their declared names.</summary>
        static string PinLabel(Element e, string pin) => e.IsCall && pin != "en" && pin != "eno" ? pin : PinName(pin);

        static string FlipFlopOperand(FlgNet net, Element e)
        {
            if (e.Name != "Rs" && e.Name != "Sr") return null;
            var w = net.Wires.FirstOrDefault(x => x.Targets.Any(t => t.Kind == EndpointKind.Pin && t.UId == e.UId && t.Pin == "operand"));
            return w != null && w.Source.Kind == EndpointKind.Operand && net.Operands.TryGetValue(w.Source.UId, out var op) ? op.Text : null;
        }

        static float BoxTop(Element e) => string.IsNullOrEmpty(e.Instance) && e.Name != "Rs" && e.Name != "Sr" ? 4 : 22;

        static Size MeasureElement(LadContext ctx, Element e)
        {
            var shape = ShapeOf(e);
            var pins = ctx.Pins[e.UId];
            if (shape == Shape.Contact || shape == Shape.Coil || shape == Shape.Compare)
            {
                var texts = new[] { "operand", "in1", "in2", "bit" }.Select(p => pins.In.TryGetValue(p, out var w) ? Describe(ctx.Net, w, true, e.UId) : "");
                var w0 = Math.Max(88, texts.Max(t => TextWidth(t)) + 18);
                return new Size { W = w0, H = ContactH, LineY = ContactLine };
            }
            ctx.PowerIn.TryGetValue(e.UId, out var pin);
            ctx.PowerOut.TryGetValue(e.UId, out var pout);
            var b = BoxLayout(ctx.Net, e, pins, pin, pout, ctx.SecondaryPins);
            var rows = Math.Max(b.Inputs.Count, b.Outputs.Count);
            var top = BoxTop(e);
            var boxH = TitleH + rows * PinH + 6;
            return new Size { W = b.LeftW + b.BoxW + b.RightW, H = top + boxH + 10, LineY = top + TitleH + PinH / 2 };
        }

        // ---------------------------------------------------------------- drawing

        static void Draw(LadContext ctx, Diagram d, Expr expr, float x, float y, float width)
        {
            var size = Measure(ctx, expr);
            switch (expr)
            {
                case EmptyExpr _:
                    d.Line(x, y + size.LineY, x + width, y + size.LineY);
                    break;

                case ElemExpr el:
                {
                    var extra = width - size.W;
                    var ly = y + size.LineY;
                    if (el.Terminal && extra > 0 && ShapeOf(el.E) == Shape.Coil)
                    {
                        d.Line(x, ly, x + extra, ly);
                        DrawElement(ctx, d, el.E, x + extra, y, size);
                    }
                    else
                    {
                        DrawElement(ctx, d, el.E, x, y, size);
                        if (extra > 0 && !el.Terminal) d.Line(x + size.W, ly, x + width, ly);
                    }
                    break;
                }

                case SeriesExpr s:
                {
                    var cx = x;
                    for (var i = 0; i < s.Items.Count; i++)
                    {
                        var cs = Measure(ctx, s.Items[i]);
                        var w = i == s.Items.Count - 1 ? width - (cx - x) : cs.W;
                        Draw(ctx, d, s.Items[i], cx, y + size.LineY - cs.LineY, w);
                        cx += w;
                    }
                    break;
                }

                case ParallelExpr p:
                {
                    var left = x + BranchPad / 2;
                    var right = x + width - BranchPad / 2;
                    var cy = y;
                    float firstLine = 0, lastLine = 0;
                    var anyTerminalOnly = p.Items.All(EndsTerminal);
                    for (var i = 0; i < p.Items.Count; i++)
                    {
                        var cs = Measure(ctx, p.Items[i]);
                        var ly = cy + cs.LineY;
                        if (i == 0) firstLine = ly;
                        lastLine = ly;
                        d.Line(left, ly, x + BranchPad, ly);
                        Draw(ctx, d, p.Items[i], x + BranchPad, cy, width - 2 * BranchPad);
                        if (!anyTerminalOnly) d.Line(x + width - BranchPad, ly, right, ly);
                        cy += cs.H + 4;
                    }
                    d.Line(x, firstLine, left, firstLine);
                    d.Line(left, firstLine, left, lastLine);
                    if (!anyTerminalOnly)
                    {
                        d.Line(right, firstLine, right, lastLine);
                        d.Line(right, firstLine, x + width, firstLine);
                    }
                    break;
                }
            }
        }

        static bool EndsTerminal(Expr e) =>
            e is ElemExpr el ? el.Terminal : e is SeriesExpr s ? EndsTerminal(s.Items.Last()) : e is ParallelExpr p && p.Items.All(EndsTerminal);

        static void DrawElement(LadContext ctx, Diagram d, Element e, float x, float y, Size size)
        {
            var pins = ctx.Pins[e.UId];
            var ly = y + size.LineY;
            var cx = x + size.W / 2;
            string Pin(string name) => pins.In.TryGetValue(name, out var w) ? Describe(ctx.Net, w, true, e.UId) : "";

            switch (ShapeOf(e))
            {
                case Shape.Contact:
                {
                    d.Line(x, ly, cx - 9, ly);
                    d.Line(cx + 9, ly, x + size.W, ly);
                    d.Line(cx - 9, ly - 12, cx - 9, ly + 12, thick: true);
                    d.Line(cx + 9, ly - 12, cx + 9, ly + 12, thick: true);
                    if (e.Negated.Contains("operand")) d.Line(cx - 6, ly + 9, cx + 6, ly - 9);
                    if (e.Name == "PContact") d.Text(cx - 9, ly - 8, 18, "P", TextStyle.Symbol, Align.Center);
                    if (e.Name == "NContact") d.Text(cx - 9, ly - 8, 18, "N", TextStyle.Symbol, Align.Center);
                    d.Text(x, y + 2, size.W, Pin("operand"), TextStyle.Operand, Align.Center);
                    if (e.Name != "Contact") d.Text(x, ly + 16, size.W, Pin("bit"), TextStyle.Operand, Align.Center);
                    break;
                }
                case Shape.Coil:
                {
                    d.Line(x, ly, cx - 12, ly);
                    if (ctx.PowerOut.ContainsKey(e.UId)) d.Line(cx + 12, ly, x + size.W, ly);
                    d.Items.Add(new ArcPrim { X = cx - 14, Y = ly - 12, W = 14, H = 24, Start = 110, Sweep = 140 });
                    d.Items.Add(new ArcPrim { X = cx, Y = ly - 12, W = 14, H = 24, Start = -70, Sweep = 140 });
                    var mark = e.Name == "SCoil" ? "S" : e.Name == "RCoil" ? "R" : e.Name == "TrCoil" ? "T" : e.Name == "SvCoil" ? "SV" : e.Name == "IlCoil" ? "IL"
                        : e.Name == "PCoil" ? "P" : e.Name == "NCoil" ? "N" : e.Negated.Contains("operand") ? "/" : "";
                    d.Text(cx - 10, ly - 8, 20, mark, TextStyle.Symbol, Align.Center);
                    d.Text(x, y + 2, size.W, Pin("operand"), TextStyle.Operand, Align.Center);
                    break;
                }
                case Shape.Compare:
                {
                    d.Line(x, ly, cx - 18, ly);
                    d.Line(cx + 18, ly, x + size.W, ly);
                    d.Rect(cx - 18, ly - 15, 36, 30);
                    d.Text(cx - 18, ly - 13, 36, CompareOps[e.Name], TextStyle.Symbol, Align.Center);
                    d.Text(cx - 24, ly + 1, 48, e.TypeInfo ?? "", TextStyle.Pin, Align.Center);
                    d.Text(x, y + 2, size.W, Pin("in1"), TextStyle.Operand, Align.Center);
                    d.Text(x, ly + 18, size.W, Pin("in2"), TextStyle.Operand, Align.Center);
                    break;
                }
                default:
                    ctx.PowerIn.TryGetValue(e.UId, out var pin);
                    ctx.PowerOut.TryGetValue(e.UId, out var pout);
                    DrawBox(d, ctx.Net, e, BoxLayout(ctx.Net, e, pins, pin, pout, ctx.SecondaryPins), x, y, connectPower: true, size.W,
                        extendOutput: pout != null, ctx.PinPositions);
                    break;
            }
        }

        /// <summary>A box with its instance name, title, pins and operand labels. Row 0 carries the power flow (EN/ENO).</summary>
        static void DrawBox(Diagram d, FlgNet net, Element e, BoxPins b, float x, float y, bool connectPower, float totalW,
                            bool extendOutput = true, Dictionary<string, (float x, float y)> pinPositions = null)
        {
            var top = y + BoxTop(e);
            var bx = x + b.LeftW;
            var rows = Math.Max(b.Inputs.Count, b.Outputs.Count);
            var boxH = TitleH + rows * PinH + 6;
            var above = e.Instance ?? FlipFlopOperand(net, e);
            if (!string.IsNullOrEmpty(above)) d.Text(bx - 30, y + 2, b.BoxW + 60, above, TextStyle.Operand, Align.Center);
            d.Rect(bx, top, b.BoxW, boxH, fill: true);
            d.Text(bx, top + 2, b.BoxW, DisplayName(e), TextStyle.BoxTitle, Align.Center);
            if (!string.IsNullOrEmpty(e.TypeInfo)) d.Text(bx, top + boxH - 16, b.BoxW, e.TypeInfo, TextStyle.Pin, Align.Center);

            for (var i = 0; i < b.Inputs.Count; i++)
            {
                var (pin, label, negated) = b.Inputs[i];
                var py = top + TitleH + i * PinH + PinH / 2;
                var stubStart = i == 0 && connectPower ? x : bx - StubW;
                d.Line(stubStart, py, negated ? bx - 6 : bx, py);
                if (pinPositions != null) pinPositions[e.UId + "." + pin] = (bx - StubW, py);
                if (negated) d.Items.Add(new CirclePrim { CX = bx - 3, CY = py, R = 3 });
                d.Text(bx + 3, py - 8, b.BoxW / 2, PinLabel(e, pin), TextStyle.Pin);
                if (i > 0 || !connectPower) d.Text(x, py - 9, b.LeftW - StubW - 2, label, TextStyle.Operand, Align.Right);
            }
            for (var i = 0; i < b.Outputs.Count; i++)
            {
                var (pin, label, negated) = b.Outputs[i];
                var py = top + TitleH + i * PinH + PinH / 2;
                var ex = bx + b.BoxW;
                var stubEnd = i == 0 && connectPower && extendOutput ? x + totalW : ex + StubW;
                d.Line(ex, py, stubEnd, py);
                d.Text(ex - b.BoxW / 2 - 3, py - 8, b.BoxW / 2, PinLabel(e, pin), TextStyle.Pin, Align.Right);
                if (i > 0 || !connectPower) d.Text(ex + StubW + 2, py - 9, b.RightW, label, TextStyle.Operand);
            }
        }

        // ================================================================== FBD (and fallback)

        static readonly Dictionary<string, string> FbdTitles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["A"] = "&", ["O"] = ">=1", ["X"] = "X", ["Coil"] = "=", ["SCoil"] = "S", ["RCoil"] = "R",
            ["Contact"] = "", ["PContact"] = "P", ["NContact"] = "N",
        };

        sealed class FbdNode
        {
            public Element E;
            public List<(string pin, string label, bool negated, string fromUId, string fromPin)> Inputs = new List<(string, string, bool, string, string)>();
            public List<(string pin, string label, bool negated)> Outputs = new List<(string, string, bool)>();
            public string Above;
            public float BoxW, LeftW, RightW, H, X, Y;
            public int Column;
            public bool Placed;
        }

        /// <summary>Boxes in columns: each element sits to the right of the elements that feed it.</summary>
        static Diagram Fbd(FlgNet net)
        {
            var pins = CollectPins(net);
            var nodes = new Dictionary<string, FbdNode>();
            foreach (var e in net.Elements.Values)
            {
                var p = pins[e.UId];
                var n = new FbdNode { E = e };
                var isLogic = FbdTitles.ContainsKey(e.Name) && !e.IsCall;
                foreach (var pin in p.InOrder)
                {
                    var w = p.In[pin];
                    if (w.Source.Kind == EndpointKind.Powerrail && (pin == "en" || pin == "in" || pin == "pre")) continue; // always-on input
                    if (pin == "operand" && isLogic) { n.Above = Describe(net, w, true, e.UId); continue; }
                    var from = w.Source.Kind == EndpointKind.Pin && net.Elements.ContainsKey(w.Source.UId) ? w.Source : null;
                    n.Inputs.Add((pin, from == null ? Describe(net, w, true, e.UId) : "", e.Negated.Contains(pin), from?.UId, from?.Pin));
                }
                if (e.IsCall)
                    foreach (var prm in e.Parameters.Where(x => x.Section != "Output" && !p.In.ContainsKey(x.Name)))
                        n.Inputs.Add((prm.Name, "...", false, null, null));
                foreach (var pin in p.OutOrder)
                {
                    var w = p.Out[pin];
                    var label = string.Join(", ", w.Targets.Where(t => t.Kind == EndpointKind.Operand && net.Operands.ContainsKey(t.UId)).Select(t => net.Operands[t.UId].Text));
                    if (label.Length > 0 || !FeedsElements(net, w) || pin == "out" || pin == "eno" || pin == "q" || pin == "Q") n.Outputs.Add((pin, label, e.Negated.Contains(pin)));
                }
                if (n.Outputs.Count == 0) n.Outputs.Add(("out", "", e.Negated.Contains("out")));

                var title = FbdTitles.TryGetValue(e.Name, out var t) && !e.IsCall ? t : DisplayName(e);
                var pinW = n.Inputs.Select(i => TextWidth(PinName(i.pin), TextStyle.Pin)).DefaultIfEmpty(0).Max() + n.Outputs.Select(o => TextWidth(PinName(o.pin), TextStyle.Pin)).DefaultIfEmpty(0).Max();
                n.BoxW = Math.Max(isLogic ? 64 : 96, Math.Max(TextWidth(title, TextStyle.BoxTitle) + 20, pinW + 20));
                n.BoxW = Math.Max(n.BoxW, TextWidth(n.Above) - 20);
                n.LeftW = n.Inputs.Select(i => TextWidth(i.label)).DefaultIfEmpty(0).Max() + StubW + 6;
                n.RightW = n.Outputs.Select(o => TextWidth(o.label)).DefaultIfEmpty(0).Max() + StubW + 6;
                var rows = Math.Max(Math.Max(n.Inputs.Count, n.Outputs.Count), 1);
                n.H = (string.IsNullOrEmpty(n.Above) && string.IsNullOrEmpty(e.Instance) ? 4 : 22) + TitleH + rows * PinH + 6;
                nodes[e.UId] = n;
            }

            // columns: depth from the right (roots: elements that feed no other element)
            var consumers = nodes.Keys.ToDictionary(k => k, k => new List<string>());
            foreach (var n in nodes.Values)
                foreach (var i in n.Inputs.Where(i => i.fromUId != null && nodes.ContainsKey(i.fromUId)))
                    consumers[i.fromUId].Add(n.E.UId);
            var depth = new Dictionary<string, int>();
            int Depth(string id, int guard)
            {
                if (depth.TryGetValue(id, out var dd)) return dd;
                if (guard > 64) return 0;
                var v = consumers[id].Count == 0 ? 0 : consumers[id].Max(c => Depth(c, guard + 1)) + 1;
                depth[id] = v;
                return v;
            }
            foreach (var id in nodes.Keys) Depth(id, 0);
            var maxDepth = depth.Values.DefaultIfEmpty(0).Max();
            var colW = new float[maxDepth + 1];
            foreach (var n in nodes.Values)
            {
                n.Column = maxDepth - depth[n.E.UId];
                colW[n.Column] = Math.Max(colW[n.Column], n.LeftW + n.BoxW + n.RightW + 20);
            }
            var colX = new float[maxDepth + 1];
            for (var c = 1; c <= maxDepth; c++) colX[c] = colX[c - 1] + colW[c - 1];

            // rows: place each root, then its inputs recursively to the left
            float cursor = 0;
            float Place(FbdNode n, float top)
            {
                n.Placed = true;
                n.Y = top;
                n.X = colX[n.Column];
                float childrenH = 0;
                foreach (var i in n.Inputs.Where(i => i.fromUId != null && nodes.ContainsKey(i.fromUId) && !nodes[i.fromUId].Placed))
                    childrenH += Place(nodes[i.fromUId], top + childrenH);
                return Math.Max(n.H, childrenH) + 8;
            }
            foreach (var root in nodes.Values.Where(n => depth[n.E.UId] == 0))
                cursor += Place(root, cursor);
            foreach (var n in nodes.Values.Where(n => !n.Placed))
                cursor += Place(n, cursor);

            var d = new Diagram();
            foreach (var n in nodes.Values) DrawFbdNode(d, n);
            foreach (var n in nodes.Values)
                for (var k = 0; k < n.Inputs.Count; k++)
                {
                    var input = n.Inputs[k];
                    if (input.fromUId == null || !nodes.TryGetValue(input.fromUId, out var src)) continue;
                    var outIndex = Math.Max(0, src.Outputs.FindIndex(o => o.pin == input.fromPin));
                    var (ox, oy) = OutputPoint(src, outIndex);
                    var (ix, iy) = InputPoint(n, k);
                    var mid = Math.Max(ox + 6, ix - 10);
                    d.Line(ox, oy, mid, oy);
                    d.Line(mid, oy, mid, iy);
                    d.Line(mid, iy, ix, iy);
                }

            d.Width = Math.Max(colX[maxDepth] + colW[maxDepth], 200);
            d.Height = Math.Max(cursor, 20);
            return d;
        }

        static float NodeTop(FbdNode n) => n.Y + (string.IsNullOrEmpty(n.Above) && string.IsNullOrEmpty(n.E.Instance) ? 4 : 22);
        static (float, float) InputPoint(FbdNode n, int i) => (n.X + n.LeftW - StubW, NodeTop(n) + TitleH + i * PinH + PinH / 2);
        static (float, float) OutputPoint(FbdNode n, int i) => (n.X + n.LeftW + n.BoxW + StubW, NodeTop(n) + TitleH + i * PinH + PinH / 2);

        static void DrawFbdNode(Diagram d, FbdNode n)
        {
            var e = n.E;
            var top = NodeTop(n);
            var bx = n.X + n.LeftW;
            var rows = Math.Max(Math.Max(n.Inputs.Count, n.Outputs.Count), 1);
            var boxH = TitleH + rows * PinH + 6;
            var above = n.Above ?? e.Instance;
            if (!string.IsNullOrEmpty(above)) d.Text(bx - 40, n.Y + 2, n.BoxW + 80, above, TextStyle.Operand, Align.Center);
            d.Rect(bx, top, n.BoxW, boxH, fill: true);
            var title = FbdTitles.TryGetValue(e.Name, out var t) && !e.IsCall ? t : DisplayName(e);
            d.Text(bx, top + 2, n.BoxW, title, TextStyle.BoxTitle, Align.Center);
            if (!string.IsNullOrEmpty(e.TypeInfo)) d.Text(bx, top + boxH - 16, n.BoxW, e.TypeInfo, TextStyle.Pin, Align.Center);
            var logic = FbdTitles.ContainsKey(e.Name) && !e.IsCall;

            for (var i = 0; i < n.Inputs.Count; i++)
            {
                var (pin, label, negated, _, _) = n.Inputs[i];
                var py = top + TitleH + i * PinH + PinH / 2;
                d.Line(bx - StubW, py, negated ? bx - 6 : bx, py);
                if (negated) d.Items.Add(new CirclePrim { CX = bx - 3, CY = py, R = 3 });
                if (!logic) d.Text(bx + 3, py - 8, n.BoxW / 2, PinLabel(e, pin), TextStyle.Pin);
                d.Text(n.X, py - 9, n.LeftW - StubW - 2, label, TextStyle.Operand, Align.Right);
            }
            for (var i = 0; i < n.Outputs.Count; i++)
            {
                var (pin, label, negated) = n.Outputs[i];
                var py = top + TitleH + i * PinH + PinH / 2;
                d.Line(negated ? bx + n.BoxW + 6 : bx + n.BoxW, py, bx + n.BoxW + StubW, py);
                if (negated) d.Items.Add(new CirclePrim { CX = bx + n.BoxW + 3, CY = py, R = 3 });   // was not drawn until 2026-12-29
                if (!logic) d.Text(bx + n.BoxW / 2 - 3, py - 8, n.BoxW / 2, PinLabel(e, pin), TextStyle.Pin, Align.Right);
                d.Text(bx + n.BoxW + StubW + 2, py - 9, n.RightW, label, TextStyle.Operand);
            }
        }
    }
}
