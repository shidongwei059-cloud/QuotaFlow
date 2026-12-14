using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Generic;

namespace QuotaFlow
{
    partial class Island
    {
        public Settings TestSettings { get { return cfg; } }
        public Window TestOptions { get { return options; } }
        public Window TestAnalysis { get { return analysis; } }
        public void TestLayout() { Apply(); }
        public Session TestFocus { get { return focus; } }
        public Board TestBoard { get { return board; } }
        public void TestSelect(Session s) { Select(s,false); Draw(); }
        public void TestScope(string path) { ChangeScope("全部",path); }
        public void TestClose() { ClosePanel(); }
        public void TestRestore() { cfg.Animate=false; cfg.Width=471; cfg.Height=620; selected="Codex"; manual=true; }
    }

    static class Checks
    {
        static int passed;
        static void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            Console.WriteLine("PASS " + name);
            passed++;
        }

        static string Event(string body, int days = 0)
        {
            return ("{'timestamp':'" + DateTime.Today.AddDays(days).AddHours(12).ToUniversalTime().ToString("o")
                + "'," + body + "}\n").Replace('\'', '"');
        }

        static void Logs(string root)
        {
            var monitor = new Monitor(root, root, Path.Combine(root, "plan.json"), root);
            Check(monitor.Scan().Items.Count == 0, "missing directories");
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "sessions")).FullName, "rollout-test.jsonl");
            string start = Event("'type':'session_meta','payload':{'cwd':'Orbit'}") +
                Event("'type':'event_msg','payload':{'type':'task_started'}");
            string count = "'type':'event_msg','payload':{'type':'token_count','info':{'total_token_usage':" +
                "{'input_tokens':100,'output_tokens':30,'cached_input_tokens':80}},'rate_limits':" +
                "{'primary':{'used_percent':20,'window_minutes':300,'resets_at':1000}}}";
            File.WriteAllText(file, start + Event(count, -1) + Event(count) + Event(count.Replace("100,", "120,")));
            var board = monitor.Scan();
            var s = board.Items.Single();
            Check(s.State == "思考中" && s.Project == "Orbit", "Codex status and project");
            Check(s.Days[DateTime.Today].Total == 20 && s.Days[DateTime.Today.AddDays(-1)].Total == 130, "local dates and deltas");
            Check(board.Quota("Codex").Single().Left == "待更新", "expired quota");
            string usage = Event("'type':'token_usage_record','payload':{'response_id':'example','usage':{'input_tokens':12,'output_tokens':3}}");
            File.AppendAllText(file, usage.TrimEnd());
            Check(monitor.Scan().Items.Single().Days.Count == 2, "partial record deferred");
            File.AppendAllText(file, "\n" + Event(count) + "invalid\n" +
                Event("'type':'event_msg','payload':{'type':'exec_approval_request'}"));
            board = monitor.Scan();
            s = board.Items.Single();
            Check(s.State == "待确认" && s.Days.Single().Value.Total == 15 && board.Issues == 1, "request records and malformed line");
            Check(s.Days.Single().Value.Hit == "—", "unknown cache");
            File.AppendAllText(file, usage);
            Check(monitor.Scan().Items.Single().Days.Single().Value.Total == 15, "response ID dedup");
            File.WriteAllText(file, Event("'type':'event_msg','payload':{'type':'task_complete'}"));
            Check(monitor.Scan().Items.Single().Days.Count == 0 && monitor.Scan().Issues == 0, "truncation");
            File.Delete(file);
            var claude = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "projects")).FullName, "test.jsonl");
            var msg = Event("'type':'assistant','message':{'id':'abc','stop_reason':'end_turn','usage':" +
                "{'input_tokens':10,'output_tokens':2,'cache_read_input_tokens':30,'cache_creation_input_tokens':10}}");
            File.WriteAllText(claude, msg + msg);
            File.WriteAllText(Path.Combine(root, "plan.json"), "{\"samples\":[{\"t\":1800000000000,\"u\":{\"fh\":26,\"sd\":12}}]}");
            board = monitor.Scan();
            Check(board.Items.Single().Days.Single().Value.Total == 52 && board.Claude.Count == 2, "Claude dedup and quota");
            Check(board.Items.Single().Days.Single().Value.Measured == 50, "Claude cache denominator");
            Check(new Session { State = "运行中", Updated = DateTime.Now.AddHours(-2) }.Status == "暂无更新", "inactive state");
        }

        [DllImport("winsqlite3.dll")] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string name, out IntPtr db);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);

        static void Database(string name, string sql)
        {
            IntPtr db;
            if (sqlite3_open16(name, out db) != 0) throw new IOException();
            try
            {
                if (sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                    throw new InvalidDataException();
            }
            finally { sqlite3_close(db); }
        }

        static void Other(string root)
        {
            string id = Guid.NewGuid().ToString();
            var dir = Path.Combine(root, ".gemini", "antigravity");
            Directory.CreateDirectory(Path.Combine(dir, "conversations"));
            Database(Path.Combine(dir, "conversation_summaries.db"),
                "create table conversation_summaries(conversation_id,workspace_uris,status,killed,not_fully_idle,last_modified_time,step_count);" +
                "insert into conversation_summaries values('" + id + "','[\"file:///C:/Orbit\"]','TASK_RUNNING',0,1,datetime('now'),1);");
            Database(Path.Combine(dir, "conversations", id + ".db"), "create table steps(idx,step_type,metadata);" +
                "insert into steps values(1,15,X'0A0208014A080803100A180228055803');");
            var board = new Board();
            var extra = new AdditionalSources(root);
            extra.Collect(board);
            Check(board.Issues == 0 && board.Items.Single().Status == "运行中" &&
                board.Items.Single().Days.Single().Value.Total == 17, "Antigravity SQLite and generation metadata");

            string dsh = ("{'type':'session','version':4,'createdAt':1000,'id':'sample'}\n" +
                "{'type':'assistant/message','time':2000,'data':{'usage':{'inputTokens':2,'outputTokens':1," +
                "'cacheReadTokens':10,'cacheWriteTokens':3,'totalTokens':16}}}\n" +
                "{'type':'turn/end','time':3000,'data':{'reason':{'kind':'completed'}}}").Replace('\'', '"');
            Check(AdditionalSources.Dsh(new StringReader(dsh), "test").Days.Single().Value.Total == 16, "DSH cache totals");
            var folder = Directory.CreateDirectory(Path.Combine(root, ".dsh", "sessions"));
            var exe = Environment.GetEnvironmentVariable("QUOTAFLOW_ZSTD");
            if (String.IsNullOrEmpty(exe)) Console.WriteLine("No QUOTAFLOW_ZSTD configured for compression round trip");
            else
            {
                var path = Path.Combine(folder.FullName, "sample.v4.jsonl");
                File.WriteAllText(path, dsh);
                using (var proc = Process.Start(new ProcessStartInfo(exe, "-q \"" + path + "\" -o \"" + path + ".zstd\"")
                    { UseShellExecute = false, CreateNoWindow = true }))
                {
                    proc.WaitForExit();
                    Check(proc.ExitCode == 0, "compress fixture");
                }
                board = new Board();
                extra.Collect(board);
                Check(board.Issues == 0 && board.Items.Any(s => s.Tool == "DSH" && s.State == "已完成"), "DSH zstd round trip");
            }
        }

        static IEnumerable<TextBlock> Labels(DependencyObject obj)
        {
            if (obj is TextBlock) yield return (TextBlock)obj;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
                foreach (var child in Labels(VisualTreeHelper.GetChild(obj, i))) yield return child;
        }

        static IEnumerable<Border> Buttons(DependencyObject obj)
        {
            if (obj is Border) yield return (Border)obj;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                foreach (var child in Buttons(VisualTreeHelper.GetChild(obj,i))) yield return child;
        }

        static void Tap(Window island, string text)
        {
            island.UpdateLayout();
            var button=Buttons(island).FirstOrDefault(t=>System.Windows.Automation.AutomationProperties.GetName(t)==text);
            if (button==null) throw new Exception("Button not found: "+text);
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Left)
                { RoutedEvent=UIElement.MouseLeftButtonUpEvent, Source=button });
            island.UpdateLayout();
        }

        static void Preview(Window w,string name)
        {
            string path=Environment.GetEnvironmentVariable("QUOTAFLOW_TEST_PREVIEW");
            if (String.IsNullOrEmpty(path)) return;
            w.UpdateLayout();
            var view=w is Island ? (FrameworkElement)w.Content : w;
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*2),(int)Math.Ceiling(view.ActualHeight*2),192,192,PixelFormats.Pbgra32);
            bmp.Render(view);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var f=File.Create(Path.Combine(path,name+".png"))) png.Save(f);
        }

        static void WindowTest(string root)
        {
            var app=new Application();
            var island=new Island {Opacity=0};
            island.TestRestore();
            island.UpdateBoard(Program.Demo());
            island.Open(true); island.Show(); island.UpdateLayout();
            Check(Labels(island).Any(t=>t.Text.Contains("Orbit")), "session cards");
            Preview(island,"cards");
            Tap(island,"Codex");
            Check(!Labels(island).Any(t=>t.Text.Contains("Atlas")), "tool filter");
            Tap(island,"全部");
            Tap(island,"展开详情");
            Check(Labels(island).Any(t=>t.Text=="任务进展"),"card details");
            Preview(island,"details");
            Tap(island,"收起详情");
            Tap(island,"设置");
            var settings=island.TestOptions;
            settings.UpdateLayout();
            Tap(settings,"内容");
            Tap(settings,"隐私模式");island.UpdateLayout();
            Check(!Labels(island).Any(t=>t.Text.Contains("Orbit")), "privacy");
            Tap(settings,"隐私模式");
            foreach(var tab in new[]{"布局","外观","内容","监控","数据源","通用"})
            {
                Tap(settings,tab);
                if(tab=="外观") Preview(settings,"settings");
            }
            settings.Close();
            island.TestSettings.Width=560;
            Tap(island,"Codex");
            Tap(island,"额度");
            Check(Labels(island).Any(t=>t.Text=="76%"),"quota panel");
            Preview(island,"quota");
            Tap(island,"周额度");
            Check(Labels(island).Any(t=>t.Text.Contains("周额度 · 消耗")),"switch quota cycle");
            Tap(island,"统计");
            Preview(island,"stats");
            Tap(island,"30 天");
            Check(Labels(island).Any(t=>t.Text==DateTime.Today.AddDays(-29).ToString("M月d日")),"30 day chart");
            Tap(island,"独立分析窗口");
            var report=island.TestAnalysis;
            report.UpdateLayout();
            foreach(var section in new[]{"用量分析","任务分析","额度分析","缓存分析","总览"})
            {
                Tap(report,section);
                if(section=="缓存分析") Preview(report,"analysis");
            }
            report.Close();
            Tap(island,"任务");
            Tap(island,"收起");
            Preview(island,"compact");
            Check(island.Width>=350 && island.Width<=650,"smart width");
            island.TestSettings.Smart=false; island.TestSettings.Compact=290;island.Tick();island.UpdateLayout();
            Check(island.Width==290,"collapse");
            island.Open(true);
            island.TestSettings.Appearance="浅色";island.TestSettings.Width=420;island.TestSettings.Height=560;
            island.TestLayout();island.UpdateLayout();
            Tap(island,"全部");
            Preview(island,"light");
            island.UpdateBoard(new Board {Indexing=true,Read=3,Files=88});
            Tap(island,"额度");
            Check(Labels(island).Any(t=>t.Text.Contains("3 / 88")),"index progress in quota view");
            Preview(island,"index");
            LiveWindow(island,root);
            island.Close();app.Shutdown();
        }

        static void WaitFor(Func<bool> ready,int limit)
        {
            var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(25)};
            var frame=new System.Windows.Threading.DispatcherFrame();
            var clock=Stopwatch.StartNew();
            timer.Tick+=delegate { if(ready() || clock.ElapsedMilliseconds>=limit) frame.Continue=false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        static string CurrentEvent(string body)
        {
            return ("{'timestamp':'"+DateTime.UtcNow.ToString("o")+"',"+body+"}\n").Replace('\'','"');
        }

        static void LiveWindow(Island island,string root)
        {
            string live=Directory.CreateDirectory(Path.Combine(root,"watch")).FullName;
            var dir=Directory.CreateDirectory(Path.Combine(live,"sessions"));
            string a=Path.Combine(dir.FullName,"rollout-a.jsonl");
            string b=Path.Combine(dir.FullName,"rollout-b.jsonl");
            string start=CurrentEvent("'type':'event_msg','payload':{'type':'task_started'}");
            File.WriteAllText(a,CurrentEvent("'type':'session_meta','payload':{'cwd':'A','id':'a'}")+start);
            File.WriteAllText(b,CurrentEvent("'type':'session_meta','payload':{'cwd':'B','id':'b'}")+start);
            Tap(island,"任务");
            island.TestSettings.Animate=true;
            island.TestScope(null);
            using (var pump=new Pump(island,new Monitor(live,live,Path.Combine(live,"plan.json"))))
            {
                pump.Start();
                WaitFor(()=>island.TestBoard.Items.Count==2 && !island.TestBoard.Indexing,4000);
                Check(island.TestBoard.Items.Count==2 && !island.TestBoard.Indexing,"startup pump delivers live board");
                island.TestScope("A");
                Check(island.TestFocus.Id=="a","project scope");
                island.TestScope(null);
                island.TestSelect(island.TestBoard.Items.Single(s=>s.Id=="a"));
                File.AppendAllText(b,CurrentEvent("'type':'event_msg','payload':{'type':'request_user_input'}"));
                WaitFor(()=>island.TestBoard.Items.Any(s=>s.Status=="待确认"),3500);
                Check(island.TestBoard.Items.Any(s=>s.Status=="待确认") && island.TestFocus.Id=="a","new activity respects selected card");
                File.AppendAllText(a,CurrentEvent("'type':'event_msg','payload':{'type':'task_complete'}"));
                WaitFor(()=>island.TestFocus.Status=="已完成",3500);
                Check(island.TestFocus.Status=="已完成","completion arrives without reopening");
                var grace=Stopwatch.StartNew();
                WaitFor(()=>island.TestFocus.Id=="b",4500);
                Check(island.TestFocus.Id=="b" && grace.ElapsedMilliseconds>=2800,"delayed handoff to approval");
                island.TestClose();
                WaitFor(()=>false,440);
                island.Open(true);
                WaitFor(()=>false,440);
                Check(island.ActualHeight>200 && island.TestFocus.Id=="b","animated expand retains selection");
            }
        }

        static void Startup(string root)
        {
            var large=Directory.CreateDirectory(Path.Combine(root,"large"));
            var dir=large.CreateSubdirectory("sessions");
            string data=Path.Combine(dir.FullName,"rollout-recent.jsonl");
            var longLine=Event("'type':'response_item','payload':{'type':'function_call_output','output':'"+
                new string('x',65536)+"','call_id':'tool'}");
            string quota=Event("'type':'event_msg','payload':{'type':'token_count','rate_limits':"+
                "{'primary':{'used_percent':18,'window_minutes':300,'resets_at':"+DateTimeOffset.Now.AddHours(2).ToUnixTimeSeconds()+"}}}");
            string meta=Event("'type':'session_meta','payload':{'id':'abc','cwd':'Orbit'}");
            using (var file=new StreamWriter(data,false,new UTF8Encoding(false)))
            {
                file.Write(meta);
                for (int i=0;i<2048;i++) file.Write(longLine);
                file.Write(quota);
            }
            File.WriteAllText(Path.Combine(large.FullName,"session_index.jsonl"),"{\"id\":\"abc\",\"thread_name\":\"Example title\"}\n");
            File.WriteAllText(Path.Combine(large.FullName,"history.jsonl"),
                "{\"sessionId\":\"hx\",\"timestamp\":1777777777777,\"project\":\"Orbit\",\"display\":\"omitted\"}\n");
            var source=new Monitor(large.FullName,large.FullName,Path.Combine(root,"unavailable.json"));
            var sw=Stopwatch.StartNew();
            long early=-1;
            Board first=null;
            var full=source.Scan(part=>
            {
                if (first==null && part.Quota("Codex").Any())
                {
                    first=part; early=sw.ElapsedMilliseconds;
                }
            });
            long elapsed=sw.ElapsedMilliseconds;
            Check(first!=null && first.Indexing && first.Read==0 && first.Items.Count==0 &&
                first.Quota("Codex").Single().Left=="82%","early quota precedes session totals");
            Check(full.Issues==0 && full.Items.Single(s=>s.Tool=="Codex").Title=="Example title","local title index");
            Check(full.Items.Single(s=>s.Tool=="Claude Code").State=="仅历史索引","Claude history only");
            File.AppendAllText(data,Event("'type':'event_msg','payload':{'type':'task_complete'}"));
            sw.Restart();
            var delta=source.Scan();
            long updated=sw.ElapsedMilliseconds;
            Check(delta.Items.First(s=>s.Tool=="Codex").State=="已完成" && full.Items.First(s=>s.Tool=="Codex").State!="已完成",
                "incremental scan preserves earlier snapshot");
            Console.WriteLine("Synthetic {0} MiB | quota {1} ms | indexed {2} ms | append {3} ms",
                new FileInfo(data).Length/1048576,early,elapsed,updated);
        }

        static void Metrics()
        {
            var u=new Usage(200000,2200,198500,0).PriceFor("gpt-6.2-astra");
            Check(Math.Abs(u.Cost-.1794)<.00001 && u.Hit=="99.25%","per-request cost and weighted cache");
            Check((u+u).Cost==2*u.Cost && new Usage(300000,0,0).PriceFor("gpt-6.2-astra").Cost==4.8,
                "long-context threshold per response");
            Check(new Usage(100,1,0).PriceFor("unknown").Price=="未定价","unknown model stays unpriced");
            var demo=Program.Demo();
            var q=demo.Quota("Codex").First();
            var f=Forecast.Calculate(demo,"Codex",q,q.Sample);
            Check(f.Hour==18 && f.Half==9 && f.Left==40 && f.Rate==18,"forecast from matched cycle");
            Check(Forecast.Calculate(demo,"Codex",q,q.Sample.AddMinutes(11)).Rate==null,"stale forecast suppressed");
            demo.Indexing=true;
            Check(Forecast.Calculate(demo,"Codex",q,q.Sample).Rate==null,"no forecast during indexing");
            var s=new Reader {Tool="Codex"};
            s.Read(Event("'type':'event_msg','payload':{'type':'task_started','model_context_window':272000}"));
            s.Read(Event("'type':'response_item','payload':{'type':'message','role':'user','content':[{'type':'input_text','text':'private'}]}"));
            s.Read(Event("'type':'response_item','payload':{'type':'reasoning','summary':[{'text':'private'}]}"));
            Check(s.Summary=="" && s.Caption=="" && !s.Events.Any(x=>x.Text.Contains("private")),"no user prompt or reasoning in UI");
            s.Read(Event("'type':'event_msg','payload':{'type':'agent_message','message':'public'}"));
            s.Read(Event("'type':'event_msg','payload':{'type':'plan_updated','plan':[{'status':'completed'},{'status':'in_progress'}]}"));
            Check(s.Summary=="public" && s.Planned==2 && s.Done==1 && s.Capacity==272000,"progress, plan and context");
            string line="{\"output\":\""+new string('x',3000)+"\\\"still ignored\",\"type\":\"event_msg\"}";
            Check(Json.Parse(Json.Project(line,false)).Text("type")=="event_msg" && Json.Project(line,false).Length<80,"skip large escaped output");
        }

        [STAThread]
        public static int Main()
        {
            var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "QuotaFlow-" + Guid.NewGuid()));
            try
            {
                Logs(root.FullName);
                Other(root.FullName);
                Metrics();
                Startup(root.FullName);
                WindowTest(root.FullName);
                Console.WriteLine("{0} checks passed", passed);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { root.Delete(true); }
        }
    }
}
