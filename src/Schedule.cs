using System;
using System.Globalization;

namespace QuotaClock
{
    // Keep the numeric value used by existing custom plans.
    internal enum JobKind { Minimal = 0, Custom = 3 }

    internal sealed class Job
    {
        public readonly JobKind Kind;
        public readonly string Name, Instruction;
        public readonly bool Search;

        public Job(JobKind kind, string instruction, bool search)
        {
            Kind = kind;
            Name = NameOf(kind);
            Instruction = (instruction ?? "").Trim();
            Search = kind == JobKind.Custom && search;
        }

        public static string NameOf(JobKind kind)
        {
            switch (kind)
            {
                case JobKind.Minimal: return "最小消耗";
                case JobKind.Custom: return "自定义任务";
                default: throw new ArgumentOutOfRangeException("kind");
            }
        }

        public bool Valid { get { return Kind == JobKind.Minimal || (Instruction.Length > 0 && Instruction.Length <= 2000); } }

        public string Prompt(Quota q)
        {
            if (!Valid) throw new InvalidOperationException("请先填写任务内容。");
            if (Kind == JobKind.Minimal)
            {
                string left = q != null && q.Supported ? Math.Floor(q.Week.Left) + "%" : "〔实时比例〕";
                return "周额度剩" + left + "，用四个字给出用量建议。不用工具。";
            }
            return (Search ? "请用内置网页搜索核实信息，附来源网址和日期。无可靠结果请说明，不要编造。"
                           : "不使用工具，不编造实时信息。") +
                "只在回复中提供结果，不访问本机文件，不执行其他操作。\n" + Instruction;
        }
    }

    internal sealed class Settings
    {
        public bool Enabled { get; set; }
        public bool Daily { get; set; }
        public int Minute { get; set; }
        public long Attempt { get; set; }
        public string Day { get; set; }
        public string Last { get; set; }
        public string LoginTag { get; set; }
        public JobKind Kind { get; set; }
        public string Custom { get; set; }
        public bool CustomSearch { get; set; }
        public string Result { get; set; }

        public Job TaskFor(JobKind kind)
        {
            return new Job(kind, kind == JobKind.Custom ? Custom : null, CustomSearch);
        }

        public bool Matches(string current)
        {
            return !String.IsNullOrEmpty(LoginTag) && LoginTag == current;
        }

        public Settings() { Minute = 300; }

        public static Settings FromJson(string text)
        {
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            var data = json.Deserialize<System.Collections.Generic.Dictionary<string, object>>(text);
            object kind;
            if (data != null && data.TryGetValue("Kind", out kind) &&
                (Object.Equals(kind, 1) || Object.Equals(kind, 2)))
            {
                // Migrate the selected v0.2 preset without changing its prompt or search permission.
                object prompt;
                data.TryGetValue(Object.Equals(kind, 1) ? "News" : "Industry", out prompt);
                data["Kind"] = (int)JobKind.Custom;
                data["Custom"] = prompt;
                data["CustomSearch"] = true;
                if (String.IsNullOrWhiteSpace(prompt as string)) data["Enabled"] = false;
            }
            return json.ConvertToType<Settings>(data);
        }

        public DateTime Slot(DateTime local)
        {
            return local.Date.AddMinutes(Minute);
        }

        public DateTime NextSlot(DateTime local)
        {
            DateTime slot = Slot(local);
            if (local < slot && local < slot.AddDays(-1).AddMinutes(10) && !Tried(slot.AddDays(-1)))
                return slot.AddDays(-1);
            return Tried(slot) || local >= slot.AddMinutes(10) ? slot.AddDays(1) : slot;
        }

        bool Tried(DateTime date)
        {
            return String.CompareOrdinal(Day, Stamp(date)) >= 0;
        }

        public bool Due(DateTime local, bool windowOpen)
        {
            if (!Enabled) return false;
            if (!Daily) return windowOpen;
            // Use local calendar days, including the ten-minute grace across midnight.
            DateTime slot = Slot(local);
            if (local < slot) slot = slot.AddDays(-1);
            return !Tried(slot) && local < slot.AddMinutes(10);
        }

