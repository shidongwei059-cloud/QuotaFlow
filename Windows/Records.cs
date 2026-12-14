using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace QuotaFlow
{
    static class Json
    {
        [ThreadStatic] static JavaScriptSerializer parser;
        public static IEnumerable<Map> Blocks(this Map row, string key)
        {
            object obj;
            return row != null && row.TryGetValue(key, out obj) && obj is System.Collections.IEnumerable && !(obj is string) ?
                ((System.Collections.IEnumerable)obj).OfType<Map>() : Enumerable.Empty<Map>();
        }

        // Drop bulky string fields before deserialization. Only unescaped key tokens
        // followed by a quoted value are eligible. Keep object/array structure intact.
        static readonly HashSet<string> ignored = new HashSet<string> {
            "encrypted_content","instructions","output","display","thinking","signature","image_url",
            "base64","data","input_text","developer_instructions","user_instructions"
        };
        public static string Project(string line, bool showOutput)
        {
            if (line.Length<1024) return line;
            System.Text.StringBuilder reduced=null;
            int start=0;
            bool plan=line.IndexOf("\"update_plan\"",StringComparison.Ordinal)>=0;
            for (int i=0;i<line.Length;i++)
            {
                if (line[i]!='"') continue;
                int first=++i;
                while (i<line.Length && line[i]!='"') { if (line[i]=='\\') i++; i++; }
                int end=i;
                int p=i+1;
                while (p<line.Length && Char.IsWhiteSpace(line[p])) p++;
                if (p>=line.Length || line[p]!=':' || end-first>30) continue;
                string key=line.Substring(first,end-first);
                if (!ignored.Contains(key) && (key!="aggregated_output" || showOutput) && (key!="arguments" || plan)) continue;
                p++;
                while (p<line.Length && Char.IsWhiteSpace(line[p])) p++;
                if (p>=line.Length || line[p]!='"') continue;
                i=++p;
                while (i<line.Length && line[i]!='"') { if (line[i]=='\\') i++; i++; }
                if (i>=line.Length) return line;
                if (reduced==null) reduced=new System.Text.StringBuilder();
                reduced.Append(line,start,p-start);
                start=i;
            }
            return reduced==null ? line : reduced.Append(line,start,line.Length-start).ToString();
        }

        public static Map Parse(string line)
        {
            if (parser == null) parser = new JavaScriptSerializer { MaxJsonLength = 16777216 };
            return parser.Deserialize<Map>(line);
        }

        public static string Text(this Map row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) ? value as string ?? "" : "";
        }

        public static Map Child(this Map row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) ? value as Map : null;
        }

        public static double Number(this Map row, string key, double fallback = 0)
        {
            object value;
            double n;
            return row != null && row.TryGetValue(key, out value) &&
                double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out n) &&
                n >= 0 && n < 4102444800000 ? n : fallback;
        }

        public static DateTime Epoch(double seconds)
        {
            return seconds > 0 && seconds < 4102444800 ?
                new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime() : DateTime.MinValue;
        }
    }

    class Limit
    {
        public int Minutes;
        public string Plan = "", Credits = "";
        public double Used;
        public DateTime Sample, Reset;
        public bool Expired { get { return Reset != DateTime.MinValue ? Reset <= DateTime.Now :
            Minutes > 0 && (DateTime.Now - Sample).TotalMinutes >= Minutes; } }
        public string Label { get { return Minutes == 10080 ? "周额度" : Minutes == 0 ? "额度" : Minutes%1440==0 ? Minutes/1440+" 天" :
            Minutes % 60 == 0 ? Minutes / 60 + " 小时" : Minutes + " 分钟"; } }
        public string Left { get { return Expired ? "待更新" : Math.Round(100 - Used,MidpointRounding.AwayFromZero).ToString("0") + "%"; } }

        public static List<Limit> Claude(string json, List<Limit> history = null)
        {
            var rows = Json.Parse(json)["samples"] as System.Collections.IEnumerable;
            var row = rows.OfType<Map>().OrderByDescending(r => r.Number("t")).FirstOrDefault();
            var result = new List<Limit>();
            var sample = Json.Epoch(row.Number("t") / 1000);
            foreach (var key in new[] { "fh", "sd" })
            {
                double used = row.Child("u").Number(key, -1);
                if (sample != DateTime.MinValue && used >= 0 && used <= 100)
                    result.Add(new Limit { Sample = sample, Minutes = key == "fh" ? 300 : 10080, Used = used });
            }
            if (history != null)
                foreach (var r in rows.OfType<Map>().Where(r => row.Number("t") - r.Number("t") <= 4000000))
                    foreach (var key in new[] { "fh", "sd" })
                    {
                        double used = r.Child("u").Number(key, -1);
                        if (used >= 0 && used <= 100) history.Add(new Limit { Used = used, Minutes = key == "fh" ? 300 : 10080,
                            Sample = Json.Epoch(r.Number("t") / 1000) });
                    }
            return result;
        }
    }

    partial class Session
    {
        public string Tool, Key, Project = "", Model = "", State = "空闲";
        public DateTime Updated;
        public List<Limit> Limits = new List<Limit>();
        public Dictionary<DateTime, Usage> Days = new Dictionary<DateTime, Usage>();

        public string Status
        {
            get
            {
                var age = (DateTime.Now - Updated).TotalMinutes;
                if ((State == "待确认" && age > 60) || ((State == "运行中" || State == "思考中") && age > 10))
                    return "暂无更新";
                return State;
            }
        }

        public Session Snapshot()
        {
            var copy = (Session)MemberwiseClone();
            copy.Events = new List<Step>(Events);
            copy.Requests = new List<Request>(Requests);
            copy.History = new List<Limit>(History);
            copy.TurnCache = new List<Usage>(TurnCache);
            copy.Finished = new List<Outcome>(Finished);
            copy.Days = new Dictionary<DateTime, Usage>(Days);
            return copy;
        }

        public Usage Between(DateTime from, DateTime end)
        {
            return Days.Where(d => d.Key >= from && d.Key < end).Aggregate(new Usage(), (a, d) => a + d.Value);
        }
    }

}
