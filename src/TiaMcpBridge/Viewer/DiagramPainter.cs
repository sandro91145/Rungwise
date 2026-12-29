#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace TiaMcpBridge.Viewer
{
    /// <summary>Draws diagrams with GDI+ (used by the app and by --render-block).</summary>
    internal sealed class DiagramPainter : IDisposable
    {
        readonly Dictionary<TextStyle, Font> fonts = new Dictionary<TextStyle, Font>();
        readonly App.Palette palette;
        readonly Pen line, thick, frame;
        readonly Brush boxFill, codeFill, highlightFill, highlightText, back;

        /// <summary>Texts that changed (compare / change marks): drawn with an amber background.</summary>
        public HashSet<string> Emphasis { get; set; }

        /// <summary>Boxes, contacts and wires that changed: drawn in amber, thicker.</summary>
        public HashSet<Prim> EmphasisPrims { get; set; }

        /// <summary>Operand to highlight (cross-references): operands equal to it or members of it, and code lines containing it.</summary>
        public string Highlight { get; set; }

        bool IsHighlighted(TextPrim t)
        {
            if (string.IsNullOrEmpty(Highlight)) return false;
            if (t.Style == TextStyle.Code) return t.Text.IndexOf(Highlight.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
            if (t.Style != TextStyle.Operand) return false;
            var h = CrossReference.Normalize(Highlight);
            var o = CrossReference.Normalize(t.Text);
            return o == h || (o.StartsWith(h, StringComparison.Ordinal) && o.Length > h.Length && (o[h.Length] == '.' || o[h.Length] == '['));
        }

        /// <summary>Painter with the given colours (default: light, as used for PNG exports).</summary>
        public DiagramPainter(App.Palette palette = null)
        {
            this.palette = palette ?? App.Theme.Light;
            var p = this.palette;
            line = new Pen(p.DiagramLine, 1.2f);
            thick = new Pen(p.DiagramLine, 2.4f);
            frame = new Pen(p.DiagramBoxBorder, 1f);
            boxFill = new SolidBrush(p.DiagramBoxFill);
            codeFill = new SolidBrush(p.CodeBack);
            highlightFill = new SolidBrush(p.Highlight);
            highlightText = new SolidBrush(p.HighlightText);
            back = new SolidBrush(p.DiagramBack);
            // in pixels: a diagram is laid out for 96 DPI and zoomed as a whole; in points only the texts grew, and were cut off (2026-12-28)
            Font F(string family, float points, FontStyle style = FontStyle.Regular) => new Font(family, points * 96 / 72, style, GraphicsUnit.Pixel);
            fonts[TextStyle.Operand] = F("Segoe UI", 8.25f);
            fonts[TextStyle.Pin] = F("Segoe UI", 7.5f);
            fonts[TextStyle.BoxTitle] = F("Segoe UI", 8.5f, FontStyle.Bold);
            fonts[TextStyle.Header] = F("Segoe UI", 9.5f, FontStyle.Bold);
            fonts[TextStyle.Comment] = F("Segoe UI", 8.25f, FontStyle.Italic);
            fonts[TextStyle.Code] = F("Consolas", 9f);
            fonts[TextStyle.Muted] = F("Segoe UI", 8.25f, FontStyle.Italic);
            fonts[TextStyle.Symbol] = F("Segoe UI", 8.5f, FontStyle.Bold);
        }

        Color ColorOf(TextStyle s)
        {
            var p = palette;
            switch (s)
            {
                case TextStyle.Header: return p.DiagramHeader;
                case TextStyle.Comment: return p.DiagramComment;
                case TextStyle.Pin: return p.DiagramPin;
                case TextStyle.Muted: return p.Muted;
                case TextStyle.Operand: return p.DiagramOperand;
                case TextStyle.Code: return p.CodeText;
                default: return p.DiagramText;
            }
        }

        public void Paint(Graphics g, Diagram d, float ox, float oy)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            foreach (var item in d.Items)
            {
                switch (item)
                {
                    case Prim e when EmphasisPrims != null && EmphasisPrims.Contains(e) && !(e is TextPrim):
                        using (var glow = new Pen(Color.FromArgb(palette.Dark ? 150 : 110, palette.Warning), 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        using (var strong = new Pen(palette.Warning, 2.2f))
                        {
                            switch (e)
                            {
                                case RectPrim er:
                                    using (var fill = new SolidBrush(Color.FromArgb(palette.Dark ? 60 : 40, palette.Warning)))
                                        g.FillRectangle(fill, ox + er.X, oy + er.Y, er.W, er.H);
                                    g.DrawRectangle(glow, ox + er.X, oy + er.Y, er.W, er.H);
                                    g.DrawRectangle(strong, ox + er.X, oy + er.Y, er.W, er.H);
                                    break;
                                case LinePrim el:
                                    g.DrawLine(glow, ox + el.X1, oy + el.Y1, ox + el.X2, oy + el.Y2);
                                    g.DrawLine(strong, ox + el.X1, oy + el.Y1, ox + el.X2, oy + el.Y2);
                                    break;
                                case ArcPrim ea:
                                    g.DrawArc(glow, ox + ea.X, oy + ea.Y, ea.W, ea.H, ea.Start, ea.Sweep);
                                    g.DrawArc(strong, ox + ea.X, oy + ea.Y, ea.W, ea.H, ea.Start, ea.Sweep);
                                    break;
                                case CirclePrim ec:
                                    g.DrawEllipse(glow, ox + ec.CX - ec.R, oy + ec.CY - ec.R, 2 * ec.R, 2 * ec.R);
                                    g.DrawEllipse(strong, ox + ec.CX - ec.R, oy + ec.CY - ec.R, 2 * ec.R, 2 * ec.R);
                                    break;
                            }
                        }
                        break;
                    case RectPrim r:
                        if (r.Fill) g.FillRectangle(r.H > 0 && r.W > 0 && r.X == 0 && r.Y == 0 ? codeFill : boxFill, ox + r.X, oy + r.Y, r.W, r.H);
                        g.DrawRectangle(frame, ox + r.X, oy + r.Y, r.W, r.H);
                        break;
                    case LinePrim l:
                        g.DrawLine(l.Thick ? thick : line, ox + l.X1, oy + l.Y1, ox + l.X2, oy + l.Y2);
                        break;
                    case ArcPrim a:
                        g.DrawArc(thick, ox + a.X, oy + a.Y, a.W, a.H, a.Start, a.Sweep);
                        break;
                    case CirclePrim c:
                        g.FillEllipse(back, ox + c.CX - c.R, oy + c.CY - c.R, 2 * c.R, 2 * c.R);
                        g.DrawEllipse(line, ox + c.CX - c.R, oy + c.CY - c.R, 2 * c.R, 2 * c.R);
                        break;
                    case TextPrim t:
                        if (Emphasis != null && Emphasis.Contains(t.Text))
                        {
                            var es = g.MeasureString(t.Text, fonts[t.Style]);
                            var ew = Math.Min(es.Width, Math.Max(t.W, 1));
                            var ex = t.Align == Align.Center ? t.X + (t.W - ew) / 2 : t.Align == Align.Right ? t.X + t.W - ew : t.X;
                            using (var em = new SolidBrush(Color.FromArgb(palette.Dark ? 110 : 90, palette.Warning)))
                                g.FillRectangle(em, ox + ex - 2, oy + t.Y - 1, ew + 4, Math.Min(es.Height, 17) + 2);
                            using (var line = new Pen(palette.Warning, 1.2f))
                                g.DrawLine(line, ox + ex - 2, oy + t.Y + Math.Min(es.Height, 17) + 1, ox + ex + ew + 2, oy + t.Y + Math.Min(es.Height, 17) + 1);
                        }
                        var lit = IsHighlighted(t);
                        if (lit)
                        {
                            var size = g.MeasureString(t.Text, fonts[t.Style]);
                            var w = Math.Min(size.Width, Math.Max(t.W, 1));
                            var hx = t.Align == Align.Center ? t.X + (t.W - w) / 2 : t.Align == Align.Right ? t.X + t.W - w : t.X;
                            g.FillRectangle(highlightFill, ox + hx - 1, oy + t.Y, w + 2, Math.Min(size.Height, 17));
                        }
                        using (var format = new StringFormat(StringFormatFlags.NoWrap)
                        {
                            Trimming = StringTrimming.EllipsisCharacter,
                            Alignment = t.Align == Align.Center ? StringAlignment.Center : t.Align == Align.Right ? StringAlignment.Far : StringAlignment.Near,
                        })
                        using (var brush = new SolidBrush(ColorOf(t.Style)))
                            g.DrawString(t.Text, fonts[t.Style], lit && t.Style != TextStyle.Code ? highlightText : brush, new RectangleF(ox + t.X, oy + t.Y, Math.Max(t.W, 1), 18), format);
                        break;
                }
            }
        }

        /// <summary>Height of one PNG page; a taller block goes on several pages (block.png, block.2.png, ...).</summary>
        public const int MaxPageHeight = 30000;

        /// <summary>
        /// Renders a whole block to PNG (used for previews and checking exports) and returns the files written. A block
        /// taller than one page is split between networks (seen: a 120-network FBD block was cut off after network ~60).
        /// </summary>
        public static List<string> RenderToPng(BlockView view, string path, int maxNetworks = 1000)
        {
            const int margin = 16;
            var pages = view.Pages(MaxPageHeight - 2 * margin, maxNetworks + 1);

            var written = new List<string>();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            for (var i = 0; i < pages.Count; i++)
            {
                float width = 1, height = 0;
                foreach (var p in pages[i]) { width = Math.Max(width, p.Width); height += p.Height; }
                var file = i == 0 ? path : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),
                                                        Path.GetFileNameWithoutExtension(path) + "." + (i + 1) + Path.GetExtension(path));
                using (var bmp = new Bitmap((int)Math.Ceiling(width) + 2 * margin, Math.Min((int)Math.Ceiling(height) + 2 * margin, MaxPageHeight)))
                using (var g = Graphics.FromImage(bmp))
                using (var painter = new DiagramPainter())
                {
                    g.Clear(Color.White);
                    float y = margin;
                    foreach (var p in pages[i])
                    {
                        painter.Paint(g, p, margin, y);
                        y += p.Height;
                    }
                    try { bmp.Save(file, ImageFormat.Png); }
                    catch { try { File.Delete(file); } catch { } throw; }   // half a picture is no picture
                }
                written.Add(file);
            }
            return written;
        }

        public void Dispose()
        {
            foreach (var f in fonts.Values) f.Dispose();
            line.Dispose();
            thick.Dispose();
            frame.Dispose();
            boxFill.Dispose();
            codeFill.Dispose();
            highlightFill.Dispose();
            highlightText.Dispose();
            back.Dispose();
        }
    }
}
#endif
