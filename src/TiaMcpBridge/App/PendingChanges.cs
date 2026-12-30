#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>What a pending change (review mode) would do: the blocks now in TIA Portal and Claude's proposal.</summary>
    internal sealed class PendingPreview
    {
        public Staging.Item Item;
        public string Title;
        public BlockDocument Before, After;           // XML imports, restores, deletes: drawn side by side
        public string BeforeText, AfterText;          // SCL/STL sources and tags: line by line
        public string BeforeLabel = "now";
        public string Error;

        /// <summary>Reads the current state from TIA Portal (run on the TIA thread).</summary>
        public static PendingPreview Build(TiaSession session, Staging.Item item)
        {
            var p = new PendingPreview { Item = item, Title = string.Join(", ", item.Targets) };
            try
            {
                if (item.Kind == Staging.Kinds.Module || item.Kind == Staging.Kinds.Network || item.Kind == Staging.Kinds.IoSystem || item.Kind == Staging.Kinds.Port)
                {
                    (p.BeforeText, p.AfterText) = item.Kind == Staging.Kinds.Module ? ModulePlug.Preview(session, ModulePlug.Plan.Read(Staging.Payload(item)))
                        : item.Kind == Staging.Kinds.IoSystem ? IoSystems.Preview(session, IoSystems.Plan.Read(Staging.Payload(item)))
                        : item.Kind == Staging.Kinds.Port ? PortSettings.Preview(session, PortSettings.Plan.Read(Staging.Payload(item)))
                        : NetworkSettings.Preview(session, NetworkSettings.Plan.Read(Staging.Payload(item)));
                    p.BeforeLabel = "station now";
                    p.Title = item.Summary;
                    return p;
                }
                var plc = session.ResolvePlc(item.Plc);
                var payload = Staging.Payload(item);
                var language = session.ShownCulture();      // both sides in the language TIA Portal shows
                switch (item.Kind)
                {
                    case Staging.Kinds.Source:
                    {
                        var before = new StringBuilder();
                        foreach (var name in item.Targets)
                        {
                            var found = PlcOps.FindBlockOrType(plc, name);
                            if (found == null) continue;
                            try { before.Append(PlcOps.GenerateSource(plc, found.Item, item.SourceType ?? "scl").Replace("\r", "")).Append('\n'); }
                            catch (Exception e) { before.Append("// \"" + name + "\" exists but cannot be shown as source (" + Offline.PlainWords.Said(e) + ")\n"); }
                        }
                        // TIA Portal writes "VAR " with a blank behind it and empty lines at the end: not a change
                        string NoTail(string text) => string.Join("\n", text.Split('\n').Select(l => l.TrimEnd())).TrimEnd('\n');
                        p.BeforeText = NoTail(before.ToString());
                        p.AfterText = NoTail(payload.Replace("\r", ""));
                        p.BeforeLabel = p.BeforeText.Length == 0 ? "does not exist yet" : "current source";
                        break;
                    }
                    case Staging.Kinds.Xml:
                    case Staging.Kinds.Restore:
                    {
                        if (item.XmlKind == "tagtable") { p.BeforeText = ""; p.AfterText = payload; break; }
                        p.After = SimaticMl.Parse(payload, language);
                        var found = PlcOps.FindBlockOrType(plc, item.Targets.FirstOrDefault());
                        if (found != null) p.Before = SimaticMl.Parse(PlcOps.ExportXml(found.Item, withDefaults: false), language);
                        p.BeforeLabel = found == null ? "does not exist yet" : "current block";
                        break;
                    }
                    case Staging.Kinds.Delete:
                    {
                        var found = PlcOps.RequireBlockOrType(plc, item.Targets.FirstOrDefault());
                        p.Before = SimaticMl.Parse(PlcOps.ExportXml(found.Item, withDefaults: false), language);
                        p.BeforeLabel = "will be deleted";
                        break;
                    }
                    case Staging.Kinds.Tags:
                    {
                        var parts = JsonNode.Parse(payload);
                        var constants = ((parts as JsonObject)?["constants"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
                        var proposed = (parts as JsonArray ?? (parts as JsonObject)?["tags"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
                        // a comment per language is shown with its languages
                        string Comment(JsonNode c) => c is JsonObject by ? string.Join(" | ", by.Select(l => l.Key + ": " + l.Value)) : c?.ToString();
                        var names = new HashSet<string>(proposed.Select(t => t["name"]?.GetValue<string>() ?? ""), StringComparer.OrdinalIgnoreCase);
                        var current = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                        var currentConstants = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                        try
                        {
                            var list = (Dictionary<string, object>)PlcOps.ListTags(plc, item.Targets.FirstOrDefault(), includeTags: true, whole: true);
                            foreach (var table in (IEnumerable<Dictionary<string, object>>)list["tables"])
                                if (table.TryGetValue("constants", out var there))
                                    foreach (var c in (IEnumerable<Dictionary<string, object>>)there) currentConstants[(string)c["name"]] = c;
                            foreach (var table in (IEnumerable<Dictionary<string, object>>)list["tables"])
                                if (table.TryGetValue("tags", out var tags))
                                    foreach (var tag in (IEnumerable<Dictionary<string, object>>)tags)
                                        if (names.Contains(tag["name"] as string ?? "")) current[(string)tag["name"]] = tag;
                        }
                        catch { /* the table does not exist yet */ }
                        string Line(string name, object type, object address, object comment) =>
                            name + "  :  " + type + "  @ " + address + (string.IsNullOrEmpty(comment as string) ? "" : "   // " + comment);
                        p.BeforeText = string.Join("\n", proposed.Select(t => t["name"]?.GetValue<string>()).Where(n => n != null && current.ContainsKey(n))
                            .Select(n => Line(n, current[n]["data_type"], current[n]["address"], current[n]["comment"])));
                        p.AfterText = string.Join("\n", proposed.Select(t =>
                        {
                            var n = t["name"]?.GetValue<string>();
                            current.TryGetValue(n ?? "", out var old);
                            return Line(n, t["data_type"]?.GetValue<string>() ?? old?["data_type"], t["address"]?.GetValue<string>() ?? old?["address"], Comment(t["comment"]) ?? old?["comment"]);
                        }));
                        string ConstantLine(string name, object type, object value, object comment) =>
                            "constant " + name + "  :  " + type + "  = " + value + (string.IsNullOrEmpty(comment as string) ? "" : "   // " + comment);
                        string Joined(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + "\n" + b;
                        p.BeforeText = Joined(string.Join("\n", constants.Select(c => c["name"]?.ToString()).Where(n => n != null && currentConstants.ContainsKey(n))
                            .Select(n => ConstantLine(n, currentConstants[n]["data_type"], currentConstants[n]["value"], currentConstants[n]["comment"]))), p.BeforeText);
                        p.AfterText = Joined(string.Join("\n", constants.Select(c =>
                        {
                            currentConstants.TryGetValue(c["name"]?.ToString() ?? "", out var old);
                            return ConstantLine(c["name"]?.ToString(), c["data_type"]?.ToString() ?? old?["data_type"], c["value"]?.ToString() ?? old?["value"], Comment(c["comment"]) ?? old?["comment"]);
                        })), p.AfterText);
                        p.BeforeLabel = current.Count + currentConstants.Count(c => constants.Any(n => string.Equals(n["name"]?.ToString(), c.Key, StringComparison.OrdinalIgnoreCase))) == 0 ? "new tags" : "current tags";
                        p.Title = item.Summary;
                        break;
                    }
                }
            }
            catch (Exception e) { p.Error = Offline.PlainWords.Said(e); }
            return p;
        }

        /// <summary>
        /// For the block as it is now: which networks / steps the proposal changes or removes, and the operands that change there.
        /// Null when the proposal is not a drawable block (SCL source, tags).
        /// </summary>
        public (Dictionary<string, DiffKind> marks, Dictionary<string, HashSet<string>> texts, string summary)? MarksOnCurrent()
        {
            if (Before == null || BeforeText != null) return null;
            var diff = BlockDiff.Compare(Before, After);
            var marks = diff.Parts.Where(p => p.OldKey != null && p.Kind != DiffKind.Same)
                .ToDictionary(p => p.OldKey, p => p.Kind == DiffKind.Removed ? DiffKind.Removed : DiffKind.Changed);
            var texts = diff.Parts.Where(p => p.OldKey != null && p.RemovedTexts.Count > 0).ToDictionary(p => p.OldKey, p => p.RemovedTexts);
            return (marks, texts, After == null ? "the block will be deleted" : diff.Summary);
        }

        public Control CreateView()
        {
            if (Error != null) return new Label { Text = "The preview could not be built: " + Error, Padding = new Padding(24), UseMnemonic = false };
            if (BeforeText != null) return new CompareView(Title, BeforeText, AfterText, BeforeLabel, Item.ByPerson ? "chosen in the app" : "from Claude");
            return new CompareView(Before, After, BeforeLabel, Item.Kind == Staging.Kinds.Delete ? "deleted" : "from Claude", "Now in TIA Portal", "Proposed");
        }
    }

    /// <summary>Bar above a pending change: what it is, Apply to TIA Portal, Discard.</summary>
    internal sealed class PendingBanner : Panel, IThemed
    {
        readonly Label text;
        readonly FlowLayoutPanel buttons;

        public event Action ApplyRequested;
        public event Action DiscardRequested;
        public event Action ReviewRequested;

        /// <param name="what">Optional: what the change does to this block ("network 2 changed, 1 added").</param>
        public PendingBanner(Staging.Item item, bool withReview = false, string what = null)
        {
            Height = 44;
            Padding = new Padding(16, 0, 8, 0);
            text = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true, Tag = "theme:skip",
                Text = (Switches.ReadOnly ? "Read-only, shown but not applied" : withReview ? "Claude proposes a change to this block (not in TIA Portal yet)" : "Waiting for review") +
                       " · " + item.Time.ToString("HH:mm") + "  ·  " + KindText(item) + ": " + (what ?? item.Summary) +
                       (item.Status == Staging.States.Failed ? "  ·  last apply failed: " + Tia.FailureWords.ForPeople(item.Result) : ""),
            };
            buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
            if (withReview)
                buttons.Controls.Add(new FlatButton("Review", "link", (s, e) => ReviewRequested?.Invoke(), "Now and proposed side by side, opened at the first change"));
            if (!Switches.ReadOnly)   // read-only: shown, not applied (reviewer, 2026-12-10)
                buttons.Controls.Add(new FlatButton("Apply to TIA Portal", "play", (s, e) => ApplyRequested?.Invoke(), "Carry out this change in TIA Portal (with a backup)") { Primary = true });
            buttons.Controls.Add(new FlatButton("Discard", "close", (s, e) => DiscardRequested?.Invoke(), "Throw this change away; TIA Portal stays as it is"));
            Controls.Add(text);
            Controls.Add(buttons);
            ApplyTheme(Theme.Current);
        }

        internal static string KindText(Staging.Item item)
        {
            switch (item.Kind)
            {
                case Staging.Kinds.Source: return "SCL source";
                case Staging.Kinds.Xml: return "imported block file";
                case Staging.Kinds.Tags: return "tags";
                case Staging.Kinds.Delete: return "delete";
                case Staging.Kinds.Restore: return "restore";
                case Staging.Kinds.Module: return "new module";
                case Staging.Kinds.Network: return "network settings";
                case Staging.Kinds.IoSystem: return "IO system";
                case Staging.Kinds.Port: return "port setting";
                default: return item.Kind;
            }
        }

        public static Color PendingColor(Palette p) => p.Dark ? Color.FromArgb(167, 139, 250) : Color.FromArgb(124, 58, 237);

        public void ApplyTheme(Palette p)
        {
            BackColor = ModernTree.Blend(p.Surface, PendingColor(p), p.Dark ? 0.18f : 0.10f);
            text.BackColor = BackColor;
            text.ForeColor = p.Text;
            text.Font = Theme.Font(9f);
            buttons.BackColor = BackColor;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var b = new SolidBrush(PendingColor(Theme.Current))) e.Graphics.FillRectangle(b, 0, 0, 4, Height);
        }
    }
}
#endif
