using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.App
{
    internal enum TreeKind { Project, Plc, BlocksRoot, TypesRoot, TagsRoot, Folder, Block, Type, TagTable }

    /// <summary>One node of the project tree, independent of the UI.</summary>
    internal sealed class TreeItem
    {
        public TreeKind Kind { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }        // e.g. "FB3 · SCL"
        public string BlockType { get; set; }     // OB, FB, FC, GlobalDB, InstanceDB, UDT
        public string Language { get; set; }
        public string Plc { get; set; }           // PLC label, for opening items
        public string Path { get; set; }          // project: its file (two copies of a project can have the same name)
        public bool Inconsistent { get; set; }
        public List<TreeItem> Children { get; } = new List<TreeItem>();

        public string Text => string.IsNullOrEmpty(Detail) ? Name : Name + "  [" + Detail + "]";
    }

    /// <summary>Reads the open project's structure through Openness (run it on the TIA worker thread).</summary>
    internal static class ProjectTree
    {
        /// <summary>A block's name for a tab or a list; with its PLC when the project has more than one (mirror PLCs have the same block names).</summary>
        internal static string NameWithPlc(string name, string plc, int plcs) => plcs > 1 && !string.IsNullOrEmpty(plc) ? name + " (" + plc + ")" : name;

        /// <summary>
        /// What tells tabs of the same name apart, one text (or null) per tab: for files the folder where their paths part, else
        /// <paramref name="tabs"/>' own place, e.g. "TIA Portal". Seen by the owner (2026-12-23): three tabs called "Main".
        /// </summary>
        internal static List<string> TabPlaces(IList<(string title, string file, string place)> tabs)
        {
            string[] Folders(string file) => (Path.GetDirectoryName(file) ?? "").Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).Reverse().ToArray();
            var result = new List<string>();
            foreach (var (title, file, place) in tabs)
            {
                var same = tabs.Where(t => string.Equals(t.title, title, StringComparison.OrdinalIgnoreCase)).ToList();
                if (same.Count < 2) { result.Add(null); continue; }
                if (file == null) { result.Add(place); continue; }
                var mine = Folders(file);
                var others = same.Where(t => t.file != null && !string.Equals(t.file, file, StringComparison.OrdinalIgnoreCase)).Select(t => Folders(t.file)).ToList();
                // from the file upwards: the first folder that no other one has at that height
                var at = Enumerable.Range(0, mine.Length).FirstOrDefault(i => others.All(o => i >= o.Length || !string.Equals(o[i], mine[i], StringComparison.OrdinalIgnoreCase)));
                result.Add(mine.Length > 0 ? mine[at] : place);
            }
            return result;
        }

        /// <summary>How many PLCs the tree shows.</summary>
        internal static int PlcCount(TreeItem root) => root?.Children.Count(c => c.Kind == TreeKind.Plc) ?? 0;

        public static TreeItem Build(TiaSession session)
        {
            var project = session.Project;
            var root = new TreeItem { Kind = TreeKind.Project, Name = Late.Str(project, "Name") ?? "Project", Path = TiaSession.ProjectPath(project) };
            foreach (var plc in session.Plcs)
            {
                var plcNode = new TreeItem { Kind = TreeKind.Plc, Name = plc.Label, Detail = Late.Str(plc.DeviceItem, "TypeIdentifier")?.Replace("OrderNumber:", ""), Plc = plc.Label };
                var blocks = new TreeItem { Kind = TreeKind.BlocksRoot, Name = "Program blocks", Plc = plc.Label };
                AddGroup(blocks, Late.TryGet(plc.Software, "BlockGroup"), "Blocks", plc.Label, isType: false);
                var types = new TreeItem { Kind = TreeKind.TypesRoot, Name = "PLC data types", Plc = plc.Label };
                AddGroup(types, Late.TryGet(plc.Software, "TypeGroup"), "Types", plc.Label, isType: true);
                var tags = new TreeItem { Kind = TreeKind.TagsRoot, Name = "PLC tags", Plc = plc.Label };
                AddTagGroup(tags, Late.TryGet(plc.Software, "TagTableGroup"), plc.Label);
                plcNode.Children.Add(blocks);
                plcNode.Children.Add(types);
                plcNode.Children.Add(tags);
                root.Children.Add(plcNode);
            }
            return root;
        }

        static void AddGroup(TreeItem parent, object group, string itemsProperty, string plc, bool isType)
        {
            if (group == null) return;
            foreach (var sub in Late.Items(Late.TryGet(group, "Groups")).OrderBy(g => Late.Str(g, "Name"), StringComparer.OrdinalIgnoreCase))
            {
                var folder = new TreeItem { Kind = TreeKind.Folder, Name = Late.Str(sub, "Name"), Plc = plc };
                AddGroup(folder, sub, itemsProperty, plc, isType);
                parent.Children.Add(folder);
            }
            var items = Late.Items(Late.TryGet(group, itemsProperty)).Select(item => isType ? TypeItem(item, plc) : BlockItem(item, plc));
            parent.Children.AddRange(items.OrderBy(i => SortKey(i)).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase));
        }

        static TreeItem BlockItem(object block, string plc)
        {
            var type = block.GetType().Name;
            var number = Late.TryGet(block, "Number");
            var language = Late.Str(block, "ProgrammingLanguage");
            var shortType = type.EndsWith("DB", StringComparison.Ordinal) ? "DB" : type;
            return new TreeItem
            {
                Kind = TreeKind.Block,
                Name = Late.Str(block, "Name"),
                BlockType = type,
                Language = language,
                Detail = shortType + number + (string.IsNullOrEmpty(language) || language == "DB" ? "" : " · " + language),
                Plc = plc,
                Inconsistent = Late.TryGet(block, "IsConsistent") is bool c && !c,
            };
        }

        static TreeItem TypeItem(object type, string plc) => new TreeItem
        {
            Kind = TreeKind.Type,
            Name = Late.Str(type, "Name"),
            BlockType = "UDT",
            Detail = "UDT",
            Plc = plc,
            Inconsistent = Late.TryGet(type, "IsConsistent") is bool c && !c,
        };

        static int SortKey(TreeItem i)
        {
            switch (i.BlockType)
            {
                case "OB": return 0;
                case "FB": return 1;
                case "FC": return 2;
                default: return 3;
            }
        }

        static void AddTagGroup(TreeItem parent, object group, string plc)
        {
            if (group == null) return;
            foreach (var sub in Late.Items(Late.TryGet(group, "Groups")))
            {
                var folder = new TreeItem { Kind = TreeKind.Folder, Name = Late.Str(sub, "Name"), Plc = plc };
                AddTagGroup(folder, sub, plc);
                parent.Children.Add(folder);
            }
            foreach (var table in Late.Items(Late.TryGet(group, "TagTables")))
            {
                var count = Late.Items(Late.TryGet(table, "Tags")).Count;
                var isDefault = Late.TryGet(table, "IsDefault") is bool d && d;
                parent.Children.Add(new TreeItem
                {
                    Kind = TreeKind.TagTable,
                    Name = Late.Str(table, "Name"),
                    Detail = count + " tags" + (isDefault ? " · default" : ""),
                    Plc = plc,
                });
            }
        }

        /// <summary>What the viewer shows for a block or type.</summary>
        internal sealed class OpenedItem
        {
            public TreeItem Item;
            public string Xml;          // LAD / FBD / GRAPH (export)
            public string Source;       // SCL / STL / DB / UDT (generated source)
            public List<Dictionary<string, object>> Tags;   // tag table
            public string Error;
            public string Language;     // of its titles and comments: the project's editing language

            // what Claude changed (filled when the block has an unseen change)
            public Viewer.BlockDocument Before, After;
            public Viewer.BlockDiff Diff;
            public string BeforeLabel, CompareError;
        }

        /// <summary>
        /// Adds the compare with the version before a change: the backup made before Claude's first unseen change, and the block now.
        /// Runs on the TIA thread (the current XML of SCL/DB blocks is exported for it).
        /// </summary>
        public static void AttachChange(TiaSession session, OpenedItem opened, string beforeBackup)
        {
            if (opened.Item.Kind == TreeKind.TagTable || opened.Error != null) return;
            try
            {
                var xml = opened.Xml;
                if (xml == null)
                {
                    var plc = session.ResolvePlc(opened.Item.Plc);
                    xml = PlcOps.ExportXml(PlcOps.RequireBlockOrType(plc, opened.Item.Name).Item, withDefaults: false);
                }
                opened.After = Viewer.SimaticMl.Parse(xml, opened.Language);
                if (beforeBackup != null)
                {
                    var entry = Backups.Find(beforeBackup);
                    if (entry.IsSource) throw new InvalidOperationException("the version before was saved as " + entry.Format.ToUpperInvariant() + " source (" + entry.XmlPath + ")");
                    opened.Before = Viewer.SimaticMl.Parse(System.IO.File.ReadAllText(entry.XmlPath), opened.Language);
                    opened.BeforeLabel = "backup " + entry.Created.ToString("yyyy-MM-dd HH:mm");
                }
                else opened.BeforeLabel = "did not exist";
                opened.Diff = Viewer.BlockDiff.Compare(opened.Before, opened.After);
            }
            catch (Exception e) { opened.CompareError = "compare not available: " + Offline.PlainWords.Said(e); }
        }

        /// <summary>Loads a block, type or tag table for viewing.</summary>
        public static OpenedItem Open(TiaSession session, TreeItem item)
        {
            var opened = new OpenedItem { Item = item, Language = session.ShownCulture() };
            var plc = session.ResolvePlc(item.Plc);
            if (item.Kind == TreeKind.TagTable)
            {
                var list = (Dictionary<string, object>)PlcOps.ListTags(plc, item.Name, includeTags: true, whole: true);
                var table = ((IEnumerable<Dictionary<string, object>>)list["tables"]).FirstOrDefault();
                opened.Tags = table != null && table.TryGetValue("tags", out var t) ? ((IEnumerable<Dictionary<string, object>>)t).ToList() : new List<Dictionary<string, object>>();
                return opened;
            }

            var found = PlcOps.RequireBlockOrType(plc, item.Name);
            var language = found.IsType ? "UDT" : Late.Str(found.Item, "ProgrammingLanguage") ?? "";
            var textual = found.IsType || language == "SCL" || language == "STL" || language == "DB" || found.Item.GetType().Name.EndsWith("DB", StringComparison.Ordinal);
            try
            {
                if (textual)
                {
                    var read = (Dictionary<string, object>)PlcOps.ReadBlock(plc, item.Name, "auto", whole: true);   // a big STL block came without its content
                    if ((string)read["format"] == "source") opened.Source = (string)read["content"];
                    else opened.Xml = (string)read["content"];
                }
                else opened.Xml = PlcOps.ExportXml(found.Item, withDefaults: false);
            }
            catch (Exception e) when (Late.TryGet(found.Item, "IsConsistent") is bool c && !c)
            {
                opened.Error = "TIA Portal cannot export this block because it is inconsistent. Compile the PLC first, then open it again. (" + Offline.PlainWords.Said(e) + ")";
            }
            return opened;
        }
    }
}
