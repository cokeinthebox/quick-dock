// QuickDock - 단축키로 열고 닫는 가벼운 프로그램 런처 위젯
// 빌드: build.ps1 (Windows 기본 .NET Framework 4 csc 사용, 외부 의존성 없음)
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuickDock
{
    // ───────────────────────── 데이터 ─────────────────────────
    public class Item
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Key { get; set; }
        public string Group { get; set; }
        public bool Fav { get; set; }
        public string Source { get; set; }   // desktop | folder | manual
        public int Count { get; set; }
        public long Last { get; set; }

        // 실행 중 / 자동 시작 탭에서만 쓰는 임시 정보 (저장 안 함)
        [ScriptIgnore] public string Kind { get; set; }   // null | run | startup
        [ScriptIgnore] public string Sub { get; set; }
        [ScriptIgnore] public bool Dim { get; set; }
        [ScriptIgnore] public object Tag { get; set; }
    }

    public class Config
    {
        public List<Item> Items { get; set; }
        public List<string> Groups { get; set; }
        public List<string> Hidden { get; set; }
        public List<string> ScanFolders { get; set; }
        public string Hotkey { get; set; }
        public bool Pinned { get; set; }
        public string Sort { get; set; }
        public string Tab { get; set; }
        public bool Initialized { get; set; }
        public bool Compact { get; set; }
        public int CW { get; set; }
        public int CH { get; set; }
        public bool AutoUpdate { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }

        public Config()
        {
            Items = new List<Item>(); Groups = new List<string>(); Hidden = new List<string>(); ScanFolders = new List<string>();
            Hotkey = "Ctrl+Alt+D"; Sort = "name"; Tab = "*all"; X = int.MinValue; Y = int.MinValue; AutoUpdate = true;
        }
    }

    static class Store
    {
        public static readonly string FilePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickDock.json");

        public static Config Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var c = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Config>(File.ReadAllText(FilePath, Encoding.UTF8));
                    if (c != null)
                    {
                        if (c.Items == null) c.Items = new List<Item>();
                        if (c.Groups == null) c.Groups = new List<string>();
                        if (c.Hidden == null) c.Hidden = new List<string>();
                        if (c.ScanFolders == null) c.ScanFolders = new List<string>();
                        if (string.IsNullOrEmpty(c.Hotkey)) c.Hotkey = "Ctrl+Alt+D";
                        c.Items.RemoveAll(i => i == null || string.IsNullOrEmpty(i.Path));
                        foreach (var i in c.Items) if (string.IsNullOrEmpty(i.Name)) i.Name = System.IO.Path.GetFileNameWithoutExtension(i.Path);
                        return c;
                    }
                }
            }
            catch { }
            return new Config();
        }

        public static void Save(Config c)
        {
            try
            {
                string json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(c);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch { }
        }
    }

    // ───────────────────────── 스캔 / 분류 ─────────────────────────
    static class Scanner
    {
        static readonly string[] Exts = { ".lnk", ".exe", ".url", ".bat", ".cmd", ".appref-ms" };
        static object shell;
        static readonly HashSet<string> dupes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static List<string> DesktopDirs()
        {
            var l = new List<string>();
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            AddDir(l, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            AddDir(l, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            AddDir(l, System.IO.Path.Combine(up, "Desktop"));
            AddDir(l, System.IO.Path.Combine(up, "OneDrive\\Desktop"));
            AddDir(l, System.IO.Path.Combine(up, "OneDrive\\바탕 화면"));
            return l;
        }

        static void AddDir(List<string> l, string d)
        {
            if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) return;
            string n = d.TrimEnd('\\');
            if (!l.Any(x => string.Equals(x.TrimEnd('\\'), n, StringComparison.OrdinalIgnoreCase))) l.Add(d);
        }

        public static string[] FilesIn(string dir)
        {
            try
            {
                return Directory.GetFiles(dir).Where(f => Exts.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())).ToArray();
            }
            catch { return new string[0]; }
        }

        public static void Resolve(string path, out string target, out string args)
        {
            target = path; args = "";
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (shell == null) shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                object lnk = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                target = (string)lnk.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, lnk, null);
                args = (string)lnk.GetType().InvokeMember("Arguments", BindingFlags.GetProperty, null, lnk, null);
                Marshal.ReleaseComObject(lnk);
            }
            catch { }
            if (string.IsNullOrEmpty(target)) target = path;
            if (args == null) args = "";
        }

        public static void CreateShortcut(string lnkPath, string target, string args)
        {
            if (shell == null) shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object lnk = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type t = lnk.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
            t.InvokeMember("Arguments", BindingFlags.SetProperty, null, lnk, new object[] { args });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { System.IO.Path.GetDirectoryName(target) });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
            Marshal.ReleaseComObject(lnk);
        }

        public const string GMade = "내가 만든 것", GApp = "앱", GWeb = "웹 앱", GChrome = "크롬 프로필", GFolder = "폴더";

        public static string Classify(string path, string target, string args)
        {
            if (Directory.Exists(path)) return GFolder;
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            string t = (target ?? "").ToLowerInvariant();
            string a = (args ?? "").ToLowerInvariant();
            string tf = "";
            try { tf = System.IO.Path.GetFileName(t); } catch { }
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).ToLowerInvariant().TrimEnd('\\') + "\\";
            string upUrl = up.Replace('\\', '/');

            if (ext == ".url") return GWeb;
            if (a.Contains("file:///" + upUrl)) return GMade;
            if (a.Contains("--app") || a.Contains("http://") || a.Contains("https://") || a.Contains("-open_g")) return GWeb;
            if ((tf == "chrome.exe" || tf == "msedge.exe" || tf == "whale.exe") && a.Contains("--profile-directory")) return GChrome;

            string[] scripty = { "python.exe", "pythonw.exe", "node.exe", "npm.cmd", "npx.cmd", "wscript.exe", "cscript.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "electron.exe", "bun.exe", "deno.exe" };
            string[] sext = { ".bat", ".cmd", ".ps1", ".py", ".pyw", ".js", ".vbs", ".html", ".htm" };
            string te = "";
            try { te = System.IO.Path.GetExtension(t); } catch { }
            if (scripty.Contains(tf) || sext.Contains(te)) return GMade;
            if (t.StartsWith(up) && !t.StartsWith(up + "appdata\\")) return GMade;
            if (t.Length > 2 && t[1] == ':' && !t.StartsWith("c:")) return GMade;
            return GApp;
        }

        public static Item MakeItem(string path, string source, string group)
        {
            string target, args;
            Resolve(path, out target, out args);
            string name = Directory.Exists(path) ? new DirectoryInfo(path).Name : System.IO.Path.GetFileNameWithoutExtension(path);
            return new Item
            {
                Name = name, Path = path, Source = source,
                Key = (target + "|" + args).ToLowerInvariant(),
                Group = group ?? Classify(path, target, args)
            };
        }

        /// 바탕화면 + 등록 폴더를 읽어 새 항목 추가 / 사라진 항목 제거. 바뀐 게 있으면 true
        public static bool Sync(Config c)
        {
            bool changed = false;
            var known = new HashSet<string>(c.Items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            var keys = new HashSet<string>(c.Items.Where(i => !string.IsNullOrEmpty(i.Key)).Select(i => i.Key));
            var hidden = new HashSet<string>(c.Hidden, StringComparer.OrdinalIgnoreCase);

            var sources = new List<KeyValuePair<string, string>>();
            foreach (var d in DesktopDirs()) sources.Add(new KeyValuePair<string, string>(d, "desktop"));
            foreach (var d in c.ScanFolders) if (Directory.Exists(d)) sources.Add(new KeyValuePair<string, string>(d, "folder"));

            foreach (var s in sources)
            {
                foreach (var f in FilesIn(s.Key))
                {
                    if (known.Contains(f) || hidden.Contains(f) || dupes.Contains(f)) continue;
                    var it = MakeItem(f, s.Value, null);
                    if (keys.Contains(it.Key)) { dupes.Add(f); continue; }   // 같은 대상을 가리키는 중복 바로가기
                    c.Items.Add(it); known.Add(f); keys.Add(it.Key); changed = true;
                    if (!c.Groups.Contains(it.Group)) c.Groups.Add(it.Group);
                }
            }

            int removed = c.Items.RemoveAll(i => (i.Source == "desktop" || i.Source == "folder") && !File.Exists(i.Path) && !Directory.Exists(i.Path));
            if (removed > 0) changed = true;
            return changed;
        }
    }

    // ───────────────────────── 자동 업데이트 (GitHub Releases) ─────────────────────────
    static class Updater
    {
        public class Info { public Version Ver; public string Tag, Url; }

        /// 로컬에서 직접 빌드한 exe(0.0.0)는 자동 업데이트하지 않음
        public static bool IsDevBuild { get { return BuildInfo.Version == "0.0.0"; } }
        public static Version Current { get { return new Version(BuildInfo.Version); } }
        public static string UpdatePath { get { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickDock.update.exe"); } }

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;
            var wc = new WebClient { Encoding = Encoding.UTF8 };
            wc.Headers[HttpRequestHeader.UserAgent] = "QuickDock-Updater";
            return wc;
        }

        public static Info Latest()
        {
            string json;
            using (var wc = Client())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                json = wc.DownloadString("https://api.github.com/repos/" + BuildInfo.Repo + "/releases/latest");
            }
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            string tag = Convert.ToString(d["tag_name"]);
            Version v;
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out v)) return null;
            var assets = d["assets"] as System.Collections.IEnumerable;
            if (assets == null) return null;
            foreach (var o in assets)
            {
                var a = o as Dictionary<string, object>;
                if (a != null && string.Equals(Convert.ToString(a["name"]), "QuickDock.exe", StringComparison.OrdinalIgnoreCase))
                    return new Info { Ver = v, Tag = tag, Url = Convert.ToString(a["browser_download_url"]) };
            }
            return null;
        }

        public static string Download(Info i)
        {
            string tmp = UpdatePath;
            if (!i.Url.StartsWith("https://github.com/" + BuildInfo.Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new Exception("예상하지 못한 다운로드 주소예요");
            using (var wc = Client()) wc.DownloadFile(i.Url, tmp);
            var b = File.ReadAllBytes(tmp);
            if (b.Length < 20000 || b[0] != 'M' || b[1] != 'Z') { File.Delete(tmp); throw new Exception("받은 파일이 올바르지 않아요"); }
            return tmp;
        }

        /// 새 exe를 '--apply-update' 모드로 실행 → 지금 프로세스가 끝나면 자기 자신을 원래 자리에 덮어쓰고 다시 실행
        public static void Apply(string updateExe, bool show)
        {
            int pid;
            using (var me = Process.GetCurrentProcess()) pid = me.Id;
            Process.Start(new ProcessStartInfo(updateExe, "--apply-update \"" + Application.ExecutablePath + "\" " + pid + (show ? " show" : ""))
            { UseShellExecute = false });
        }

        public static void RunApply(string[] args)
        {
            string target = args[1];
            int pid;
            int.TryParse(args[2], out pid);
            bool show = args.Length > 3 && args[3] == "show";
            try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(20000); } catch { }
            bool ok = false;
            for (int i = 0; i < 40 && !ok; i++)
            {
                try { File.Copy(Application.ExecutablePath, target, true); ok = true; }
                catch
                {
                    // 이전 exe가 아직 잡혀 있으면 이름을 바꿔 치우고 그 자리에 복사 (실행 중인 exe도 이름 변경은 됨)
                    try
                    {
                        if (i >= 6 && File.Exists(target))
                            File.Move(target, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(target), "QuickDock.old" + DateTime.Now.Ticks + ".exe"));
                    }
                    catch { }
                    Thread.Sleep(500);
                }
            }
            // 백신이 막 바뀐 exe를 검사하는 동안 실행이 잠깐 거부될 수 있어서, 몇 번 다시 시도해요 (실패해도 죽지 않게)
            string arg = ok ? (show ? "--updated-show" : "--updated") : "--update-failed";
            for (int i = 0; i < 15; i++)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(target, arg)
                    { UseShellExecute = i % 2 == 1, WorkingDirectory = System.IO.Path.GetDirectoryName(target) });
                    return;
                }
                catch { Thread.Sleep(1000); }
            }
        }

        public static void CleanupLater()
        {
            var t = new Thread(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(1500);
                    try { if (File.Exists(UpdatePath)) File.Delete(UpdatePath); } catch { continue; }
                    break;
                }
                // 지난 업데이트 때 치워둔 이전 exe 정리 (아직 잡혀 있으면 다음에)
                try
                {
                    foreach (var f in Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "QuickDock.old*.exe"))
                        try { File.Delete(f); } catch { }
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // ───────────────────────── 실행 중 앱 / 자동 시작 / 바탕화면 ─────────────────────────
    class ProcGroup
    {
        public string Path;
        public List<int> Pids = new List<int>();
        public long Mem;
        public IntPtr Window;
    }

    class StartupEntry
    {
        public string Name, Command, Exe, IconPath, ApprovedSub, ValueName;
        public bool Machine, Enabled, Folder;
    }

    static class SysTools
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint a, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int f, StringBuilder sb, ref int size);
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string t);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);

        static readonly Dictionary<string, string> descCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        static Dictionary<int, IntPtr> VisibleWindows()
        {
            var d = new Dictionary<int, IntPtr>();
            EnumProc cb = (h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                if (GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return true;
                if (GetWindowTextLength(h) == 0) return true;
                if ((GetWindowLong(h, -20) & 0x80) != 0) return true; // 툴 윈도우
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (!d.ContainsKey(pid)) d[pid] = h;
                return true;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return d;
        }

        public static string Describe(string path)
        {
            string d;
            lock (descCache) if (descCache.TryGetValue(path, out d)) return d;
            d = null;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(v.FileDescription) && v.FileDescription.Trim().Length < 40) d = v.FileDescription.Trim();
                else if (!string.IsNullOrWhiteSpace(v.ProductName)) d = v.ProductName.Trim();
            }
            catch { }
            if (string.IsNullOrEmpty(d)) d = System.IO.Path.GetFileNameWithoutExtension(path);
            lock (descCache) descCache[path] = d;
            return d;
        }

        public static string Mb(long b)
        {
            double mb = b / 1048576.0;
            return mb >= 1024 ? (mb / 1024).ToString("0.0") + " GB" : mb.ToString("0") + " MB";
        }

        /// 내 계정에서 돌고 있는 앱(윈도우 기본 구성요소 제외)을 실행 파일별로 묶어서 메모리 큰 순으로
        public static List<ProcGroup> Running()
        {
            int session, myPid;
            using (var me = Process.GetCurrentProcess()) { session = me.SessionId; myPid = me.Id; }
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant().TrimEnd('\\') + "\\";
            var wins = VisibleWindows();
            var map = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == myPid || p.Id <= 4 || p.SessionId != session) continue;
                    string path = ImagePath(p.Id);
                    if (string.IsNullOrEmpty(path) || path.ToLowerInvariant().StartsWith(win)) continue;
                    ProcGroup g;
                    if (!map.TryGetValue(path, out g)) { g = new ProcGroup { Path = path }; map[path] = g; }
                    g.Pids.Add(p.Id);
                    g.Mem += p.WorkingSet64;
                    IntPtr w;
                    if (g.Window == IntPtr.Zero && wins.TryGetValue(p.Id, out w)) g.Window = w;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return map.Values.OrderByDescending(g => g.Mem).ToList();
        }

        /// 창이 있으면 정상 종료 요청 → 2.5초 안에 안 꺼지면 강제 종료. 실패한 개수 반환 (UI 스레드 밖에서 호출)
        public static int EndApp(ProcGroup g)
        {
            foreach (int pid in g.Pids)
            {
                try { using (var p = Process.GetProcessById(pid)) if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
            }
            var until = DateTime.Now.AddSeconds(2.5);
            int failed = 0;
            foreach (int pid in g.Pids)
            {
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        int left = (int)Math.Max(0, (until - DateTime.Now).TotalMilliseconds);
                        if (!p.WaitForExit(left)) { p.Kill(); p.WaitForExit(2000); }
                    }
                }
                catch (ArgumentException) { }            // 이미 종료됨
                catch (InvalidOperationException) { }    // 이미 종료됨
                catch { failed++; }                      // 권한 부족 등
            }
            return failed;
        }

        public static void FocusWindow(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, 9);
            SetForegroundWindow(h);
        }

        // ── 자동 시작 (작업 관리자 '시작 앱'과 같은 방식으로 켜고 끔) ──
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        static RegistryKey Root(bool machine) { return machine ? Registry.LocalMachine : Registry.CurrentUser; }

        public static List<StartupEntry> StartupEntries()
        {
            var l = new List<StartupEntry>();
            ReadRun(l, false, RunKey, "Run");
            ReadRun(l, true, RunKey, "Run");
            ReadRun(l, true, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32");
            ReadFolder(l, false, Environment.GetFolderPath(Environment.SpecialFolder.Startup));
            ReadFolder(l, true, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            return l;
        }

        static string ExeFrom(string cmd)
        {
            cmd = Environment.ExpandEnvironmentVariables(cmd ?? "").Trim();
            if (cmd.StartsWith("\""))
            {
                int e = cmd.IndexOf('"', 1);
                return e > 1 ? cmd.Substring(1, e - 1) : cmd.Trim('"');
            }
            int i = cmd.ToLowerInvariant().IndexOf(".exe");
            return i > 0 ? cmd.Substring(0, i + 4) : cmd.Split(' ')[0];
        }

        static void ReadRun(List<StartupEntry> l, bool machine, string key, string sub)
        {
            try
            {
                using (var k = Root(machine).OpenSubKey(key))
                {
                    if (k == null) return;
                    foreach (var n in k.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(n)) continue;
                        string cmd = Convert.ToString(k.GetValue(n));
                        string exe = ExeFrom(cmd);
                        l.Add(new StartupEntry
                        {
                            Name = n, Command = cmd, Exe = exe, IconPath = File.Exists(exe) ? exe : "",
                            Machine = machine, ApprovedSub = sub, ValueName = n, Enabled = IsApproved(machine, sub, n)
                        });
                    }
                }
            }
            catch { }
        }

        static void ReadFolder(List<StartupEntry> l, bool machine, string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir))
            {
                string fn = System.IO.Path.GetFileName(f);
                if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string t, a;
                Scanner.Resolve(f, out t, out a);
                l.Add(new StartupEntry
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(f), Command = f, Exe = t, IconPath = f,
                    Machine = machine, ApprovedSub = "StartupFolder", ValueName = fn, Folder = true,
                    Enabled = IsApproved(machine, "StartupFolder", fn)
                });
            }
        }

        static bool IsApproved(bool machine, string sub, string name)
        {
            try
            {
                using (var k = Root(machine).OpenSubKey(ApprovedBase + sub))
                {
                    var b = k == null ? null : k.GetValue(name) as byte[];
                    return b == null || b.Length == 0 || (b[0] & 1) == 0;
                }
            }
            catch { return true; }
        }

        /// HKLM(모든 사용자) 항목은 관리자 권한이 없으면 UnauthorizedAccessException
        public static void SetApproved(StartupEntry e, bool on)
        {
            var b = new byte[12];
            b[0] = (byte)(on ? 2 : 3);
            if (!on) Array.Copy(BitConverter.GetBytes(DateTime.Now.ToFileTimeUtc()), 0, b, 4, 8);
            using (var k = Root(e.Machine).CreateSubKey(ApprovedBase + e.ApprovedSub))
                k.SetValue(e.ValueName, b, RegistryValueKind.Binary);
            e.Enabled = on;
        }

        // ── 바탕화면 아이콘 보이기/숨기기 (탐색기의 '바탕 화면 아이콘 표시'와 같음, 파일은 그대로) ──
        static IntPtr DefView()
        {
            IntPtr dv = FindWindowEx(FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv == IntPtr.Zero)
            {
                IntPtr w = IntPtr.Zero;
                while ((w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
                {
                    dv = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (dv != IntPtr.Zero) break;
                }
            }
            return dv;
        }

        public static bool DesktopIconsVisible()
        {
            var dv = DefView();
            if (dv == IntPtr.Zero) return true;
            var lv = FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
            return lv == IntPtr.Zero || IsWindowVisible(lv);
        }

        public static bool SetDesktopIcons(bool show)
        {
            if (DesktopIconsVisible() == show) return true;
            var dv = DefView();
            if (dv == IntPtr.Zero) return false;
            SendMessage(dv, 0x111 /*WM_COMMAND*/, (IntPtr)0x7402, IntPtr.Zero);
            return true;
        }

        // ── 휴지통 ──
        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr owner, string root, uint flags);

        public static bool RecycleBinInfo(out long count, out long bytes)
        {
            var q = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
            int hr = SHQueryRecycleBin(null, ref q);
            count = q.i64NumItems; bytes = q.i64Size;
            return hr == 0;
        }

        // 윈도우 기본 확인창("영구 삭제하시겠습니까?")을 띄운 뒤 비워요. 사용자가 '아니요'를 누르면 아무것도 지우지 않아요.
        public static bool EmptyRecycleBin(IntPtr owner)
        {
            return SHEmptyRecycleBin(owner, null, 0) == 0;
        }

        public static void OpenRecycleBin()
        {
            try { Process.Start("explorer.exe", "shell:RecycleBinFolder"); } catch { }
        }

        public static string SizeText(long b)
        {
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.0") + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0.0") + " MB";
            if (b >= 1L << 10) return (b / 1024.0).ToString("0") + " KB";
            return b + " B";
        }
    }

    // ───────────────────────── 아이콘 ─────────────────────────
    static class IconLoader
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon; public int iIcon; public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string p, uint attr, ref SHFILEINFO sfi, uint cb, uint flags);
        [DllImport("shell32.dll")] static extern int SHGetImageList(int i, ref Guid riid, out IntPtr ppv);
        [DllImport("comctl32.dll")] static extern IntPtr ImageList_GetIcon(IntPtr himl, int i, int flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        static IntPtr himl = IntPtr.Zero;

        public static Bitmap Load(string path)
        {
            Bitmap bmp = null;
            try
            {
                var sfi = new SHFILEINFO();
                SHGetFileInfo(path, 0, ref sfi, (uint)Marshal.SizeOf(sfi), 0x4000 /*SHGFI_SYSICONINDEX*/);
                if (himl == IntPtr.Zero)
                {
                    Guid iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
                    IntPtr h0;
                    if (SHGetImageList(2 /*SHIL_EXTRALARGE 48px*/, ref iid, out h0) == 0) himl = h0;
                }
                if (himl != IntPtr.Zero)
                {
                    IntPtr h = ImageList_GetIcon(himl, sfi.iIcon, 1);
                    if (h != IntPtr.Zero)
                    {
                        using (var ic = Icon.FromHandle(h)) bmp = ic.ToBitmap();
                        DestroyIcon(h);
                    }
                }
            }
            catch { }
            if (bmp == null)
            {
                try { if (File.Exists(path)) { var ic = Icon.ExtractAssociatedIcon(path); if (ic != null) bmp = ic.ToBitmap(); } } catch { }
            }
            return bmp;
        }
    }

    // ───────────────────────── 테마 / 그리기 ─────────────────────────
    static class Theme
    {
        public static float Scale = 1f;
        public static Color Bg = Color.FromArgb(23, 25, 31);
        public static Color Panel = Color.FromArgb(33, 36, 44);
        public static Color Hover = Color.FromArgb(44, 48, 59);
        public static Color Border = Color.FromArgb(52, 57, 70);
        public static Color Text = Color.FromArgb(232, 234, 240);
        public static Color Sub = Color.FromArgb(137, 145, 163);
        public static Color Accent = Color.FromArgb(99, 145, 255);
        public static Color SelBg = Color.FromArgb(36, 54, 96);
        public static Color Gold = Color.FromArgb(250, 204, 21);
        public static Font Font, FontBold, FontSmall, FontSearch, Glyph, GlyphSmall;

        public static void Init()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
            const string ff = "맑은 고딕";
            Font = new Font(ff, 9f); FontBold = new Font(ff, 9f, FontStyle.Bold);
            FontSmall = new Font(ff, 8f); FontSearch = new Font(ff, 10.5f);
            string gf = HasFont("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            Glyph = new Font(gf, 10.5f); GlyphSmall = new Font(gf, 8f);
        }

        static bool HasFont(string n) { using (var f = new Font(n, 9f)) return f.Name == n; }
        public static int S(int v) { return (int)Math.Round(v * Scale); }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, float rad, Color c)
        {
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }
    }

    static class Logo
    {
        public static Bitmap Draw(int s)
        {
            var b = new Bitmap(s, s, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rc = new RectangleF(s * 0.04f, s * 0.04f, s * 0.92f, s * 0.92f);
                using (var path = Theme.Round(rc, s * 0.22f))
                using (var br = new LinearGradientBrush(rc, Color.FromArgb(108, 99, 255), Color.FromArgb(56, 189, 248), 45f))
                    g.FillPath(br, path);
                float pad = s * 0.24f, gap = s * 0.08f, cell = (s - pad * 2 - gap) / 2;
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 2; j++)
                    {
                        var cr = new RectangleF(pad + i * (cell + gap), pad + j * (cell + gap), cell, cell);
                        Theme.Fill(g, cr, cell * 0.28f, Color.FromArgb(i == 1 && j == 1 ? 140 : 245, 255, 255, 255));
                    }
            }
            return b;
        }

        public static Icon MakeIcon(int s)
        {
            using (var b = Draw(s)) return Icon.FromHandle(b.GetHicon());
        }

        public static void WriteIco(string path)
        {
            int[] sizes = { 256, 64, 48, 32, 24, 16 };
            var pngs = new List<byte[]>();
            foreach (int s in sizes)
                using (var bm = Draw(s)) using (var ms = new MemoryStream()) { bm.Save(ms, ImageFormat.Png); pngs.Add(ms.ToArray()); }
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte d = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    w.Write(d); w.Write(d); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32); w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }

    class DarkColors : ProfessionalColorTable
    {
        public override Color MenuItemSelected { get { return Theme.Hover; } }
        public override Color MenuItemBorder { get { return Theme.Hover; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.Border; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.Hover; } }
        public override Color MenuItemPressedGradientBegin { get { return Theme.Hover; } }
        public override Color MenuItemPressedGradientEnd { get { return Theme.Hover; } }
        public override Color CheckBackground { get { return Theme.Panel; } }
        public override Color CheckSelectedBackground { get { return Theme.Hover; } }
        public override Color CheckPressedBackground { get { return Theme.Hover; } }
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Sub;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Sub;
            base.OnRenderArrow(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, "✓", Theme.FontBold, e.ImageRectangle, Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    // ───────────────────────── 컨트롤 ─────────────────────────
    class FlatBtn : Control
    {
        public string Glyph, Badge;
        public bool Active, Primary, IsChip;
        public int PadX = 22;
        bool hover;

        public FlatBtn()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Font;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        public Size Measure()
        {
            const TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int w = TextRenderer.MeasureText(Text, Font, Size.Empty, f).Width;
            if (Badge != null) w += Theme.S(6) + TextRenderer.MeasureText(Badge, Theme.FontSmall, Size.Empty, f).Width;
            return new Size(w + Theme.S(PadX), Theme.S(28));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = Color.Empty;
            if (Primary) fill = hover ? Color.FromArgb(129, 167, 255) : Theme.Accent;
            else if (Active && IsChip) fill = hover ? Color.FromArgb(46, 66, 112) : Theme.SelBg;
            else if (hover) fill = Theme.Hover;
            if (fill != Color.Empty)
                Theme.Fill(g, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), IsChip ? Height / 2f : Theme.S(7), fill);

            Color fg = Primary ? Color.White : Active ? (IsChip ? Theme.Text : Theme.Accent) : (IsChip ? Theme.Sub : Theme.Text);
            if (hover && IsChip && !Active) fg = Theme.Text;
            const TextFormatFlags cf = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

            if (Glyph != null && string.IsNullOrEmpty(Text))
            {
                TextRenderer.DrawText(g, Glyph, Theme.Glyph, ClientRectangle, fg, cf);
            }
            else if (Badge != null)
            {
                const TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
                int w1 = TextRenderer.MeasureText(Text, Font, Size.Empty, f).Width;
                int w2 = TextRenderer.MeasureText(Badge, Theme.FontSmall, Size.Empty, f).Width;
                int x = (Width - (w1 + Theme.S(6) + w2)) / 2;
                TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, w1 + 2, Height), fg, f);
                TextRenderer.DrawText(g, Badge, Theme.FontSmall, new Rectangle(x + w1 + Theme.S(6), 0, w2 + 2, Height), Active ? Theme.Accent : Theme.Sub, f);
            }
            else
            {
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg, cf);
            }
        }
    }

    class RoundPanel : Panel
    {
        public Color Fill = Theme.Panel;
        public RoundPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Fill(e.Graphics, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), Theme.S(9), Fill);
        }
    }

    class Section
    {
        public string Title;
        public List<Item> Items = new List<Item>();
    }

    class TileGrid : ScrollableControl
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);

        public HashSet<Item> Selected = new HashSet<Item>();
        public Func<Item, Bitmap> IconOf;
        public string EmptyText = "";
        public int FocusIndex = -1;
        public event Action<Item, MouseEventArgs> ItemClick;
        public event Action<Item, Point> ItemRightClick;
        public event Action<Point> BackgroundRightClick;

        List<Section> sections = new List<Section>();
        readonly List<Rectangle> rects = new List<Rectangle>();
        readonly List<KeyValuePair<Rectangle, string>> headers = new List<KeyValuePair<Rectangle, string>>();
        public readonly List<Item> Flat = new List<Item>();
        int hover = -1;
        public int Cols = 1;
        public bool Compact;
        readonly ToolTip tip = new ToolTip { InitialDelay = 350, ReshowDelay = 100 };
        static readonly ImageAttributes dimAttr = MakeDim();

        static ImageAttributes MakeDim()
        {
            var a = new ImageAttributes();
            a.SetColorMatrix(new ColorMatrix { Matrix33 = 0.35f });
            return a;
        }

        public TileGrid()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            AutoScroll = true;
            BackColor = Theme.Bg;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { SetWindowTheme(Handle, "DarkMode_Explorer", null); } catch { }
        }

        public Item FocusedItem { get { return FocusIndex >= 0 && FocusIndex < Flat.Count ? Flat[FocusIndex] : null; } }

        public void SetData(List<Section> s)
        {
            sections = s;
            hover = -1;
            Relayout();
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Relayout();
            Invalidate();
        }

        void Relayout()
        {
            rects.Clear(); headers.Clear(); Flat.Clear();
            int tw = Compact ? Theme.S(62) : Theme.S(98), th = Compact ? Theme.S(60) : Theme.S(94);
            int gap = Theme.S(4), pad = Theme.S(8), hh = Compact ? Theme.S(24) : Theme.S(30);
            int avail = Math.Max(tw, Width - SystemInformation.VerticalScrollBarWidth - pad * 2);
            Cols = Math.Max(1, (avail + gap) / (tw + gap));
            int realTw = (avail - (Cols - 1) * gap) / Cols;
            int y = pad;
            foreach (var sec in sections)
            {
                if (sec.Items.Count == 0) continue;
                if (sec.Title != null)
                {
                    headers.Add(new KeyValuePair<Rectangle, string>(new Rectangle(pad + Theme.S(4), y, avail - Theme.S(4), hh), sec.Title + "|" + sec.Items.Count));
                    y += hh;
                }
                for (int i = 0; i < sec.Items.Count; i++)
                {
                    int c = i % Cols, r = i / Cols;
                    rects.Add(new Rectangle(pad + c * (realTw + gap), y + r * (th + gap), realTw, th));
                    Flat.Add(sec.Items[i]);
                }
                y += ((sec.Items.Count + Cols - 1) / Cols) * (th + gap) + Theme.S(8);
            }
            AutoScrollMinSize = new Size(0, y + pad);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            int oy = AutoScrollPosition.Y;

            if (rects.Count == 0)
            {
                TextRenderer.DrawText(g, EmptyText, Theme.Font, new Rectangle(Theme.S(20), 0, Width - Theme.S(40), Height), Theme.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            foreach (var h in headers)
            {
                var r = h.Key; r.Offset(0, oy);
                if (r.Bottom < 0 || r.Top > Height) continue;
                var parts = h.Value.Split('|');
                const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                int w = TextRenderer.MeasureText(parts[0], Theme.FontBold, Size.Empty, f).Width;
                TextRenderer.DrawText(g, parts[0], Theme.FontBold, r, Theme.Text, f);
                var r2 = new Rectangle(r.X + w + Theme.S(6), r.Y, Theme.S(60), r.Height);
                TextRenderer.DrawText(g, parts[1], Theme.FontSmall, r2, Theme.Sub, f);
                int lx = r.X + w + Theme.S(14) + TextRenderer.MeasureText(parts[1], Theme.FontSmall, Size.Empty, f).Width;
                using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, lx, r.Y + r.Height / 2, r.Right - Theme.S(8), r.Y + r.Height / 2);
            }

            int isz = Compact ? Theme.S(34) : Theme.S(40);
            for (int i = 0; i < rects.Count; i++)
            {
                var r = rects[i]; r.Offset(0, oy);
                if (r.Bottom < 0 || r.Top > Height) continue;
                var it = Flat[i];
                bool sel = Selected.Contains(it), hov = i == hover, foc = i == FocusIndex;

                if (sel) Theme.Fill(g, r, Theme.S(10), hov ? Color.FromArgb(44, 64, 110) : Theme.SelBg);
                else if (hov) Theme.Fill(g, r, Theme.S(10), Theme.Hover);
                if (foc)
                    using (var p = Theme.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.S(10)))
                    using (var pen = new Pen(Theme.Accent, Math.Max(1f, Theme.Scale * 1.5f))) g.DrawPath(pen, p);

                var ir = Compact
                    ? new Rectangle(r.X + (r.Width - isz) / 2, r.Y + (r.Height - isz) / 2, isz, isz)
                    : new Rectangle(r.X + (r.Width - isz) / 2, r.Y + Theme.S(10), isz, isz);
                var bmp = IconOf != null ? IconOf(it) : null;
                if (bmp != null)
                {
                    if (it.Dim) g.DrawImage(bmp, ir, 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, dimAttr);
                    else g.DrawImage(bmp, ir);
                }
                else
                {
                    Theme.Fill(g, ir, Theme.S(9), Theme.Border);
                    string ch = string.IsNullOrEmpty(it.Name) ? "?" : it.Name.Substring(0, 1).ToUpper();
                    TextRenderer.DrawText(g, ch, Theme.FontSearch, ir, it.Dim ? Theme.Sub : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }

                if (!Compact)
                {
                    Color nameColor = it.Dim ? Theme.Sub : Theme.Text;
                    if (it.Sub != null)
                    {
                        var nr = new Rectangle(r.X + Theme.S(5), ir.Bottom + Theme.S(5), r.Width - Theme.S(10), Theme.S(18));
                        TextRenderer.DrawText(g, it.Name, Theme.Font, nr, nameColor,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                        var sr = new Rectangle(nr.X, nr.Bottom, nr.Width, Theme.S(16));
                        TextRenderer.DrawText(g, it.Sub, Theme.FontSmall, sr, it.Dim ? Theme.Border : Theme.Sub,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                    else
                    {
                        var tr = new Rectangle(r.X + Theme.S(5), ir.Bottom + Theme.S(6), r.Width - Theme.S(10), r.Bottom - ir.Bottom - Theme.S(8));
                        TextRenderer.DrawText(g, it.Name, Theme.Font, tr, nameColor,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                    }
                }

                if (it.Fav)
                    TextRenderer.DrawText(g, "★", Theme.FontSmall, new Rectangle(r.Right - Theme.S(22), r.Y + Theme.S(4), Theme.S(18), Theme.S(16)), Theme.Gold,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                if (sel)
                {
                    var cr = new Rectangle(r.X + Theme.S(6), r.Y + Theme.S(6), Theme.S(18), Theme.S(18));
                    using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, cr);
                    TextRenderer.DrawText(g, "✓", Theme.FontSmall, cr, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        int HitTest(Point p)
        {
            var q = new Point(p.X, p.Y - AutoScrollPosition.Y);
            for (int i = 0; i < rects.Count; i++) if (rects[i].Contains(q)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            if (h != hover)
            {
                hover = h;
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                tip.SetToolTip(this, h >= 0 ? Flat[h].Name + (Flat[h].Sub != null ? "\n" + Flat[h].Sub : "") : null);
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int h = HitTest(e.Location);
            if (e.Button == MouseButtons.Left && h >= 0) { if (ItemClick != null) ItemClick(Flat[h], e); }
            else if (e.Button == MouseButtons.Right)
            {
                if (h >= 0) { if (ItemRightClick != null) ItemRightClick(Flat[h], e.Location); }
                else if (BackgroundRightClick != null) BackgroundRightClick(e.Location);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int y = -AutoScrollPosition.Y - e.Delta * Theme.S(100) / 120;
            AutoScrollPosition = new Point(0, Math.Max(0, y));
            Invalidate();
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate();
        }

        public void ScrollTop() { AutoScrollPosition = new Point(0, 0); Invalidate(); }

        public void MoveFocus(int delta)
        {
            if (Flat.Count == 0) return;
            FocusIndex = FocusIndex < 0 ? 0 : Math.Max(0, Math.Min(Flat.Count - 1, FocusIndex + delta));
            EnsureVisible(FocusIndex);
            Invalidate();
        }

        public void EnsureVisible(int idx)
        {
            if (idx < 0 || idx >= rects.Count) return;
            var r = rects[idx];
            int top = -AutoScrollPosition.Y;
            int pad = Theme.S(8);
            if (r.Y - pad < top) AutoScrollPosition = new Point(0, Math.Max(0, r.Y - pad - Theme.S(30)));
            else if (r.Bottom + pad > top + ClientSize.Height) AutoScrollPosition = new Point(0, r.Bottom + pad - ClientSize.Height);
            Invalidate();
        }
    }

    // ───────────────────────── 메인 창 ─────────────────────────
    class DockForm : Form
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        const int HK = 0x5151;
        readonly Config cfg;
        string tab;
        bool suppressHide, exiting;
        DateTime lastAutoHide = DateTime.MinValue;

        readonly Panel header, footer;
        readonly RoundPanel searchWrap;
        readonly Label searchGlyph, status;
        readonly TextBox search;
        readonly FlowLayoutPanel tabs;
        readonly TileGrid grid;
        readonly FlatBtn sortBtn, miniBtn, pinBtn, addBtn, menuBtn, closeBtn, runSel, clearSel;
        List<Item> runItems = new List<Item>(), startItems = new List<Item>();
        bool sysBusy, sysLoaded;
        readonly System.Windows.Forms.Timer sysTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 20000 };
        string pendingUpdate;
        bool updateBusy;
        readonly NotifyIcon tray;
        readonly ToolTip tip = new ToolTip();
        readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer();

        readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> iconQueued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static readonly StringComparer KoCmp = StringComparer.Create(new CultureInfo("ko-KR"), true);
        static int S(int v) { return Theme.S(v); }

        static readonly string[] HotkeyPresets = { "Ctrl+Alt+D", "Ctrl+Alt+W", "Ctrl+Alt+Q", "Ctrl+Shift+Space", "Ctrl+Alt+Space", "Alt+Oemtilde" };

        public DockForm(EventWaitHandle showSignal)
        {
            cfg = Store.Load();
            tab = string.IsNullOrEmpty(cfg.Tab) ? "*all" : cfg.Tab;

            Text = "QuickDock";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            MaximizeBox = false;
            TopMost = !cfg.Pinned;
            BackColor = Theme.Bg;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Padding = new Padding(S(7));
            MinimumSize = new Size(S(380), S(300));
            AllowDrop = true;
            DoubleBuffered = true;
            Icon = Logo.MakeIcon(32);
            Size = WantedSize();

            // 헤더: 검색 + 버튼
            header = new Panel { Dock = DockStyle.Top, Height = S(48), BackColor = Theme.Bg };
            searchWrap = new RoundPanel { BackColor = Theme.Bg };
            searchGlyph = new Label { Text = "", Font = Theme.Glyph, ForeColor = Theme.Sub, BackColor = Theme.Panel, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false };
            search = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Panel, ForeColor = Theme.Text, Font = Theme.FontSearch };
            searchWrap.Controls.Add(search);
            searchWrap.Controls.Add(searchGlyph);
            searchWrap.Resize += (s, e) =>
            {
                searchGlyph.SetBounds(S(4), 0, S(32), searchWrap.Height);
                search.SetBounds(S(38), (searchWrap.Height - search.Height) / 2, searchWrap.Width - S(48), search.Height);
            };
            searchWrap.MouseDown += (s, e) => search.Focus();
            searchGlyph.MouseDown += (s, e) => search.Focus();

            sortBtn = IconBtn("");
            miniBtn = IconBtn("");
            pinBtn = IconBtn("");
            addBtn = IconBtn("");
            menuBtn = IconBtn("");
            closeBtn = IconBtn("");
            header.Controls.AddRange(new Control[] { searchWrap, sortBtn, miniBtn, pinBtn, addBtn, menuBtn, closeBtn });
            header.Resize += (s, e) => LayoutHeader();
            header.MouseDown += DragWindow;

            // 탭
            tabs = new FlowLayoutPanel { Dock = DockStyle.Top, BackColor = Theme.Bg, WrapContents = true, Padding = new Padding(S(2), S(4), S(2), S(2)), Height = S(40) };
            tabs.MouseDown += DragWindow;

            // 하단
            footer = new Panel { Dock = DockStyle.Bottom, Height = S(36), BackColor = Theme.Bg };
            status = new Label { ForeColor = Theme.Sub, BackColor = Theme.Bg, Font = Theme.FontSmall, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            runSel = new FlatBtn { Text = "▶  선택한 것 실행", Primary = true, Visible = false };
            clearSel = new FlatBtn { Text = "선택 해제", Visible = false };
            footer.Controls.AddRange(new Control[] { status, runSel, clearSel });
            footer.Resize += (s, e) => LayoutFooter();
            footer.MouseDown += DragWindow;
            status.MouseDown += DragWindow;

            // 그리드
            grid = new TileGrid { Dock = DockStyle.Fill, IconOf = GetIcon, AllowDrop = true, Compact = cfg.Compact };
            footer.Visible = !cfg.Compact;
            grid.ItemClick += OnItemClick;
            grid.ItemRightClick += ShowItemMenu;
            grid.BackgroundRightClick += p => { var m = BuildMainMenu(false); m.Show(grid, p); };

            Controls.Add(grid);
            Controls.Add(footer);
            Controls.Add(tabs);
            Controls.Add(header);

            ToolStripManager.Renderer = new DarkRenderer();

            // 이벤트
            search.TextChanged += (s, e) => RefreshGrid();
            search.KeyDown += SearchKeyDown;
            sortBtn.Click += (s, e) => { cfg.Sort = cfg.Sort == "usage" ? "name" : "usage"; Save(); UpdateButtons(); RefreshGrid(); Flash(cfg.Sort == "usage" ? "자주 쓰는 순으로 정렬" : "이름순으로 정렬"); };
            pinBtn.Click += (s, e) => { cfg.Pinned = !cfg.Pinned; TopMost = !cfg.Pinned; Save(); UpdateButtons(); Flash(cfg.Pinned ? "고정됨 — 실행하거나 다른 곳을 눌러도 닫히지 않아요" : "고정 해제 — 실행하거나 다른 곳을 누르면 자동으로 닫혀요"); };
            addBtn.Click += (s, e) => AddFiles();
            menuBtn.Click += (s, e) => { var m = BuildMainMenu(false); m.Show(menuBtn, new Point(0, menuBtn.Height)); };
            closeBtn.Click += (s, e) => HideDock();
            miniBtn.Click += (s, e) => ToggleCompact();
            runSel.Click += (s, e) => RunSelected();
            sysTimer.Tick += (s, e) => { if (Visible && tab == "*run" && !suppressHide) RefreshSystemAsync(); };
            sysTimer.Start();
            // 켜고 20초 뒤 한 번, 그 뒤로 6시간마다 새 버전 확인
            updateTimer.Tick += (s, e) => { updateTimer.Interval = 6 * 3600 * 1000; if (cfg.AutoUpdate && !Updater.IsDevBuild) CheckForUpdate(false); };
            updateTimer.Start();
            clearSel.Click += (s, e) => { grid.Selected.Clear(); grid.Invalidate(); UpdateFooter(); };
            DragEnter += OnDragEnter; DragDrop += OnDragDrop;
            grid.DragEnter += OnDragEnter; grid.DragDrop += OnDragDrop;
            statusTimer.Interval = 3500;
            statusTimer.Tick += (s, e) => { statusTimer.Stop(); UpdateFooter(); };

            tip.SetToolTip(sortBtn, "정렬 바꾸기 (이름순 / 자주 쓰는 순)");
            tip.SetToolTip(addBtn, "프로그램·파일 추가 (창에 끌어다 놓아도 돼요)");
            tip.SetToolTip(menuBtn, "메뉴");
            tip.SetToolTip(closeBtn, "닫기 (Esc)");

            // 트레이
            tray = new NotifyIcon { Icon = Icon, Visible = true, ContextMenuStrip = new ContextMenuStrip() };
            tray.ContextMenuStrip.Opening += (s, e) =>
            {
                var src = BuildMainMenu(true);
                tray.ContextMenuStrip.Items.Clear();
                foreach (var it in src.Items.Cast<ToolStripItem>().ToList()) tray.ContextMenuStrip.Items.Add(it);
                tray.ContextMenuStrip.Font = Theme.Font;
                e.Cancel = false;
            };
            tray.MouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                // 트레이를 눌러 창이 막 닫힌 경우엔 다시 열지 않음 (토글처럼 동작)
                if ((DateTime.Now - lastAutoHide).TotalMilliseconds < 400) return;
                Toggle();
            };

            // 핸들 생성 + 단축키
            var hnd = Handle;
            if (!ApplyHotkey(cfg.Hotkey))
                tray.ShowBalloonTip(4000, "QuickDock", HotkeyLabel(cfg.Hotkey) + " 단축키가 다른 프로그램과 겹쳐요. 메뉴 > 열기 단축키에서 바꿔 주세요.", ToolTipIcon.Warning);

            // 두 번째 실행(아이콘 더블클릭 등) 신호 → 창 보이기
            var t = new Thread(() =>
            {
                while (true)
                {
                    showSignal.WaitOne();
                    try { BeginInvoke(new Action(ShowDock)); } catch { }
                }
            });
            t.IsBackground = true;
            t.Start();

            // 첫 스캔
            if (!cfg.Initialized && cfg.Groups.Count == 0)
                cfg.Groups.AddRange(new[] { Scanner.GMade, Scanner.GApp, Scanner.GWeb, Scanner.GChrome });
            Scanner.Sync(cfg);
            if (!cfg.Initialized)
            {
                cfg.Groups.RemoveAll(g => !cfg.Items.Any(i => i.Group == g));
                cfg.Initialized = true;
            }
            Save();
            UpdateButtons();
            Rebuild();
            RefreshSystemAsync();
            tray.Text = "QuickDock (" + HotkeyLabel(cfg.Hotkey) + ")";
        }

        Size WantedSize()
        {
            return cfg.Compact
                ? new Size(cfg.CW > 0 ? cfg.CW : S(470), cfg.CH > 0 ? cfg.CH : S(420))
                : new Size(cfg.W > 0 ? cfg.W : S(820), cfg.H > 0 ? cfg.H : S(560));
        }

        void CheckForUpdate(bool manual)
        {
            if (updateBusy) return;
            if (pendingUpdate != null) { if (manual) ApplyUpdate(); return; }
            updateBusy = true;
            if (manual) Flash("새 버전 확인 중...");
            var th = new Thread(() =>
            {
                string msg = null, path = null;
                try
                {
                    var info = Updater.Latest();
                    if (info == null) msg = manual ? "배포된 버전을 찾지 못했어요" : null;
                    else if (!Updater.IsDevBuild && info.Ver <= Updater.Current) msg = manual ? "최신 버전이에요 (v" + BuildInfo.Version + ")" : null;
                    else if (Updater.IsDevBuild && !manual) msg = null;
                    else path = Updater.Download(info);
                    if (path != null) msg = info.Tag;
                }
                catch (WebException ex)
                {
                    if (manual) msg = ex.Status == WebExceptionStatus.Timeout || ex.Status == WebExceptionStatus.ConnectFailure
                        ? "인터넷에 연결하지 못했어요 — 백신 방화벽에서 QuickDock 허용이 필요할 수 있어요"
                        : "업데이트 확인 실패: " + ex.Message;
                }
                catch (Exception ex) { if (manual) msg = "업데이트 확인 실패: " + ex.Message; }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        updateBusy = false;
                        if (path != null)
                        {
                            pendingUpdate = path;
                            if (manual || !Visible) ApplyUpdate();
                            else Flash("새 버전 " + msg + " 준비됨 — 창을 닫으면 자동으로 적용돼요");
                        }
                        else if (msg != null) Flash(msg);
                    }));
                }
                catch { updateBusy = false; }
            });
            th.IsBackground = true;
            th.Start();
        }

        void ApplyUpdate()
        {
            if (pendingUpdate == null || !File.Exists(pendingUpdate)) { pendingUpdate = null; return; }
            try
            {
                Updater.Apply(pendingUpdate, Visible);
                ExitApp();
            }
            catch (Exception ex) { pendingUpdate = null; Flash("업데이트 적용 실패: " + ex.Message); }
        }

        void ToggleCompact()
        {
            SaveBounds();
            cfg.Compact = !cfg.Compact;
            grid.Compact = cfg.Compact;
            footer.Visible = !cfg.Compact;
            Size = WantedSize();
            Save();
            UpdateButtons();
            Rebuild();
            grid.ScrollTop();
            Flash(cfg.Compact ? "미니 모드 — 아이콘만 보여요 (이름은 마우스를 올리면 나와요)" : "기본 모드");
        }

        // ── 실행 중 앱 / 자동 시작 ──
        void RefreshSystemAsync()
        {
            if (sysBusy) return;
            sysBusy = true;
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in cfg.Items)
            {
                if (string.IsNullOrEmpty(i.Key)) continue;
                // 인자 없는 바로가기만 이름으로 씀 (크롬 프로필 바로가기 이름이 크롬 전체에 붙지 않게)
                var parts = i.Key.Split('|');
                string t = parts[0];
                if (parts.Length > 1 && parts[1].Trim().Length > 0) continue;
                if (t.EndsWith(".exe") && !names.ContainsKey(t)) names[t] = i.Name;
            }
            var th = new Thread(() =>
            {
                List<ProcGroup> procs; List<StartupEntry> st;
                try { procs = SysTools.Running(); } catch { procs = new List<ProcGroup>(); }
                try { st = SysTools.StartupEntries(); } catch { st = new List<StartupEntry>(); }
                Func<string, string, string> nameOf = (path, fallback) =>
                {
                    string n;
                    if (!string.IsNullOrEmpty(path) && names.TryGetValue(path, out n)) return n;
                    return fallback ?? SysTools.Describe(path);
                };
                var byPath = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in procs) byPath[g.Path] = g;
                var run = procs.Select(g => new Item
                {
                    Name = nameOf(g.Path, null), Path = g.Path, Kind = "run", Tag = g,
                    Sub = SysTools.Mb(g.Mem) + (g.Pids.Count > 1 ? " · " + g.Pids.Count + "개" : "")
                }).ToList();
                var start = st.Select(e =>
                {
                    ProcGroup pg = null;
                    if (!string.IsNullOrEmpty(e.Exe)) byPath.TryGetValue(e.Exe, out pg);
                    return new Item
                    {
                        Name = nameOf(e.Exe, e.Name), Path = e.IconPath ?? "", Kind = "startup", Dim = !e.Enabled,
                        Tag = Tuple.Create(e, pg),
                        Sub = (e.Enabled ? "켜짐" : "꺼짐") + (pg != null ? " · 실행 중 " + SysTools.Mb(pg.Mem) : "") + (e.Machine ? " · 모든 사용자" : "")
                    };
                }).ToList();
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        runItems = run; startItems = start; sysBusy = false; sysLoaded = true;
                        UpdateTabBadges();
                        if ((tab == "*run" || tab == "*startup") && search.Text.Length == 0 && !suppressHide) RefreshGrid();
                    }));
                }
                catch { sysBusy = false; }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }

        StartupEntry FindStartup(string exePath)
        {
            foreach (var i in startItems)
            {
                var e = ((Tuple<StartupEntry, ProcGroup>)i.Tag).Item1;
                if (string.Equals(e.Exe, exePath, StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }

        void SetStartupEntry(StartupEntry e, bool on)
        {
            try
            {
                SysTools.SetApproved(e, on);
                Flash("'" + e.Name + "' 자동 시작을 " + (on ? "켰어요" : "껐어요 — 다음 부팅부터 자동으로 안 떠요"));
            }
            catch (Exception ex)
            {
                if (ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    Flash("'" + e.Name + "'은(는) 모든 사용자 항목이라 관리자 권한이 필요해요 — 작업 관리자 '시작 앱'을 열었어요");
                    try { Process.Start("taskmgr.exe", "/0 /startup"); } catch { }
                }
                else Flash("자동 시작 설정 실패: " + ex.Message);
            }
            RefreshSystemAsync();
        }

        void EndApps(List<Item> items)
        {
            var groups = items.Select(i => i.Tag as ProcGroup ?? (i.Tag is Tuple<StartupEntry, ProcGroup> ? ((Tuple<StartupEntry, ProcGroup>)i.Tag).Item2 : null))
                              .Where(g => g != null).ToList();
            if (groups.Count == 0) return;
            if (groups.Any(g => System.IO.Path.GetFileName(g.Path).Equals("claude.exe", StringComparison.OrdinalIgnoreCase)))
            {
                suppressHide = true;
                var r = MessageBox.Show(this, "Claude 앱도 함께 종료돼요. 계속할까요?", "QuickDock", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                suppressHide = false;
                if (r != DialogResult.Yes) return;
            }
            string label = items.Count == 1 ? "'" + items[0].Name + "'" : items.Count + "개 앱";
            Flash(label + " 종료하는 중...");
            grid.Selected.Clear();
            UpdateFooter();
            var th = new Thread(() =>
            {
                int failed = 0;
                foreach (var g in groups) failed += SysTools.EndApp(g);
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        Flash(failed == 0 ? label + " 종료했어요" : label + " 중 일부는 종료하지 못했어요 (관리자 권한으로 실행된 앱일 수 있어요)");
                        RefreshSystemAsync();
                    }));
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        void RunSelected()
        {
            var sel = grid.Selected.ToList();
            if (sel.Count == 0) return;
            if (sel[0].Kind == "run") EndApps(sel);
            else LaunchMany(sel.Where(i => i.Kind == null).ToList());
        }

        void ShowRunMenu(Item it, Point p)
        {
            var targets = grid.Selected.Contains(it) && grid.Selected.Count > 1 ? grid.Selected.ToList() : new List<Item> { it };
            var g = (ProcGroup)it.Tag;
            var m = NewMenu();
            if (targets.Count > 1)
            {
                AddMenu(m, targets.Count + "개 종료", () => EndApps(targets)).Font = Theme.FontBold;
            }
            else
            {
                if (g.Window != IntPtr.Zero)
                    AddMenu(m, "창 앞으로 가져오기", () => { SysTools.FocusWindow(g.Window); if (!cfg.Pinned) HideDock(); });
                AddMenu(m, "종료" + (g.Pids.Count > 1 ? "  (프로세스 " + g.Pids.Count + "개)" : ""), () => EndApps(targets)).Font = Theme.FontBold;
                var se = FindStartup(it.Path);
                if (se != null) AddMenu(m, se.Enabled ? "자동 시작 끄기 (다음 부팅부터 안 뜸)" : "자동 시작 다시 켜기", () => SetStartupEntry(se, !se.Enabled));
                else AddMenu(m, "자동 시작 목록에는 없음", null).Enabled = false;
                AddMenu(m, grid.Selected.Contains(it) ? "선택 해제" : "선택 (여러 개 한번에 종료)", () =>
                {
                    if (grid.Selected.Any(s => s.Kind != "run")) grid.Selected.Clear();
                    if (!grid.Selected.Remove(it)) grid.Selected.Add(it);
                    grid.Invalidate(); UpdateFooter();
                });
                m.Items.Add(new ToolStripSeparator());
                AddMenu(m, "파일 위치 열기", () => { try { Process.Start("explorer.exe", "/select,\"" + it.Path + "\""); } catch { } });
                if (!cfg.Items.Any(i => string.Equals(i.Path, it.Path, StringComparison.OrdinalIgnoreCase)))
                    AddMenu(m, "QuickDock 목록에 추가", () => AddPaths(new[] { it.Path }));
            }
            m.Show(grid, p);
        }

        void ShowStartupMenu(Item it, Point p)
        {
            var t = (Tuple<StartupEntry, ProcGroup>)it.Tag;
            var e = t.Item1;
            var m = NewMenu();
            AddMenu(m, e.Enabled ? "자동 시작 끄기" : "자동 시작 켜기", () => SetStartupEntry(e, !e.Enabled)).Font = Theme.FontBold;
            if (t.Item2 != null) AddMenu(m, "지금 종료  (" + SysTools.Mb(t.Item2.Mem) + ")", () => EndApps(new List<Item> { it }));
            m.Items.Add(new ToolStripSeparator());
            string loc = e.Folder ? e.Command : e.Exe;
            AddMenu(m, "파일 위치 열기", () => { try { Process.Start("explorer.exe", "/select,\"" + loc + "\""); } catch { } }).Enabled = File.Exists(loc);
            AddMenu(m, "작업 관리자 '시작 앱' 열기", () => { try { Process.Start("taskmgr.exe", "/0 /startup"); } catch { } });
            var info = AddMenu(m, (e.Machine ? "모든 사용자 항목 (관리자 권한 필요)" : "내 계정 항목") + " · " + (e.Folder ? "시작프로그램 폴더" : "레지스트리 Run"), null);
            info.Enabled = false;
            m.Show(grid, p);
        }

        void UpdateTabBadges()
        {
            foreach (Control c in tabs.Controls)
            {
                var b = c as FlatBtn;
                if (b == null || b.Badge == null) continue;
                string nb = BadgeFor((string)b.Tag);
                if (nb == b.Badge) continue;
                b.Badge = nb;
                b.Size = b.Measure();
                b.Invalidate();
            }
            FitTabs();
        }

        string BadgeFor(string k)
        {
            if (k == "*run") return sysLoaded ? runItems.Count.ToString() : "…";
            if (k == "*startup") return sysLoaded ? startItems.Count(i => !i.Dim) + "/" + startItems.Count : "…";
            return ItemsFor(k).Count().ToString();
        }

        FlatBtn IconBtn(string glyph)
        {
            return new FlatBtn { Glyph = glyph, Size = new Size(S(34), S(34)) };
        }

        // ── 창 스타일 ──
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: Alt+Tab에 안 나오게
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);         // 둥근 모서리 (Win11)
                int border = 0x00463A34; DwmSetWindowAttribute(Handle, 34, ref border, 4); // 테두리 색
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HK) { Toggle(); return; }
            if (m.Msg == 0x84) // WM_NCHITTEST: 가장자리로 크기 조절
            {
                base.WndProc(ref m);
                if (m.Result.ToInt64() == 1)
                {
                    long lp = m.LParam.ToInt64();
                    var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    int b = S(7);
                    bool l = p.X < b, r = p.X >= ClientSize.Width - b, t = p.Y < b, bo = p.Y >= ClientSize.Height - b;
                    int res = t && l ? 13 : t && r ? 14 : bo && l ? 16 : bo && r ? 17 : l ? 10 : r ? 11 : t ? 12 : bo ? 15 : 2;
                    m.Result = (IntPtr)res; // 가장자리가 아니면 HTCAPTION(2)으로 창 이동
                }
                return;
            }
            base.WndProc(ref m);
        }

        void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        }

        bool wasActivated;

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            wasActivated = true;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // 실제로 한 번 포커스를 받은 뒤에만 자동으로 닫음 (띄우자마자 사라지는 것 방지)
            if (wasActivated && !cfg.Pinned && !suppressHide && Visible && !exiting)
            {
                lastAutoHide = DateTime.Now;
                HideDock();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideDock(); return; }
            base.OnFormClosing(e);
        }

        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); SaveBounds(); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (tabs != null) FitTabs();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Tab || keyData == (Keys.Control | Keys.Tab)) { CycleTab(1); return true; }
            if (keyData == (Keys.Shift | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab)) { CycleTab(-1); return true; }
            if ((keyData & Keys.Control) == Keys.Control)
            {
                Keys k = keyData & Keys.KeyCode;
                if (k >= Keys.D1 && k <= Keys.D9) { var keys = TabKeys(); int i = k - Keys.D1; if (i < keys.Count) SwitchTab(keys[i]); return true; }
                if (k == Keys.F) { search.Focus(); search.SelectAll(); return true; }
                if (k == Keys.P) { pinBtn.PerformClickSafe(); return true; }
            }
            if (keyData == Keys.Escape)
            {
                if (search.Text.Length > 0) search.Clear();
                else if (grid.Selected.Count > 0) { grid.Selected.Clear(); grid.Invalidate(); UpdateFooter(); }
                else HideDock();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ── 보이기 / 숨기기 ──
        public void ShowDock()
        {
            if (Scanner.Sync(cfg)) Save();
            Rebuild();
            RefreshSystemAsync();
            if (!Visible)
            {
                PlaceWindow();
                Show();
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            SetForegroundWindow(Handle);
            search.Focus();
            search.SelectAll();
        }

        public void HideDock()
        {
            if (!Visible) return;
            SaveBounds();
            Hide();
            wasActivated = false;
            grid.Selected.Clear();
            if (search.Text.Length > 0) search.Text = "";
            grid.FocusIndex = -1;
            UpdateFooter();
            if (pendingUpdate != null) BeginInvoke(new Action(ApplyUpdate));
        }

        void Toggle()
        {
            if (Visible && Form.ActiveForm == this) HideDock();
            else ShowDock();
        }

        void PlaceWindow()
        {
            var r = new Rectangle(cfg.X, cfg.Y, Width, Height);
            bool onScreen = cfg.X != int.MinValue && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y + 10, Math.Max(1, r.Width - 80), 40)));
            if (onScreen) Location = new Point(cfg.X, cfg.Y);
            else
            {
                var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 3);
            }
        }

        void SaveBounds()
        {
            if (WindowState != FormWindowState.Normal) return;
            cfg.X = Left; cfg.Y = Top;
            if (cfg.Compact) { cfg.CW = Width; cfg.CH = Height; }
            else { cfg.W = Width; cfg.H = Height; }
            Save();
        }

        void Save() { cfg.Tab = tab; Store.Save(cfg); }

        // ── 레이아웃 ──
        void LayoutHeader()
        {
            int bw = S(34), h = header.Height;
            int x = header.Width;
            foreach (var b in new[] { closeBtn, menuBtn, addBtn, pinBtn, miniBtn, sortBtn })
            {
                x -= bw;
                b.Location = new Point(x, (h - bw) / 2);
                x -= S(2);
            }
            int sh = S(36);
            searchWrap.SetBounds(S(2), (h - sh) / 2, Math.Max(S(120), x - S(10)), sh);
        }

        void LayoutFooter()
        {
            int h = footer.Height, x = footer.Width - S(2);
            foreach (var b in new[] { runSel, clearSel })
            {
                if (!b.Visible) continue;
                var sz = b.Measure();
                x -= sz.Width;
                b.SetBounds(x, (h - sz.Height) / 2, sz.Width, sz.Height);
                x -= S(6);
            }
            status.SetBounds(S(6), 0, Math.Max(10, x - S(6)), h);
        }

        void FitTabs()
        {
            int h = tabs.GetPreferredSize(new Size(Math.Max(50, tabs.Width), 0)).Height;
            tabs.Height = Math.Max(S(38), h);
        }

        void UpdateButtons()
        {
            pinBtn.Glyph = cfg.Pinned ? "" : "";
            pinBtn.Active = cfg.Pinned;
            sortBtn.Active = cfg.Sort == "usage";
            tip.SetToolTip(pinBtn, cfg.Pinned ? "고정됨 (Ctrl+P로 해제)" : "고정하기 — 실행 후에도 창 유지 (Ctrl+P)");
            miniBtn.Glyph = cfg.Compact ? "" : "";
            tip.SetToolTip(miniBtn, cfg.Compact ? "기본 모드로" : "미니 모드 (아이콘만 작게)");
            pinBtn.Invalidate(); sortBtn.Invalidate(); miniBtn.Invalidate();
        }

        void UpdateFooter()
        {
            int n = grid.Selected.Count;
            runSel.Visible = n > 0;
            clearSel.Visible = n > 0;
            bool endMode = n > 0 && grid.Selected.First().Kind == "run";
            if (n > 0) runSel.Text = endMode ? "■  " + n + "개 종료" : "▶  " + n + "개 한번에 실행";
            if (!statusTimer.Enabled)
            {
                status.ForeColor = Theme.Sub;
                if (n > 0) status.Text = n + "개 선택됨 · Enter로 한번에 " + (endMode ? "종료" : "실행");
                else if (tab == "*run")
                    status.Text = "앱 " + runItems.Count + "개 · 합계 " + SysTools.Mb(runItems.Sum(i => ((ProcGroup)i.Tag).Mem)) + " · 클릭하면 종료/자동 시작 끄기 · Ctrl+클릭 여러 개";
                else if (tab == "*startup")
                    status.Text = "클릭하면 켜기/끄기 · 꺼 두면 다음 부팅부터 트레이에 자동으로 안 떠요 (지금 떠 있는 건 '실행 중'에서 종료)";
                else
                    status.Text = cfg.Items.Count + "개 · Ctrl+클릭으로 여러 개 선택 · " + HotkeyLabel(cfg.Hotkey) + " 열기/닫기 · 우클릭으로 그룹·즐겨찾기";
            }
            LayoutFooter();
        }

        public void Notify(string msg)
        {
            if (Visible) Flash(msg);
            else tray.ShowBalloonTip(3500, "QuickDock", msg, ToolTipIcon.Info);
        }

        void Flash(string msg)
        {
            statusTimer.Stop();
            status.ForeColor = Theme.Accent;
            status.Text = msg;
            statusTimer.Start();
            if (!Visible) tray.ShowBalloonTip(2500, "QuickDock", msg, ToolTipIcon.None);
        }

        // ── 탭 ──
        List<string> TabKeys()
        {
            var keys = new List<string> { "*all", "*fav" };
            keys.AddRange(cfg.Groups);
            if (cfg.Items.Any(i => !InGroup(i))) keys.Add("*none");
            keys.Add("*run");
            keys.Add("*startup");
            return keys;
        }

        static bool IsSysTab(string k) { return k == "*run" || k == "*startup"; }

        bool InGroup(Item i) { return !string.IsNullOrEmpty(i.Group) && cfg.Groups.Contains(i.Group); }

        IEnumerable<Item> ItemsFor(string key)
        {
            if (key == "*all") return cfg.Items;
            if (key == "*fav") return cfg.Items.Where(i => i.Fav);
            if (key == "*none") return cfg.Items.Where(i => !InGroup(i));
            if (key == "*run") return runItems;
            if (key == "*startup") return startItems;
            return cfg.Items.Where(i => i.Group == key);
        }

        static string TabLabel(string k)
        {
            return k == "*all" ? "전체" : k == "*fav" ? "★ 즐겨찾기" : k == "*none" ? "그룹 없음"
                 : k == "*run" ? "실행 중" : k == "*startup" ? "자동 시작" : k;
        }

        void BuildTabs()
        {
            tabs.SuspendLayout();
            foreach (var c in tabs.Controls.Cast<Control>().ToList()) c.Dispose();
            tabs.Controls.Clear();
            var keys = TabKeys();
            if (!keys.Contains(tab)) tab = "*all";
            foreach (var k in keys)
            {
                if (k == "*run")
                {
                    var plus = new FlatBtn { Glyph = "", IsChip = true, Tag = "*new", Size = new Size(S(28), S(28)), Margin = new Padding(0, 0, S(4), S(4)) };
                    plus.MouseUp += ChipMouseUp;
                    tip.SetToolTip(plus, "새 그룹 만들기");
                    tabs.Controls.Add(plus);
                    tabs.Controls.Add(new Label { Text = "│", ForeColor = Theme.Border, AutoSize = false, Size = new Size(S(14), S(28)), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 0, S(4), S(4)) });
                }
                var chip = cfg.Compact
                    ? new FlatBtn { Text = k == "*fav" ? "★" : TabLabel(k), IsChip = true, Active = k == tab, Tag = k, PadX = 14 }
                    : new FlatBtn { Text = TabLabel(k), Badge = BadgeFor(k), IsChip = true, Active = k == tab, Tag = k };
                chip.Size = chip.Measure();
                chip.Margin = new Padding(0, 0, S(4), S(4));
                chip.MouseUp += ChipMouseUp;
                tabs.Controls.Add(chip);
                if (k == "*run") tip.SetToolTip(chip, "지금 떠 있는 앱 (트레이·백그라운드 포함) — 종료하거나 자동 시작 끄기");
                if (k == "*startup") tip.SetToolTip(chip, "윈도우 켤 때 자동으로 뜨는 앱 켜기/끄기");
            }
            tabs.ResumeLayout();
            FitTabs();
        }

        void ChipMouseUp(object sender, MouseEventArgs e)
        {
            string key = (string)((Control)sender).Tag;
            if (e.Button == MouseButtons.Left)
            {
                if (key == "*new") NewGroup(null);
                else SwitchTab(key);
            }
            else if (e.Button == MouseButtons.Right && key != "*new")
            {
                ShowTabMenu(key, (Control)sender, e.Location);
            }
        }

        void SwitchTab(string key)
        {
            if (IsSysTab(key) || IsSysTab(tab)) grid.Selected.Clear();
            if (IsSysTab(key)) RefreshSystemAsync();
            tab = key;
            if (search.Text.Length > 0) search.Text = "";
            foreach (Control c in tabs.Controls) { var b = c as FlatBtn; if (b != null) { b.Active = (string)b.Tag == key; b.Invalidate(); } }
            RefreshGrid();
            grid.ScrollTop();
            Save();
            search.Focus();
        }

        void CycleTab(int d)
        {
            var keys = TabKeys();
            int i = keys.IndexOf(tab);
            i = ((i < 0 ? 0 : i) + d + keys.Count) % keys.Count;
            SwitchTab(keys[i]);
        }

        void ShowTabMenu(string key, Control chip, Point p)
        {
            var m = NewMenu();
            if (IsSysTab(key))
            {
                AddMenu(m, "새로 고침", () => { SwitchTab(key); });
                AddMenu(m, "작업 관리자 열기", () => { try { Process.Start("taskmgr.exe", key == "*startup" ? "/0 /startup" : ""); } catch { } });
                m.Show(chip, p);
                return;
            }
            var list = ItemsFor(key).ToList();
            AddMenu(m, "이 탭 " + list.Count + "개 모두 실행", () => LaunchMany(list)).Enabled = list.Count > 0;
            bool isGroup = cfg.Groups.Contains(key);
            if (isGroup)
            {
                m.Items.Add(new ToolStripSeparator());
                AddMenu(m, "그룹 이름 바꾸기...", () =>
                {
                    string n = Prompt("그룹 이름 바꾸기", key);
                    if (string.IsNullOrWhiteSpace(n) || n == key) return;
                    n = n.Trim();
                    if (cfg.Groups.Contains(n)) { Flash("같은 이름의 그룹이 이미 있어요"); return; }
                    cfg.Groups[cfg.Groups.IndexOf(key)] = n;
                    foreach (var it in cfg.Items.Where(i => i.Group == key)) it.Group = n;
                    if (tab == key) tab = n;
                    Save(); Rebuild();
                });
                int idx = cfg.Groups.IndexOf(key);
                AddMenu(m, "◀  앞으로 옮기기", () => { cfg.Groups.RemoveAt(idx); cfg.Groups.Insert(idx - 1, key); Save(); Rebuild(); }).Enabled = idx > 0;
                AddMenu(m, "뒤로 옮기기  ▶", () => { cfg.Groups.RemoveAt(idx); cfg.Groups.Insert(idx + 1, key); Save(); Rebuild(); }).Enabled = idx < cfg.Groups.Count - 1;
                m.Items.Add(new ToolStripSeparator());
                AddMenu(m, "그룹 삭제 (프로그램은 '그룹 없음'으로)", () =>
                {
                    cfg.Groups.Remove(key);
                    foreach (var it in cfg.Items.Where(i => i.Group == key)) it.Group = "";
                    if (tab == key) tab = "*all";
                    Save(); Rebuild();
                });
            }
            m.Show(chip, p);
        }

        void NewGroup(List<Item> moveItems)
        {
            string n = Prompt("새 그룹 이름", "");
            if (string.IsNullOrWhiteSpace(n)) return;
            n = n.Trim();
            if (n.StartsWith("*")) n = n.TrimStart('*');
            if (!cfg.Groups.Contains(n)) cfg.Groups.Add(n);
            if (moveItems != null) foreach (var it in moveItems) it.Group = n;
            tab = n;
            Save(); Rebuild();
            if (moveItems != null) Flash(moveItems.Count + "개를 '" + n + "' 그룹으로 옮겼어요");
        }

        // ── 그리드 데이터 ──
        void Rebuild()
        {
            BuildTabs();
            RefreshGrid();
        }

        List<Item> Sorted(IEnumerable<Item> src)
        {
            if (cfg.Sort == "usage")
                return src.OrderByDescending(i => i.Count).ThenByDescending(i => i.Last).ThenBy(i => i.Name, KoCmp).ToList();
            return src.OrderBy(i => i.Name, KoCmp).ToList();
        }

        void RefreshGrid()
        {
            string q = search.Text.Trim();
            var secs = new List<Section>();
            if (q.Length > 0)
            {
                var res = cfg.Items.Select(i => new { i, s = Match(i, q) }).Where(x => x.s > 0)
                    .OrderByDescending(x => x.s).ThenByDescending(x => x.i.Count).ThenBy(x => x.i.Name, KoCmp).Select(x => x.i).ToList();
                secs.Add(new Section { Items = res });
                grid.EmptyText = "'" + q + "'에 맞는 프로그램이 없어요";
            }
            else if (tab == "*all")
            {
                var fav = cfg.Items.Where(i => i.Fav).ToList();
                if (fav.Count > 0) secs.Add(new Section { Title = "★ 즐겨찾기", Items = Sorted(fav) });
                foreach (var g in cfg.Groups) secs.Add(new Section { Title = g, Items = Sorted(cfg.Items.Where(i => i.Group == g)) });
                secs.Add(new Section { Title = "그룹 없음", Items = Sorted(cfg.Items.Where(i => !InGroup(i))) });
                grid.EmptyText = "아직 등록된 프로그램이 없어요.\n파일이나 바로가기를 여기로 끌어다 놓거나 + 버튼을 눌러 추가하세요.";
            }
            else if (tab == "*run")
            {
                secs.Add(new Section { Title = "창 없이 뒤에서 실행 중 (트레이·백그라운드)", Items = runItems.Where(i => ((ProcGroup)i.Tag).Window == IntPtr.Zero).ToList() });
                secs.Add(new Section { Title = "창이 열려 있는 앱", Items = runItems.Where(i => ((ProcGroup)i.Tag).Window != IntPtr.Zero).ToList() });
                grid.EmptyText = sysLoaded ? "실행 중인 앱이 없어요" : "불러오는 중...";
            }
            else if (tab == "*startup")
            {
                secs.Add(new Section { Title = "켜짐 — 윈도우 켤 때 자동 실행", Items = startItems.Where(i => !i.Dim).OrderBy(i => i.Name, KoCmp).ToList() });
                secs.Add(new Section { Title = "꺼짐", Items = startItems.Where(i => i.Dim).OrderBy(i => i.Name, KoCmp).ToList() });
                grid.EmptyText = sysLoaded ? "자동 시작 항목이 없어요" : "불러오는 중...";
            }
            else
            {
                secs.Add(new Section { Items = Sorted(ItemsFor(tab)) });
                grid.EmptyText = tab == "*fav"
                    ? "즐겨찾기가 비어 있어요.\n프로그램을 우클릭해서 ☆ 즐겨찾기에 추가하세요."
                    : "이 그룹은 비어 있어요.\n프로그램을 우클릭 > 그룹 이동으로 넣거나, 이 탭에서 파일을 끌어다 놓으세요.";
            }
            // 실행 중 목록은 새로 읽을 때마다 새 객체라 선택을 경로로 이어 붙임
            var oldRun = new HashSet<string>(grid.Selected.Where(i => i.Kind == "run").Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            if (oldRun.Count > 0)
            {
                grid.Selected.RemoveWhere(i => i.Kind == "run");
                foreach (var it in runItems) if (oldRun.Contains(it.Path)) grid.Selected.Add(it);
            }
            int keepFocus = IsSysTab(tab) && q.Length == 0 ? grid.FocusIndex : -1;
            grid.SetData(secs);
            grid.FocusIndex = q.Length > 0 && grid.Flat.Count > 0 ? 0 : (keepFocus < grid.Flat.Count ? keepFocus : -1);
            if (q.Length > 0) grid.ScrollTop();
            QueueIcons(grid.Flat);
            UpdateFooter();
        }

        static readonly char[] CHO = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ".ToCharArray();

        static string Chosung(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c >= '가' && c <= '힣' ? CHO[(c - 0xAC00) / 588] : c);
            return sb.ToString();
        }

        static int Match(Item i, string q)
        {
            string n = (i.Name ?? "").ToLowerInvariant();
            string ql = q.ToLowerInvariant();
            if (n.StartsWith(ql)) return 100;
            if (n.Contains(ql)) return 80;
            if (ql.All(c => (c >= 'ㄱ' && c <= 'ㅎ') || c == ' '))
            {
                string ch = Chosung(n);
                if (ch.StartsWith(ql)) return 70;
                if (ch.Contains(ql)) return 60;
            }
            var words = n.Split(new[] { ' ', '-', '_', '(', ')', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1 && new string(words.Select(w => w[0]).ToArray()).StartsWith(ql)) return 50;
            if ((i.Group ?? "").ToLowerInvariant().Contains(ql)) return 20;
            return 0;
        }

        // ── 아이콘 (백그라운드 로딩) ──
        Bitmap GetIcon(Item it)
        {
            Bitmap b;
            lock (icons) return icons.TryGetValue(it.Path, out b) ? b : null;
        }

        void QueueIcons(IEnumerable<Item> items)
        {
            var paths = new List<string>();
            lock (icons)
                foreach (var it in items)
                    if (!icons.ContainsKey(it.Path) && iconQueued.Add(it.Path)) paths.Add(it.Path);
            if (paths.Count == 0) return;
            var th = new Thread(() =>
            {
                int n = 0;
                foreach (var p in paths)
                {
                    var b = IconLoader.Load(p);
                    lock (icons) icons[p] = b;
                    if (++n % 8 == 0) Repaint();
                }
                Repaint();
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }

        void Repaint()
        {
            try { if (IsHandleCreated) BeginInvoke(new Action(() => grid.Invalidate())); } catch { }
        }

        // ── 실행 ──
        void OnItemClick(Item it, MouseEventArgs e)
        {
            if (it.Kind == "startup")
            {
                var se = ((Tuple<StartupEntry, ProcGroup>)it.Tag).Item1;
                SetStartupEntry(se, !se.Enabled);
                return;
            }
            if ((ModifierKeys & Keys.Control) == Keys.Control || (ModifierKeys & Keys.Shift) == Keys.Shift)
            {
                if (grid.Selected.Any(s => s.Kind != it.Kind)) grid.Selected.Clear();
                if (!grid.Selected.Remove(it)) grid.Selected.Add(it);
                grid.Invalidate();
                UpdateFooter();
                return;
            }
            if (it.Kind == "run") { ShowRunMenu(it, grid.PointToClient(Cursor.Position)); return; }
            if (Launch(it, false))
            {
                Save();
                AfterLaunch();
            }
        }

        bool Launch(Item it, bool admin)
        {
            try
            {
                if (!File.Exists(it.Path) && !Directory.Exists(it.Path))
                {
                    Flash("'" + it.Name + "' 파일을 찾을 수 없어요 (옮겨졌거나 삭제됨)");
                    return false;
                }
                var psi = new ProcessStartInfo(it.Path) { UseShellExecute = true };
                if (File.Exists(it.Path) && !it.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    psi.WorkingDirectory = System.IO.Path.GetDirectoryName(it.Path);
                if (admin) psi.Verb = "runas";
                Process.Start(psi);
                it.Count++;
                it.Last = DateTime.Now.Ticks;
                return true;
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) Flash("'" + it.Name + "' 실행 실패: " + ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Flash("'" + it.Name + "' 실행 실패: " + ex.Message);
                return false;
            }
        }

        void LaunchMany(List<Item> list)
        {
            if (list.Count == 0) return;
            int ok = 0;
            foreach (var it in Sorted(list)) if (Launch(it, false)) ok++;
            grid.Selected.Clear();
            Save();
            UpdateFooter();
            grid.Invalidate();
            if (ok > 0) { AfterLaunch(); Flash(ok + "개 실행했어요"); }
        }

        void AfterLaunch()
        {
            if (!cfg.Pinned) HideDock();
            else grid.Invalidate();
        }

        void SearchKeyDown(object sender, KeyEventArgs e)
        {
            bool empty = search.Text.Length == 0;
            switch (e.KeyCode)
            {
                case Keys.Enter:
                    e.SuppressKeyPress = true;
                    if (empty && grid.Selected.Count > 0 && grid.FocusIndex < 0) RunSelected();
                    else if (grid.FocusedItem != null)
                    {
                        var f = grid.FocusedItem;
                        if (e.Control && f.Kind != "startup") { if (!grid.Selected.Remove(f)) grid.Selected.Add(f); grid.Invalidate(); UpdateFooter(); }
                        else if (grid.Selected.Count > 0 && empty) RunSelected();
                        else if (f.Kind != null) OnItemClick(f, null);
                        else if (Launch(f, e.Shift)) { Save(); AfterLaunch(); }
                    }
                    break;
                case Keys.Down: e.SuppressKeyPress = true; grid.MoveFocus(grid.FocusIndex < 0 ? 0 : grid.Cols); break;
                case Keys.Up: e.SuppressKeyPress = true; grid.MoveFocus(-grid.Cols); break;
                case Keys.Right: if (empty) { e.SuppressKeyPress = true; grid.MoveFocus(grid.FocusIndex < 0 ? 0 : 1); } break;
                case Keys.Left: if (empty) { e.SuppressKeyPress = true; grid.MoveFocus(-1); } break;
                case Keys.Space:
                    if (empty && grid.FocusedItem != null)
                    {
                        e.SuppressKeyPress = true;
                        var f = grid.FocusedItem;
                        if (!grid.Selected.Remove(f)) grid.Selected.Add(f);
                        grid.Invalidate(); UpdateFooter();
                    }
                    break;
            }
        }

        // ── 메뉴 ──
        ContextMenuStrip NewMenu()
        {
            var m = new ContextMenuStrip { Font = Theme.Font, ShowImageMargin = true };
            m.Opened += (s, e) => suppressHide = true;
            m.Closed += (s, e) => { suppressHide = false; };
            return m;
        }

        ToolStripMenuItem AddMenu(ToolStrip m, string text, Action a)
        {
            var mi = new ToolStripMenuItem(text) { Font = Theme.Font };
            if (a != null) mi.Click += (s, e) => a();
            m.Items.Add(mi);
            return mi;
        }

        ToolStripMenuItem AddSub(ToolStripMenuItem parent, string text, Action a)
        {
            var mi = new ToolStripMenuItem(text) { Font = Theme.Font };
            if (a != null) mi.Click += (s, e) => a();
            parent.DropDownItems.Add(mi);
            return mi;
        }

        void ShowItemMenu(Item it, Point p)
        {
            if (it.Kind == "run") { ShowRunMenu(it, p); return; }
            if (it.Kind == "startup") { ShowStartupMenu(it, p); return; }
            var targets = grid.Selected.Contains(it) && grid.Selected.Count > 1 ? grid.Selected.ToList() : new List<Item> { it };
            bool multi = targets.Count > 1;
            var m = NewMenu();
            if (multi) AddMenu(m, targets.Count + "개 한번에 실행", () => LaunchMany(targets)).Font = Theme.FontBold;
            else
            {
                AddMenu(m, "실행", () => { if (Launch(it, false)) { Save(); AfterLaunch(); } }).Font = Theme.FontBold;
                AddMenu(m, "관리자 권한으로 실행", () => { if (Launch(it, true)) { Save(); AfterLaunch(); } });
                AddMenu(m, grid.Selected.Contains(it) ? "선택 해제" : "선택 (여러 개 실행용)", () =>
                {
                    if (!grid.Selected.Remove(it)) grid.Selected.Add(it);
                    grid.Invalidate(); UpdateFooter();
                });
            }
            m.Items.Add(new ToolStripSeparator());

            bool allFav = targets.All(t => t.Fav);
            AddMenu(m, allFav ? "★ 즐겨찾기 해제" : "☆ 즐겨찾기 추가", () => { foreach (var t in targets) t.Fav = !allFav; Save(); Rebuild(); });

            var gm = AddMenu(m, multi ? targets.Count + "개 그룹 이동" : "그룹 이동", null);
            foreach (var g in cfg.Groups)
            {
                string gg = g;
                var sub = AddSub(gm, g, () => { foreach (var t in targets) t.Group = gg; Save(); Rebuild(); Flash(targets.Count + "개를 '" + gg + "'(으)로 옮겼어요"); });
                sub.Checked = targets.All(t => t.Group == g);
            }
            gm.DropDownItems.Add(new ToolStripSeparator());
            AddSub(gm, "그룹 없음", () => { foreach (var t in targets) t.Group = ""; Save(); Rebuild(); });
            AddSub(gm, "새 그룹 만들어서 이동...", () => NewGroup(targets));

            if (!multi)
            {
                AddMenu(m, "이름 바꾸기...", () =>
                {
                    string n = Prompt("표시 이름 바꾸기", it.Name);
                    if (!string.IsNullOrWhiteSpace(n)) { it.Name = n.Trim(); Save(); RefreshGrid(); }
                });
                AddMenu(m, "파일 위치 열기", () =>
                {
                    try { Process.Start("explorer.exe", "/select,\"" + it.Path + "\""); } catch { }
                    if (!cfg.Pinned) HideDock();
                });
            }
            m.Items.Add(new ToolStripSeparator());
            AddMenu(m, multi ? targets.Count + "개 목록에서 빼기" : "목록에서 빼기", () => RemoveItems(targets));
            m.Show(grid, p);
        }

        void EmptyRecycleBin()
        {
            long before, bytes, after, b2;
            SysTools.RecycleBinInfo(out before, out bytes);
            suppressHide = true;
            try { SysTools.EmptyRecycleBin(Visible ? Handle : IntPtr.Zero); }
            finally { suppressHide = false; }
            if (!SysTools.RecycleBinInfo(out after, out b2)) after = before;
            if (after == 0 && before > 0) Notify("휴지통을 비웠어요 (" + before + "개 · " + SysTools.SizeText(bytes) + " 정리)");
            else if (after < before) Notify((before - after) + "개를 정리했어요 (남은 항목 " + after + "개)");
            else Notify("휴지통을 그대로 두었어요");
        }

        void RemoveItems(List<Item> targets)
        {
            foreach (var t in targets)
            {
                if (t.Source != "manual" && !cfg.Hidden.Contains(t.Path, StringComparer.OrdinalIgnoreCase)) cfg.Hidden.Add(t.Path);
                cfg.Items.Remove(t);
                grid.Selected.Remove(t);
            }
            Save(); Rebuild();
            Flash(targets.Count + "개를 목록에서 뺐어요 (원본 파일은 그대로예요. 메뉴 > 숨긴 항목 복원으로 되돌리기)");
        }

        ContextMenuStrip BuildMainMenu(bool forTray)
        {
            var m = NewMenu();
            if (forTray)
            {
                AddMenu(m, Visible ? "닫기" : "열기  (" + HotkeyLabel(cfg.Hotkey) + ")", Toggle).Font = Theme.FontBold;
                m.Items.Add(new ToolStripSeparator());
            }
            AddMenu(m, "프로그램·파일 추가...", AddFiles);
            AddMenu(m, "폴더 자체를 바로가기로 추가...", AddFolderItem);
            AddMenu(m, "폴더 통째로 등록 (안의 프로그램 자동 포함)...", AddScanFolder);
            if (cfg.ScanFolders.Count > 0)
            {
                var fm = AddMenu(m, "등록한 폴더", null);
                foreach (var f in cfg.ScanFolders.ToList())
                {
                    string ff = f;
                    var sub = AddSub(fm, ff, null);
                    AddSub(sub, "폴더 열기", () => { try { Process.Start("explorer.exe", "\"" + ff + "\""); } catch { } });
                    AddSub(sub, "등록 해제 (목록에서 이 폴더 항목 제거)", () =>
                    {
                        cfg.ScanFolders.Remove(ff);
                        cfg.Items.RemoveAll(i => i.Source == "folder" && string.Equals(System.IO.Path.GetDirectoryName(i.Path), ff.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                        Save(); Rebuild();
                    });
                }
            }
            AddMenu(m, "바탕화면 다시 읽기", () => { bool ch = Scanner.Sync(cfg); Save(); Rebuild(); Flash(ch ? "새 항목을 반영했어요" : "바뀐 게 없어요"); });
            AddMenu(m, "숨긴 항목 복원 (" + cfg.Hidden.Count + ")", () => { int n = cfg.Hidden.Count; cfg.Hidden.Clear(); Scanner.Sync(cfg); Save(); Rebuild(); Flash(n + "개를 되돌렸어요"); }).Enabled = cfg.Hidden.Count > 0;
            m.Items.Add(new ToolStripSeparator());
            bool iconsHidden = !SysTools.DesktopIconsVisible();
            AddMenu(m, "바탕화면 아이콘 숨기기 (QuickDock으로 대신 쓰기)", () =>
            {
                bool ok = SysTools.SetDesktopIcons(iconsHidden);
                Flash(!ok ? "바탕화면을 찾지 못했어요"
                    : iconsHidden ? "바탕화면 아이콘을 다시 보이게 했어요"
                    : "바탕화면 아이콘을 숨겼어요 (파일은 그대로예요) — " + HotkeyLabel(cfg.Hotkey) + "로 QuickDock을 여세요");
            }).Checked = iconsHidden;
            long rbCount, rbBytes;
            bool rbOk = SysTools.RecycleBinInfo(out rbCount, out rbBytes);
            var rb = AddMenu(m, rbOk ? (rbCount > 0 ? "휴지통  (" + rbCount + "개 · " + SysTools.SizeText(rbBytes) + ")" : "휴지통  (비어 있음)") : "휴지통", null);
            AddSub(rb, "휴지통 열기", () => { SysTools.OpenRecycleBin(); if (!cfg.Pinned) HideDock(); }).Font = Theme.FontBold;
            AddSub(rb, "휴지통 비우기...", () => BeginInvoke(new Action(EmptyRecycleBin))).Enabled = !rbOk || rbCount > 0;
            AddMenu(m, "미니 모드 (아이콘만 작게)", ToggleCompact).Checked = cfg.Compact;
            AddMenu(m, "실행 중인 앱 보기 / 종료", () => { if (!Visible) ShowDock(); SwitchTab("*run"); });
            AddMenu(m, "자동 시작 앱 관리", () => { if (!Visible) ShowDock(); SwitchTab("*startup"); });
            m.Items.Add(new ToolStripSeparator());

            var hk = AddMenu(m, "열기 단축키", null);
            foreach (var p in HotkeyPresets)
            {
                string pp = p;
                var sub = AddSub(hk, HotkeyLabel(p), () =>
                {
                    if (ApplyHotkey(pp)) { cfg.Hotkey = pp; Save(); tray.Text = "QuickDock (" + HotkeyLabel(pp) + ")"; UpdateFooter(); Flash("단축키를 " + HotkeyLabel(pp) + "(으)로 바꿨어요"); }
                    else { ApplyHotkey(cfg.Hotkey); Flash(HotkeyLabel(pp) + "는 다른 프로그램이 쓰고 있어요"); }
                });
                sub.Checked = p == cfg.Hotkey;
            }
            var st = AddMenu(m, "윈도우 시작할 때 자동 실행", () => ToggleStartup());
            st.Checked = File.Exists(StartupLnk);
            AddMenu(m, "업데이트 확인  (현재 " + (Updater.IsDevBuild ? "개발 빌드" : "v" + BuildInfo.Version) + ")", () => CheckForUpdate(true));
            AddMenu(m, "자동 업데이트", () => { cfg.AutoUpdate = !cfg.AutoUpdate; Save(); Flash(cfg.AutoUpdate ? "자동 업데이트를 켰어요" : "자동 업데이트를 껐어요"); }).Checked = cfg.AutoUpdate;
            AddMenu(m, "GitHub 페이지 열기", () => { try { Process.Start("https://github.com/" + BuildInfo.Repo); } catch { } });
            AddMenu(m, "설정 파일 위치 열기", () => { try { Process.Start("explorer.exe", "/select,\"" + Store.FilePath + "\""); } catch { } });
            m.Items.Add(new ToolStripSeparator());
            AddMenu(m, "QuickDock 종료", ExitApp);
            return m;
        }

        // ── 추가 ──
        void AddFiles()
        {
            using (var d = new OpenFileDialog
            {
                Title = "추가할 프로그램/바로가기/파일 선택 (여러 개 가능)",
                Multiselect = true,
                DereferenceLinks = false,
                Filter = "프로그램·바로가기|*.exe;*.lnk;*.url;*.bat;*.cmd;*.appref-ms;*.ps1;*.py;*.pyw;*.vbs;*.html|모든 파일|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
            })
            {
                suppressHide = true;
                var r = d.ShowDialog(this);
                suppressHide = false;
                Activate();
                if (r == DialogResult.OK) AddPaths(d.FileNames);
            }
        }

        void AddFolderItem()
        {
            using (var d = new FolderBrowserDialog { Description = "바로 열 수 있게 추가할 폴더를 고르세요" })
            {
                suppressHide = true;
                var r = d.ShowDialog(this);
                suppressHide = false;
                Activate();
                if (r == DialogResult.OK) AddPaths(new[] { d.SelectedPath });
            }
        }

        void AddScanFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "이 폴더 안의 프로그램·바로가기를 자동으로 목록에 포함해요 (새로 생기면 자동 추가)" })
            {
                suppressHide = true;
                var r = d.ShowDialog(this);
                suppressHide = false;
                Activate();
                if (r != DialogResult.OK) return;
                if (!cfg.ScanFolders.Contains(d.SelectedPath, StringComparer.OrdinalIgnoreCase)) cfg.ScanFolders.Add(d.SelectedPath);
                int before = cfg.Items.Count;
                Scanner.Sync(cfg);
                Save(); Rebuild();
                Flash("폴더를 등록했어요 (" + (cfg.Items.Count - before) + "개 추가)");
            }
        }

        void AddPaths(IEnumerable<string> paths)
        {
            string group = cfg.Groups.Contains(tab) ? tab : null;
            int added = 0;
            foreach (var p in paths)
            {
                if (cfg.Items.Any(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase))) continue;
                cfg.Hidden.RemoveAll(h => string.Equals(h, p, StringComparison.OrdinalIgnoreCase));
                var it = Scanner.MakeItem(p, "manual", group);
                if (!string.IsNullOrEmpty(it.Group) && !cfg.Groups.Contains(it.Group)) cfg.Groups.Add(it.Group);
                cfg.Items.Add(it);
                added++;
            }
            Save(); Rebuild();
            Flash(added > 0 ? added + "개 추가했어요" + (group != null ? " ('" + group + "' 그룹)" : "") : "이미 목록에 있어요");
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0) AddPaths(files);
        }

        // ── 단축키 ──
        static bool ParseHotkey(string s, out uint mods, out Keys key)
        {
            mods = 0; key = Keys.None;
            if (string.IsNullOrEmpty(s)) return false;
            var parts = s.Split('+');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].Trim().ToLowerInvariant())
                {
                    case "alt": mods |= 1; break;
                    case "ctrl": case "control": mods |= 2; break;
                    case "shift": mods |= 4; break;
                    case "win": mods |= 8; break;
                }
            }
            try { key = (Keys)Enum.Parse(typeof(Keys), parts[parts.Length - 1].Trim(), true); } catch { return false; }
            return key != Keys.None;
        }

        static string HotkeyLabel(string s)
        {
            return string.Join(" + ", s.Split('+').Select(p => p == "Oemtilde" ? "`" : p));
        }

        bool ApplyHotkey(string hk)
        {
            UnregisterHotKey(Handle, HK);
            uint mods; Keys key;
            if (!ParseHotkey(hk, out mods, out key)) return false;
            return RegisterHotKey(Handle, HK, mods | 0x4000, (uint)key);
        }

        // ── 자동 실행 ──
        static string StartupLnk
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "QuickDock.lnk"); }
        }

        void ToggleStartup()
        {
            try
            {
                if (File.Exists(StartupLnk)) { File.Delete(StartupLnk); Flash("자동 실행을 껐어요"); }
                else { Scanner.CreateShortcut(StartupLnk, Application.ExecutablePath, "--tray"); Flash("윈도우 시작 시 트레이에서 조용히 켜져요"); }
            }
            catch (Exception ex) { Flash("자동 실행 설정 실패: " + ex.Message); }
        }

        void ExitApp()
        {
            exiting = true;
            SaveBounds();
            Save();
            UnregisterHotKey(Handle, HK);
            tray.Visible = false;
            tray.Dispose();
            Application.Exit();
        }

        // ── 입력 대화상자 ──
        string Prompt(string title, string initial)
        {
            suppressHide = true;
            try
            {
                using (var f = new Form())
                {
                    f.Text = title;
                    f.FormBorderStyle = FormBorderStyle.FixedToolWindow;
                    f.StartPosition = FormStartPosition.CenterParent;
                    f.BackColor = Theme.Panel; f.ForeColor = Theme.Text; f.Font = Theme.Font;
                    f.ClientSize = new Size(S(340), S(104));
                    f.TopMost = true; f.ShowInTaskbar = false; f.MinimizeBox = false; f.MaximizeBox = false;
                    var tb = new TextBox { Text = initial ?? "", BackColor = Theme.Bg, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSearch };
                    tb.SetBounds(S(14), S(16), S(312), tb.Height);
                    var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Color.White };
                    var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, BackColor = Theme.Hover, ForeColor = Theme.Text };
                    ok.FlatAppearance.BorderSize = 0; cancel.FlatAppearance.BorderSize = 0;
                    cancel.SetBounds(S(246), S(62), S(80), S(30));
                    ok.SetBounds(S(160), S(62), S(80), S(30));
                    f.Controls.AddRange(new Control[] { tb, ok, cancel });
                    f.AcceptButton = ok; f.CancelButton = cancel;
                    f.Shown += (s, e) => { tb.Focus(); tb.SelectAll(); };
                    var r = f.ShowDialog(this);
                    return r == DialogResult.OK ? tb.Text : null;
                }
            }
            finally
            {
                suppressHide = false;
                if (Visible) Activate();
            }
        }
    }

    static class Ext
    {
        public static void PerformClickSafe(this FlatBtn b)
        {
            var m = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
            m.Invoke(b, new object[] { EventArgs.Empty });
        }
    }

    // ───────────────────────── 진입점 ─────────────────────────
    static class Program
    {
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

        static bool OtherInstanceAlive()
        {
            int me;
            using (var p = Process.GetCurrentProcess()) me = p.Id;
            foreach (var p in Process.GetProcessesByName("QuickDock"))
            {
                using (p)
                {
                    try { if (p.Id != me && !p.HasExited) return true; }
                    catch { return true; } // 확인할 수 없으면 살아 있다고 봄
                }
            }
            return false;
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--make-icon")
            {
                Theme.Init();
                Logo.WriteIco(args[1]);
                return;
            }
            if (args.Length >= 3 && args[0] == "--apply-update")
            {
                Updater.RunApply(args);
                return;
            }

            using (var mutex = new Mutex(false, "QuickDock.SingleInstance"))
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, "QuickDock.ShowSignal"))
            {
                // 업데이트 직후엔 이전 프로세스가 끝나는 중일 수 있어 조금 더 기다림
                bool relaunch = args.Any(a => a.StartsWith("--update"));
                bool got;
                try { got = mutex.WaitOne(relaunch ? 15000 : 300); }
                catch (AbandonedMutexException) { got = true; }
                // 이미 끝났는데 흔적만 남은 프로세스가 잡고 있는 경우: 살아 있는 QuickDock이 없으면 그냥 시작
                if (!got && !OtherInstanceAlive()) got = true;
                if (!got)
                {
                    // 이미 실행 중이면 그 창을 띄우고 종료
                    AllowSetForegroundWindow(-1);
                    signal.Set();
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Theme.Init();
                var form = new DockForm(signal);
                bool updated = args.Any(a => a == "--updated" || a == "--updated-show");
                bool startHidden = args.Any(a => a == "--tray" || a == "--updated");
                if (!startHidden) form.ShowDock();
                Updater.CleanupLater();
                if (updated) { form.Notify("v" + BuildInfo.Version + "(으)로 업데이트됐어요"); }
                if (args.Any(a => a == "--update-failed")) form.Notify("업데이트를 적용하지 못했어요. 다음에 다시 시도할게요.");
                Application.Run();
                GC.KeepAlive(mutex);
            }
        }
    }
}
