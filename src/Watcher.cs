using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace QuotaClock
{
    internal sealed partial class Dashboard
    {
        bool busy, opened;
        int revision;
        long checkAt, pollWindow;
        string exe, checkedLogin;
        Codex active;
        static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); } }

        bool Persist()
        {
            try { Store.Save(settings); return true; }
            catch
            {
                settings.Enabled = false;
                revision++;
                detail.Text = "无法保存设置，本次运行已暂停。请检查用户目录权限。";
                LayoutPlan();
                MessageBox.Show(this, "本次运行已暂停，但无法保存。重启后旧计划可能恢复，请检查 " +
                    Store.Folder, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        void Toggle()
        {
            if (!settings.Enabled && !SelectedJob().Valid) return;
            if (!settings.Enabled && String.IsNullOrEmpty(checkedLogin))
            {
                detail.Text = "请先刷新额度，确认登录和五小时窗口。";
                return;
            }
            revision++;
            bool wasEnabled = settings.Enabled;
            settings.Enabled = !wasEnabled;
            settings.LoginTag = wasEnabled ? null : checkedLogin;
            settings.Daily = daily.Checked;
            settings.Kind = selection;
            settings.Minute = time.Value.Hour * 60 + time.Value.Minute;
            checkAt = pollWindow = 0;
            opened = false;
            if (!Persist()) return;
            detail.Text = wasEnabled ? "已暂停。已提交的任务仍可能完成。" :
                settings.Daily ? "每天只检查一次，已有活动窗口时跳过。" : "等待检查窗口和用量…";
            LayoutPlan();
            if (!wasEnabled) TickPlan();
        }

        bool VerifyLogin(Quota q)
        {
            Display(q);
            checkedLogin = q.Supported ? q.LoginTag : null;
            if (!settings.Enabled || settings.Matches(q.LoginTag)) return true;
            settings.Enabled = false;
            revision++;
            settings.Last = "登录或套餐发生变化，计划已暂停。";
            if (Persist()) detail.Text = "请核对 ChatGPT 账号后重新启用。";
            return false;
        }

        void TickPlan()
        {
            if (closing || busy || !settings.Enabled) return;
            long now = Now;
            if (!settings.Daily && now >= pollWindow)
            {
                pollWindow = now + 8;
                try
                {
                    if (exe == null || !File.Exists(exe)) exe = Desktop.FindCli(false);
                    bool current = Desktop.WindowOpen(exe);
                    if (current != opened)
                    {
                        opened = current;
                        if (opened) checkAt = 0;
                        else detail.Text = "窗口关闭期间不执行任务。";
                        LayoutPlan();
                    }
                    if (exe == null)
                    {
                        pollWindow = now + 60;
                        detail.Text = "没有找到新版 ChatGPT。";
                    }
                }
                catch { detail.Text = "无法检测 ChatGPT，稍后再检查。"; opened = false; }
            }
            if (settings.Daily && Visible) LayoutPlan();
            if (now >= checkAt && settings.Due(DateTime.Now, opened)) Check(false);
        }

        bool StillDue(int generation, string path)
        {
            return !closing && generation == revision &&
                settings.Due(DateTime.Now, settings.Daily || Desktop.WindowOpen(path));
        }

        void WaitFor(Decision decision)
        {
            detail.Text = decision.Note;
            checkAt = decision.CheckAt;
            if (settings.Daily && decision.SkipDay)
            {
                settings.MarkDay(DateTime.Now);
                settings.Last = DateTime.Now.ToString("MM/dd HH:mm") + "  跳过 · " + decision.Note;
                checkAt = 0;
                Persist();
            }
        }

        // All scheduling and durable writes run on the UI thread. Only blocking
        // app-server I/O runs on a worker. Recheck after each await before sending.
        async void Check(bool readOnly)
        {
            if (closing || busy) return;
            busy = true;
            refresh.Enabled = false;
            if (readOnly) checkedLogin = null;
            int generation = revision;
            bool reserved = false;
            Codex client = null;
            detail.Text = "正在读取 ChatGPT 额度…";
            try
            {
                string path = Desktop.FindCli(false);
                exe = path;
                if (!readOnly && !StillDue(generation, path)) return;
                client = await Task.Run(() => new Codex(path, Path.Combine(Store.Folder, "work")));
                if (closing || generation != revision) return;
                active = client;
                Quota q = await Task.Run(() => client.ReadQuota());
                if (closing || generation != revision || !VerifyLogin(q)) return;
                Decision decision = Decision.Inspect(q, settings.Attempt, Now);
                if (readOnly)
                {
                    detail.Text = decision.Note + " · 仅查询";
                    return;
                }
                if (!StillDue(generation, path)) return;
                if (!decision.Send) { WaitFor(decision); return; }
                detail.Text = "正在核对临时会话与最新额度…";
                long? previousReset = q.Short.resetsAt;
                // A fixed near-five-hour timestamp can be a just-started task
                // rounded to 0%. Let a moving estimate advance before comparing.
                if (previousReset > Now) await Task.Delay(2100);
                if (!StillDue(generation, path)) return;
                Job job = settings.TaskFor(settings.Kind);
                q = await Task.Run(() => { client.Prepare(job); return client.ReadQuota(); });
                if (!StillDue(generation, path) || !VerifyLogin(q)) return;
                decision = Decision.Confirm(q, settings.Attempt, Now, previousReset);
                if (!decision.Send) { WaitFor(decision); return; }
                // Reserve even if the request times out. Never retry a model turn.
                settings.Reserve(DateTimeOffset.Now);
                if (!Persist()) return;
                reserved = true;
                checkAt = settings.Attempt + 18002;
                detail.Text = "正在执行 · " + job.Name;
                string answer = await Task.Run(() => client.Brief(q));
                string stamp = DateTime.Now.ToString("yyyy/MM/dd HH:mm") + "  " + job.Name;
                settings.Result = stamp + "\r\n\r\n" + answer;
                settings.Last = stamp + (job.Kind == JobKind.Minimal ? "  ·  " + answer : "  ·  已完成");
                reserved = false;
                if (!Persist()) return;
                if (closing || generation != revision) return;
                detail.Text = "任务已完成，实际计时以 ChatGPT 用量页为准。";
                if (job.Kind != JobKind.Minimal)
                    tray.ShowBalloonTip(5000, AppInfo.Name, job.Name + "已完成，点击查看结果。", ToolTipIcon.Info);
                try
                {
                    Quota after = await Task.Run(() => client.ReadQuota());
                    if (!closing) Display(after);
                }
                catch { /* The completed turn must not be retried if the refresh fails. */ }
            }
            catch (Exception e)
            {
                if (reserved)
                {
                    settings.Last = DateTime.Now.ToString("MM/dd HH:mm") + "  任务结果未确认，本轮不重发。";
                    Persist();
                }
                if (generation != revision || closing) return;
                if (!readOnly && !reserved) checkAt = Now + 180;
                detail.Text = reserved ? "本次可能已消耗额度，请在 ChatGPT 中核实。" :
                    e is TimeoutException ? "读取超时，请检查网络。" :
                    e is InvalidOperationException ? e.Message : "无法连接 Codex，请检查客户端版本、登录和网络。";
            }
            finally
            {
                active = null;
                if (client != null) System.Threading.ThreadPool.QueueUserWorkItem(delegate { client.Dispose(); });
                busy = false;
                if (!closing)
                {
                    refresh.Enabled = true;
                    LayoutPlan();
                }
            }
        }
    }
}
