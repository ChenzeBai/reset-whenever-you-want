using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace QuotaClock
{
    // Both ends of the stdio transport are this test executable. No network,
    // real Codex process, account credentials or changes to local preferences.
    internal static class Smoke
    {
        static int Simulate()
        {
            Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
            var json = new JavaScriptSerializer();
            int calls = 0;
            bool web = false;
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                if (line.Trim('\uFEFF', ' ').Length == 0) continue;
                var request = json.Deserialize<Map>(line);
                string method = (string)request["method"];
                object body = null;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                switch (method)
                {
                    case "initialized": continue;
                    case "initialize": body = new { }; break;
                    case "account/read":
                        body = new { account = new { type = "chatgpt", planType = "plus", email = "test@example.invalid" } };
                        break;
                    case "account/rateLimits/read":
                        body = new { rateLimits = new {
                            limitId = "codex",
                            primary = new { usedPercent = 0, windowDurationMins = 300, resetsAt = now + 18000 },
                            secondary = new { usedPercent = 24, windowDurationMins = 10080, resetsAt = now + 250000 }
                        } };
                        break;
                    case "thread/start":
                        var config = (Map)((Map)request["params"])["config"];
                        web = (string)config["web_search"] == "live";
                        if (!web && (string)config["web_search"] != "disabled") return 9;
                        body = new { model = "gpt-6-luna",
                            thread = new { id = "test", ephemeral = true, modelProvider = "openai" } };
                        break;
                    case "turn/start":
                        if (++calls != 1 || !line.Contains("readOnly") || web != line.Contains("内置网页搜索") ||
                            !line.Contains("gpt-6-luna") || !line.Contains("low")) return 2;
                        body = new { turn = new { id = "turn1" } };
                        break;
                    default: return 3;
                }
                Console.WriteLine(json.Serialize(new { id = request["id"], result = body }));
                if (method == "turn/start")
                {
                    if (web && !line.Contains("无搜索记录"))
                        Console.WriteLine(json.Serialize(new { method = "item/completed", @params = new {
                            threadId = "test", item = new { type = "webSearch" } } }));
                    string answer = line.Contains("周额度剩76%") ? "周额度充足，可按需使用。" : LongText;
                    Console.WriteLine(json.Serialize(new { method = "item/completed", @params = new {
                        threadId = "test", item = new { type = "agentMessage", text = answer } } }));
                    Console.WriteLine(json.Serialize(new { method = "turn/completed", @params = new {
                        threadId = "test", turn = new { status = "completed" } } }));
                }
            }
            return 0;
        }

        static readonly string LongText = new string('文', 120) + "\n来源 https://example.invalid/";

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length != 0 && args[0] == "app-server") return Simulate();
            var opts = new Settings { Enabled = true, Daily = true };
            string self = Process.GetCurrentProcess().MainModule.FileName;
            Quota q;
            using (var c = new Codex(self, Path.GetFullPath("build")))
            {
                q = c.ReadQuota();
                opts.LoginTag = q.LoginTag;
                if (!Decision.Inspect(q, 0, DateTimeOffset.Now.ToUnixTimeSeconds()).Send) return 4;
                c.Prepare(opts.TaskFor(JobKind.Minimal));
                q = c.ReadQuota();
                if (!opts.Matches(q.LoginTag)) return 7;
                opts.Reserve(DateTimeOffset.Now);
                opts.Last = c.Brief(q);
                if (opts.Last != "周额度充足，可按需使用。") return 5;
                if (Decision.Inspect(c.ReadQuota(), opts.Attempt, DateTimeOffset.Now.ToUnixTimeSeconds()).Send)
                    return 6;
            }
            Console.WriteLine("Passed mock account, fresh window, one turn, UTF-8 reply and duplicate guard.");
            foreach (Job job in new[] {
                new Job(JobKind.Custom, "一句话\n\"中文\"", false),
                new Job(JobKind.Custom, "查一条新闻", true),
                new Job(JobKind.Custom, "无搜索记录", true)
            })
            using (var c = new Codex(self, Path.GetFullPath("build")))
            {
                c.Prepare(job);
                var answer = c.Brief(q);
                if (!answer.EndsWith(LongText) || answer.StartsWith("未检测到") != (job.Instruction == "无搜索记录"))
                    return 8;
            }
            Console.WriteLine("Passed offline/online custom tasks, missing search warning and full results.");
            if (args.Length == 1 && args[0] == "--snapshot")
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                opts.Enabled = false;
                using (var form = new Dashboard(opts))
                {
                    form.TopLevel = false;
                    form.Visible = true;
                    form.Display(q);
                    var options = new System.Collections.Generic.Dictionary<string, RadioButton>();
                    Button edit = null;
                    foreach (Control box in form.Controls)
                        foreach (Control c in box.Controls)
                        {
                            if (c is RadioButton && box.AccessibleName == "执行任务") options.Add(c.Text, (RadioButton)c);
                            if (c is Button && c.Text == "编辑任务") edit = (Button)c;
                        }
                    if (options.Count != 2 || !options["最小消耗"].Checked ||
                        edit == null || edit.Enabled) return 10;
                    // DrawToBitmap can hide native control clipping. Check actual bounds too.
                    foreach (var choice in options.Values)
                        foreach (Control sibling in choice.Parent.Controls)
                            if (sibling != choice && sibling.Bounds.IntersectsWith(choice.Bounds))
                                throw new InvalidOperationException(choice.Text + " overlaps " + sibling.Text);
                    options["自定义任务"].Checked = true;
                    if (!edit.Enabled || edit.Text != "填写任务") return 11;
                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save("build/snapshot-custom.png");
                    }
                    options["最小消耗"].Checked = true;
                    opts.Custom = "当日新闻汇总";
                    options["自定义任务"].Checked = true;
                    if (!edit.Enabled || edit.Text != "编辑任务") return 12;
                    options["最小消耗"].Checked = true;
                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save("build/snapshot.png");
                    }
                }
            }
            return 0;
        }
    }
}
