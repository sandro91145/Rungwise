using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    internal enum DeviceKind { Controller, IoStation, Switch, Drive, Other }

    /// <summary>A device as the drawing needs it (backlog item 29): from the project's data, or made up in a test.</summary>
    internal sealed class DevicePicture
    {
        public string Name, Type, Article;
        public DeviceKind Kind = DeviceKind.Other;
        /// <summary>What is plugged in beside the head, by slot.</summary>
        public List<ModulePicture> Modules = new List<ModulePicture>();
        public List<PortPicture> Ports = new List<PortPicture>();
    }

    internal sealed class ModulePicture
    {
        public string Slot, Name;
        /// <summary>The words of the yellow mark: "F" (fail-safe), "F part" (only some of its addresses), "F ?" (could not be read). Null: standard, no mark.</summary>
        public string FailSafe;
    }

    internal sealed class PortPicture
    {
        /// <summary>Unique in the device: two interfaces can both have a P1.</summary>
        public string Key;
        public string Label;
        /// <summary>"Switch_1 P3", or null when nothing is connected.</summary>
        public string Partner;
        public bool Off, Check;
        /// <summary>For the settings beside the drawing: "X1, P1R (Port_1)", where the partner is, what to check, and each setting in words.</summary>
        public string Title, PartnerKey, PartnerDevice;
        public List<string> Checks = new List<string>();
        public readonly List<(string name, string value)> Settings = new List<(string, string)>();

        /// <summary>For a screen reader and the tip: everything the picture says, in words.</summary>
        public string InWords => "Port " + Label + (Partner == null ? ", free" : ", connected to " + Partner) + (Off ? ", off" : "") + (Check ? ", worth a look" : "");
    }

    /// <summary>
    /// One general shape, as data: sizes in units (about a pixel at 100 %), apart from the code that draws it, so a better drawing of one
    /// article can be added later by adding a shape (item 33). Never a photo, a logo or a picture out of TIA Portal or a GSD file.
    /// </summary>
    internal sealed class DeviceShape
    {
        public DeviceKind Kind;
        public string Words;
        /// <summary>Order number or GSD name begins with this: a shape for that article only. Null: the general shape of its kind.</summary>
        public string Article;
        /// <summary>The head: at least this big; it grows with its ports.</summary>
        public float Width, Height;
        /// <summary>Height above the ports that holds the name and, if any, the display.</summary>
        public float Top;
        public bool Display;
        public int PortsPerRow;

        public static readonly List<DeviceShape> All = new List<DeviceShape>
        {
            new DeviceShape { Kind = DeviceKind.Controller, Words = "Controller", Width = 190, Height = 300, Top = 160, Display = true, PortsPerRow = 2 },
            new DeviceShape { Kind = DeviceKind.IoStation, Words = "I/O station", Width = 170, Height = 240, Top = 60, PortsPerRow = 2 },
            new DeviceShape { Kind = DeviceKind.Switch, Words = "Switch", Width = 380, Height = 220, Top = 46, PortsPerRow = 4 },
            new DeviceShape { Kind = DeviceKind.Drive, Words = "Drive", Width = 160, Height = 340, Top = 200, Display = true, PortsPerRow = 2 },
            new DeviceShape { Kind = DeviceKind.Other, Words = "Device", Width = 260, Height = 240, Top = 60, PortsPerRow = 3 },
        };

        public static DeviceShape For(DevicePicture device) =>
            All.Where(s => s.Article != null && device.Article != null && device.Article.StartsWith(s.Article, StringComparison.OrdinalIgnoreCase))
               .OrderByDescending(s => s.Article.Length).FirstOrDefault() ?? All.First(s => s.Article == null && s.Kind == device.Kind);
    }

    internal struct Box
    {
        public float X, Y, W, H;
        public Box(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }
        public float Right => X + W;
        public float Bottom => Y + H;
        public bool Has(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;
        public bool Overlaps(Box o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
        public bool Inside(Box o) => X >= o.X && Y >= o.Y && Right <= o.Right && Bottom <= o.Bottom;
    }

    /// <summary>Where everything of one device goes, in units. The painter only draws this; a click asks it which port is there.</summary>
    internal sealed class DeviceLayout
    {
        public const float Margin = 24, Depth = 34, Rise = 24;                 // room for the top and right side that give the depth
        const float PortW = 72, PortH = 80, Gap = 10, Pad = 14;
        const float ModuleW = 46, ModuleH = 200, RailGap = 44;
        const int ModulesBesideHead = 12, ModulesPerRail = 16;                 // more go on a rail below: 60 modules in one row would be unreadable

        public DevicePicture Device;
        public DeviceShape Shape;
        public Box Head;
        public Box? Display;
        /// <summary>The body behind each row of modules; the first one continues the head.</summary>
        public readonly List<Box> Rails = new List<Box>();
        public readonly List<(ModulePicture module, Box box)> Modules = new List<(ModulePicture, Box)>();
        public readonly List<(PortPicture port, Box box)> Ports = new List<(PortPicture, Box)>();
        public float Width, Height;

        public static DeviceLayout Of(DevicePicture device)
        {
            var shape = DeviceShape.For(device);
            var layout = new DeviceLayout { Device = device, Shape = shape };
            var count = device.Ports.Count;
            var perRow = Math.Max(1, count > 16 ? Math.Max(8, shape.PortsPerRow) : count > 8 ? Math.Max(6, shape.PortsPerRow) : shape.PortsPerRow);
            var rows = (count + perRow - 1) / perRow;
            var inRow = Math.Min(perRow, Math.Max(count, 1));
            var width = Math.Max(shape.Width, 2 * Pad + inRow * PortW + (inRow - 1) * Gap);
            var height = Math.Max(shape.Height, shape.Top + rows * (PortH + Gap) + Pad);
            var top = Margin + Rise;
            layout.Head = new Box(Margin, top, width, height);
            if (shape.Display) layout.Display = new Box(Margin + 20, top + 44, width - 40, Math.Min(96, shape.Top - 60));

            // ports from the bottom up, so that a controller has them where a hand would look for them; a last row that is not full starts at the left like the others
            for (var i = 0; i < count; i++)
            {
                var row = i / perRow;
                var left = Margin + (width - (inRow * PortW + (inRow - 1) * Gap)) / 2;
                layout.Ports.Add((device.Ports[i], new Box(left + (i - row * perRow) * (PortW + Gap), top + height - Pad - (rows - row) * (PortH + Gap) + Gap, PortW, PortH)));
            }

            var modules = device.Modules;
            var beside = Math.Min(modules.Count, ModulesBesideHead);
            if (beside > 0) layout.Rail(modules.Take(beside), layout.Head.Right, top, height);
            var y = top + height + RailGap;
            for (var i = beside; i < modules.Count; i += ModulesPerRail)
            {
                layout.Rail(modules.Skip(i).Take(ModulesPerRail), Margin, y, ModuleH);
                y += ModuleH + RailGap;
            }
            var bodies = layout.Rails.Concat(new[] { layout.Head }).ToList();
            layout.Width = bodies.Max(b => b.Right) + Depth + Margin;
            layout.Height = bodies.Max(b => b.Bottom) + Margin;
            return layout;
        }

        void Rail(IEnumerable<ModulePicture> modules, float x, float y, float height)
        {
            var left = x;
            foreach (var module in modules)
            {
                Modules.Add((module, new Box(x, y, ModuleW, height)));
                x += ModuleW;
            }
            Rails.Add(new Box(left, y, x - left, height));
        }

        /// <summary>The port at a point (in units), or null.</summary>
        public PortPicture At(float x, float y) => Ports.Where(p => p.box.Has(x, y)).Select(p => p.port).FirstOrDefault();

        /// <summary>The port an arrow key goes to from this one: the nearest in that direction, or the same when there is none.</summary>
        public PortPicture Next(PortPicture from, int dx, int dy)
        {
            if (Ports.Count == 0) return null;
            var at = Ports.FirstOrDefault(p => p.port == from);
            if (at.port == null) return Ports[0].port;
            float Cx(Box b) => b.X + b.W / 2;
            float Cy(Box b) => b.Y + b.H / 2;
            var best = Ports.Where(p => p.port != from)
                .Select(p => (p.port, along: (Cx(p.box) - Cx(at.box)) * dx + (Cy(p.box) - Cy(at.box)) * dy, aside: Math.Abs((Cx(p.box) - Cx(at.box)) * dy) + Math.Abs((Cy(p.box) - Cy(at.box)) * dx)))
                .Where(p => p.along > 1 && (dy != 0 || p.aside < PortH / 2)).OrderBy(p => p.along + 2 * p.aside).ToList();
            return best.Count == 0 ? from : best[0].port;
        }
    }
}
