using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Every Openness type the bridge looks up by its name (everything else is reached through properties and methods of
    /// objects TIA Portal hands out). V21 split the API into Siemens.Engineering.Base, .Step7, .Safety and more: checked on
    /// 2026-12-07, all of these resolve on V20 (Siemens.Engineering) and V21 (Base; SafetyAdministration in Safety).
    /// `--check` reports any that the loaded version lacks. Add a new name here, not as a string elsewhere (a test looks).
    /// </summary>
    internal static class OpennessNames
    {
        public const string TiaPortal = "Siemens.Engineering.TiaPortal";
        public const string TiaPortalMode = "Siemens.Engineering.TiaPortalMode";
        public const string Compilable = "Siemens.Engineering.Compiler.ICompilable";
        public const string SafetyAdministration = "Siemens.Engineering.Safety.SafetyAdministration";
        public const string LibraryTypeInstanceInfo = "Siemens.Engineering.Library.Types.LibraryTypeInstanceInfo";
        public const string SoftwareContainer = "Siemens.Engineering.HW.Features.SoftwareContainer";

        public const string NetworkInterface = "Siemens.Engineering.HW.Features.NetworkInterface";
        public const string NetworkPort = "Siemens.Engineering.HW.Features.NetworkPort";

        public static readonly string[] All = { TiaPortal, TiaPortalMode, Compilable, SafetyAdministration, LibraryTypeInstanceInfo, SoftwareContainer, NetworkInterface, NetworkPort };

        /// <summary>The names the loaded Openness API does not have.</summary>
        public static List<string> Missing() => All.Where(n => OpennessRuntime.FindType(n) == null).ToList();
    }
}
