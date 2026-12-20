using System;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// A protected project refuses what the logged-on user has no right to. TIA Portal V20 throws
    /// Siemens.Engineering.FunctionRightNotFoundException, e.g. (2026-12-07, a user with only "Open the project read-only"):
    /// "The current user needs the function right 'Open the project with read and write rights' to execute this operation."
    /// and, for a user who may edit but not through Openness: "... the function right 'Edit project via Openness API' ...".
    /// </summary>
    internal static class FunctionRights
    {
        static readonly Regex Needed = new Regex(@"needs the function right '([^']+)'", RegexOptions.IgnoreCase);

        /// <summary>What to tell the user, or null when the error is not a missing right.</summary>
        public static string Explain(Exception e)
        {
            for (var x = e; x != null; x = x.InnerException)
            {
                var m = Needed.Match(x.Message ?? "");
                if (!m.Success && x.GetType().Name != "FunctionRightNotFoundException") continue;
                var right = m.Success ? "the right '" + m.Groups[1].Value + "'" : "the right for this";
                return "TIA Portal refused this: the user logged on to this protected project does not have " + right + ". " +
                       "A project administrator can give that right to the user's role in TIA Portal (Security settings > Users and roles). " +
                       "Or open the project as another user: tia_close_project, then tia_open_project with user='<that user>' " +
                       "(the Log on window asks for the password).";
            }
            return null;
        }
    }
}
