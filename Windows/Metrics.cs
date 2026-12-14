using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace QuotaFlow
{
    // Keep pricing per request. A daily sum must never trigger a long-context surcharge.
    struct Usage
    {
        public long Input, Output, Cached, Measured, Written, Reasoning, Priced;
        public int Hits, Samples, Count, WriteSamples, ReasonSamples;
        public double InputCost, ReadCost, WriteCost, OutputCost, Savings;
        public long Total { get { return Input + Output; } }
        public double Cost { get { return InputCost + ReadCost + WriteCost + OutputCost; } }
        public string Hit { get { return Percent(Cached, Measured); } }
        public string Price { get { return Total == 0 ? "—" : Priced == 0 ? "未定价" : (Priced < Total ? "≥" : "≈") + USD(Cost); } }

        public static string Percent(double n, double total)
        {
            return total <= 0 ? "—" : (100 * n / total).ToString("0.##") + "%";
        }

        public static string USD(double n)
        {
            return n > 0 && n < .01 ? "<$0.01" : n.ToString("C2", CultureInfo.GetCultureInfo("en-US"));
        }

        public Usage(long input, long output, long cached, long written = -1, long reasoning = -1) : this()
        {
            Input = input;
            Output = output;
            Measured = cached >= 0 && cached <= input ? input : 0;
            Cached = Measured > 0 ? cached : 0;
            Written = Math.Max(0, written);
            Reasoning = Math.Max(0, reasoning);
            WriteSamples = written >= 0 ? 1 : 0;
            ReasonSamples = reasoning >= 0 ? 1 : 0;
            Count = Total > 0 ? 1 : 0;
            Samples = Measured > 0 ? 1 : 0;
            Hits = Cached > 0 ? 1 : 0;
        }

        public Usage PriceFor(string model, long hourWrites = 0)
        {
            if (Cached + Written > Input || hourWrites > Written) return this;
            double rate, read, output;
            switch ((model ?? "").ToLowerInvariant())
            {
                case "gpt-6.2-astra": case "gpt-6.3-astra": case "gpt-6.2-sol":
                    rate = model.EndsWith("sol", StringComparison.OrdinalIgnoreCase) ? 2 : 8;
                    output = rate * (Input > 272000 ? 7.5 : 5);
                    if (Input > 272000) rate *= 2;
                    read = rate * .05;
                    break;
                case "gemini-4-neon": rate = 3; read = .15; output = 15; break;
                case "gemini-4-hydrogen": case "gemini-4-hydrogen-tiered-high": rate = 1.5; read = .075; output = 7.5; break;
                case "claude-opus-5-5": case "claude-opus-5-5-high": case "claude-opus-5-5-medium":
                    rate = 4; read = .2; output = 20; break;
                case "claude-sonnet-5-5": case "claude-sonnet-5-5-medium": case "claude-sonnet-5":
                    rate = 2; read = .1; output = 10; break;
                case "claude-haiku-5-5":
                    rate = Input > 100000 ? .5 : .1; read = rate / 10; output = rate * 5; break;
                case "claude-opus-5": case "claude-opus-4-8": case "claude-opus-4-7": case "claude-opus-4-6":
                case "claude-opus-4-5": case "claude-opus-4-5-20251101": rate = 5; read = .5; output = 25; break;
                case "claude-sonnet-4-6": case "claude-sonnet-4-5": case "claude-sonnet-4-5-20250929":
                case "claude-sonnet-4-20250514": rate = 3; read = .3; output = 15; break;
                case "claude-haiku-4-5": case "claude-haiku-4-5-20251001": rate = 1; read = .1; output = 5; break;
                default: return this;
            }
            Priced = Total;
            InputCost = (Input - Cached - Written) * rate / 1e6;
            ReadCost = Cached * read / 1e6;
            WriteCost = ((Written - hourWrites) * 1.25 + hourWrites * 2) * rate / 1e6;
            OutputCost = Output * output / 1e6;
            Savings = Input * rate / 1e6 - InputCost - ReadCost - WriteCost;
            return this;
        }

        public static Usage operator +(Usage a, Usage b)
        {
            a.Input += b.Input; a.Output += b.Output; a.Cached += b.Cached; a.Measured += b.Measured;
            a.Written += b.Written; a.Reasoning += b.Reasoning; a.Priced += b.Priced;
            a.Count += b.Count; a.Hits += b.Hits; a.Samples += b.Samples;
            a.WriteSamples += b.WriteSamples; a.ReasonSamples += b.ReasonSamples;
            a.InputCost += b.InputCost; a.ReadCost += b.ReadCost; a.WriteCost += b.WriteCost;
            a.OutputCost += b.OutputCost; a.Savings += b.Savings;
            return a;
        }

        public static Usage Sum(IEnumerable<Usage> values) { return values.Aggregate(new Usage(), (a,b) => a + b); }
    }

    class Request
    {
        public DateTime Date;
        public string Model;
        public Usage Value;
    }

    class Step
    {
        public DateTime Date;
        public string Text, Output;
        public bool Failed;
    }

    class Outcome
    {
        public string State;
        public DateTime End;
        public double Seconds;
    }

    partial class Session
    {
        public string Id = "", Parent = "", Title = "", Caption = "", Summary = "", Action = "";
        public DateTime Started, Ended, LastTool, RequestStart, ToolStart, WaitStart;
        public double ToolSeconds, WaitSeconds, RateSeconds, LastSpeed;
        public int Calls, Compactions, Planned, Done, Background, BeforeCompact;
        public long Context, Capacity, RateOutput;
        public List<Request> Requests = new List<Request>();
        public List<Step> Events = new List<Step>();
        public List<Limit> History = new List<Limit>();
        public List<Usage> TurnCache = new List<Usage>();
        public List<Outcome> Finished = new List<Outcome>();
        public Usage Turn;
        public bool Live { get { return Status == "运行中" || Status == "待确认" || Status == "思考中"; } }
        public Usage Total { get { return Usage.Sum(Days.Values); } }
        public Usage Current { get { return Started == DateTime.MinValue ? Total : Turn; } }
        public double Seconds { get { return Started == DateTime.MinValue ? 0 : Math.Max(0,
            ((Ended != DateTime.MinValue ? Ended : Live ? DateTime.Now : Updated) - Started).TotalSeconds); } }
        public double Speed { get { return Ended != DateTime.MinValue && RateSeconds > 0 ? RateOutput / RateSeconds : LastSpeed; } }
        public Usage Recent(int n) { return Usage.Sum(TurnCache.Skip(Math.Max(0,TurnCache.Count - n))); }

        public void Record(DateTime date, Usage value, long hourWrites = 0)
        {
            if (value.Total == 0) return;
            var priced = value.PriceFor(Model, hourWrites);
            Usage old;
            Days.TryGetValue(date.Date, out old);
            Days[date.Date] = old + priced;
            Requests.Add(new Request { Date = date, Model = Model, Value = priced });
            if (date < Started) return;
            Turn += priced;
            TurnCache.Add(priced);
            if (RequestStart != DateTime.MinValue && date > RequestStart && value.Output > 0)
            {
                double seconds = (date - RequestStart).TotalSeconds;
                LastSpeed = value.Output / seconds;
                RateSeconds += seconds;
                RateOutput += value.Output;
            }
            RequestStart = DateTime.MinValue;
        }

        public void Begin(DateTime date)
        {
            Started = date;
            Ended = ToolStart = WaitStart = DateTime.MinValue;
            Calls = Compactions = Planned = Done = Background = BeforeCompact = 0;
            Context = Capacity = RateOutput = 0;
            ToolSeconds = WaitSeconds = RateSeconds = LastSpeed = 0;
            Caption = Summary = "";
            Turn = new Usage();
            Events.Clear(); TurnCache.Clear();
            Log(date, "开始处理任务", "思考中");
        }

        public void Log(DateTime date, string text, string state = "", string output = "", bool failed = false)
        {
            if (state != "")
            {
                if (State == "运行中" && state != State && ToolStart != DateTime.MinValue)
                {
                    ToolSeconds += Math.Max(0, (date - ToolStart).TotalSeconds);
                    ToolStart = DateTime.MinValue;
                }
                if (State == "待确认" && state != State && WaitStart != DateTime.MinValue)
                {
                    WaitSeconds += Math.Max(0, (date - WaitStart).TotalSeconds);
                    WaitStart = DateTime.MinValue;
                }
                if (state == "运行中" && ToolStart == DateTime.MinValue) ToolStart = date;
                if (state == "待确认" && WaitStart == DateTime.MinValue) WaitStart = date;
                if (state == "思考中" && (State != state || RequestStart == DateTime.MinValue)) RequestStart = date;
                State = state;
                Action = text;
            }
            Events.Add(new Step { Date = date, Text = text, Output = output, Failed = failed });
            if (Events.Count > 120) Events.RemoveAt(0);
        }

        public void Finish(DateTime date, string state)
        {
            if (Ended == DateTime.MinValue && Started != DateTime.MinValue && date >= Started)
                Finished.Add(new Outcome { State = state, End = date, Seconds = (date - Started).TotalSeconds });
            Ended = date;
            Background = 0;
            Log(date, "任务" + state, state, "", state == "失败");
        }
    }

    class Forecast
    {
        public double? Half, Hour, Rate, Budget, Left;
        public int Count;
        public DateTime Exhaustion;
        public static bool Same(Limit a, Limit b)
        {
            return a.Minutes == b.Minutes && Math.Abs((a.Reset - b.Reset).TotalSeconds) <= Math.Min(60, a.Minutes * 3);
        }

        static double? Delta(List<Limit> samples, Limit latest, int minutes)
        {
            var target = latest.Sample.AddMinutes(-minutes);
            var nearest = samples.OrderBy(x => Math.Abs((x.Sample - target).TotalSeconds)).First();
            return Math.Abs((nearest.Sample - target).TotalSeconds) <= 180 ? latest.Used - nearest.Used : (double?)null;
        }

        public static Forecast Calculate(Board board, string tool, Limit latest, DateTime now)
        {
            var f = new Forecast();
            if (latest == null || latest.Expired || latest.Minutes <= 0 || board.Indexing || board.HasIssue(tool)
                || latest.Sample > now || (now - latest.Sample).TotalMinutes > 10) return f;
            var samples = board.Trend(tool).Where(x => Same(x, latest) && x.Sample <= latest.Sample &&
                (latest.Sample - x.Sample).TotalSeconds <= 4000).GroupBy(x => x.Sample.Ticks / TimeSpan.TicksPerMinute)
                .Select(g => g.OrderByDescending(x => x.Sample).First()).OrderBy(x => x.Sample).ToList();
            if (samples.Count < 3 || samples.Last().Sample != latest.Sample) return f;
            int start = 0;
            for (int i = 1; i < samples.Count; i++)
                if (samples[i].Used < samples[i-1].Used || (samples[i].Sample - samples[i-1].Sample).TotalMinutes > 20) start = i;
            samples.RemoveRange(0, start);
            f.Count = samples.Count;
            f.Half = Delta(samples, latest, 30);
            f.Hour = Delta(samples, latest, 60);
            if (latest.Reset <= now) return f;
            f.Budget = (100 - latest.Used) / (latest.Reset - latest.Sample).TotalHours;
            if (f.Count < 4 || (latest.Sample - samples[0].Sample).TotalMinutes < 27 || !(f.Half > 0)) return f;
            if (f.Hour.HasValue && Math.Abs(f.Hour.Value - 2 * f.Half.Value) > Math.Max(2, f.Hour.Value * .55)) return f;
            double rate = f.Hour ?? (2 * f.Half.Value);
            if (rate < .01) return f;
            f.Rate = rate;
            f.Left = Math.Max(0, 100 - latest.Used - rate * (latest.Reset - latest.Sample).TotalHours);
            f.Exhaustion = latest.Sample.AddHours((100 - latest.Used) / rate);
            return f;
        }
    }
}
