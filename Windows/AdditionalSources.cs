using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace QuotaFlow
{
    class AdditionalSources
    {
        readonly string home;
        readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>();
        class Entry
        {
            public DateTime Stamp;
            public Dictionary<DateTime, Usage> Days;
            public Session Item;
        }

        public AdditionalSources(string folder) { home = folder; }

        public void Collect(Board board)
        {
            var seen = new HashSet<string>();
            foreach (string dir in new[] { "antigravity", "antigravity-cli" })
            {
                var root = Path.Combine(home, ".gemini", dir);
                var summary = Path.Combine(root, "conversation_summaries.db");
                if (!File.Exists(summary)) continue;
                try
                {
                    foreach (var s in Gravity.Summaries(summary))
                    {
                        var path = Path.Combine(root, "conversations", s.Key + ".db");
                        s.Key = path;
                        board.Items.Add(s);
                        if (!File.Exists(path)) continue;
                        seen.Add(path);
                        try
                        {
                            var stamp = new[] { File.GetLastWriteTimeUtc(path), File.GetLastWriteTimeUtc(path + "-wal") }.Max();
                            Entry entry;
                            if (!cache.TryGetValue(path, out entry) || entry.Stamp != stamp)
                            {
                                Gravity.Steps(path, s);
                                cache[path] = new Entry { Stamp = stamp, Days = s.Days, Item = s };
                            }
                            else
                            {
                                s.Days = entry.Days;
                                s.Model = entry.Item.Model;
                                s.Requests = entry.Item.Requests;
                                s.Events = entry.Item.Events;
                            }
                        }
                        catch (Exception) { board.Issue("Antigravity"); }
                    }
                }
                catch (Exception) { board.Issue("Antigravity"); }
            }

            var dsh = Path.Combine(home, ".dsh", "sessions");
            if (Directory.Exists(dsh))
            {
                string exe = Environment.GetEnvironmentVariable("QUOTAFLOW_ZSTD");
                if (String.IsNullOrEmpty(exe)) exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "zstd.exe");
                if (!Path.IsPathRooted(exe) || !File.Exists(exe)) board.MissingZstd = true;
                else
                {
                    try
                    {
                        foreach (var file in Compressed(new DirectoryInfo(dsh)))
                        {
                            seen.Add(file.FullName);
                            try
                            {
                                Entry entry;
                                if (!cache.TryGetValue(file.FullName, out entry) || entry.Stamp != file.LastWriteTimeUtc)
                                {
                                    entry = new Entry { Stamp = file.LastWriteTimeUtc, Item = Decompress(exe, file.FullName) };
                                    cache[file.FullName] = entry;
                                }
                                board.Items.Add(entry.Item);
                            }
                            catch (Exception) { board.Issue("DSH"); }
                        }
                    }
                    catch (Exception) { board.Issue("DSH"); }
                }
            }
            foreach (string file in cache.Keys.Where(k => !seen.Contains(k)).ToList()) cache.Remove(file);
        }

        static IEnumerable<FileInfo> Compressed(DirectoryInfo dir)
        {
            foreach (var file in dir.GetFiles("*.v4.jsonl.zstd"))
                if ((file.Attributes & FileAttributes.ReparsePoint) == 0) yield return file;
            foreach (var child in dir.GetDirectories())
                if ((child.Attributes & FileAttributes.ReparsePoint) == 0)
                    foreach (var file in Compressed(child)) yield return file;
        }

        static Session Decompress(string exe, string path)
        {
            var info = new ProcessStartInfo(exe, "-d -q -c --memory=128MB -- \"" + path + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8, RedirectStandardError = true
            };
            using (var proc = Process.Start(info))
            {
                proc.BeginErrorReadLine();
                try
                {
                    var session = Dsh(proc.StandardOutput, path);
                    proc.WaitForExit();
                    if (proc.ExitCode != 0) throw new InvalidDataException();
                    return session;
                }
                finally { if (!proc.HasExited) proc.Kill(); }
            }
        }

        public static Session Dsh(TextReader input, string key)
        {
            var s = new Session { Tool = "DSH", Key = key };
            string line;
            bool header = false;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Length == 0) continue;
                var row = Json.Parse(line);
                var date = Json.Epoch(row.Number("time", row.Number("createdAt")) / 1000);
                if (date == DateTime.MinValue) continue;
                var data = row.Child("data");
                switch (row.Text("type"))
                {
                    case "session":
                        if (row.Number("version") != 4 || row.Text("id") == "") throw new InvalidDataException();
                        header = true;
                        s.Id = row.Text("id"); s.Project = row.Text("cwd");
                        break;
                    case "session/title": s.Title = Reader.Clean(data.Text("title"),80); break;
                    case "turn/start": s.Begin(date); break;
                    case "step/start": s.RequestStart = date; break;
                    case "tool/result": s.Log(date, "工具执行结束", "思考中"); break;
                    case "todo/write":
                        s.Planned = data.Blocks("todos").Count();
                        s.Done = data.Blocks("todos").Count(x => x.Text("status") == "completed");
                        break;
                    case "tool/call": s.Calls++; s.Log(date,"正在执行工具","运行中"); break;
                    case "request/context": s.Model = data.Text("model"); s.Capacity = (long)data.Number("contextWindow"); break;
                    case "assistant/message":
                        var u = data.Child("usage");
                        if (u == null) break;
                        long read = (long)u.Number("cacheReadTokens", -1);
                        long count = (long)(u.Number("inputTokens") + u.Number("cacheWriteTokens")) + Math.Max(0, read);
                        var value = new Usage(count, (long)u.Number("outputTokens"), read,(long)u.Number("cacheWriteTokens",-1));
                        if (value.Total != u.Number("totalTokens")) throw new InvalidDataException();
                        s.Record(date,value);
                        s.Context = value.Total;
                        s.Log(date,"已生成回复","运行中");
                        break;
                    case "turn/end":
                        var reason = data.Child("reason").Text("kind");
                        s.Finish(date, reason == "completed" ? "已完成" : reason == "error" ? "失败" : "已停止");
                        break;
                }
                s.Updated = date;
            }
            if (!header) throw new InvalidDataException();
            return s;
        }
    }
}
