#if NETFRAMEWORK
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using TiaMcpBridge.App;

namespace TiaMcpBridge.Viewer
{
    /// <summary>
    /// Draws a DeviceLayout with depth, in the theme's colours (backlog item 29, after the owner's sketch docs/port-view-sketch.html).
    /// Nothing is said by colour alone: a connected port has a plug, a free one an empty socket, one that is off says "off", one worth a look has a "!".
    /// </summary>
    internal static class DevicePainter
    {
        static Color C(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

        public static void Paint(Graphics g, DeviceLayout layout, Palette p, float scale, PortPicture selected = null, bool focused = false)
        {
            var state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.ScaleTransform(scale, scale);
                Color front = p.Dark ? C(0x59636C) : C(0xEEF1F3), top = p.Dark ? C(0x76818B) : C(0xFFFFFF), side = p.Dark ? C(0x30373D) : C(0xA3ADB5),
                      plate = p.Dark ? C(0x444D55) : C(0xC9D0D6), edge = p.Dark ? C(0x20262B) : C(0x8A959D), ink = p.Dark ? C(0xF4F6F8) : C(0x101214);
                using (var line = new Pen(edge, 1.2f))
                using (var inkBrush = new SolidBrush(ink))
                using (var plateBrush = new SolidBrush(plate))
                using (var sideBrush = new SolidBrush(side))
                using (var name = Font(15, FontStyle.Bold))
                using (var small = Font(11, FontStyle.Regular))
                using (var label = Font(14, FontStyle.Bold))
                using (var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (var upright = new StringFormat(StringFormatFlags.DirectionVertical | StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                {
                    // from the back to the front: the rails right of and below the head first
                    foreach (var rail in layout.Rails) Body(g, rail, front, top, side, line);
                    Body(g, layout.Head, front, top, layout.Rails.Count > 0 && layout.Rails[0].Y == layout.Head.Y ? Color.Empty : side, line);

                    foreach (var (module, box) in layout.Modules)
                    {
                        g.DrawLine(line, box.X, box.Y, box.X, box.Bottom);
                        g.DrawLine(line, box.X, box.Y, box.X + DeviceLayout.Depth, box.Y - DeviceLayout.Rise);
                        g.FillRectangle(plateBrush, box.X + 5, box.Y + 8, box.W - 10, 22);
                        g.DrawString(module.Slot ?? "", small, inkBrush, Rect(box.X + 1, box.Y + 8, box.W - 2, 22), centre);
                        g.DrawString(module.Name ?? "", small, inkBrush, Rect(box.X + 14, box.Y + 36, 18, box.H - (module.FailSafe != null ? 66 : 44)), upright);
                        // fail-safe in words, not only by the yellow
                        if (module.FailSafe == null) continue;
                        using (var yellow = new SolidBrush(C(0xF2C230))) g.FillRectangle(yellow, box.X + 4, box.Bottom - 26, box.W - 8, 18);
                        using (var black = new SolidBrush(C(0x101214))) g.DrawString(module.FailSafe, small, black, Rect(box.X + 4, box.Bottom - 26, box.W - 8, 18), centre);
                    }

                    var head = layout.Head;
                    g.DrawString(layout.Device.Name ?? "", name, inkBrush, Rect(head.X + 12, head.Y + 10, head.W - 20, 22), left);
                    if (layout.Display is Box screen)
                    {
                        using (var path = Theme.RoundedRect(Rect(screen.X, screen.Y, screen.W, screen.H), 5))
                        using (var dark = new SolidBrush(C(0x1C2329))) g.FillPath(dark, path);
                        using (var text = new Pen(C(0x9FB4C0), 5))
                            for (var i = 0; i < 3; i++) g.DrawLine(text, screen.X + 14, screen.Y + 24 + i * 22, screen.X + 14 + screen.W * new[] { .45f, .3f, .38f }[i], screen.Y + 24 + i * 22);
                    }

                    foreach (var (port, box) in layout.Ports) Port(g, port, box, p, port == selected, focused, ink, label, centre);
                }
            }
            finally { g.Restore(state); }
        }

        static void Body(Graphics g, Box b, Color front, Color top, Color side, Pen line)
        {
            const float dx = DeviceLayout.Depth, dy = DeviceLayout.Rise;
            using (var f = new SolidBrush(front)) g.FillRectangle(f, b.X, b.Y, b.W, b.H);
            var lid = new[] { new PointF(b.X, b.Y), new PointF(b.X + dx, b.Y - dy), new PointF(b.Right + dx, b.Y - dy), new PointF(b.Right, b.Y) };
            using (var t = new SolidBrush(top)) g.FillPolygon(t, lid);
            g.DrawPolygon(line, lid);
            if (!side.IsEmpty)
            {
                var wall = new[] { new PointF(b.Right, b.Y), new PointF(b.Right + dx, b.Y - dy), new PointF(b.Right + dx, b.Bottom - dy), new PointF(b.Right, b.Bottom) };
                using (var s = new SolidBrush(side)) g.FillPolygon(s, wall);
                g.DrawPolygon(line, wall);
            }
            g.DrawRectangle(line, b.X, b.Y, b.W, b.H);
        }

        static void Port(Graphics g, PortPicture port, Box box, Palette p, bool selected, bool focused, Color ink, Font font, StringFormat centre)
        {
            if (selected)
            {
                using (var path = Theme.RoundedRect(Rect(box.X + 2, box.Y + 2, box.W - 4, box.H - 4), 8))
                {
                    using (var fill = new SolidBrush(p.Surface)) g.FillPath(fill, path);
                    using (var ring = new Pen(focused ? p.Accent : ink, focused ? 4 : 3)) g.DrawPath(ring, path);
                }
                ink = p.Text;
            }
            float x = box.X + 10, y = box.Y + 9;
            using (var path = Theme.RoundedRect(Rect(x, y, 52, 42), 4))
            {
                using (var socket = new SolidBrush(C(0x20262B))) g.FillPath(socket, path);
                using (var rim = new Pen(C(0x66727B), 2)) g.DrawPath(rim, path);
            }
            if (port.Partner != null)
            {
                using (var path = Theme.RoundedRect(Rect(x + 10, y + 8, 32, 26), 3))
                using (var plug = new SolidBrush(port.Off ? C(0x66727B) : C(0x0E8A57))) g.FillPath(plug, path);
                if (!port.Off) using (var pin = new Pen(Color.FromArgb(190, 255, 255, 255), 2))
                    for (var i = 0; i < 3; i++) g.DrawLine(pin, x + 18 + i * 8, y + 14, x + 18 + i * 8, y + 28);
            }
            else if (!port.Off)
            {
                var hole = new[] { new PointF(x + 12, y + 10), new PointF(x + 40, y + 10), new PointF(x + 40, y + 24), new PointF(x + 33, y + 24), new PointF(x + 33, y + 31),
                                   new PointF(x + 19, y + 31), new PointF(x + 19, y + 24), new PointF(x + 12, y + 24) };
                using (var empty = new SolidBrush(C(0x0A0C0E))) g.FillPolygon(empty, hole);
                using (var rim = new Pen(C(0x66727B), 1)) g.DrawPolygon(rim, hole);
            }
            using (var brush = new SolidBrush(ink)) g.DrawString(port.Label, font, brush, Rect(box.X + 2, box.Y + 54, box.W - 4, 20), centre);
            // in the socket, so that a long label cannot push it out
            if (port.Off) using (var white = new SolidBrush(Color.White)) g.DrawString("off", font, white, Rect(x, y + 1, 52, 40), centre);
            if (!port.Check) return;
            using (var red = new SolidBrush(C(0xC91C10))) g.FillEllipse(red, x + 42, y - 9, 22, 22);
            using (var white = new SolidBrush(Color.White)) g.DrawString("!", font, white, Rect(x + 42, y - 9, 22, 22), centre);
        }

        /// <summary>In units of the drawing (pixels at 100 %), whatever the screen's DPI: the whole picture is scaled at once.</summary>
        static Font Font(float size, FontStyle style) => new Font("Segoe UI", size, style, GraphicsUnit.Pixel);
        static RectangleF Rect(float x, float y, float w, float h) => new RectangleF(x, y, w, h);
    }
}
#endif
