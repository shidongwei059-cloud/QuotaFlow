using System;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace QuotaFlow
{
    class Reader : Session
    {
        Usage previous;
        DateTime fork;
        bool records;
        string turn = "", waiting = "";
        readonly HashSet<string> messages = new HashSet<string>();
        readonly HashSet<string> calls = new HashSet<string>();
        readonly HashSet<string> items = new HashSet<string>();
        readonly HashSet<string> commands = new HashSet<string>();
        public bool ShowOutput;

        static readonly Regex secret = new Regex(
            @"(?i)\b(?:sk-|ghp_|github_pat_|eyJ|AKIA)[A-Za-z0-9_/+=.\-]{8,}|\b(?:bearer|password|passwd|api[_\-]?key|token|authorization|secret)\s*[:=\s]+\S+|[\w.+-]+@[\w.-]+\.\w+|\b1[3-9]\d{9}\b|(?:[a-z]:[\\/]+users[\\/]+|/users/)[^\\/\s]+",
            RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

        public static string Clean(string text, int max)
        {
            if (String.IsNullOrWhiteSpace(text)) return "";
            text = text.Substring(0,Math.Min(max, text.Length));
            return secret.Replace(text, "•••").Replace("\r","").Trim();
        }

        public void Read(string line)
        {
            var row = Json.Parse(Json.Project(line,ShowOutput));
            DateTime date;
            if (!DateTime.TryParse(row.Text("timestamp"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date)) return;
            date = date.ToLocalTime();
            if (Tool == "Claude Code") Claude(row, date);
            else Codex(row.Text("type"), row.Child("payload"), date);
            if (date > Updated) Updated = date;
        }

        void Message(string text, DateTime date)
        {
            var clean = Clean(text, 5000);
            if (clean == "" || clean == Summary) return;
            Summary = clean;
            if (Caption == "") Caption = clean.Split('\n','。','！','？')[0].Trim(' ', '#', '*', '-');
            Log(date, "更新了任务进展");
        }

        void Plan(Map p)
        {
            var steps = p.Blocks("plan").ToList();
            if (steps.Count == 0) return;
            Planned = steps.Count;
            Done = steps.Count(x => x.Text("status") == "completed");
        }

        void Reset(DateTime date)
        {
            calls.Clear(); items.Clear(); commands.Clear();
            waiting = "";
            Begin(date);
        }

        void Claude(Map row, DateTime date)
        {
            if (row.Text("cwd") != "") Project = row.Text("cwd");
            if (Id == "") Id = Parent=="" ? row.Text("sessionId") : System.IO.Path.GetFileNameWithoutExtension(Key);
            var msg = row.Child("message");
            switch (row.Text("type"))
            {
                case "custom-title": Title = Clean(row.Text("customTitle"), 80); return;
                case "system":
                    if (row.Text("subtype") == "turn_duration" && LiveState) Finish(date, "已完成");
                    return;
                case "user":
                    var results = msg.Blocks("content").Where(b => b.Text("type") == "tool_result").ToArray();
                    if (results.Length == 0) Reset(date);
                    else foreach (var result in results) Returned(result.Text("tool_use_id"), date);
                    return;
                case "assistant": if (msg == null) return; break;
                default: return;
            }
            if (msg.Text("model") != "" && msg.Text("model") != "<synthetic>") Model = Clean(msg.Text("model"), 80);
            var u = msg.Child("usage");
            if (u != null && (msg.Text("id") == "" || messages.Add(msg.Text("id"))))
            {
                long hit = (long)u.Number("cache_read_input_tokens", -1);
                long write = (long)u.Number("cache_creation_input_tokens", -1);
                long input = (long)u.Number("input_tokens") + Math.Max(hit,0) + Math.Max(write,0);
                Record(date, new Usage(input, (long)u.Number("output_tokens"), hit, write),
                    (long)u.Child("cache_creation").Number("ephemeral_1h_input_tokens"));
                Context = input + (long)u.Number("output_tokens");
            }
            foreach (var block in msg.Blocks("content"))
            {
                if (block.Text("type") == "text") Message(block.Text("text"),date);
                if (block.Text("type") == "tool_use")
                {
                    StartTool(block.Text("id"), block.Text("name"), date);
                    if (block.Text("name") == "TodoWrite")
                    {
                        var todos = block.Child("input").Blocks("todos");
                        Planned = todos.Count(); Done = todos.Count(t => t.Text("status") == "completed");
                    }
                }
            }
            object error;
            string reason = msg.Text("stop_reason");
            if (row.TryGetValue("isApiErrorMessage", out error) && true.Equals(error)) Finish(date, "失败");
            else if (reason == "end_turn" || reason == "stop_sequence") Finish(date, "已完成");
            else if (calls.Count == 0) Log(date, "正在处理", reason == "tool_use" ? "运行中" : "思考中");
        }

        bool LiveState { get { return State == "思考中" || State == "运行中" || State == "待确认"; } }

        void StartTool(string id, string name, DateTime date)
        {
            if (!calls.Add(id)) return;
            Calls++;
            LastTool = date;
            if (name.Contains("request_user_input") || name == "AskUserQuestion" || name == "ExitPlanMode")
            {
                waiting = id;
                Log(date, "等待你的回复", "待确认");
                return;
            }
            string action;
            switch (name)
            {
                case "apply_patch": case "Edit": case "Write": action = "正在修改文件"; break;
                case "exec": case "exec_command": case "Bash": action = "正在执行工具"; break;
                case "wait": case "wait_agent": action = "等待执行结果"; break;
                case "spawn_agent": case "Agent": action = "正在启动子任务"; break;
                case "send_message": case "followup_task": action = "正在协调子任务"; break;
                default: action = "正在调用工具"; break;
            }
            Log(date, action, State == "待确认" ? "" : "运行中");
        }

        void Returned(string id, DateTime date)
        {
            bool matched = calls.Remove(id);
            if (State == "待确认" && id != waiting && waiting != "") return;
            if (!matched && !LiveState) return;
            waiting = "";
            Log(date, "工具执行结束", calls.Count + items.Count == 0 ? "思考中" : "运行中");
        }

        void Codex(string type, Map p, DateTime date)
        {
            if (p == null || date<fork) return;
            if ((type=="event_msg" || type=="response_item") && turn!="" && p.Text("turn_id")!="" &&
                turn!=p.Text("turn_id") && p.Text("type")!="turn_started" && p.Text("type")!="task_started") return;
            string kind = p.Text("type");
            switch (type)
            {
                case "session_meta": case "turn_context":
                    if (p.Text("cwd") != "") Project = p.Text("cwd");
                    if (p.Text("model") != "") Model = Clean(p.Text("model"), 80);
                    if (type == "session_meta")
                    {
                        if (Id!="") return;
                        if (p.Text("forked_from_id")!="") fork=date;
                        Id = p.Text("id") == "" ? p.Text("session_id") : p.Text("id");
                        Parent = p.Child("source").Child("subagent").Child("thread_spawn").Text("parent_thread_id");
                        Title = Clean(p.Text("thread_name") == "" ? p.Text("agent_nickname") : p.Text("thread_name"), 80);
                    }
                    return;
                case "token_usage_record":
                    if (p.Child("usage") == null) return;
                    if (p.Text("response_id") != "" && !messages.Add(p.Text("response_id"))) return;
                    if (p.Text("model") != "") Model = Clean(p.Text("model"), 80);
                    if (!records)
                    {
                        // New records supersede the cumulative series, including its per-turn cache.
                        Days.Clear(); Requests.Clear(); TurnCache.Clear(); Turn = new Usage();
                        RateOutput = 0; RateSeconds = LastSpeed = 0;
                        records = true;
                    }
                    Record(date, Counts(p.Child("usage")));
                    return;
                case "response_item":
                    switch (kind)
                    {
                        case "message":
                            if (p.Text("role") == "assistant" && new[] { "commentary", "partial_answer", "final_answer" }.Contains(p.Text("phase")))
                                Message(String.Join(" ", p.Blocks("content").Where(x => x.Text("type") == "output_text").Select(x => x.Text("text"))), date);
                            if (p.Text("role") == "developer" && LiveState)
                            {
                                string text = p.Blocks("content").FirstOrDefault().Text("text");
                                if (!text.StartsWith("<command_sessions>") || !text.EndsWith("</command_sessions>")) return;
                                commands.Clear();
                                var match = Regex.Match(text, @"^<command_sessions>running ([\d ]+)");
                                if (match.Success) foreach (var n in match.Groups[1].Value.Split(' ')) if (n != "") commands.Add(n);
                                Background = commands.Count;
                            }
                            break;
                        case "custom_tool_call": case "function_call":
                            if (p.Text("name") == "update_plan" && p.Text("arguments").StartsWith("{"))
                                Plan(Json.Parse(p.Text("arguments")));
                            StartTool(p.Text("call_id"), p.Text("name"), date);
                            break;
                        case "custom_tool_call_output": case "function_call_output": Returned(p.Text("call_id"), date); break;
                    }
                    return;
                case "event_msg": break;
                default: return;
            }

            switch (kind)
            {
                case "task_started": case "turn_started":
                    if (turn != "" && turn == p.Text("turn_id")) return;
                    turn = p.Text("turn_id");
                    Reset(date);
                    Capacity = (long)p.Number("model_context_window");
                    break;
                case "task_complete": case "turn_complete": case "turn_aborted": case "error":
                    if (turn != "" && p.Text("turn_id") != "" && p.Text("turn_id") != turn) return;
                    if (p.Text("last_agent_message") != "") Summary = Clean(p.Text("last_agent_message"),5000);
                    calls.Clear(); items.Clear(); commands.Clear();
                    Finish(date, kind == "error" ? "失败" : kind == "turn_aborted" ? "已停止" : "已完成");
                    break;
                case "request_user_input": case "exec_approval_request": case "apply_patch_approval_request":
                    waiting = p.Text("call_id"); Log(date,"请在 Codex 中确认","待确认"); break;
                case "agent_message": Message(p.Text("message"), date); break;
                case "context_compacted":
                    BeforeCompact = TurnCache.Count;
                    Compactions++; Context = 0; Log(date, "上下文已压缩"); break;
                case "plan_update": case "plan_updated": Plan(p); break;
                case "token_count":
                    var info = p.Child("info");
                    Capacity = (long)info.Number("model_context_window", Capacity);
                    Context = (long)info.Child("last_token_usage").Number("total_tokens", Context);
                    var u = info.Child("total_token_usage");
                    if (!records && u != null)
                    {
                        var current = Counts(u);
                        Record(date, new Usage(Math.Max(0, current.Input - previous.Input), Math.Max(0, current.Output - previous.Output),
                            u.ContainsKey("cached_input_tokens") ? Math.Max(0, current.Cached - previous.Cached) : -1,
                            u.ContainsKey("cache_write_input_tokens") ? Math.Max(0, current.Written - previous.Written) : -1,
                            u.ContainsKey("reasoning_output_tokens") ? Math.Max(0, current.Reasoning - previous.Reasoning) : -1));
                        previous = current;
                    }
                    Quota(p.Child("rate_limits"), date);
                    break;
                case "item_started": case "item_completed":
                    var item = p.Child("item");
                    if (item == null || !LiveState) break;
                    string itemType = item.Text("type");
                    if (!new[] { "CommandExecution", "FileChange", "McpToolCall", "ImageView", "Extension" }.Contains(itemType)) break;
                    if (kind == "item_started")
                    {
                        items.Add(item.Text("id"));
                        LastTool = date;
                        Log(date, itemType == "FileChange" ? "正在修改文件" : "正在执行工具", State == "待确认" ? "" : "运行中");
                    }
                    else
                    {
                        items.Remove(item.Text("id"));
                        string output = "";
                        bool bad = item.Text("status").ToLowerInvariant() == "failed";
                        if (itemType == "CommandExecution")
                        {
                            commands.Remove(item.Text("process_id"));
                            Background = commands.Count;
                            object code;
                            output = item.TryGetValue("exit_code", out code) && code is int ? "退出码 " + code : "命令已结束";
                            if (item.Number("duration_ms") > 0) output += " · " + item.Number("duration_ms") + " ms";
                            if (ShowOutput) output += "\n" + Clean(item.Text("aggregated_output"),600);
                        }
                        Log(date, bad ? "工具返回错误" : "工具执行结束",
                            State == "待确认" || items.Count + calls.Count > 0 ? "" : "思考中", output, bad);
                    }
                    break;
            }
        }

        static Usage Counts(Map u)
        {
            return new Usage((long)u.Number("input_tokens"), (long)u.Number("output_tokens"),
                (long)u.Number("cached_input_tokens", -1), (long)u.Number("cache_write_input_tokens", -1),
                (long)u.Number("reasoning_output_tokens", -1));
        }

        void Quota(Map p, DateTime date)
        {
            string id = p.Text("limit_id").ToLowerInvariant();
            if (p == null || (id != "" && id != "codex")) return;
            var credits = p.Child("credits");
            var next = new List<Limit>();
            foreach (string slot in new[] { "primary", "secondary" })
            {
                var window = p.Child(slot);
                double used = window.Number("used_percent", -1);
                if (used < 0 || used > 100) continue;
                var q = new Limit { Used = used, Sample = date, Reset = Json.Epoch(window.Number("resets_at")),
                    Minutes = (int)window.Number("window_minutes"), Plan = Clean(p.Text("plan_type"), 24) };
                decimal balance;
                if (credits != null && credits.ContainsKey("unlimited") && true.Equals(credits["unlimited"])) q.Credits = "不限";
                else if (decimal.TryParse(credits.Text("balance"), NumberStyles.Number, CultureInfo.InvariantCulture, out balance))
                    q.Credits = balance.ToString("0.##");
                next.Add(q);
                History.Add(q);
            }
            if (next.Count > 0 && (Limits.Count == 0 || date >= Limits[0].Sample)) Limits = next;
        }
    }
}
