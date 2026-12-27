using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace QuotaClock
{
    internal static class AppInfo
    {
        public const string Name = "reset whenever I want";
        public const string Version = "0.3.3";
    }

    internal static class Desktop
    {
        // Look up the current Store package instead of hard-coding a version or
        // executing whatever happens to be called codex in the working directory.
        public static string FindCli(bool requireWindow)
        {
            const string packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            using (var key = Registry.CurrentUser.OpenSubKey(packages))
            {
                if (key == null) return null;
                foreach (string name in key.GetSubKeyNames().OrderByDescending(x => x))
                {
                    if (!name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) ||
                        !name.EndsWith("__2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var package = key.OpenSubKey(name))
                    {
                        string root = package == null ? null : package.GetValue("PackageRootFolder") as string;
                        if (String.IsNullOrEmpty(root) || !Path.IsPathRooted(root) ||
                            !String.Equals(Path.GetFileName(root), name, StringComparison.OrdinalIgnoreCase)) continue;
                        string exe = Path.Combine(root, @"app\resources\codex.exe");
                        if (File.Exists(exe) && (!requireWindow || WindowOpen(exe))) return exe;
                    }
                }
            }
            return null;
        }

        public static bool WindowOpen(string exe)
        {
            if (String.IsNullOrEmpty(exe)) return false;
            string app = Path.GetDirectoryName(Path.GetDirectoryName(exe));
            bool found = false;
            foreach (Process p in Process.GetProcessesByName("ChatGPT"))
            {
                using (p)
                {
                    if (found) continue;
                    try
                    {
                        if (p.MainWindowHandle != IntPtr.Zero &&
                            String.Equals(Path.GetDirectoryName(p.MainModule.FileName), app,
                                StringComparison.OrdinalIgnoreCase)) found = true;
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            return found;
        }
    }

    internal sealed class Codex : IDisposable
    {
        const string Model = "gpt-6-luna";
        const string Args = "app-server --stdio --disable plugins --disable shell_tool --disable hooks " +
            "--disable memories --disable multi_agent --disable multi_agent_v2 --enable omit_skill_descriptions";
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly Process server = new Process();
        readonly Stopwatch clock = Stopwatch.StartNew();
        StreamWriter writer;
        int serial;
        string thread;
        Job prepared;
        public readonly string Exe;

        public Codex(string exe, string folder)
        {
            if (exe == null) throw new InvalidOperationException("未找到新版 ChatGPT，请检查 Microsoft Store 安装。");
            Exe = exe;
            Directory.CreateDirectory(folder);
            var start = new ProcessStartInfo(exe, Args) {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
            };
            foreach (string key in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL",
                "CODEX_HOME", "CODEX_THREAD_ID", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE" })
                start.EnvironmentVariables.Remove(key);
            server.StartInfo = start;
            try
            {
                // Framework's Process borrows Console.InputEncoding and can
                // emit a BOM before the first JSON line on UTF-8 consoles.
                try { Console.InputEncoding = Utf8; } catch (IOException) { }
                server.Start();
                server.BeginErrorReadLine(); // Drain diagnostics, never persist raw RPC or stderr.
                writer = new StreamWriter(server.StandardInput.BaseStream, Utf8) { AutoFlush = true };
                if (server.StandardInput.Encoding.GetPreamble().Length != 0) writer.WriteLine();
                Call("initialize", new { clientInfo = new { name = "reset_whenever_i_want", title = AppInfo.Name, version = AppInfo.Version },
                                         capabilities = new { experimentalApi = false } });
                writer.WriteLine(@"{""method"":""initialized"",""params"":{}}");
            }
            catch { Dispose(); throw; }
        }

        static object Get(Map map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        static Map Child(Map map, string key) { return Get(map, key) as Map; }

        Map Read(int limit)
        {
            int ms = limit - (int)clock.ElapsedMilliseconds;
            if (ms <= 0) throw new TimeoutException();
            var line = server.StandardOutput.ReadLineAsync();
            if (!line.Wait(ms)) throw new TimeoutException();
            if (line.Result == null) throw new IOException("Codex exited");
            Map data = json.Deserialize<Map>(line.Result);
            if (data.ContainsKey("method") && data.ContainsKey("id"))
                throw new InvalidOperationException("Codex 需要额外操作，任务已停止。");
            return data;
        }

        Map Call(string method, object parameters)
        {
            clock.Restart();
            int id = ++serial;
            writer.WriteLine(parameters == null ? json.Serialize(new { method = method, id = id }) :
                json.Serialize(new { method = method, id = id, @params = parameters }));
            while (true)
            {
                var response = Read(25000);
                if (!Object.Equals(Get(response, "id"), id)) continue;
                if (Child(response, "result") == null)
                    throw new InvalidOperationException("Codex 请求失败，请检查登录、网络或版本。");
                return Child(response, "result");
            }
        }

        public Quota ReadQuota()
        {
            var login = Call("account/read", new { refreshToken = false });
            var account = Child(login, "account");
            if ((string)Get(account, "type") != "chatgpt")
                throw new InvalidOperationException("请在新版 ChatGPT 中登录订阅账号。");
            var result = Call("account/rateLimits/read", null);
            var quota = Parse(result, Get(account, "planType") as string);
            string who = Get(login, "userId") as string ?? Get(account, "email") as string;
            if (!String.IsNullOrWhiteSpace(who))
            {
                string tag = "QuotaClock/v1|" + who + "|" + quota.Plan + "|" +
                    Get(login, "workspaceId") + "|" + Get(account, "workspaceId") + "|" + Get(account, "accountId");
                using (var hash = SHA256.Create())
                    quota.LoginTag = Convert.ToBase64String(hash.ComputeHash(Utf8.GetBytes(tag)));
            }
            return quota;
        }

        internal static Quota Parse(Map result, string plan)
        {
            var buckets = Child(result, "rateLimitsByLimitId");
            var bucket = buckets != null && buckets.Count > 0 ? Child(buckets, "codex") : Child(result, "rateLimits");
            string id = Get(bucket, "limitId") as string;
            if (bucket == null || (id != null && id != "codex")) return new Quota();
            var q = new Quota { Plan = Get(bucket, "planType") as string ?? plan,
                Blocked = Get(bucket, "rateLimitReachedType") != null };
            var parser = new JavaScriptSerializer();
            foreach (string key in new[] { "primary", "secondary" })
            {
                var w = Child(bucket, key);
                if (w == null || !w.ContainsKey("resetsAt")) continue;
                var window = parser.ConvertToType<Window>(w);
                if (window.windowDurationMins == 300) q.Short = window;
                if (window.windowDurationMins == 10080) q.Week = window;
            }
            return q;
        }

        // Use the very same authenticated process for the check and the turn.
        // Starting the temporary thread does not submit a model request.
        public void Prepare(Job job)
        {
            if (!job.Valid) throw new InvalidOperationException("请先填写任务内容。");
            var r = Call("thread/start", new {
                model = Model, modelProvider = "openai", ephemeral = true,
                cwd = server.StartInfo.WorkingDirectory, sandbox = "read-only", approvalPolicy = "never",
                config = new { web_search = job.Search ? "live" : "disabled", model_reasoning_effort = "low" }
            });
            var t = Child(r, "thread");
            thread = Get(t, "id") as string;
            if (String.IsNullOrEmpty(thread) || !Object.Equals(Get(t, "ephemeral"), true) ||
                !Object.Equals(Get(t, "modelProvider"), "openai") || !Object.Equals(Get(r, "model"), Model))
                throw new InvalidOperationException("无法确认 GPT-6 Luna 临时会话，已跳过。");
            prepared = job;
        }

        public string Brief(Quota q)
        {
            if (prepared == null) throw new InvalidOperationException("未准备临时会话。");
            var job = prepared;
            prepared = null;
            string prompt = job.Prompt(q);
            Call("turn/start", new {
                threadId = thread, input = new[] { new { type = "text", text = prompt } },
                model = Model, effort = "low", serviceTierForTurn = "default", approvalPolicy = "never",
                sandboxPolicy = new { type = "readOnly", networkAccess = false }
            });
            string answer = "";
            bool searched = false;
            clock.Restart();
            while (true)
            {
                Map msg = Read(job.Search ? 180000 : 90000);
                Map args = Child(msg, "params");
                if (!Object.Equals(Get(args, "threadId"), thread)) continue;
                string method = Get(msg, "method") as string;
                var item = Child(args, "item");
                if (method == "item/completed" && Object.Equals(Get(item, "type"), "webSearch"))
                    searched = true;
                if (method == "item/completed" && Object.Equals(Get(item, "type"), "agentMessage") &&
                    !Object.Equals(Get(item, "phase"), "commentary"))
                    answer = Get(item, "text") as string ?? "";
                if (method != "turn/completed") continue;
                if (!Object.Equals(Get(Child(args, "turn"), "status"), "completed"))
                    throw new InvalidOperationException("任务未完成，本轮不重发。");
                answer = answer.Trim();
                if (answer.Length == 0) return "任务已完成，未收到文字结果。";
                if (job.Search && !searched) answer = "未检测到网页搜索记录，请自行核实内容时效。\r\n\r\n" + answer;
                return answer;
            }
        }

        public void Dispose()
        {
            try { if (writer != null) writer.Close(); } catch { }
            try { if (!server.WaitForExit(1500)) server.Kill(); } catch { }
            server.Dispose();
        }
    }
}
