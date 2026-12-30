using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;

namespace TiaMcpBridge.Tia
{
    /// <summary>What the Log on window is asked for (a protected project, i.e. TIA Portal user management / UMAC).</summary>
    internal sealed class ProjectLogonRequest
    {
        public string ProjectName { get; set; }
        public string ProjectPath { get; set; }
        /// <summary>"local" (a user of the project) or "global" (a UMC user).</summary>
        public string UserType { get; set; } = "local";
        public string UserName { get; set; }
        /// <summary>Why the previous attempt failed (wrong password...), or null on the first attempt.</summary>
        public string Error { get; set; }
        /// <summary>TIA Portal's whole text, when Error says it in short; else null.</summary>
        public string Details { get; set; }
        public int Attempt { get; set; } = 1;
    }

    /// <summary>The answer of the Log on window. The password is only handed to TIA Portal.</summary>
    internal sealed class ProjectLogon
    {
        public string UserType { get; set; } = "local";
        public string UserName { get; set; }
        public SecureString Password { get; set; }
        /// <summary>Keep the password on this PC (encrypted for the Windows user) so the window does not appear again.</summary>
        public bool Remember { get; set; }

        public static SecureString Secure(string text)
        {
            var s = new SecureString();
            foreach (var c in text ?? "") s.AppendChar(c);
            s.MakeReadOnly();
            return s;
        }

