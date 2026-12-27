using System;
using System.Drawing;
using System.Windows.Forms;

namespace QuotaClock
{
    internal sealed partial class Dashboard
    {
        Job SelectedJob() { return settings.TaskFor(selection); }

        static void SmallButton(Control parent, Button button, string caption, int x, int y, int w, EventHandler click)
        {
            button.Text = caption;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Color.FromArgb(191, 212, 208);
            button.BackColor = Color.White;
            button.ForeColor = Teal;
            button.Cursor = Cursors.Hand;
            button.Font = Face(9, true);
            button.Click += click;
            Put(parent, button, x, y, w, 30);
        }

        Form Dialog(string title)
        {
            return new Form { Text = title + "  ·  " + AppInfo.Name, Icon = Icon, Font = Font,
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = Color.White, ForeColor = Ink, FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false,
                ClientSize = new Size(528, 354), ShowInTaskbar = false };
        }

        static string WindowsLines(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        }

        void EditTask(object sender, EventArgs args)
        {
            Job job = SelectedJob();
            if (settings.Enabled || job.Kind == JobKind.Minimal) return;
            using (var form = Dialog(job.Name))
            {
                string hint = "例如，汇总今天的科技新闻并附来源。查最新消息请勾选网页搜索。";
                Caption(form, hint, 17, 12, 492, 26, Ink, 10, true);
                var input = Put(form, new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical,
                    AcceptsReturn = true, MaxLength = 2000, Text = WindowsLines(job.Instruction),
                    AccessibleName = "任务内容" }, 20, 50, 488, 161);
                var web = Put(form, new CheckBox { Text = "使用网页搜索", Checked = job.Search }, 20, 218, 172, 28);
                var count = Caption(form, "", 377, 218, 133, 28, Muted);
                count.TextAlign = ContentAlignment.MiddleRight;
                Caption(form, "内容会保存在本机并在执行时提交。联网搜索可能增加用量，请勿填写敏感信息。",
                    17, 253, 496, 40, Muted);
                var save = new Button();
                var cancel = new Button();
                SmallButton(form, cancel, "取消", 294, 304, 98, delegate { form.DialogResult = DialogResult.Cancel; });
                SmallButton(form, save, "保存任务", 404, 304, 104, delegate { form.DialogResult = DialogResult.OK; });
                form.CancelButton = cancel;
                Action validate = delegate {
                    count.Text = input.TextLength + " / 2000";
                    save.Enabled = !String.IsNullOrWhiteSpace(input.Text) && input.TextLength <= 2000;
                };
                input.TextChanged += delegate { validate(); };
                validate();
                if (form.ShowDialog(this) != DialogResult.OK) return;
                settings.Custom = input.Text.Trim();
                settings.CustomSearch = web.Checked;
                settings.Kind = job.Kind;
                if (Persist()) detail.Text = "已保存自定义任务。";
                LayoutPlan();
            }
        }

        void ShowResult(object sender, EventArgs args)
        {
            Restore();
            if (String.IsNullOrEmpty(settings.Result))
            {
                detail.Text = "还没有完成的任务。";
                return;
            }
            using (var form = Dialog("上次结果"))
            {
                var output = Put(form, new TextBox { Multiline = true, ReadOnly = true, BackColor = Color.White,
                    ScrollBars = ScrollBars.Vertical, Text = WindowsLines(settings.Result), AccessibleName = "任务结果" },
                    18, 18, 492, 266);
                var copy = new Button();
                var close = new Button();
                SmallButton(form, copy, "复制全文", 18, 304, 134, delegate {
                    try { Clipboard.SetText(output.Text); copy.Text = "已复制"; }
                    catch (System.Runtime.InteropServices.ExternalException) { copy.Text = "复制失败，请重试"; }
                });
                SmallButton(form, close, "关闭", 406, 304, 104, delegate { form.Close(); });
                form.CancelButton = close;
                form.Shown += delegate { output.Select(0, 0); };
                form.ShowDialog(this);
            }
        }
    }
}
