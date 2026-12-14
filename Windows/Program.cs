using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace QuotaFlow
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool demo=Array.IndexOf(args,"--demo")>=0;
            bool first;
            using (var mutex=new System.Threading.Mutex(true,@"Local\QuotaFlow.Windows"+(demo ? ".Demo" : ""),out first))
            {
                if (!first)
                {
                    MessageBox.Show("余量已经在运行。请从系统托盘退出运行中的版本，再打开此程序。","余量");
                    return;
                }
                var app=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
                var island=new Island(!demo);
                app.MainWindow=island;
                island.InstallTray();
                if (demo)
                {
                    island.Title="余量 · QuotaFlow · 示例";
                    island.Demonstrate(Demo());
                    island.Open(true);
                    var clock=new DispatcherTimer { Interval=TimeSpan.FromSeconds(2) };
                    clock.Tick+=delegate { island.Tick(); };
                    clock.Start();
                }
                else
                {
                    var pump=new Pump(island);
                    island.Rescan=pump.Reset;
                    island.Loaded+=delegate { pump.Start(); };
                    island.Closed+=delegate { pump.Dispose(); };
                }
                app.Run(island);
            }
        }

        // Isolated UI examples never instantiate a local reader or persist preferences.
        public static Board Demo()
        {
            var board=new Board();
            var now=DateTime.Now;
            var states=new[]{"运行中","思考中","待确认"};
            var titles=new[]{"优化界面的滚动体验","核对深色模式下的图标","更新组件的布局规则"};
            var models=new[]{"gpt-6.2-astra","claude-sonnet-5-5","gemini-4-neon"};
            var sources=new[]{"Codex","Claude Code","Antigravity"};
            for(int i=0;i<3;i++)
            {
                var s=new Session {Tool=sources[i],Key=sources[i],Id=sources[i],Title=titles[i],
                    Project=i==0 ? "Orbit" : "Atlas",Model=models[i],Updated=now.AddSeconds(-i)};
                for (int day=13;day>0;day--)
                    s.Record(DateTime.Today.AddDays(-day).AddHours(8+day%9),new Usage(95000+(day*35719%175000),2400,83000-i*3000,0));
                s.Begin(now.AddSeconds(-90+10*i));
                s.Capacity=i==0 ? 272000 : 0; s.Context=i==0 ? 202200 : 0;
                s.Record(now.AddSeconds(-20),new Usage(200000,2200,i==0 ? 198500 : i==1 ? 164000 : 0,0));
                s.LastSpeed=23.5;
                s.Summary="正在验证悬停和收起时的滚动表现";
                s.Log(now.AddSeconds(-10),"更新了任务进展");
                s.Log(now.AddSeconds(-3),i==0 ? "正在验证悬停和收起时的滚动表现" : i==1 ? "思考中" : "等待你的回复",states[i]);
                if (i==0)
                {
                    for (int minute=60;minute>=0;minute-=10)
                    {
                        var q=new Limit { Minutes=300,Used=24-minute*.3,Sample=now.AddMinutes(-minute),Reset=now.AddHours(2) };
                        s.History.Add(q); if (minute==0) s.Limits.Add(q);
                    }
                    var week=new Limit {Minutes=10080,Used=31,Sample=now,Reset=now.AddDays(2).AddHours(3)};
                    s.Limits.Add(week);s.History.Add(week);
                }
                board.Items.Add(s);
            }
            return board;
        }
    }

    class Pump : IDisposable
    {
        readonly Island island;
        readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};
        readonly DispatcherTimer batch=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(20)};
        readonly List<FileSystemWatcher> watchers=new List<FileSystemWatcher>();
        Monitor monitor;
        bool busy,dirty,disposed,reset;
        int queued;

        public Pump(Island owner, Monitor source=null)
        {
            island=owner; monitor=source ?? Monitor.Local();
            timer.Tick+=delegate { if (!busy) Refresh(); };
            batch.Tick+=delegate {batch.Stop(); Refresh();};
        }

        public void Start()
        {
            AddWatchers();
            timer.Start(); Refresh();
        }

        void AddWatchers()
        {
            foreach (var path in monitor.Roots.Where(Directory.Exists))
            {
                if (watchers.Any(w=>w.Path==path)) continue;
                try
                {
                    var watcher=new FileSystemWatcher(path,"*.jsonl") {IncludeSubdirectories=true,
                        NotifyFilter=NotifyFilters.Size|NotifyFilters.FileName|NotifyFilters.LastWrite};
                    watcher.Changed+=OnWrite;watcher.Created+=OnWrite;watcher.Deleted+=OnWrite;watcher.Renamed+=OnWrite;
                    watcher.EnableRaisingEvents=true;
                    watchers.Add(watcher);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        void OnWrite(object sender,FileSystemEventArgs e)
        {
            if (disposed || System.Threading.Interlocked.Exchange(ref queued,1)!=0) return;
            island.Dispatcher.BeginInvoke(new Action(delegate
            {
                System.Threading.Interlocked.Exchange(ref queued,0);
                if (!disposed && !batch.IsEnabled) batch.Start();
            }));
        }

        public void Reset() {reset=true; Refresh();}

        void Refresh()
        {
            if (disposed) return;
            if (busy) {dirty=true;return;}
            if (reset) {monitor=Monitor.Local(); AddWatchers(); reset=false;}
            busy=true;
            monitor.ShowOutput=island.OutputEnabled;
            // Queue both partial and final snapshots on the same dispatcher in order.
            // The first scan may start before WPF installs a synchronization context.
            var dispatcher=island.Dispatcher;
            Task.Run(delegate
            {
                Board value;
                try
                {
                    value=monitor.Scan(part=>
                    {
                        if (!dispatcher.HasShutdownStarted)
                            dispatcher.BeginInvoke(new Action(delegate { if (!disposed && !reset) island.UpdateBoard(part); }));
                    });
                }
                catch (Exception) { value=new Board {Issues=1}; }
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.BeginInvoke(new Action(delegate
                    {
                        busy=false;
                        if (disposed) return;
                        if (!reset) island.UpdateBoard(value);
                        if (dirty) {dirty=false; batch.Start();}
                    }));
            });
        }

        public void Dispose()
        {
            disposed=true;
            timer.Stop(); batch.Stop();
            foreach (var w in watchers) w.Dispose();
        }
    }
}
