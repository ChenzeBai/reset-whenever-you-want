using System;
using System.Drawing;
using System.Windows.Forms;

namespace QuotaClock
{
    internal sealed partial class Dashboard : Form
    {
        static readonly Color Ink = Color.FromArgb(26, 47, 48);
        static readonly Color Muted = Color.FromArgb(84, 105, 107);
        static readonly Color Teal = Color.FromArgb(13, 115, 104);
        static readonly Color Pale = Color.FromArgb(229, 246, 240);
        readonly Settings settings;
        readonly Timer timer = new Timer { Interval = 3000 };
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem pause = new ToolStripMenuItem("暂停计划");
        readonly RadioButton follow = new RadioButton();
        readonly RadioButton daily = new RadioButton();
        readonly DateTimePicker time = new DateTimePicker();
        readonly CheckBox startup = new CheckBox();
        readonly Gauge five = new Gauge(), week = new Gauge();
        readonly RadioButton minimal = new RadioButton { Text = "最小消耗" };
        readonly RadioButton custom = new RadioButton { Text = "自定义任务" };
        JobKind selection;
        readonly Button edit = new Button();
        readonly Button result = new Button();
        Label badge, notice, detail, history, updated;
        Button action, refresh;
        bool closing, changing;

        static Font Face(float size, bool bold)
        {
            return new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        static T Put<T>(Control parent, T c, int x, int y, int w, int h) where T : Control
        {
            c.SetBounds(x, y, w, h);
            parent.Controls.Add(c);
            return c;
        }

        static Label Caption(Control parent, string text, int x, int y, int w, int h,
            Color color, float size = 9, bool bold = false)
        {
            return Put(parent, new Label { Text = text, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
                Font = Face(size, bold), ForeColor = color, AutoEllipsis = true, UseMnemonic = false }, x, y, w, h);
        }

        Button MakeButton(string text, int x, int w, bool primary, EventHandler click)
        {
            var b = Put(this, new Button { Text = text, FlatStyle = FlatStyle.Flat,
                Font = Face(10, true), ForeColor = primary ? Color.White : Teal,
                BackColor = primary ? Teal : Color.White, Cursor = Cursors.Hand }, x, 565, w, 40);
            b.FlatAppearance.BorderColor = primary ? Teal : Color.FromArgb(191, 212, 208);
            b.Click += click;
            return b;
        }

        internal Dashboard(Settings s)
        {
            settings = s;
            SuspendLayout();
            Text = AppInfo.Name;
            Font = Face(10, false);
            ForeColor = Ink;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            BackColor = Color.FromArgb(245, 248, 248);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(600, 642);

            var title = Caption(this, AppInfo.Name, 21, 12, 420, 38, Ink, 18, true);
            title.Font = new Font("Segoe UI", 19, FontStyle.Bold);
            badge = Caption(this, "", 468, 19, 110, 28, Teal, 9, true);
            badge.TextAlign = ContentAlignment.MiddleCenter;
            updated = Caption(this, "ChatGPT  ·  尚未读取额度", 23, 50, 440, 23, Muted);
            Put(this, five, 22, 78, 273, 106);
            Put(this, week, 305, 78, 273, 106);
            five.Set("五小时剩余", null);
            week.Set("本周剩余", null);

            var box = Put(this, new Panel { BackColor = Color.White }, 22, 196, 556, 190);
            Caption(box, "运行方式", 14, 6, 118, 24, Ink, 10, true);
            follow.Text = "持续检测五小时刷新状态，刷新后立即运行一次";
            daily.Text = "定时运行任务，适合上班族使用。需要电脑和此程序保持开启状态";
            Put(box, follow, 17, 32, 522, 26);
            Caption(box, "需保持新版 ChatGPT 窗口打开，可最小化", 34, 57, 490, 21, Muted);
            Put(box, daily, 17, 82, 522, 26);
            Caption(box, "此模式有十分钟补执行时间", 34, 109, 268, 24, Muted);
            Caption(box, "每天  ·  本地时间", 323, 109, 116, 24, Muted);
            time.Format = DateTimePickerFormat.Custom;
            time.CustomFormat = "HH:mm";
            time.ShowUpDown = true;
            time.Value = DateTime.Today.AddMinutes(s.Minute);
            time.AccessibleName = "每天的运行时间";
            Put(box, time, 442, 109, 96, 27);
            Put(box, new Panel { BackColor = BackColor }, 16, 143, 524, 1);
            startup.Text = "开机自启动";
            Put(box, startup, 17, 152, 124, 27);
            try { startup.Checked = Store.AutoStart; }
            catch { startup.Enabled = false; }
            startup.CheckedChanged += ChangeStartup;
            daily.Checked = s.Daily;
            follow.Checked = !s.Daily;
            daily.CheckedChanged += delegate { LayoutPlan(); };
            time.ValueChanged += delegate { LayoutPlan(); };

            var task = Put(this, new Panel { BackColor = Color.White }, 22, 398, 556, 78);
            Caption(task, "执行任务", 14, 10, 78, 29, Ink, 10, true);
            task.AccessibleName = "执行任务";
            selection = s.Kind;
            Put(task, minimal, 108, 10, 115, 28);
            Put(task, custom, 238, 10, 133, 28);
            minimal.Checked = selection == JobKind.Minimal;
            custom.Checked = selection == JobKind.Custom;
            custom.CheckedChanged += delegate {
                selection = custom.Checked ? JobKind.Custom : JobKind.Minimal;
                LayoutPlan();
            };
            SmallButton(task, edit, "编辑任务", 420, 9, 118, EditTask);
            Caption(task, "不搜索网页", 124, 42, 110, 24, Muted);
            notice = Caption(this, "", 22, 483, 556, 27, Ink, 10, true);
            detail = Caption(this, "刷新额度不会向模型发送消息。", 22, 510, 556, 23, Muted);
            history = Caption(this, "", 22, 535, 420, 24, Muted);
            SmallButton(this, result, "查看上次结果", 444, 529, 134, ShowResult);
            action = MakeButton("启用计划", 306, 272, true, delegate { Toggle(); });
            refresh = MakeButton("刷新额度", 22, 272, false, delegate { Check(true); });
            Caption(this, "每次执行会消耗订阅额度。关闭窗口后程序留在托盘，修改设置前请先暂停计划。",
                22, 611, 560, 24, Muted, 8.5f);
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开 " + AppInfo.Name, null, delegate { Restore(); });
            menu.Items.Add("查看上次结果", null, ShowResult);
            pause.Click += delegate { if (settings.Enabled) Toggle(); };
            menu.Items.Add(pause);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { Quit(); });
            tray.Icon = Icon;
            tray.ContextMenuStrip = menu;
            tray.BalloonTipClicked += ShowResult;
            tray.MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left) Restore();
            };
            timer.Tick += delegate { TickPlan(); };
            LayoutPlan();
            ResumeLayout(true);
        }

        void ChangeStartup(object sender, EventArgs e)
        {
            if (changing) return;
            try { Store.AutoStart = startup.Checked; }
            catch
            {
                changing = true;
                startup.Checked = !startup.Checked;
                changing = false;
                MessageBox.Show(this, "无法更新当前用户的登录启动项。", Text);
            }
        }

        void LayoutPlan()
        {
            bool on = settings.Enabled;
            follow.Enabled = daily.Enabled = !on;
            time.Enabled = !on && daily.Checked;
            var job = SelectedJob();
            minimal.Enabled = custom.Enabled = !on;
            edit.Enabled = !on && job.Kind != JobKind.Minimal;
            edit.Text = job.Valid ? "编辑任务" : "填写任务";
            result.Enabled = !String.IsNullOrEmpty(settings.Result);
            badge.Text = on ? "计划运行中" : "未启用";
            badge.BackColor = on ? Pale : Color.FromArgb(229, 235, 235);
            badge.ForeColor = on ? Teal : Muted;
            action.Text = on ? "暂停计划" : "启用计划";
            action.Enabled = on || (job.Valid && !String.IsNullOrEmpty(checkedLogin));
            pause.Enabled = on;
            history.Text = settings.Last ?? "还没有执行记录";
            if (!on) notice.Text = "计划已关闭";
            else if (settings.Daily)
                notice.Text = "下次检查   " + settings.NextSlot(DateTime.Now).ToString("MM/dd HH:mm") + "   ·   本地时间";
            else notice.Text = opened ? "正在跟随 ChatGPT" : "等待新版 ChatGPT 窗口打开";
            tray.Text = AppInfo.Name + "  ·  " + notice.Text;
        }

        internal void Display(Quota q)
        {
            five.Set("五小时剩余", q.Short);
            week.Set("本周剩余", q.Week);
            updated.Text = "ChatGPT  ·  " + (q.Plan ?? "Codex") + "     " +
                DateTime.Now.ToString("HH:mm:ss") + " 更新";
        }

        internal void Start(bool hidden)
        {
            tray.Visible = true;
            if (!hidden) Restore();
            timer.Start();
            // Schedule after the Windows Forms message loop starts.
            BeginInvoke(new Action(delegate {
                if (!hidden) Check(true);
                else TickPlan();
            }));
        }

        internal void Restore()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            LayoutPlan();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !closing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            closing = true;
            tray.Visible = false;
            base.OnFormClosing(e);
            Application.ExitThread();
        }

        void Quit()
        {
            closing = true;
            timer.Stop();
            if (active != null) active.Dispose();
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                if (tray.ContextMenuStrip != null) tray.ContextMenuStrip.Dispose();
                tray.Dispose();
            }
            base.Dispose(disposing);
        }

        internal sealed class Gauge : Panel
        {
            readonly Label name, amount, reset;
            double left;
            internal Gauge()
            {
                BackColor = Color.White;
                DoubleBuffered = true;
                name = Caption(this, "", 12, 6, 190, 23, Muted, 9, true);
                amount = Caption(this, "—", 11, 26, 191, 37, Teal, 17, true);
                reset = Caption(this, "", 12, 78, 195, 21, Muted, 8.5f);
            }
            public void Set(string title, Window w)
            {
                name.Text = title;
                bool valid = w != null && w.Valid;
                left = valid ? w.Left : 0;
                amount.Text = valid ? left.ToString("0.#") + "%" : "—";
                reset.Text = valid ? "预计刷新   " + w.Time : "暂无数据";
                Invalidate();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                int x = Width / 15, w = Width - 2 * x, y = Height * 64 / 100, h = Height / 20;
                using (var bg = new SolidBrush(Pale))
                using (var fg = new SolidBrush(Teal))
                {
                    e.Graphics.FillRectangle(bg, x, y, w, h);
                    e.Graphics.FillRectangle(fg, x, y, (int)Math.Round(w * left / 100), h);
                }
            }
        }
    }
}
