using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle(QuotaClock.AppInfo.Name)]
[assembly: System.Reflection.AssemblyProduct(QuotaClock.AppInfo.Name)]
[assembly: System.Reflection.AssemblyVersion(QuotaClock.AppInfo.Version + ".0")]

namespace QuotaClock
{
    internal static class Store
    {
        public static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaClock");
        static readonly string FileName = Path.Combine(Folder, "state.json");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static Settings Load()
        {
            if (!File.Exists(FileName)) return new Settings();
            var s = Settings.FromJson(File.ReadAllText(FileName));
            if (s == null || s.Minute < 0 || s.Minute >= 1440 || s.Attempt < 0 ||
                !Enum.IsDefined(typeof(JobKind), s.Kind) || (s.Enabled && !s.TaskFor(s.Kind).Valid))
                throw new InvalidDataException();
            return s;
        }

        public static void Save(Settings s)
        {
            Directory.CreateDirectory(Folder);
            string temp = FileName + ".tmp";
            using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(s));
                f.Write(data, 0, data.Length);
                f.Flush(true);
            }
            if (File.Exists(FileName)) File.Replace(temp, FileName, null);
            else File.Move(temp, FileName);
        }

        public static bool AutoStart
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && (k.GetValue(AppInfo.Name) != null || k.GetValue("QuotaClock") != null);
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(AppInfo.Name, "\"" + Application.ExecutablePath + "\" --tray");
                    else k.DeleteValue(AppInfo.Name, false);
                    k.DeleteValue("QuotaClock", false);
                }
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool hidden = Array.IndexOf(args, "--tray") >= 0;
            bool owner;
            using (var mutex = new Mutex(true, @"Local\QuotaClock.UserApp.v1", out owner))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\QuotaClock.Show.v1"))
            {
                if (!owner) { if (!hidden) show.Set(); return; }
                Settings s;
                try { s = Store.Load(); }
                catch
                {
                    MessageBox.Show("不能安全读取设置，程序已停止。请检查 " + Store.Folder,
                        AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                using (var window = new Dashboard(s))
                {
                    var handle = window.Handle;
                    var signal = ThreadPool.RegisterWaitForSingleObject(show, delegate {
                        try { window.BeginInvoke(new Action(window.Restore)); }
                        catch (InvalidOperationException) { }
                    }, null, -1, false);
                    try
                    {
                        window.Start(hidden);
                        Application.Run();
                    }
                    finally { signal.Unregister(null); }
                }
            }
        }
    }
}
