using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace QuotaFlow
{
    partial class Island : Window
    {
        static readonly string[] Tools = { "全部", "Codex", "Claude Code", "Antigravity", "DSH" };
        static readonly string[] Pages = { "任务", "额度", "统计" };
        readonly Forms.NotifyIcon tray=new Forms.NotifyIcon();
        readonly DispatcherTimer hover=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(240) };
        readonly DispatcherTimer leave=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(380) };
        readonly DispatcherTimer handoff=new DispatcherTimer { Interval=TimeSpan.FromSeconds(3) };
        readonly Dictionary<string,int> ids=new Dictionary<string,int>();
        readonly HashSet<string> stars=new HashSet<string>();
        readonly bool persist;
        Settings cfg;
        Board board=new Board { Indexing=true };
        string tool, project, selected, detail, page="任务", statsKey, handoffKey, notice="";
        DateTime noticeEnd, pulse, lastHover, lastTool, lastPaint, lastAux;
        bool expanded,pinned,menuOpen,all,dragging,restoring=true,manual;
        ScrollViewer scroll;
        Session focus;
        List<Session> scope=new List<Session>(), roots=new List<Session>();
        Window options, analysis, desktop;
        public Action Rescan = delegate {};
        public bool OutputEnabled { get { return cfg.Output && !cfg.Privacy; } }

        public Island(bool local=false)
        {
            persist=local;
            cfg=local ? Settings.Load() : new Settings();
            tool=Tools.Contains(cfg.Tool) ? cfg.Tool : "全部";
            Title="余量 · QuotaFlow";
            WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.NoResize;
            AllowsTransparency=true;
            Background=Brushes.Transparent;
            SizeToContent=SizeToContent.Height;
            ShowInTaskbar=ShowActivated=false;
            Topmost=true;
            FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft YaHei");
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Ideal);
            UseLayoutRounding=true;
            hover.Tick+=delegate
            {
                hover.Stop();
                if (!dragging && !expanded && IsMouseOver && cfg.Hover && Mouse.GetPosition(this).Y<38) Open(false);
            };
            MouseMove+=delegate
            {
                leave.Stop();
                if (!expanded && !dragging && cfg.Hover && !hover.IsEnabled && Mouse.GetPosition(this).Y<38 &&
                    DateTime.Now>lastHover) hover.Start();
            };
            MouseLeave+=delegate { hover.Stop(); leave.Start(); };
            leave.Tick+=delegate
            {
                leave.Stop();
                if (expanded && !IsMouseOver && !pinned && !menuOpen && !dragging) ClosePanel();
            };
            handoff.Tick+=delegate
            {
                handoff.Stop();
                if (!cfg.Next || selected!=handoffKey || focus==null || focus.Live) return;
                var next=Rank(roots.Where(x=>x.Live)).FirstOrDefault();
                if (next!=null) { Select(next,false); manual=false; Draw(); }
            };
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e) { if (e.Key==Key.Escape) ClosePanel(); };
            Closed+=delegate
            {
                leave.Stop(); hover.Stop(); handoff.Stop();
                if (desktop!=null) desktop.Close();
                if (analysis!=null) analysis.Close();
                if (options!=null) options.Close();
                tray.Visible=false; tray.Dispose();
            };
            Loaded+=delegate { Draw(); UpdateDesktop(); };
            Draw();
        }

        public void InstallTray()
        {
            var menu=new Forms.ContextMenuStrip();
            menu.Items.Add("展开浮岛",null,delegate { Open(true); });
            menu.Items.Add("用量统计",null,delegate { ShowAnalysis(); });
            var privacy=menu.Items.Add("隐私模式",null,delegate { cfg.Privacy=!cfg.Privacy; Apply(); if (cfg.Output) Rescan(); });
            menu.Opening+=delegate { privacy.Text=cfg.Privacy ? "关闭隐私模式" : "开启隐私模式"; };
            menu.Items.Add("设置",null,delegate { ShowSettings(); });
            menu.Items.Add("收起",null,delegate { ClosePanel(); });
            menu.Items.Add("退出余量",null,delegate { Close(); });
            tray.ContextMenuStrip=menu;
            tray.Text="余量 · QuotaFlow";
            tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
            tray.MouseClick+=delegate(object sender,Forms.MouseEventArgs e)
            {
                if (e.Button==Forms.MouseButtons.Left) Open(true);
            };
            tray.Visible=true;
        }

        void Save()
        {
            cfg.Tool=tool;
            if (!restoring)
            {
                cfg.ProjectHash=Settings.Hash(project);
                cfg.SessionHash=Settings.Hash(selected);
            }
            if (persist && !cfg.Save()) Notice("未能保存本地偏好");
        }

        void Notice(string message) { notice=message; noticeEnd=DateTime.Now.AddSeconds(4); }

        IEnumerable<Session> Rank(IEnumerable<Session> rows)
        {
            return rows.OrderByDescending(s=>s.Status=="待确认").ThenByDescending(s=>s.Live)
                .ThenByDescending(s=>stars.Contains(s.Key)).ThenByDescending(s=>s.Updated);
        }

        IEnumerable<Session> MainSessions()
        {
            var parents=new HashSet<string>(board.Items.Where(s=>s.Parent=="" && s.Id!="").Select(s=>s.Tool+s.Id));
            return board.Items.Where(s=>s.Parent=="" || !parents.Contains(s.Tool+s.Parent));
        }

        void Filter()
        {
            if (restoring)
            {
                if (cfg.ProjectHash!="") project=board.Items.Select(s=>s.Project).Distinct().FirstOrDefault(p=>Settings.Hash(p)==cfg.ProjectHash);
                if (cfg.SessionHash!="")
                {
                    var restored=board.Items.FirstOrDefault(s=>Settings.Hash(s.Key)==cfg.SessionHash);
                    if (restored!=null) { selected=restored.Key; manual=true; }
                }
                if (!board.Indexing) restoring=false;
                else if (cfg.ProjectHash!="" && project==null)
                {
                    roots.Clear(); scope.Clear(); focus=null; return;
                }
            }
            if (!board.Indexing && board.Issues==0 && project!=null && !board.Items.Any(s=>s.Project==project)) project=null;
            scope=board.Items.Where(s=>(tool=="全部" || tool==s.Tool) && (project==null || s.Project==project)).ToList();
            roots=Rank(MainSessions().Where(s=>(tool=="全部" || tool==s.Tool) && (project==null || s.Project==project))).ToList();
            var previous=focus;
            focus=roots.FirstOrDefault(s=>s.Key==selected);
            if (focus==null || (!manual && !focus.Live && !handoff.IsEnabled && (previous==null || !previous.Live)))
                focus=roots.FirstOrDefault();
            if (focus==null) return;
            selected=focus.Key;
            if (previous==null || previous.Key!=selected) return;
            if (focus.Live && !previous.Live) { handoff.Stop(); noticeEnd=DateTime.MinValue; }
            if (focus.Status!=previous.Status && previous.Live)
            {
                pulse=DateTime.Now;
                if (cfg.Alerts && (!focus.Live || focus.Status=="待确认")) Notice(focus.Status=="待确认" ? "请在 "+focus.Tool+" 中回复" : "任务"+focus.Status);
                if (!focus.Live && cfg.Next)
                {
                    manual=true; handoffKey=selected;
                    handoff.Stop(); handoff.Start();
                }
            }
        }

        public void UpdateBoard(Board value)
        {
            if (cfg.Alerts && !board.Indexing && !value.Indexing)
                foreach (var t in Tools.Skip(1).Where(t=>tool=="全部" || tool==t))
                    foreach (var window in value.Quota(t).Where(x=>!x.Expired))
                    {
                        var prior=board.Quota(t).FirstOrDefault(x=>x.Minutes==window.Minutes);
                        if (prior==null || prior.Sample>=window.Sample) continue;
                        if (window.Used>=90 && prior.Used<90) Notice(t+" "+window.Label+"剩余 "+window.Left);
                        if (window.Used<90 && prior.Used>=90) Notice(t+" "+window.Label+"已恢复");
                    }
            bool same=board.Issues==value.Issues && board.Files==value.Files && board.MissingZstd==value.MissingZstd &&
                !value.Indexing && !board.Indexing && board.Items.SequenceEqual(value.Items) &&
                board.Claude.Select(x=>x.Sample).SequenceEqual(value.Claude.Select(x=>x.Sample));
            board=value;
            Filter();
            if (menuOpen || dragging || motionEnd>DateTime.Now || Mouse.LeftButton==MouseButtonState.Pressed && IsMouseOver)
            {
                lastPaint=lastAux=DateTime.MinValue;
                return;
            }
            var now=DateTime.Now;
            if (!same || now.Minute!=lastPaint.Minute || lastPaint.Date!=now.Date || (noticeEnd>lastPaint && noticeEnd<=now) ||
                (expanded && page=="任务" && roots.Any(s=>s.Live)) || (!expanded && focus!=null && (focus.Live || (now-focus.Updated).TotalSeconds<18)) ||
                (page=="统计" && (now-lastPaint).TotalSeconds>5)) Draw();
            if (!same || (now-lastAux).TotalSeconds>=5)
            {
                lastAux=now;
                UpdateDesktop(); RefreshAnalysis(); RefreshDiagnostics();
            }
        }

        void ChangeScope(string source,string folder)
        {
            handoff.Stop(); restoring=false;
            tool=source; project=folder; all=false; detail=statsKey=null;
            manual=false; scroll=null; selected=null; focus=null; slots.Clear(); order.Clear(); picked=null;
            Filter(); Save(); Draw(); RefreshAnalysis();
        }

        void Select(Session s,bool open)
        {
            handoff.Stop();
            manual=true; restoring=false; selected=s.Key; focus=s;
            detail=open ? s.Key : null; history=false; full=false; detailPage="进展"; follow=true;
            Save();
        }

        public void Demonstrate(Board value)
        {
            if (persist) return;
            manual=true; selected="Codex";
            UpdateBoard(value);
        }

        public void Tick() { if (!menuOpen && !dragging) Draw(); }

        public void Open(bool pin)
        {
            bool change=!expanded;
            expanded=true; pinned=pin;
            Draw(change);
        }

        void ClosePanel()
        {
            expanded=pinned=false; hover.Stop();
            lastHover=DateTime.Now.AddMilliseconds(650);
            Draw(true);
        }

        Rect WorkArea()
        {
            var screen=Forms.Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==cfg.Screen);
            if (screen==null) return SystemParameters.WorkArea;
            var area=screen.WorkingArea;
            var source=PresentationSource.FromVisual(this);
            var matrix=source==null ? Matrix.Identity : source.CompositionTarget.TransformFromDevice;
            return new Rect(matrix.Transform(new Point(area.Left,area.Top)),matrix.Transform(new Point(area.Right,area.Bottom)));
        }

        static Usage Sum(IEnumerable<Session> rows,DateTime from,DateTime to)
        {
            return Usage.Sum(rows.Select(s=>s.Between(from,to)));
        }

        string Id(string key)
        {
            if (!ids.ContainsKey(key)) ids.Add(key,ids.Count+1);
            return ids[key].ToString("00");
        }

        string Project(string path)
        {
            if (path==null) return "全部项目";
            if (cfg.Privacy || !cfg.Project) return "项目 "+Id(path);
            if (path=="") return "未标注项目";
            var parts=path.TrimEnd('\\','/').Split('\\','/');
            var name=parts.Last();
            if (parts.Length>1 && board.Items.Any(s=>s.Project!=path && s.Project.TrimEnd('\\','/').Split('\\','/').Last()==name))
                name=parts[parts.Length-2]+"/"+name;
            return Reader.Clean(name,80);
        }

        void Projects(Border anchor)
        {
            var menu=Menu(anchor);
            var sessions=MainSessions().ToList();
            var projects=sessions.Select(s=>s.Project).Distinct().OrderByDescending(p=>sessions.Any(s=>s.Project==p && s.Live))
                .ThenBy(p=>Project(p));
            foreach (var path in new string[] {null}.Concat(projects))
            {
                var matches=sessions.Where(s=>path==null || s.Project==path);
                string title=(path==project ? "✓   " : "     ")+Project(path);
                var label=Pair(Label(title,path==project ? Mint : TextColor,13,true),
                    Gap(Label(matches.Count().ToString(),Muted,12),18));
                label.Width=250;
                var item=new MenuItem { Header=label, Padding=new Thickness(6,7,6,7) };
                item.Click+=delegate { ChangeScope(tool,path); };
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }

        ContextMenu Menu(FrameworkElement anchor)
        {
            menuOpen=true;
            var menu=new ContextMenu { PlacementTarget=anchor, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
                Background=Ink(light ? "#F0F6FC" : "#20232A"),Foreground=Ink(TextColor),BorderBrush=Ink(Alpha(TextColor,.25)),MaxHeight=308 };
            menu.Closed+=delegate { menuOpen=false; leave.Start(); RefreshAnalysis(); };
            return menu;
        }

        Border Sources(bool wide=false)
        {
            var width=wide ? 800 : Width;
            return Strip(Row(Tools.Select(t=>
            {
                bool on=t==tool;
                string name=t=="Claude Code" && width<600 ? "Claude" : t;
                var label=Line(Mark(t,width>=480 ? 18 : 15));
                if (t=="全部" || width>459 || on)
                    label.Children.Add(Gap(Label(name,on ? Brand(t) : TextColor,width<480 ? 11 : 12,true),4));
                if (!wide && width>=600 && page=="任务")
                    label.Children.Add(Gap(Label(rootsCount(t).ToString(),Muted,10),4));
                label.HorizontalAlignment=HorizontalAlignment.Center;
                var fit=new Viewbox { Child=label,StretchDirection=StretchDirection.DownOnly,Margin=new Thickness(3,0,3,0) };
                var button=Segment(fit,on,t,delegate { ChangeScope(t,project); });
                button.ToolTip=name+" · "+rootsCount(t)+" 个主会话";
                return button;
            }).ToArray()));
        }

        int rootsCount(string t)
        {
            return MainSessions().Count(s=>(t=="全部" || s.Tool==t) && (project==null || s.Project==project));
        }

        Border ProjectButton()
        {
            var name=Label(Project(project),TextColor,14,true);
            name.MaxWidth=Math.Max(80,Width-230);
            var button=Box(Line(MarkFolder(),Gap(name,7,0,7),Glyph("下",9,Muted)),"#00000000",12,2);
            button.HorizontalAlignment=HorizontalAlignment.Left;
            Click(button,delegate { Projects(button); },"切换项目");
            return button;
        }

        static FrameworkElement MarkFolder() { return Glyph("项目",15,Mint); }

        UIElement Header()
        {
            var row=Pair(ProjectButton(),Line(Circle("设置",ShowSettings),
                Gap(Circle(pinned ? "取消固定" : "固定",delegate { pinned=!pinned; Draw(); },pinned),6,0,6),
                Circle("收起",ClosePanel)));
            row.Height=45;
            return row;
        }

        UIElement Navigation()
        {
            var bar=Row(Pages.Select(p=>
            {
                var label=Line(Glyph(p,15,TextColor),Gap(Label(p,TextColor,13,true),8));
                label.HorizontalAlignment=HorizontalAlignment.Center;
                return Segment(label,p==page,p,delegate { page=p; scroll=null; Draw(); },true);
            }).ToArray());
            return Gap(Strip(bar,true),0,12,0,12);
        }

        FrameworkElement Grip(int side)
        {
            var line=Box(null,Alpha(TextColor,.42),3,0);
            line.Width=3.5; line.Height=expanded ? 36 : 14;
            var hit=Box(line,"#00000000",0,0);
            hit.Width=13; hit.Height=expanded ? 72 : 37;
            hit.VerticalAlignment=VerticalAlignment.Center;
            hit.HorizontalAlignment=side<0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            hit.Margin=new Thickness(cfg.Pill ? 0 : 9,0,cfg.Pill ? 0 : 9,0);
            hit.Cursor=Cursors.SizeWE; hit.ToolTip="拖动调宽 · 双击恢复默认";
            hit.MouseEnter+=delegate { line.Background=Ink(TextColor); };
            hit.MouseLeave+=delegate { line.Background=Ink(Alpha(TextColor,.42)); };
            hit.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e)
            {
                e.Handled=true;
                if (e.ClickCount==2)
                {
                    if (expanded) cfg.Width=560;
                    else { cfg.Smart=true; cfg.Compact=550; }
                    Save(); Draw(); return;
                }
                dragging=true; CaptureMouse(); hover.Stop();
            };
            return hit;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            var w=Math.Round(Math.Abs(e.GetPosition(this).X-Width/2)*2+(cfg.Pill ? 13 : 31));
            if (expanded) cfg.Width=Math.Max(420,Math.Min(1000,w));
            else { cfg.Smart=false; cfg.Compact=Math.Max(280,Math.Min(900,w)); }
            Draw();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (dragging)
            {
                dragging=false; ReleaseMouseCapture(); Save(); lastHover=DateTime.Now.AddMilliseconds(650);
                e.Handled=true;
            }
            base.OnMouseLeftButtonUp(e);
        }

        Brush Surface()
        {
            if (light) return Gradient(42,"#F8F1F6FF","#E6CFDFEF","#F2E3EEFB");
            double a=cfg.Appearance=="透明玻璃" && !SystemParameters.HighContrast ? 1-.105*cfg.Clarity : 1;
            return Gradient(44,Alpha("#34373C",a),Alpha("#16191F",a),Alpha("#191C22",a),Alpha("#2E3138",a));
        }

        void Draw(bool animate=false)
        {
            lastPaint=DateTime.Now;
            Point? origin=null;
            double oldDiameter=0, oldWidth=ActualWidth, oldHeight=ActualHeight;
            if (animate && cfg.Motion && activeOrb!=null && activeOrb.IsLoaded)
            {
                oldDiameter=activeOrb.Width;
                var center=activeOrb.TranslatePoint(new Point(oldDiameter/2,oldDiameter/2),this);
                origin=new Point(center.X-oldWidth/2,center.Y);
            }
            activeOrb=null;
            light=cfg.Appearance=="浅色" || cfg.Appearance=="跟随系统" && (int)Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)!=0;
            var area=WorkArea();
            Width=Math.Min(area.Width,expanded ? cfg.Width : CompactWidth());
            Left=Math.Round(area.Left+(area.Width-Width)/2);
            Top=area.Top+(cfg.Pill ? 7 : 0);
            var panel=new Grid();
            var body=new StackPanel();
            var shell=Box(body,Plate,cfg.Radius,0);
            shell.Background=Brushes.Transparent;
            shell.Margin=new Thickness(cfg.Pill ? 0 : 9,0,cfg.Pill ? 0 : 9,0);
            shell.Padding=new Thickness(expanded ? 13 : 15,0,expanded ? 13 : 15,0);
            double radius=expanded ? cfg.Radius : 17;
            shell.CornerRadius=cfg.Pill ? new CornerRadius(radius) : new CornerRadius(0,0,radius,radius);
            shell.BorderThickness=new Thickness(1,0,1,1);
            string edge=focus!=null && focus.Live ? Stage(focus.Status,light) : TextColor;
            shell.BorderBrush=Brushes.Transparent;
            var surface=new SurfaceShape {Radius=radius,Pill=cfg.Pill,Fill=Surface(),
                Rim=Gradient(40,Alpha(TextColor,cfg.Edge),Alpha(edge,cfg.Edge*.32),Alpha(TextColor,cfg.Edge*.64),Alpha(edge,cfg.Edge*.6))};
            panel.Children.Add(surface);
            panel.Children.Add(shell);
            panel.Children.Add(Grip(-1)); panel.Children.Add(Grip(1));
            if (expanded)
            {
                body.Children.Add(Header());
                body.Children.Add(Gap(Sources(),0,0,0,8));
                var list=new StackPanel { Margin=new Thickness(1) };
                if (board.Indexing)
                {
                    string caption=board.Files==0 ? "正在读取本机会话" : "正在汇总本机记录    "+board.Read+" / "+board.Files;
                    list.Children.Add(Gap(Pair(Label(caption,Mint,11,true),Label("后台索引",Muted,11)),6,1,6,5));
                    list.Children.Add(Gap(Bar((double)board.Read/Math.Max(1,board.Files),Mint,3),6,0,6,10));
                }
                else if (noticeEnd>DateTime.Now) list.Children.Add(Gap(Label(notice,Mint,12,true),6,0,0,8));
                if (board.Issues>0 && (tool=="全部" || board.HasIssue(tool)))
                    list.Children.Add(Gap(Link("部分记录未能读取  ·  查看数据源",delegate { ShowSettingsAt("数据源"); },Amber),6,0,0,8));
                if (board.MissingZstd && (tool=="全部" || tool=="DSH"))
                    list.Children.Add(Gap(Label("DSH 需要 zstd.exe，请放在应用同目录。",Amber,11),6,0,0,8));
                if (page=="任务") Tasks(list);
                else if (page=="额度") Quotas(list);
                else Statistics(list,false);
                var offset=scroll==null ? 0 : scroll.VerticalOffset;
                scroll=new ScrollViewer {Content=list, MaxHeight=Math.Max(110,Math.Min(cfg.Height,area.Height-10)-153),
                    VerticalScrollBarVisibility=ScrollBarVisibility.Hidden,PanningMode=PanningMode.VerticalOnly };
                scroll.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e)
                {
                    if (history && detail!=null && e.Delta>0) follow=false;
                };
                body.Children.Add(scroll);
                scroll.ScrollToVerticalOffset(offset);
                body.Children.Add(Navigation());
                Content=panel;
            }
            else
            {
                shell.Height=37;
                body.Children.Add(Compact());
                Click(shell,delegate { Open(true); },"点击展开并固定 · 拖动左右边缘调宽");
                var stack=Stack(panel);
                if (cfg.Badge) stack.Children.Add(Gap(Badge(),0,6));
                Content=stack;
            }
            if (animate && cfg.Motion) Transition(panel,oldWidth,oldHeight,origin,oldDiameter);
            if (focus!=null && focus.LastTool>lastTool && cfg.Motion)
            {
                lastTool=focus.LastTool;
                if ((DateTime.Now-lastTool).TotalSeconds<2)
                {
                    var glow=new System.Windows.Media.Effects.DropShadowEffect {ShadowDepth=0,Color=Ink(Mint).Color,BlurRadius=13};
                    surface.Effect=glow;
                    glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,
                        new DoubleAnimation(.95,0,TimeSpan.FromMilliseconds(250)));
                }
            }
        }
    }
}