        static string Stamp(DateTime date)
        {
            return date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        public void MarkDay(DateTime local)
        {
            DateTime slot = Slot(local);
            Day = Stamp(local < slot ? slot.AddDays(-1) : slot);
        }

        public void Reserve(DateTimeOffset now)
        {
            Attempt = now.ToUnixTimeSeconds();
            if (Daily) MarkDay(now.DateTime);
            Last = now.ToString("MM/dd HH:mm") + "  已登记本次尝试，结果待确认";
        }
    }

    internal sealed class Window
    {
        public double? usedPercent { get; set; }
        public int? windowDurationMins { get; set; }
        public long? resetsAt { get; set; }
        public bool Valid
        {
            get
            {
                return usedPercent >= 0 && usedPercent <= 100 &&
                    (!resetsAt.HasValue || (resetsAt >= 0 && resetsAt < 253402300800L));
            }
        }
        public double Left { get { return 100 - usedPercent.Value; } }
        public string Time
        {
            get
            {
                return resetsAt.GetValueOrDefault() <= 0 ? "时间待定" :
                    DateTimeOffset.FromUnixTimeSeconds(resetsAt.Value).ToLocalTime().ToString("MM/dd HH:mm");
            }
        }
    }

    internal sealed class Quota
    {
        public Window Short, Week;
        public bool Blocked;
        public string Plan;
        public string LoginTag;
        public bool Supported
        {
            get
            {
                return Short != null && Week != null && Short.Valid && Week.Valid &&
                    Short.windowDurationMins == 300 && Week.windowDurationMins == 10080;
            }
        }
    }

    internal sealed class Decision
    {
        public bool Send, SkipDay;
        public string Note;
        public long CheckAt;

        static Decision Wait(string reason, long next, bool skip)
        {
            return new Decision { Note = reason, CheckAt = next, SkipDay = skip };
        }

        public static Decision Confirm(Quota q, long attempt, long now, long? previousReset)
        {
            var decision = Inspect(q, attempt, now);
            if (decision.Send && previousReset > now && q.Short.resetsAt == previousReset)
                return Wait("刷新时间固定，可能已有活动窗口", previousReset.Value + 2, true);
            return decision;
        }

        // A displayed 0% used can also mean a tiny request rounded down. Never
        // send because a timer alone expired. Check the live bucket first.
        public static Decision Inspect(Quota q, long attempt, long now)
        {
            if (q == null || !q.Supported)
                return Wait("缺少有效的五小时或周额度", now + 3600, true);
            long reset = q.Short.resetsAt.GetValueOrDefault();
            long week = q.Week.resetsAt.GetValueOrDefault();
            if (attempt > now)
                return Wait("系统时间早于上次尝试，请检查时钟", now + 900, true);
            if (attempt != 0 && now < attempt + 18000)
                return Wait("距上次尝试不足五小时", attempt + 18002, true);
            if (q.Week.Left < 3)
                return Wait("周额度不足 3%，已暂停消耗", week > now ? week + 2 : now + 900, true);
            if (week <= now && q.Week.usedPercent > 0)
                return Wait("周额度数据尚未更新", now + 90, false);
            if (q.Short.usedPercent > 0)
            {
                if (reset > now && reset <= now + 18120)
                    return Wait("本轮已开始，预计 " + q.Short.Time + " 刷新", reset + 2, true);
                return Wait("等待服务端更新额度", now + 90, false);
            }
            if (q.Blocked)
                return Wait("服务端报告限额，已跳过", now + 900, true);
            if (reset > now + 18120)
                return Wait("时间异常，请核对系统时钟", now + 900, true);
            if (reset > now && reset < now + 17880)
                return Wait("可能已有低用量任务，等待 " + q.Short.Time, reset + 2, true);
            return new Decision { Send = true, Note = "额度满足任务执行条件" };
        }
    }
}
