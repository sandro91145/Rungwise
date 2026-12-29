using System;
using System.IO;
using System.Xml;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Why a file could not be read, for someone at the machine (reviewer, 2026-12-18): "the file is cut or damaged (line 12)"
    /// instead of "Root element is missing". What the program itself said goes to the bridge's log.
    /// </summary>
    internal static class PlainWords
    {
        public static string Why(Exception e)
        {
            switch (e)
            {
                case UserError said: return said.Message;
                case AggregateException several when several.InnerException != null: return Why(several.InnerException);
                case XmlException cut: return "the file is cut or damaged" + (cut.LineNumber > 0 ? " (line " + cut.LineNumber + ")" : "");
                case FileNotFoundException _:
                case DirectoryNotFoundException _: return "it is no longer there";
                case UnauthorizedAccessException _: return "this Windows user may not open it";
                case PathTooLongException _: return "its path is too long";
                case IOException windows: return windows.Message.Trim().TrimEnd('.');            // Windows' own words: "… is being used by another process"
            }
            Log.Warn("Offline, not understood: " + e);
            return "its content is not what TIA Portal writes (the details are in the bridge's log)";
        }

        /// <summary>
        /// What went wrong online or in the app: the bridge's own refusals and TIA Portal's own error text as they are (they say
        /// what TIA Portal objects to), but not a program error of the bridge ("Object reference not set …"): that goes to the log.
        /// </summary>
        public static string Said(Exception e)
        {
            switch (e)
            {
                case null: return "";
                case AggregateException several when several.InnerException != null: return Said(several.InnerException);
                case XmlException _: return Why(e);
                case IOException full when DiskRoom.IsFull(full): return char.ToUpperInvariant(full.Message[0]) + full.Message.Substring(1);
                case NullReferenceException _:
                case InvalidCastException _:
                case IndexOutOfRangeException _:
                case ArgumentOutOfRangeException _:
                case ArgumentNullException _:
                case System.Collections.Generic.KeyNotFoundException _:
                case ObjectDisposedException _:
                case FormatException _:
                case System.Text.Json.JsonException _:
                    Log.Warn("An error of the bridge itself: " + e);
                    return "The bridge made an error of its own (the details are in the bridge's log; please report it).";
            }
            return e.Message;
        }
    }
}
