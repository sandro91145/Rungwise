using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    /// <summary>All diagrams of a block, stacked: a header (name, title, comment) followed by one diagram per network.</summary>
    internal sealed class BlockView
    {
        public BlockDocument Block { get; }
        public List<Diagram> Parts { get; } = new List<Diagram>();
        public float Width => Parts.Count == 0 ? 0 : Parts.Max(p => p.Width);
        public float Height => Parts.Sum(p => p.Height);

        /// <summary>
        /// The parts split into pages no taller than pageHeight, between parts (a part taller than a page gets one of its own).
        /// Seen: a 120-network FBD block was cut off after network ~60 in one 30000-px PNG.
        /// </summary>
        public List<List<Diagram>> Pages(float pageHeight, int maxParts = int.MaxValue)
        {
            var pages = new List<List<Diagram>> { new List<Diagram>() };
            float height = 0;
            foreach (var p in Parts.Take(maxParts))
            {
                if (pages[pages.Count - 1].Count > 0 && height + p.Height > pageHeight)
                {
                    pages.Add(new List<Diagram>());
                    height = 0;
                }
                pages[pages.Count - 1].Add(p);
                height += p.Height;
            }
            return pages;
        }

        /// <summary>The block header followed by the given diagrams (GRAPH single step view).</summary>
        public BlockView(BlockDocument block, IEnumerable<Diagram> parts) : this(block, headerOnly: true)
        {
            Parts.AddRange(parts);
        }

        public BlockView(BlockDocument block) : this(block, headerOnly: false) { }

        BlockView(BlockDocument block, bool headerOnly)
        {
            Block = block;
            var header = new Diagram();
            var name = "\"" + block.Name + "\"" + (string.IsNullOrEmpty(block.Number) ? "" : "  (" + ShortType(block.BlockType) + block.Number + ")") +
                       (string.IsNullOrEmpty(block.Language) ? "" : "  ·  " + block.Language);
            header.Text(0, 0, 2000, name, TextStyle.Header);
            float y = 22;
            if (!string.IsNullOrWhiteSpace(block.Title)) { header.Text(0, y, 2000, block.Title, TextStyle.Operand); y += 16; }
            if (!string.IsNullOrWhiteSpace(block.Comment))
                foreach (var line in block.Comment.Replace("\r", "").Split('\n')) { header.Text(0, y, 2000, line, TextStyle.Comment); y += 16; }
            header.Width = NetworkLayout.TextWidth(name, TextStyle.Header);
            header.Height = y + 10;
            header.Key = "HEAD";
            Parts.Add(header);
            if (headerOnly) return;

            if (block.Graph != null)
            {
                foreach (var section in GraphLayout.Sections(block))
                {
                    try { Parts.Add(GraphLayout.BuildSection(section)); }
                    catch (Exception e)
                    {
                        var d = new Diagram { Width = 600, Height = 40 };
                        d.Text(0, 0, 2000, section.Header + ": could not be drawn (" + Offline.PlainWords.Said(e).TrimEnd('.') + ")", TextStyle.Muted);
                        Parts.Add(d);
                    }
                }
                return;
            }

            foreach (var network in block.Networks)
            {
                try
                {
                    var d = NetworkLayout.Build(network, block.Language);
                    d.Key = "N" + Parts.Count;   // network 1 is part 1 (part 0 is the header)
                    Parts.Add(d);
                }
                catch (Exception e)
                {
                    var d = new Diagram { Width = 600, Height = 40, Key = "N" + Parts.Count };
                    d.Text(0, 0, 2000, "Network " + network.Index + ": could not be drawn (" + Offline.PlainWords.Said(e).TrimEnd('.') + ")", TextStyle.Muted);
                    Parts.Add(d);
                }
            }
            if (block.Networks.Count == 0)
            {
                var d = new Diagram { Width = 400, Height = 30 };
                d.Text(0, 0, 2000, block.Language == "GRAPH" ? "GRAPH sequences are not drawn yet." : "No networks.", TextStyle.Muted);
                Parts.Add(d);
            }
        }

        static string ShortType(string type) =>
            type == "GlobalDB" || type == "InstanceDB" || type == "ArrayDB" ? "DB" : type ?? "";
    }
}
