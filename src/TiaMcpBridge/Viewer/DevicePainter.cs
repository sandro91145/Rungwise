#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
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
                using (var printed = Font(12, FontStyle.Bold))   // what stands on the device itself (owner, 2027-01-02: in bold it is easier to read)
                using (var label = Font(14, FontStyle.Bold))
                using (var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (var upright = new StringFormat(StringFormatFlags.DirectionVertical | StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                {
                    // from the back to the front: the rails right of and below the head first
                    foreach (var rail in layout.Bodies) Body(g, rail, front, top, side, line);
                    Body(g, layout.Head, front, top, layout.Rails.Count > 0 && layout.Rails[0].Y == layout.Head.Y ? Color.Empty : side, line);

                    foreach (var (module, box) in layout.Modules)
                    {
                        g.DrawLine(line, box.X, box.Y, box.X, box.Bottom);
                        g.DrawLine(line, box.X, box.Y, box.X + DeviceLayout.Depth, box.Y - DeviceLayout.Rise);
                        if (layout.ShowsFront(module))
                        {
                            foreach (var mark in module.Front.Marks) Draw(g, mark, DeviceLayout.OnFront(module.Front, box, mark.Box), plate, edge, inkBrush, centre);
                            // a socket the project does not use: only its outline
                            foreach (var unused in module.Front.Spots.Where(s => !layout.Ports.Any(o => o.port.On == module && o.port.Spot == s)))
                            {
                                var s = DeviceLayout.OnFront(module.Front, box, unused.Socket);
                                g.DrawEllipse(line, s.X, s.Y, s.W, s.H);
                                g.DrawString(unused.Printed, printed, inkBrush, Rect(s.X, s.Y, s.W, s.H), centre);
                            }
                            var slim = box.W < 100;                                   // no room for the module's name: it is in the card
                            var place = module.Front.SlotAt is Box own ? DeviceLayout.OnFront(module.Front, box, own) : (Box?)null;
                            var slot = place is Box at ? Rect(at.X, at.Y, at.W, at.H) : slim ? Rect(box.X + 5, box.Y + 9, box.W - 10, 20) : Rect(box.X + 32, box.Y + 9, 58, 20);
                            g.FillRectangle(plateBrush, slot);
                            g.DrawString(module.Slot ?? "", printed, inkBrush, slot, centre);
                            if (module.FailSafe == null && !slim && place == null) g.DrawString(module.Name ?? "", small, inkBrush, Rect(box.X + 4, box.Bottom - 21, box.W - 8, 18), centre);
                        }
                        else
                        {
                        g.FillRectangle(plateBrush, box.X + 5, box.Y + 8, box.W - 10, 22);
                        g.DrawString(module.Slot ?? "", printed, inkBrush, Rect(box.X + 1, box.Y + 8, box.W - 2, 22), centre);
                        g.DrawString(module.Name ?? "", small, inkBrush, Rect(box.X + 14, box.Y + 36, 18, box.H - (module.FailSafe != null ? 66 : 44) - (layout.Ports.Any(o => o.port.IsModule && o.port.On == module) ? DeviceLayout.WholeH : 0)), upright);
                        }
                        // fail-safe in words, not only by the yellow
                        if (module.FailSafe == null) continue;
                        using (var yellow = new SolidBrush(C(0xF2C230))) g.FillRectangle(yellow, box.X + 4, box.Bottom - 26, box.W - 8, 18);
                        using (var black = new SolidBrush(C(0x101214))) g.DrawString(module.FailSafe, printed, black, Rect(box.X + 4, box.Bottom - 26, box.W - 8, 18), centre);
                    }

                    var head = layout.Head;
                    using (var under = new SolidBrush(p.Text))
                        g.DrawString(layout.Device.Name ?? "", name, layout.Shape.Spots == null ? inkBrush : under, Rect(layout.Title.X, layout.Title.Y, layout.Title.W, layout.Title.H), left);
                    foreach (var mark in layout.Shape.Marks) Draw(g, mark, layout.OnFront(mark.Box), plate, edge, inkBrush, centre);
                    if (layout.Display is Box screen)
                    {
                        using (var path = Theme.RoundedRect(Rect(screen.X, screen.Y, screen.W, screen.H), 5))
                        using (var dark = new SolidBrush(C(0x1C2329))) g.FillPath(dark, path);
                        using (var text = new Pen(C(0x9FB4C0), 5))
                            for (var i = 0; i < 3; i++) g.DrawLine(text, screen.X + 14, screen.Y + 24 + i * 22, screen.X + 14 + screen.W * new[] { .45f, .3f, .38f }[i], screen.Y + 24 + i * 22);
                    }

                    using (var beside = new SolidBrush(p.Text))
                        foreach (var (text, box) in layout.Continues) g.DrawString(text, small, beside, Rect(box.X, box.Y, box.W, box.H), left);
                    if (layout.FailSafe != null)
                    {
                        var at = layout.FailSafeAt;
                        var mark = Rect(at.X, at.Y, at.W, at.H);
                        using (var yellow = new SolidBrush(C(0xF2C230))) g.FillRectangle(yellow, mark);
                        using (var black = new SolidBrush(C(0x101214))) g.DrawString(layout.FailSafe, printed, black, mark, centre);
                    }

                    // the socket of a combo port that the project does not use: only its outline
                    foreach (var unused in (layout.Shape.Spots ?? new List<PortSpot>()).Where(s => !layout.Ports.Any(o => s.Is(o.port))))
                    {
                        var s = layout.OnFront(unused.Socket);
                        if (unused.Round) { g.DrawEllipse(line, s.X, s.Y, s.W, s.H); continue; }
                        using (var fill = new SolidBrush(plate)) g.FillRectangle(fill, s.X, s.Y, s.W, s.H);
                        g.DrawRectangle(line, s.X, s.Y, s.W, s.H);
                    }

                    foreach (var (port, box) in layout.Ports)
                    {
                        if (port.IsHousing) { Bar(g, port, box, p, port == selected, focused, ink, plate, edge, label, centre); continue; }
                        if (port.IsModule) { Terminals(g, port, box, p, port == selected, focused, ink, edge, label, centre); continue; }
                        if (port.IsSocket)
                        {
                            var module = layout.Modules.Find(m => m.module == port.On);
                            var real = layout.ShowsFront(port.On) ? port.Spot : null;
                            if (port.Spot?.Terminal == true) { Terminal(g, port, box, p, port == selected, focused, ink, plate, edge, printed, centre); continue; }
                            Socket(g, port, box, real == null ? new Box(box.X + (box.W - 44) / 2, box.Y + 8, 44, 44) : DeviceLayout.OnFront(module.module.Front, module.box, real.Socket), p, port == selected, focused, ink, plate, edge, label, centre);
                            continue;
                        }
                        if (port.IoLink) { Round(g, port, box, p, port == selected, focused, ink, label, centre); continue; }
                        var spot = layout.Shape.Spots?.Find(s => s.Is(port));
                        if (spot == null) Port(g, port, box, p, port == selected, focused, ink, label, centre);
                        else PortOnFront(g, port, box, layout.OnFront(spot.Socket), spot, p, port == selected, focused, ink, plate, edge, label, printed, centre);
                    }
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

        /// <summary>All inputs and outputs of one housing: a button under it with words, no picture of a socket.</summary>
        static void Bar(Graphics g, PortPicture port, Box box, Palette p, bool selected, bool focused, Color ink, Color plate, Color edge, Font font, StringFormat centre)
        {
            using (var path = Theme.RoundedRect(Rect(box.X + 1, box.Y + 1, box.W - 2, box.H - 2), 8))
            using (var fill = new SolidBrush(selected ? p.Surface : plate))
            using (var ring = selected ? new Pen(focused ? p.Accent : p.Text, 3) : new Pen(edge, 1.2f))
            using (var text = new SolidBrush(selected ? p.Text : ink))
            {
                g.FillPath(fill, path);
                g.DrawPath(ring, path);
                g.DrawString(port.Label, font, text, Rect(box.X + 4, box.Y, box.W - 8, box.H), centre);
            }
        }

        /// <summary>The inputs and outputs of a module whose sockets are not known: a sign for terminals, no picture of them.</summary>
        static void Terminals(Graphics g, PortPicture port, Box box, Palette p, bool selected, bool focused, Color ink, Color edge, Font font, StringFormat centre)
        {
            if (selected)
            {
                using (var path = Theme.RoundedRect(Rect(box.X + 1, box.Y + 1, box.W - 2, box.H - 2), 8))
                {
                    using (var fill = new SolidBrush(p.Surface)) g.FillPath(fill, path);
                    using (var ring = new Pen(focused ? p.Accent : ink, 3)) g.DrawPath(ring, path);
                }
                ink = p.Text;
            }
            var sign = Rect(box.X + (box.W - 22) / 2, box.Y + 6, 22, 20);
            using (var line = new Pen(selected ? ink : edge, 1.4f))
            {
                g.DrawRectangle(line, sign.X, sign.Y, sign.Width, sign.Height);
                foreach (var x in new[] { 4f, 13f }) foreach (var y in new[] { 3.5f, 11.5f }) g.DrawEllipse(line, sign.X + x, sign.Y + y, 5, 5);
            }
            using (var brush = new SolidBrush(ink)) g.DrawString(port.Label, font, brush, Rect(box.X, box.Y + 27, box.W, box.H - 29), centre);
        }

        /// <summary>A socket of an I/O module: an M12 as on the device, without the blue of IO-Link or the green of a cable: the project does not say what is plugged in.</summary>
        static void Socket(Graphics g, PortPicture port, Box box, Box s, Palette p, bool selected, bool focused, Color ink, Color plate, Color edge, Font font, StringFormat centre)
        {
            if (selected)
            {
                using (var path = Theme.RoundedRect(Rect(box.X + 1, box.Y + 1, box.W - 2, box.H - 2), 8))
                {
                    using (var fill = new SolidBrush(p.Surface)) g.FillPath(fill, path);
                    using (var ring = new Pen(focused ? p.Accent : ink, 3)) g.DrawPath(ring, path);
                }
                ink = p.Text;
            }
            using (var ring = new SolidBrush(plate)) g.FillEllipse(ring, s.X, s.Y, s.W, s.H);
            using (var line = new Pen(edge, 1.4f)) g.DrawEllipse(line, s.X, s.Y, s.W, s.H);
            using (var dark = new SolidBrush(C(0x20262B))) g.FillEllipse(dark, s.X + s.W * .16f, s.Y + s.H * .16f, s.W * .68f, s.H * .68f);
            using (var white = new SolidBrush(Color.White))
                foreach (var (x, y) in new[] { (.38f, .38f), (.62f, .38f), (.38f, .62f), (.62f, .62f), (.5f, .5f) }) g.FillEllipse(white, s.X + s.W * x - 2, s.Y + s.H * y - 2, 4, 4);
            using (var brush = new SolidBrush(ink)) g.DrawString(port.Label, font, brush, Rect(box.X + 2, s.Bottom, box.W - 4, box.Bottom - s.Bottom), centre);
        }

        /// <summary>A terminal for one wire that has an address: a frame with its name, where the others have only the name.</summary>
        static void Terminal(Graphics g, PortPicture port, Box box, Palette p, bool selected, bool focused, Color ink, Color plate, Color edge, Font font, StringFormat centre)
        {
            var at = Rect(box.X + 1, box.Y + 1, box.W - 2, box.H - 2);
            using (var fill = new SolidBrush(selected ? p.Surface : plate)) g.FillRectangle(fill, at);
            using (var line = new Pen(selected ? focused ? p.Accent : ink : edge, selected ? 3 : 1.4f)) g.DrawRectangle(line, at.X, at.Y, at.Width, at.Height);
            using (var brush = new SolidBrush(selected ? p.Text : ink)) g.DrawString(port.Label, font, brush, at, centre);
        }

        /// <summary>An IO-Link port: a round M12 socket, blue where the network ports are green, "off" in words.</summary>
        static void Round(Graphics g, PortPicture port, Box box, Palette p, bool selected, bool focused, Color ink, Font font, StringFormat centre)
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
            float cx = box.X + box.W / 2, cy = box.Y + 30;
            using (var rim = new SolidBrush(port.Off ? C(0x66727B) : C(0x2F6FB5))) g.FillEllipse(rim, cx - 22, cy - 22, 44, 44);
            using (var dark = new SolidBrush(C(0x20262B))) g.FillEllipse(dark, cx - 17, cy - 17, 34, 34);
            using (var white = new SolidBrush(Color.White))
                if (port.Off) g.DrawString("off", font, white, Rect(cx - 22, cy - 12, 44, 24), centre);
                else foreach (var (x, y) in new[] { (-7, -7), (7, -7), (-7, 7), (7, 7), (0, 0) }) g.FillEllipse(white, cx + x - 2, cy + y - 2, 4, 4);
            using (var brush = new SolidBrush(ink)) g.DrawString(port.Label.Replace("IO-Link ", ""), font, brush, Rect(box.X + 2, box.Y + 55, box.W - 4, 20), centre);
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

        static void Draw(Graphics g, Mark mark, Box b, Color plate, Color edge, Brush ink, StringFormat centre)
        {
            var r = Rect(b.X, b.Y, b.W, b.H);
            using (var line = new Pen(edge, 1.2f))
            using (var fill = new SolidBrush(plate))
            using (var dark = new SolidBrush(C(0x20262B)))
                switch (mark.Kind)
                {
                    case MarkKind.Line: g.DrawLine(line, b.X, b.Y, b.Right, b.Bottom); break;
                    case MarkKind.Panel: g.FillRectangle(fill, r); g.DrawRectangle(line, b.X, b.Y, b.W, b.H); break;
                    case MarkKind.Screw:
                        g.FillEllipse(fill, r); g.DrawEllipse(line, r);
                        g.DrawLine(line, b.X + b.W * .3f, b.Y + b.H / 2, b.X + b.W * .7f, b.Y + b.H / 2);
                        g.DrawLine(line, b.X + b.W / 2, b.Y + b.H * .3f, b.X + b.W / 2, b.Y + b.H * .7f);
                        break;
                    case MarkKind.Round:
                        using (var ring = new SolidBrush(mark.Yellow ? C(0xF2C230) : plate)) g.FillEllipse(ring, r);
                        g.DrawEllipse(line, r);
                        g.FillEllipse(dark, Rect(b.X + b.W * .2f, b.Y + b.H * .2f, b.W * .6f, b.H * .6f));
                        foreach (var (x, y) in new[] { (.38f, .38f), (.62f, .38f), (.38f, .62f), (.62f, .62f), (.5f, .5f) })
                            g.FillEllipse(fill, Rect(b.X + b.W * x - 2, b.Y + b.H * y - 2, 4, 4));
                        break;
                    case MarkKind.Led:
                        g.FillEllipse(fill, r); g.DrawEllipse(line, r);
                        using (var tiny = Font(9.5f, FontStyle.Bold))
                        using (var beside = new StringFormat(centre) { Alignment = mark.TextRight ? StringAlignment.Near : StringAlignment.Far, Trimming = StringTrimming.None })
                            g.DrawString(mark.Text, tiny, ink, mark.TextRight ? Rect(b.Right + 1, b.Y - 4, 30, b.H + 8) : Rect(b.X - 31, b.Y - 4, 30, b.H + 8), beside);
                        break;
                    case MarkKind.Button:
                        g.FillEllipse(fill, r); g.DrawEllipse(line, r);
                        using (var words = Font(12, FontStyle.Bold))
                        using (var whole = new StringFormat(centre) { Trimming = StringTrimming.None, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip })
                            g.DrawString(mark.Text, words, ink, r, whole);
                        break;
                    case MarkKind.Label:
                        using (var words = Font(12, FontStyle.Bold))
                        using (var whole = new StringFormat(centre) { Trimming = StringTrimming.None, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip })
                            g.DrawString(mark.Text, words, ink, r, whole);
                        break;
                    case MarkKind.Switches:
                        g.FillRectangle(dark, r);
                        for (var i = 0; i < mark.Count; i++) g.FillRectangle(fill, b.X + (i + .25f) * b.W / mark.Count, b.Y + b.H * .45f, b.W / mark.Count / 2, b.H * .4f);
                        break;
                }
        }

        /// <summary>A port at its place on the device. A push-pull socket: the raised, sloping housing, its metal flange with two screws, the RJ45 in it (after the owner's photos of 8110370). The same words and marks as on the general shapes.</summary>
        static void PortOnFront(Graphics g, PortPicture port, Box box, Box s, PortSpot spot, Palette p, bool selected, bool focused, Color ink, Color plate, Color edge, Font font, Font small, StringFormat centre)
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
            using (var brush = new SolidBrush(ink))
            {
                if (spot.Side != 0)
                {
                    var beside = spot.Side < 0 ? Rect(box.X + 2, box.Y, s.X - box.X - 2, box.H) : Rect(s.Right, box.Y, box.Right - s.Right - 2, box.H);
                    var other = spot.Printed != spot.Port;                                                   // the device prints another name than the project's
                    if (other) beside.Height -= 18;
                    g.DrawString(port.Label, font, brush, beside, centre);
                    if (other) g.DrawString(spot.Printed, small, brush, Rect(beside.X, box.Y + 18, beside.Width, box.H - 18), centre);
                }
                else g.DrawString(port.Label, font, brush, Rect(box.X + 2, box.Y + 8, box.W - 4, 20), centre);
                if (spot.Side == 0) g.DrawString(spot.Printed, small, brush, Rect(box.X + 2, box.Y + 27, box.W - 4, 16), centre);
            }
            if (spot.Round) RoundSocket(g, port, s, font, plate, edge, centre);
            else Rj45(g, port, s, spot.Plain, spot.Sfp == true, font, plate, edge, centre);
            if (!port.Check) return;
            using (var red = new SolidBrush(C(0xC91C10))) g.FillEllipse(red, s.Right - 14, s.Y - 12, 22, 22);
            using (var white = new SolidBrush(Color.White)) g.DrawString("!", font, white, Rect(s.Right - 14, s.Y - 12, 22, 22), centre);
        }

        /// <summary>A network port on an M12 socket: with a partner a green plug in it, free the four pins, "off" in words.</summary>
        static void RoundSocket(Graphics g, PortPicture port, Box s, Font font, Color plate, Color edge, StringFormat centre)
        {
            using (var ring = new SolidBrush(plate)) g.FillEllipse(ring, s.X, s.Y, s.W, s.H);
            using (var line = new Pen(edge, 1.2f)) g.DrawEllipse(line, s.X, s.Y, s.W, s.H);
            using (var fill = new SolidBrush(port.Partner != null && !port.Off ? C(0x0E8A57) : C(0x20262B)))
                g.FillEllipse(fill, s.X + s.W * .14f, s.Y + s.H * .14f, s.W * .72f, s.H * .72f);
            using (var white = new SolidBrush(Color.White))
                if (port.Off) g.DrawString("off", font, white, Rect(s.X - 4, s.Y, s.W + 8, s.H), centre);
                else foreach (var (x, y) in new[] { (.4f, .4f), (.6f, .4f), (.4f, .6f), (.6f, .6f) }) g.FillEllipse(white, s.X + s.W * x - 2, s.Y + s.H * y - 2, 4, 4);
        }

        static void Rj45(Graphics g, PortPicture port, Box s, bool plain, bool sfp, Font font, Color plate, Color edge, StringFormat centre)
        {
            float cx = s.X + s.W / 2;
            using (var line = new Pen(edge, 1.2f))
            using (var body = new SolidBrush(plate))
            using (var dark = new SolidBrush(C(0x20262B)))
            using (var rim = new Pen(C(0x66727B), 2))
            {
                if (!plain)
                {
                    var slope = new[] { new PointF(cx - 33, s.Y - 4), new PointF(cx - 24, s.Y - 28), new PointF(cx + 24, s.Y - 28), new PointF(cx + 33, s.Y - 4) };
                    g.FillPolygon(body, slope); g.DrawPolygon(line, slope);
                    g.FillRectangle(body, cx - 33, s.Y - 4, 66, s.H + 8); g.DrawRectangle(line, cx - 33, s.Y - 4, 66, s.H + 8);
                    foreach (var x in new[] { cx - 27, cx + 27 })
                    {
                        g.DrawEllipse(line, x - 4, s.Y + s.H / 2 - 4, 8, 8);
                        g.DrawLine(line, x - 2, s.Y + s.H / 2, x + 2, s.Y + s.H / 2);
                    }
                }
                using (var path = Theme.RoundedRect(Rect(cx - 21, s.Y, 42, s.H), 5)) { g.FillPath(dark, path); g.DrawPath(rim, path); }
            }
            if (port.Off) using (var white = new SolidBrush(Color.White)) g.DrawString("off", font, white, Rect(s.X, s.Y, s.W, s.H), centre);
            else if (port.Partner != null)
            {
                using (var path = Theme.RoundedRect(Rect(cx - 17, s.Y + 8, 34, s.H - 16), 4))
                using (var plug = new SolidBrush(C(0x0E8A57))) g.FillPath(plug, path);
                using (var pin = new Pen(Color.FromArgb(190, 255, 255, 255), 2))
                    for (var i = 0; i < 4; i++) g.DrawLine(pin, cx - 12 + i * 8, s.Y + 16, cx - 12 + i * 8, s.Bottom - 16);
            }
            else if (sfp)
            {
                using (var empty = new SolidBrush(C(0x0A0C0E)))
                using (var rim = new Pen(C(0x9FB4C0), 1.5f))
                    foreach (var x in new[] { cx - 9, cx + 9 }) { g.FillEllipse(empty, x - 6, s.Y + s.H / 2 - 6, 12, 12); g.DrawEllipse(rim, x - 6, s.Y + s.H / 2 - 6, 12, 12); }
            }
            else
            {
                float t = s.Y + 10, b = s.Bottom - 8;
                var hole = new[] { new PointF(cx - 17, t), new PointF(cx + 17, t), new PointF(cx + 17, b - 9), new PointF(cx + 8, b - 9), new PointF(cx + 8, b), new PointF(cx - 8, b), new PointF(cx - 8, b - 9), new PointF(cx - 17, b - 9) };
                using (var empty = new SolidBrush(C(0x0A0C0E))) g.FillPolygon(empty, hole);
                using (var rim = new Pen(C(0x66727B), 1)) g.DrawPolygon(rim, hole);
            }
        }

        /// <summary>In units of the drawing (pixels at 100 %), whatever the screen's DPI: the whole picture is scaled at once.</summary>
        static Font Font(float size, FontStyle style) => new Font("Segoe UI", size, style, GraphicsUnit.Pixel);
        static RectangleF Rect(float x, float y, float w, float h) => new RectangleF(x, y, w, h);
    }
}
#endif