        internal static string Plain(SecureString s)
        {
            if (s == null) return "";
            var ptr = Marshal.SecureStringToGlobalAllocUnicode(s);
            try { return Marshal.PtrToStringUni(ptr) ?? ""; }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(ptr); }
        }
    }

    /// <summary>
    /// TIA Portal's error after a log on, for a person (backlog item 42). V20 and V21 put the reason behind the same lines: the method, what could not be
    /// done, the path, "Either login or authentication is failed with provided credentials." and then the reason. Only the reasons that are about the user
    /// name or the password get the short sentence; a UMC server that does not answer, an expired password or another language keep TIA Portal's text.
    /// </summary>
    internal static class LogonFailure
    {
        internal const string Wrong = "The user name or password is wrong, or this user is switched off.";

        // Siemens.Automation.Umac.BL.resources of V20 and V21 (read 2026-12-30); only English is installed here
        static readonly string[] Refused = { "Either your credentials are incorrect or the user account you are trying to log in with is deactivated", "Unknown user and/or incorrect password" };

        public static bool IsWrong(string text) => text != null && Refused.Any(r => text.IndexOf(r, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>TIA Portal's text without the line that names the method, without a line that only repeats the project's path, and with one full stop at the end.</summary>
        public static string Shorter(string text)
        {
            var parts = (text ?? "").Replace("\r", "").Split('\n').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            var kept = parts.Where(p => p.IndexOf("'Siemens.Engineering.", StringComparison.Ordinal) < 0 && !System.Text.RegularExpressions.Regex.IsMatch(p, @"\.(ap|zap)\d+(_\d+)?['""]?\.?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
            if (kept.Count == 0) kept = parts;
            return System.Text.RegularExpressions.Regex.Replace(string.Join(" ", kept), @"(?<!\.)\.\.$", ".");
        }
    }

    /// <summary>
    /// Remembered logons per project file: user type and user name always (they are not secret),
    /// the password only when the user ticked "remember", encrypted with Windows DPAPI for the current Windows user.
    /// </summary>
    internal static class LogonStore
    {
        sealed class Entry
        {
            public string UserType { get; set; }
            public string UserName { get; set; }
            public string Password { get; set; } // DPAPI, base64
        }

        static string path;

        /// <summary>The file (tests point it to a temporary folder).</summary>
        public static string FilePath
        {
            get => path ?? Path.Combine(Setup.SetupPaths.DataDir, "logons.json");
            set => path = value;
        }

        static readonly object sync = new object();

        /// <summary>
        /// Claude Desktop runs more than one bridge, and the app reads the file too (reviewer, 2026-12-07): one at a time, across
        /// processes, for the whole load-change-save.
        /// </summary>
        static T Shared<T>(Func<T> body)
        {
            lock (sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                using (var mutex = new System.Threading.Mutex(false, Log.MutexName(FilePath, "Logons")))
                {
                    bool owned;
                    try { owned = mutex.WaitOne(5000); }
                    catch (System.Threading.AbandonedMutexException) { owned = true; }   // a bridge was killed while holding it
                    if (!owned) Log.Warn("Saved logons: another bridge holds them for more than 5 s; going on without waiting.");
                    try { return body(); }
                    finally { if (owned) mutex.ReleaseMutex(); }
                }
            }
        }

        /// <summary>The saved logons, or null when the file is there but cannot be read: then nothing may be saved over it.</summary>
        static Dictionary<string, Entry> Load()
        {
            if (!File.Exists(FilePath)) return new Dictionary<string, Entry>();
            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, Entry>();
            }
            catch (Exception e)
            {
                Log.Warn("Could not read saved logons (" + FilePath + "): " + e.Message + ". The file is left as it is.");
                return null;
            }
        }

        /// <summary>Written to a temporary file first, then put in place: a reader never sees half a file.</summary>
        static void Save(Dictionary<string, Entry> all)
        {
            var temp = FilePath + ".tmp-" + System.Diagnostics.Process.GetCurrentProcess().Id;
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
            }
            catch (Exception e)
            {
                Log.Warn("Could not save the logon: " + e.Message);
                try { File.Delete(temp); } catch { /* ignore */ }
            }
        }

        const string NotSaved = "Saved logons not changed: logons.json could not be read, and saving would drop every logon in it.";

        static string Key(string projectPath) => ProjectFiles.Canonical(projectPath).ToUpperInvariant();

        /// <summary>
        /// The key before 484c37d (GetFullPath only): a logon saved for Z:\Line1 or C:\PROGRA~1\... was stored under it, and
        /// would no longer be found under the canonical key (reviewer, 2026-12-07). Null when it is the same as the new key.
        /// </summary>
        static string OldKey(string projectPath)
        {
            try
            {
                var old = Path.GetFullPath(projectPath).ToUpperInvariant();
                return old == Key(projectPath) ? null : old;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { return null; }
        }

        /// <summary>The saved logon (password may be null), or null. One saved under the old key is moved to the new one.</summary>
        public static ProjectLogon Get(string projectPath) => Shared(() =>
            {
                var all = Load();
                if (all == null) return null;
                if (!all.TryGetValue(Key(projectPath), out var e))
                {
                    var old = OldKey(projectPath);
                    if (old == null || !all.TryGetValue(old, out e)) return null;
                    all.Remove(old);
                    all[Key(projectPath)] = e;
                    Save(all);
                    Log.Info("Saved logon moved to the project's full path: " + Key(projectPath));
                }
                SecureString password = null;
                if (!string.IsNullOrEmpty(e.Password))
                {
                    try { password = ProjectLogon.Secure(Unprotect(e.Password)); }
                    catch { password = null; } // other Windows user or damaged: ask again
                }
                return new ProjectLogon { UserType = e.UserType ?? "local", UserName = e.UserName, Password = password, Remember = password != null };
            });

        public static void Put(string projectPath, ProjectLogon logon) => Shared(() =>
            {
                var all = Load();
                if (all == null) { Log.Warn(NotSaved); return false; }
                string protectedPassword = null;
                if (logon.Remember && CanProtect)
                {
                    try { protectedPassword = Protect(ProjectLogon.Plain(logon.Password)); }
                    catch (Exception e) { Log.Warn("Could not encrypt the password, it is not saved: " + e.Message); }
                }
                var old = OldKey(projectPath);
                if (old != null) all.Remove(old);
                all[Key(projectPath)] = new Entry { UserType = logon.UserType, UserName = logon.UserName, Password = protectedPassword };
                Save(all);
                return true;
            });

        /// <summary>Removes the saved password of a project (after it was rejected), keeping the user name.</summary>
        public static void ForgetPassword(string projectPath) => Shared(() =>
            {
                var all = Load();
                if (all == null) { Log.Warn(NotSaved); return false; }
                var changed = false;
                foreach (var key in new[] { Key(projectPath), OldKey(projectPath) })
                    if (key != null && all.TryGetValue(key, out var e) && e.Password != null) { e.Password = null; changed = true; }
                if (changed) Save(all);
                return changed;
            });

        /// <summary>Forgets every saved logon (also from a file that cannot be read). Returns how many projects had one.</summary>
        public static int ForgetAll() => Shared(() =>
            {
                var count = Load()?.Count ?? 0;
                try { if (File.Exists(FilePath)) File.Delete(FilePath); }
                catch (Exception e) { Log.Warn("Could not delete saved logons: " + e.Message); }
                return count;
            });

        public static int Count => Shared(() => Load()?.Count(e => e.Value.Password != null) ?? 0);

        /// <summary>Passwords can only be remembered where Windows can encrypt them for the user.</summary>
        public static bool CanProtect =>
#if NETFRAMEWORK
            OpennessLocator.IsWindows;
#else
            false;
#endif

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TiaMcpBridge project logon");

        static string Protect(string plain)
        {
#if NETFRAMEWORK
            var bytes = Encoding.UTF8.GetBytes(plain);
            try
            {
                return Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(bytes, Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
#else
            throw new PlatformNotSupportedException();
#endif
        }

        static string Unprotect(string data)
        {
#if NETFRAMEWORK
            return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(data), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
#else
            throw new PlatformNotSupportedException();
#endif
        }
    }

    /// <summary>
    /// Opens a project and answers TIA Portal's logon request of a protected project.
    /// Works with both Openness ways: Projects.Open(file, UmacDelegate) (all versions that have it)
    /// and, where that overload is missing, the TiaPortal.Authentication event.
    /// TIA Portal only asks when the project is protected; for other projects nothing is shown.
    /// </summary>
    internal sealed class ProjectOpener
    {
        readonly object portal;
        FileInfo file;
        readonly Func<ProjectLogonRequest, ProjectLogon> provider;
        readonly string presetUser, presetType;
        ProjectArchive archive;              // null: a project file

        ProjectLogon current;
        string lastError, lastDetails;
        bool savedTried;
        int attempt;

        public bool Asked { get; private set; }
        public bool Cancelled { get; private set; }
        bool usedSaved;

        public ProjectOpener(object portal, FileInfo file, Func<ProjectLogonRequest, ProjectLogon> provider, string user, string userType, ProjectArchive archive = null)
        {
            this.archive = archive;
            this.portal = portal;
            this.file = file;
            this.provider = provider;
            presetUser = user;
            presetType = userType;
        }

        public object Open(object projects, string method)
        {
            const int maxAttempts = 3;
            for (attempt = 1; ; attempt++)
            {
                Asked = false;
                usedSaved = false;
                try
                {
                    var project = OpenOnce(projects, method);
                    if (Asked && current != null)
                    {
                        Log.Info("Logged on to project " + file.Name + " (" + current.UserType + " user)");   // not who: the log is sent with a problem report
                        // of an archive: for the unpacked project, which is what is opened from now on
                        LogonStore.Put(archive != null ? TiaSession.ProjectPath(project) : file.FullName, current);
                    }
                    return project;
                }
                catch (Exception e)
                {
                    var error = Inner(e);
                    var left = archive?.LeftBehind() ?? "";
                    if (Cancelled && provider == null)
                        throw new UserError("Project " + file.Name + " is protected (user management) and needs a log on, but this bridge cannot show the Log on window here. " +
                            "Open the project in TIA Portal yourself, log on there, then connect." + left);
                    if (Cancelled)
                        throw new UserError("Logging on to the protected project " + file.Name + " was cancelled (or the Log on window got no answer within 10 minutes), so it was not opened. " +
                            "Alternative: open the project in TIA Portal yourself and log on there, then call tia_connect." + left);
                    if (!Asked)
                    {
                        if (LooksProtected(error))
                            throw new UserError("Project " + file.Name + " is protected (user management) and needs a log on. " +
                                (provider == null
                                    ? "This bridge cannot show the Log on window here: open the project in TIA Portal yourself, log on there, then connect."
                                    : "TIA Portal did not ask for the credentials; open the project in TIA Portal, log on there, then connect.") + left, error.Message);
                        throw new UserError(archive != null ? "TIA Portal could not retrieve " + file.Name + ": " + error.Message.Trim() + left + " The archive is as it was."
                                                            : OpenFailure(file.FullName, error.Message));
                    }
                    if (usedSaved) LogonStore.ForgetPassword(file.FullName);
                    var wrong = LogonFailure.IsWrong(error.Message);
                    var reason = wrong ? LogonFailure.Wrong : LogonFailure.Shorter(error.Message);
                    lastError = wrong ? reason + " Try again." : "TIA Portal did not accept the log on: " + reason;
                    lastDetails = reason == error.Message.Trim() ? null : error.Message.Trim();
                    Log.Warn("Log on to " + file.Name + " failed (attempt " + attempt + "): " + WithoutUser(error.Message));
                    // unpacked before the log on was asked for: the next attempt opens that project instead of unpacking into a folder in use
                    if (archive?.Unpacked() is FileInfo unpacked)
                    {
                        file = unpacked;
                        archive = null;
                        method = method == "RetrieveWithUpgrade" ? "OpenWithUpgrade" : "Open";
                    }
                    if (attempt >= maxAttempts)
                        throw new UserError("Could not log on to project " + file.Name + " (" + WithoutUser(reason).TrimEnd('.') + "). Check the user type, user name and password." + left, WithoutUser(error.Message));
                }
            }
        }

        /// <summary>TIA Portal's text without the name of who logs on: it goes to the log and the activity list, which the user may send on.</summary>
        string WithoutUser(string text)
        {
            var user = current?.UserName;
            return string.IsNullOrWhiteSpace(user) || text == null ? text
                : System.Text.RegularExpressions.Regex.Replace(text, @"(?<!\w)" + System.Text.RegularExpressions.Regex.Escape(user) + @"(?!\w)", "(the user)",
                                                               System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        object OpenOnce(object projects, string method)
        {
            // 1) Projects.Open(FileInfo, UmacDelegate) / OpenWithUpgrade(FileInfo, UmacDelegate); for an archive the target folder is between the two
            var start = archive == null ? new object[] { file } : new object[] { file, archive.Target };
            var withDelegate = projects.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m =>
            {
                if (m.Name != method) return false;
                var ps = m.GetParameters();
                return ps.Length == start.Length + 1 && ps[0].ParameterType == typeof(FileInfo) && typeof(Delegate).IsAssignableFrom(ps[start.Length].ParameterType);
            });
            if (withDelegate != null)
            {
                var callback = Delegate.CreateDelegate(withDelegate.GetParameters()[start.Length].ParameterType, this,
                    typeof(ProjectOpener).GetMethod(nameof(FillCredentials), BindingFlags.NonPublic | BindingFlags.Instance));
                return Invoke(() => withDelegate.Invoke(projects, start.Concat(new object[] { callback }).ToArray()));
            }

            // 2) TiaPortal.Authentication event (newer Openness)
            var ev = portal?.GetType().GetEvent("Authentication");
            if (ev != null)
            {
                var handler = Delegate.CreateDelegate(ev.EventHandlerType, this,
                    typeof(ProjectOpener).GetMethod(nameof(OnAuthentication), BindingFlags.NonPublic | BindingFlags.Instance));
                ev.AddEventHandler(portal, handler);
                try { return Invoke(() => Late.Call(projects, method, start)); }
                finally { ev.RemoveEventHandler(portal, handler); }
            }

            // 3) old Openness without logon support
            return Invoke(() => Late.Call(projects, method, start));
        }

        static object Invoke(Func<object> call)
        {
            try { return call(); }
            catch (TargetInvocationException e) when (e.InnerException != null) { throw e.InnerException; }
        }

        static Exception Inner(Exception e)
        {
            while ((e is TargetInvocationException || e is LateBindingException) && e.InnerException != null) e = e.InnerException;
            return e;
        }

        /// <summary>Whether Open would try a saved password for this project first (the same rule as NextLogon).</summary>
        internal static bool HasSavedLogon(string path, string user)
        {
            var saved = LogonStore.Get(path);
            return saved?.Password != null && (user == null || string.Equals(user, saved.UserName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Whether the file starts like a TIA Portal project file (XML, <Data Type="Project" ...>); null if it cannot be read.</summary>
        internal static bool? LooksLikeProjectFile(string path)
        {
            try
            {
                var buffer = new char[2048];
                int read;
                using (var reader = new StreamReader(path)) read = reader.ReadBlock(buffer, 0, buffer.Length);
                return new string(buffer, 0, read).Contains("Type=\"Project\"");
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// TIA Portal's reason, plus what to do when it lacks device descriptions. Seen upgrading a V20 project in V21
        /// (2026-12-05): "Required products are missing in the installation. The project cannot be opened without these
        /// products: gsdml-v2.35-....xml, ...". GSD files are installed per TIA Portal version, only through its dialog.
        /// </summary>
        internal static string OpenFailure(string projectFile, string tiaMessage)
        {
            var text = "Could not open " + Path.GetFileName(projectFile) + ": " + tiaMessage;
            // seen on V20 (2026-12-07): a text file named .ap20 gave only "The specified path 'C:\Projects\...' is invalid."
            if (LooksLikeProjectFile(projectFile) == false)
                text += "\n\n'" + Path.GetFileName(projectFile) + "' does not look like a TIA Portal project file. The project file is the .ap17 ... .ap21 " +
                        "file in the project's folder, next to folders such as System and XRef (it starts with <Data Type=\"Project\" ...>). Give that file's path.";
            var lower = (tiaMessage ?? "").ToLowerInvariant();
            if (!lower.Contains("required products") && !System.Text.RegularExpressions.Regex.IsMatch(lower, @"gsd(ml)?-[^,\s]*\.xml")) return text;
            var from = OpennessRuntime.MajorOfProjectFile(projectFile);
            return text + "\n\nThis TIA Portal lacks device descriptions (GSD/GSDML files) or support packages that the project uses; " +
                   "they are installed per TIA Portal version. Install them in this TIA Portal: Options > Manage general station " +
                   "description files (GSD), and Options > Support packages for the others" +
                   (from is int v
                       ? ". The TIA Portal V" + v + " that the project comes from keeps its GSD files in C:\\ProgramData\\Siemens\\Automation\\Portal V" + v + "\\data\\Xdd\\gsd"
                       : "") +
                   ". Copying the files into a folder is not enough. Then open the project again.";
        }

        static bool LooksProtected(Exception e)
        {
            var text = (e.GetType().Name + " " + e.Message).ToLowerInvariant();
            return text.Contains("umac") || text.Contains("protected") || text.Contains("credential") || text.Contains("log on") ||
                   text.Contains("logon") || text.Contains("login") || text.Contains("authenticat") || text.Contains("user management") ||
                   text.Contains("geschützt") || text.Contains("anmeld");
        }

        // Called by TIA Portal (Openness thread) when the project is protected.
        void OnAuthentication(object sender, object e)
        {
            try { Late.Set(e, "AuthenticationTypeProvider", "Credentials"); }
            catch (Exception x) { Log.Warn("Authentication type not set: " + x.Message); }
            var credentials = Late.TryGet(e, "Credentials");
            if (credentials != null) FillCredentials(credentials);
        }

        void FillCredentials(object credentials)
        {
            Asked = true;
            var logon = NextLogon();
            if (logon == null) { Cancelled = true; return; }
            current = logon;

            Late.Set(credentials, "Name", logon.UserName ?? "");
            var typeProperty = credentials.GetType().GetProperty("Type");
            if (typeProperty != null && typeProperty.PropertyType.IsEnum)
            {
                var names = Enum.GetNames(typeProperty.PropertyType);
                var wanted = logon.UserType == "global"
                    ? names.FirstOrDefault(n => n.IndexOf("Global", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Umc", StringComparison.OrdinalIgnoreCase) >= 0)
                    : names.FirstOrDefault(n => n.IndexOf("Project", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Local", StringComparison.OrdinalIgnoreCase) >= 0);
                if (wanted != null) typeProperty.SetValue(credentials, Enum.Parse(typeProperty.PropertyType, wanted), null);
            }
            Late.Call(credentials, "SetPassword", logon.Password ?? ProjectLogon.Secure(""));
            JobProgress.Set("Log on sent to TIA Portal; it is opening " + file.Name + " (big projects take a few minutes)");
        }

        ProjectLogon NextLogon()
        {
            // a remembered password is tried once, without showing the window
            if (!savedTried)
            {
                savedTried = true;
                var saved = LogonStore.Get(file.FullName);
                if (saved?.Password != null && (presetUser == null || string.Equals(presetUser, saved.UserName, StringComparison.OrdinalIgnoreCase)))
                {
                    usedSaved = true;
                    Log.Info("Using the saved log on for " + file.Name);
                    return saved;
                }
            }
            if (provider == null) return null;
            var known = LogonStore.Get(file.FullName);
            var request = new ProjectLogonRequest
            {
                ProjectName = Path.GetFileNameWithoutExtension(file.Name),
                ProjectPath = file.FullName,
                UserName = current?.UserName ?? presetUser ?? known?.UserName,
                UserType = current?.UserType ?? NormalizeType(presetType) ?? known?.UserType ?? "local",
                Error = lastError,
                Details = lastDetails,
                Attempt = attempt,
            };
            JobProgress.Set("Project " + file.Name + " is protected: waiting for the user to log on in the Log on window on the PC");
            return provider(request);
        }

        public static string NormalizeType(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return null;
            var t = type.Trim().ToLowerInvariant();
            return t.StartsWith("g") || t.Contains("umc") ? "global" : "local";
        }
    }
}
