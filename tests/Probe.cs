using System;
using System.IO;

namespace QuotaClock
{
    // Explicit online diagnostic, never sends turn/start.
    internal static class Probe
    {
        static int Main()
        {
            try
            {
                var exe = Desktop.FindCli(false);
                Console.WriteLine("ChatGPT window = " + Desktop.WindowOpen(exe));
                using (var client = new Codex(exe, Path.GetFullPath("build/probe")))
                {
                    var q = client.ReadQuota();
                    Console.WriteLine("Five-hour and weekly windows = " + q.Supported);
                    if (!q.Supported || String.IsNullOrEmpty(q.LoginTag)) return 2;
                    Console.WriteLine("Next reset = " + q.Short.Time);
                    var settings = new Settings();
                    client.Prepare(settings.TaskFor(JobKind.Minimal));
                    client.Prepare(new Job(JobKind.Custom, "当日新闻汇总", true));
                    Console.WriteLine("Temporary Luna threads ready with search off and live. No prompt submitted.");
                }
                return 0;
            }
            catch (Exception e)
            {
                Console.WriteLine(e.GetType().Name + " " + e.Message);
                return 1;
            }
        }
    }
}
