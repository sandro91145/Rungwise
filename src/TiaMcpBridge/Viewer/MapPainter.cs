#if NETFRAMEWORK
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using TiaMcpBridge.App;

namespace TiaMcpBridge.Viewer
{
    /// <summary>Draws a NetworkMap in the theme's colours. Nothing by colour alone: each kind has its sign, a device that would be cut off a cross, a finding a "!".</summary>
    internal static class MapPainter
    {
        public static void Paint(Graphics g, NetworkMap map, Palette p, float scale, int selected = -1, bool focused = false, ICollection<int> found = null)
        {
            var state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.ScaleTransform(scale, scale);
                var cut = selected < 0 ? new HashSet<int>() : new HashSet<int>(map.CutOff(selected));
                using (var name = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var bold = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var head = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var small = new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var port = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))   // as big as the names of the devices (owner, 2027-01-02: too small)
                using (var left = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                using (var text = new SolidBrush(p.Text))
                using (var muted = new SolidBrush(p.Muted))
                using (var plate = new SolidBrush(p.Surface))
                using (var cable = new Pen(p.Muted, 1.6f) { LineJoin = LineJoin.Round })
                using (var ring = new Pen(p.Muted, 1.6f) { LineJoin = LineJoin.Round, DashStyle = DashStyle.Dash })
                using (var chosen = new Pen(p.Accent, 3f) { LineJoin = LineJoin.Round })
                using (var edge = new Pen(p.Muted, 1.2f))
                using (var thick = new Pen(p.Text, 2.4f))
                using (var gone = new Pen(p.Error, 2f) { DashStyle = DashStyle.Dash })
                using (var cross = new Pen(p.Error, 2.4f))
                using (var warn = new SolidBrush(Color.FromArgb(0xC8, 0x1E, 0x12)))
                {
                    foreach (var (text1, box, less) in map.Heads) g.DrawString(text1, less ? small : head, less ? muted : text, new RectangleF(box.X, box.Y, box.W, box.H), left);
                    foreach (var line in map.Lines.OrderBy(l => l.extra ? 0 : 1).ThenBy(l => Touches(l.cable, selected) ? 1 : 0))
                        g.DrawLines(Touches(line.cable, selected) ? chosen : line.extra ? ring : cable, line.way.Select(w => new PointF(w.x, w.y)).ToArray());
                    foreach (var line in map.Lines)
                    {
                        g.DrawString(line.cable.FromPort + " – " + line.cable.ToPort, port, text, new RectangleF(line.label.X, line.label.Y, line.label.W, line.label.H), left);
                        if (line.cable.Check == null) continue;
                        var (x, y) = line.way[line.way.Count - 1];
                        g.FillEllipse(warn, x - 18, y - 8, 16, 16);
                        g.DrawString("!", bold, Brushes.White, new RectangleF(x - 18, y - 8, 16, 16), centre);
                    }
                    for (var i = 0; i < map.Devices.Count; i++)
                    {
                        var b = map.Boxes[i];
                        var device = map.Devices[i];
                        var control = device.Kind == DeviceKind.Controller;
                        using (var path = Theme.RoundedRect(new RectangleF(b.X, b.Y, b.W, b.H), 5))
                        {
                            g.FillPath(plate, path);
                            g.DrawPath(i == selected ? chosen : cut.Contains(i) ? gone : found != null && found.Contains(i) ? thick : control || device.Kind == DeviceKind.Switch ? thick : edge, path);
                        }
                        // the end of a name tells it from the next one: the cross takes the place of the sign, not of the name
                        if (cut.Contains(i)) { g.DrawLine(cross, b.X + 10, b.Y + 10, b.X + 20, b.Y + 20); g.DrawLine(cross, b.X + 20, b.Y + 10, b.X + 10, b.Y + 20); }
                        else Sign(g, device.Kind, b.X + 8, b.Y + 8, edge, text);
                        var room = device.Problem != null ? 52 : 34;
                        if (found != null && found.Contains(i)) using (var mark = new SolidBrush(p.Highlight)) g.FillRectangle(mark, b.X + 28, b.Y + 5, b.W - room, b.H - 10);
                        using (var ink = new SolidBrush(found != null ? found.Contains(i) ? p.HighlightText : p.Muted : p.Text))
                            g.DrawString(device.Name ?? "", control || device.Kind == DeviceKind.Switch ? bold : name, ink, new RectangleF(b.X + 28, b.Y, b.W - room, b.H), left);
                        if (device.Problem != null) g.DrawString("?", bold, text, new RectangleF(b.Right - 20, b.Y, 16, b.H), centre);
                        if (i != selected || !focused) continue;
                        using (var ringed = new Pen(p.Accent, 1.4f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(ringed, b.X - 5, b.Y - 5, b.W + 10, b.H + 10);
                    }
                }
            }
            finally { g.Restore(state); }
        }

        static bool Touches(MapCable cable, int device) => device >= 0 && (cable.From == device || cable.To == device);

        /// <summary>Controller: a box with a display. Switch: four sockets. Drive: a wave. Anything else: a plain box.</summary>
        static void Sign(Graphics g, DeviceKind kind, float x, float y, Pen line, Brush full)
        {
            if (kind == DeviceKind.Switch) { foreach (var (dx, dy) in new[] { (0f, 0f), (8f, 0f), (0f, 8f), (8f, 8f) }) g.FillRectangle(full, x + dx, y + dy, 6, 6); return; }
            g.DrawRectangle(line, x, y, 14, 14);
            if (kind == DeviceKind.Controller) g.FillRectangle(full, x + 3, y + 3, 8, 5);
            if (kind == DeviceKind.Drive) g.DrawBezier(line, x + 2, y + 7, x + 6, y - 1, x + 8, y + 15, x + 12, y + 7);
        }
    }
}
#endif
