using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace QuotaFlow
{
    class Tail
    {
        public Reader Data;
        public int Invalid;
        Session frozen;
        public Session Snapshot()
        {
            if (frozen==null) frozen=Data.Snapshot();
            return frozen;
        }
        long offset;
        DateTime modified, created;
        readonly MemoryStream pending = new MemoryStream();
        bool overflow;

        public void Refresh(FileInfo file, string tool, bool output)
        {
            if (Data != null && Data.ShowOutput != output) Data = null;
            if (Data != null && file.Length == offset && file.LastWriteTimeUtc == modified && file.CreationTimeUtc == created) return;
            frozen=null;
            using (var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (Data == null || file.Length <= offset || file.CreationTimeUtc != created)
                {
                    Data = new Reader { Tool = tool, Key = file.FullName, ShowOutput = output };
                    if (tool == "Claude Code" && file.Directory.Name == "subagents" && file.Directory.Parent != null)
                        Data.Parent = file.Directory.Parent.Name;
                    offset = Invalid = 0;
                    pending.SetLength(0);
                    overflow = false;
                    created = file.CreationTimeUtc;
                }
                stream.Position = offset;
                byte[] buffer = new byte[65536];
                while (offset < file.Length)
                {
                    int n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, file.Length - offset));
                    if (n == 0) break;
                    int start = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (buffer[i] != 10) continue;
                        Append(buffer, start, i - start);
                        Consume();
                        start = i + 1;
                    }
                    Append(buffer, start, n - start);
                    offset += n;
                }
                modified = file.LastWriteTimeUtc;
            }
        }

        void Append(byte[] buffer, int start, int count)
        {
            if (pending.Length + count > 16777216) overflow = true;
            if (!overflow) pending.Write(buffer, start, count);
        }

        void Consume()
        {
            try
            {
                if (overflow) Invalid++;
                else if (pending.Length > 0)
                    Data.Read(Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimStart('\uFEFF'));
            }
            catch (Exception) { Invalid++; } // Never print the failing record.
            pending.SetLength(0);
            if (pending.Capacity > 131072) pending.Capacity = 0;
            overflow = false;
        }
    }

    class Board
    {
        public List<Session> Items = new List<Session>();
        public List<Limit> RecentCodex = new List<Limit>();
        public List<Limit> Claude = new List<Limit>();
        public int Issues;
        public List<Limit> ClaudeTrend = new List<Limit>();
        public HashSet<string> Problems = new HashSet<string>();
        public int Read, Files;
        public bool MissingZstd, Indexing;
        public DateTime Scanned = DateTime.Now;
        public bool HasIssue(string tool) { return Problems.Contains(tool) || Issues > 0 && Problems.Count == 0; }
        public void Issue(string tool, int count = 1)
        {
            if (count <= 0) return;
            Problems.Add(tool);
            Issues += count;
        }

        public IEnumerable<Limit> Trend(string tool)
        {
            return tool == "Claude Code" ? ClaudeTrend : Items.Where(s => s.Tool == tool).SelectMany(s => s.History);
        }

        public Board Partial()
        {
            var copy = (Board)MemberwiseClone();
            copy.Indexing = true;
            copy.Items = new List<Session>(Items);
            copy.Problems = new HashSet<string>(Problems);
            return copy;
        }
        public IEnumerable<Limit> Quota(string tool)
        {
            if (tool == "Claude Code") return Claude;
            var latest = Items.Where(s => s.Tool == tool && s.Limits.Count > 0)
                .OrderByDescending(s => s.Limits[0].Sample).Select(s => s.Limits).FirstOrDefault() ?? new List<Limit>();
            if (tool=="Codex" && Indexing && RecentCodex.Count>0 && (latest.Count==0 || RecentCodex[0].Sample>latest[0].Sample)) return RecentCodex;
            return latest;
        }
    }

    class Monitor
    {
        readonly Dictionary<string, Tail> files = new Dictionary<string, Tail>(StringComparer.OrdinalIgnoreCase);
        readonly AdditionalSources extra;
        readonly string codex, claude, plan;

        public Monitor(string codexHome, string claudeHome, string planPath, string home = null)
        {
            codex = Path.Combine(codexHome, "sessions");
            claude = Path.Combine(claudeHome, "projects");
            plan = planPath;
            if (home != null) extra = new AdditionalSources(home);
        }

        public static Monitor Local()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return new Monitor(Root("CODEX_HOME", Path.Combine(home, ".codex")),
                Root("CLAUDE_CONFIG_DIR", Path.Combine(home, ".claude")),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Claude", "plan-usage-history.json"), home);
        }

        static string Root(string variable, string fallback)
        {
            string path = Environment.GetEnvironmentVariable(variable);
            return !String.IsNullOrWhiteSpace(path) && path.Length >= 3 && path[1] == ':' &&
                (path[2] == '\\' || path[2] == '/') ? path : fallback;
        }

        readonly Dictionary<string,string> names = new Dictionary<string,string>();
        DateTime indexStamp;
        public bool ShowOutput { get; set; }
        public IEnumerable<string> Roots { get { return new[] { codex, claude }; } }

        void Index(Board board)
        {
            string file = Path.Combine(Path.GetDirectoryName(codex), "session_index.jsonl");
            if (!File.Exists(file)) { names.Clear(); indexStamp = DateTime.MinValue; return; }
            var modified = File.GetLastWriteTimeUtc(file);
            if (modified == indexStamp) return;
            try
            {
                names.Clear();
                using (var reader = new StreamReader(File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length > 65536) continue;
                        try
                        {
                            var row = Json.Parse(line);
                            string id = row.Text("id"), title = row.Text("thread_name");
                            if (id != "" && title != "") names[id] = Reader.Clean(title,80);
                        }
                        catch (Exception) { board.Issue("Codex"); }
                    }
                }
                indexStamp = modified;
            }
            catch (IOException) { board.Issue("Codex"); }
        }

        // A cold start can contain gigabytes of old output. Show only recent quota
        // windows early; never treat a tail fragment as a complete usage history.
        static List<Limit> RecentQuota(IEnumerable<Tuple<FileInfo,string>> queue)
        {
            var reader=new Reader {Tool="Codex"};
            foreach (var entry in queue.Where(x=>x.Item2=="Codex").OrderByDescending(x=>x.Item1.LastWriteTimeUtc).Take(6))
            {
                try
                {
                    using (var stream=entry.Item1.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    {
                        int size=(int)Math.Min(524288,stream.Length);
                        var bytes=new byte[size];
                        bool fragment=size<stream.Length;
                        stream.Seek(-size,SeekOrigin.End);
                        int got=stream.Read(bytes,0,size);
                        var lines=Encoding.UTF8.GetString(bytes,0,got).Split('\n');
                        for (int i=lines.Length-2;i>=(fragment ? 1 : 0);i--)
                        {
                            if (lines[i].IndexOf("\"rate_limits\"",StringComparison.Ordinal)<0) continue;
                            try { reader.Read(lines[i]); }
                            catch (Exception) { continue; }
                            if (reader.Limits.Count>0) break;
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return reader.Limits;
        }

        DateTime historyStamp;
        readonly Dictionary<string,Session> history=new Dictionary<string,Session>();
        void ClaudeHistory(Board result)
        {
            string file=Path.Combine(Path.GetDirectoryName(claude),"history.jsonl");
            if (!File.Exists(file)) { history.Clear(); historyStamp=DateTime.MinValue;return; }
            var stamp=File.GetLastWriteTimeUtc(file);
            if (stamp!=historyStamp)
            {
                using (var reader=new StreamReader(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)))
                {
                    history.Clear();
                    string line;
                    while ((line=reader.ReadLine())!=null)
                    {
                        try
                        {
                            var row=Json.Parse(Json.Project(line,false));
                            string id=row.Text("sessionId");
                            var when=Json.Epoch(row.Number("timestamp")/1000);
                            if (id=="" || when==DateTime.MinValue) continue;
                            history[id]=new Session {Id=id,Key="claude:"+id,Tool="Claude Code",Project=row.Text("project"),
                                Updated=when,State="仅历史索引",Action="仅有会话历史，未记录用量"};
                        }
                        catch (Exception) { result.Issue("Claude Code"); }
                    }
                }
                historyStamp=stamp;
            }
            var ids=new HashSet<string>(result.Items.Where(x=>x.Tool=="Claude Code").Select(x=>x.Id));
            result.Items.AddRange(history.Values.Where(x=>!ids.Contains(x.Id)));
        }

        public Board Scan(Action<Board> progress = null)
        {
            var result = new Board();
            var seen = new HashSet<string>(files.Comparer);
            var queue = new List<Tuple<FileInfo,string>>();
            ScanTree(codex, "Codex", "rollout-*.jsonl", queue, result);
            ScanTree(claude, "Claude Code", "*.jsonl", queue, result);
            result.Files = queue.Count;
            bool initial = files.Count == 0;
            if (initial && progress != null && queue.Count > 0) progress(result.Partial());
            try { Index(result); } catch (UnauthorizedAccessException) { result.Issue("Codex"); }
            try
            {
                if (File.Exists(plan)) result.Claude = Limit.Claude(File.ReadAllText(plan),result.ClaudeTrend);
            }
            catch (Exception) { result.Issue("Claude Code"); }
            if (initial && progress!=null)
            {
                result.RecentCodex=RecentQuota(queue);
                if (result.RecentCodex.Count+result.Claude.Count>0) progress(result.Partial());
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var entry in queue.OrderByDescending(x => x.Item1.LastWriteTimeUtc))
            {
                var file = entry.Item1;
                string tool = entry.Item2;
                seen.Add(file.FullName);
                Tail tail;
                if (!files.TryGetValue(file.FullName, out tail)) files[file.FullName] = tail = new Tail();
                try
                {
                    tail.Refresh(file, tool, ShowOutput);
                    if (tail.Data.Updated != DateTime.MinValue)
                    {
                        var snapshot = tail.Snapshot();
                        string title;
                        if (tool == "Codex" && names.TryGetValue(snapshot.Id,out title) && title!=snapshot.Title)
                        {
                            snapshot=snapshot.Snapshot(); snapshot.Title=title;
                        }
                        if (tool == "Claude Code" && snapshot.Parent == "" && snapshot.Id == "")
                            snapshot.Id = Path.GetFileNameWithoutExtension(file.Name);
                        result.Items.Add(snapshot);
                    }
                    result.Issue(tool,tail.Invalid);
                }
                catch (Exception) { result.Issue(tool); }
                result.Read++;
                if (progress != null && initial && (result.Read == 1 || clock.ElapsedMilliseconds >= 300))
                {
                    progress(result.Partial());
                    clock.Restart();
                }
            }
            foreach (var key in files.Keys.Where(k => !seen.Contains(k)).ToArray()) files.Remove(key);
            try { ClaudeHistory(result); }
            catch (IOException) { result.Issue("Claude Code"); }
            catch (UnauthorizedAccessException) { result.Issue("Claude Code"); }
            if (extra != null) extra.Collect(result);
            MergeSegments(result);
            result.Scanned = DateTime.Now;
            return result;
        }

        static void MergeSegments(Board result)
        {
            foreach (var group in result.Items.Where(s => s.Id != "" && s.Parent == "")
                .GroupBy(s => s.Tool + ":" + s.Id).Where(g => g.Count() > 1).ToList())
            {
                var newest=group.OrderByDescending(s=>s.Updated).First();
                var latest=newest.Snapshot();
                result.Items[result.Items.IndexOf(newest)]=latest;
                foreach (var other in group.Where(x => x != newest).OrderByDescending(x=>x.Updated))
                {
                    result.Items.Remove(other);
                    if (other.Requests.Count > 0 && latest.Requests.Count > 0 &&
                        other.Requests.Max(r => r.Date) >= latest.Requests.Min(r => r.Date)) continue;
                    foreach (var day in other.Days)
                    {
                        Usage old;
                        latest.Days.TryGetValue(day.Key,out old);
                        latest.Days[day.Key] = old + day.Value;
                    }
                    latest.Requests.AddRange(other.Requests);
                    latest.History.AddRange(other.History);
                    latest.Finished.AddRange(other.Finished);
                    if (latest.Limits.Count == 0) latest.Limits = other.Limits;
                }
            }
        }

        static void ScanTree(string root, string tool, string pattern, List<Tuple<FileInfo,string>> queue, Board result)
        {
            if (!Directory.Exists(root)) return;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var child in dir.GetDirectories())
                        if ((child.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(child);
                    foreach (var file in dir.GetFiles(pattern))
                        if ((file.Attributes & FileAttributes.ReparsePoint) == 0) queue.Add(Tuple.Create(file, tool));
                }
                catch (Exception) { result.Issue(tool); }
            }
        }
    }
}
