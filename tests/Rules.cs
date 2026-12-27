using System;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace QuotaClock
{
    // Offline tests. Only Codex.Parse is used, never a live client.
    internal static class Rules
    {
        const long Now = 1800000000;
        static int checks;

        static void Check(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
            checks++;
        }

        static void ScheduleChecks()
        {
            var s = new Settings();
            var local = new DateTime(2026, 12, 31, 5, 0, 0);
            Check(!s.Enabled && !s.Due(local, true), "First launch must be idle");
            Check(!s.Matches(null), "Unknown account is not eligible");
            s.LoginTag = "A";
            Check(s.Matches("A") && !s.Matches("B"), "Account change stops the plan");
            s.Enabled = true;
            s.Daily = false;
            Check(!s.Due(local, false) && s.Due(local, true), "Follow the desktop window");
            s.Daily = true;
            Check(s.Minute == 300 && s.NextSlot(local.Date) == local, "Default time is 05:00");
            Check(!s.Due(local.AddSeconds(-1), true), "Never run early");
            Check(s.Due(local, false), "Daily mode works without a desktop window");
            Check(s.Due(local.AddSeconds(599), false), "Wake inside the grace period");
            Check(!s.Due(local.AddMinutes(10), true), "Grace period is half open");
            Check(s.NextSlot(local.AddHours(1)) == local.AddDays(1), "Missed slot rolls over");

            var attempt = new DateTimeOffset(local, TimeSpan.FromHours(9));
            s.Reserve(attempt);
            var json = new JavaScriptSerializer();
            s = json.Deserialize<Settings>(json.Serialize(s));
            Check(s.Attempt == attempt.ToUnixTimeSeconds() && s.Day == "20261231",
                "Persist an absolute attempt and the local calendar day");
            Check(!s.Due(local.AddMinutes(1), true), "No duplicate after restart");
            Check(!s.Due(local.AddDays(-1), true), "No duplicate after clock rollback");
            Check(s.NextSlot(local) == local.AddDays(1) && s.Due(local.AddDays(1), false),
                "New year starts a new daily slot");

            s = new Settings { Enabled = true, Daily = true, Minute = 1439 };
            var midnight = local.Date.AddDays(1);
            Check(s.Due(midnight.AddMinutes(8), false), "23:59 grace crosses midnight");
            Check(s.NextSlot(midnight) == midnight.AddMinutes(-1), "Correct day during grace");
            Check(!s.Due(midnight.AddMinutes(9), true), "23:59 grace expires at 00:09");
            s.MarkDay(midnight);
            Check(s.Day == "20261231" && !s.Due(midnight, false), "Charge the prior date only");
            Check(s.Due(midnight.AddMinutes(1439), false), "Next evening remains eligible");
        }

        static Map Bucket()
        {
            return new Map {
                { "limitId", "codex" },
                { "primary", new Map { { "usedPercent", 0 }, { "windowDurationMins", 300 },
                                       { "resetsAt", Now + 18000 } } },
                { "secondary", new Map { { "usedPercent", 21.5 }, { "windowDurationMins", 10080 },
                                         { "resetsAt", Now + 360000 } } }
            };
        }

        static Quota Parse(Map bucket)
        {
            return Codex.Parse(new Map { { "rateLimits", bucket } }, "plus");
        }

        static Decision Inspect(Quota q, long attempt = 0)
        {
            return Decision.Inspect(q, attempt, Now);
        }

        static void ParseChecks()
        {
            Check(!Inspect(null).Send && !Inspect(Parse(null)).Send, "No response or bucket");
            var bucket = Bucket();
            var q = Parse(bucket);
            Check(q.Supported && q.Plan == "plus" && q.Week.Left == 78.5, "Legacy single bucket");
            var other = Bucket();
            other["limitId"] = "other";
            var buckets = new Map { { "other", other } };
            var result = new Map { { "rateLimitsByLimitId", buckets }, { "rateLimits", bucket } };
            Check(!Parse(other).Supported && !Codex.Parse(result, "plus").Supported,
                "Never substitute an unrelated bucket");
            buckets["codex"] = bucket;
            bucket["planType"] = "business";
            bucket["rateLimitReachedType"] = "usageLimitReached";
            var temp = bucket["primary"];
            bucket["primary"] = bucket["secondary"];
            bucket["secondary"] = temp;
            q = Codex.Parse(result, "plus");
            Check(q.Supported && q.Week.Left == 78.5 && q.Plan == "business", "Order by duration");
            Check(q.Blocked && !Inspect(q).Send, "Respect explicit service limits");
            bucket.Remove("secondary");
            Check(!Inspect(Parse(bucket)).Send, "Missing five-hour window");
            bucket = Bucket();
            ((Map)bucket["primary"]).Remove("usedPercent");
            Check(!Inspect(Parse(bucket)).Send, "Missing usage must not become zero");
            bucket = Bucket();
            ((Map)bucket["secondary"])["windowDurationMins"] = 1440;
            Check(!Inspect(Parse(bucket)).Send, "Daily limit is not a weekly limit");
        }

        static void DecisionChecks()
        {
            var q = Parse(Bucket());
            Check(Inspect(q).Send, "Fresh allowance");
            Check(!Decision.Confirm(q, 0, Now, Now + 18000).Send, "Fixed future time may be a rounded turn");
            Check(Decision.Confirm(q, 0, Now, Now + 17998).Send, "Moving estimate");
            q.Short.resetsAt = null;
            Check(Decision.Confirm(q, 0, Now, null).Send, "Explicitly idle window");
            q = Parse(Bucket());
            Check(!Inspect(q, Now + 1).Send, "Clock earlier than last attempt");
            var d = Inspect(q, Now - 17999);
            Check(!d.Send && d.CheckAt >= Now + 1, "Protect a rounded-down attempt");
            Check(Inspect(q, Now - 18000).Send, "Cooldown expires at five hours");
            q.Week.usedPercent = 97;
            Check(Inspect(q).Send, "Exactly 3 percent weekly remains");
            q.Week.usedPercent = 97.01;
            d = Inspect(q);
            Check(!d.Send && d.SkipDay && d.CheckAt > q.Week.resetsAt, "Preserve the weekly reserve");
            q.Week.usedPercent = 100;
            Check(!Inspect(q).Send, "Weekly limit exhausted");
            q.Week.usedPercent = 50;
            q.Week.resetsAt = Now;
            Check(!Inspect(q).Send && !Inspect(q).SkipDay, "Wait for stale weekly data");
            q.Week.resetsAt = null;
            Check(!Inspect(q).Send, "An active week needs a reset time");

            q = Parse(Bucket());
            q.Short.usedPercent = 0.1;
            q.Short.resetsAt = Now + 30;
            d = Inspect(q);
            Check(!d.Send && d.CheckAt > q.Short.resetsAt, "Existing session wins");
            q.Short.resetsAt = Now - 1;
            Check(!Inspect(q).Send && !Inspect(q).SkipDay, "Time alone cannot confirm a reset");
            q.Short.usedPercent = 0;
            q.Short.resetsAt = Now + 900;
            Check(!Inspect(q).Send, "Rounded usage in a running window");
            q.Short.resetsAt = Now + 18121;
            Check(!Inspect(q).Send, "Implausibly late reset");
            foreach (long invalid in new long[] { -1, 253402300800L })
            {
                q.Short.resetsAt = invalid;
                Check(!q.Supported && !Inspect(q).Send, "Invalid reset timestamp");
            }
            q = Parse(Bucket());
            foreach (double invalid in new double[] { -1, 101, double.NaN, double.PositiveInfinity })
            {
                q.Week.usedPercent = invalid;
                Check(!q.Supported && !Inspect(q).Send, "Invalid percentage");
            }
        }

        static void JobChecks()
        {
            var json = new JavaScriptSerializer();
            var s = json.Deserialize<Settings>("{\"Minute\":300}");
            var basic = s.TaskFor(s.Kind);
            Check(basic.Kind == JobKind.Minimal && basic.Valid && !basic.Search, "Legacy settings default to minimal");
            Check(!s.TaskFor(JobKind.Custom).Valid, "Empty custom job");
            s.Custom = " \t\r\n ";
            Check(!s.TaskFor(JobKind.Custom).Valid, "Blank custom job");
            s.Custom = new string('x', 2001);
            Check(!s.TaskFor(JobKind.Custom).Valid, "Long custom job");
            s.Custom = "生成一句瑞典语例句";
            s.Kind = JobKind.Custom;
            var offline = s.TaskFor(s.Kind);
            Check(!offline.Search && offline.Prompt(null).Contains(s.Custom), "Offline custom task");
            s.CustomSearch = true;
            s.Result = new string('测', 200) + "\r\nhttps://example.invalid/";
            var loaded = Settings.FromJson(json.Serialize(s));
            Check(loaded.TaskFor(loaded.Kind).Search && loaded.Custom == s.Custom, "Custom search persisted");
            Check(loaded.Result == s.Result, "Long result persisted");
            Check(!loaded.TaskFor(JobKind.Minimal).Search, "Minimal stays offline");
            Check(Enum.GetValues(typeof(JobKind)).Length == 2, "Only two job choices");
            var news = Settings.FromJson("{\"Kind\":1,\"News\":\"瑞典新闻\",\"Enabled\":true,\"Attempt\":123}");
            Check(news.Kind == JobKind.Custom && news.CustomSearch && news.Custom == "瑞典新闻" &&
                news.Enabled && news.Attempt == 123, "Preserve previous news plan");
            var industry = Settings.FromJson("{\"Kind\":2,\"Industry\":\"游戏行业简报\"}");
            Check(industry.Kind == JobKind.Custom && industry.CustomSearch &&
                industry.Custom == "游戏行业简报", "Preserve previous industry plan");
            Check(!Settings.FromJson("{\"Kind\":2,\"Enabled\":true}").Enabled, "Do not send an empty preset");
        }

        public static int Main()
        {
            try
            {
                ScheduleChecks();
                ParseChecks();
                DecisionChecks();
                JobChecks();
                Console.WriteLine("Passed {0} offline checks.", checks);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Failed after {0} checks. {1}", checks, e);
                return 1;
            }
        }
    }
}
