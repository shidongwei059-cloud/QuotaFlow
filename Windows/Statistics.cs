using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QuotaFlow
{
    partial class Island
    {
        int range=7;
        DateTime? picked;
        DateTime from=DateTime.Today.AddDays(-6), through=DateTime.Today;
        string section="总览", trend="用量", group="项目";
        bool costs, byPrice, showRanks;
        ScrollViewer report;
        static readonly string[] Sections={"总览","用量分析","缓存分析","额度分析","任务分析"};

        void ShowAnalysis()
        {
            if (analysis!=null) { analysis.Activate(); return; }
            analysis=Auxiliary("余量 · 用量统计",860,780);
            analysis.MinWidth=660;
            report=new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            analysis.Content=report;
            analysis.Closed+=delegate { analysis=null; report=null; };
            RefreshAnalysis();
            analysis.Show();
        }

        void RefreshAnalysis()
        {
            if (analysis==null || report==null || menuOpen) return;
            analysis.Background=Surface();
            var view=Gap(Stack(),20,14,20,18);
            var folder=ProjectButton();
            folder.MaxWidth=184;
            view.Children.Add(Prefix(Gap(folder,0,0,14),Sources(true)));
            view.Children.Add(Gap(Strip(Row(Sections.Select(t=>Segment(new TextBlock { Text=t, FontSize=13,FontWeight=FontWeights.Bold,Foreground=Ink(TextColor),TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center },t==section,t,delegate
            {
                section=t; picked=null; trend=section=="缓存分析" ? "缓存率" : "用量"; group=section=="任务分析" ? "会话" : "项目";
                report.ScrollToTop(); RefreshAnalysis();
            },true)).ToArray()),true),0,12,0,12));
            if (section=="额度分析") Quotas(view,true); else Statistics(view,true);
            double offset=report.VerticalOffset;
            report.Content=view;
            report.ScrollToVerticalOffset(offset);
        }

        void RedrawStats() { Draw(); RefreshAnalysis(); }

        DateTime Start(List<Session> sessions)
        {
            var today=DateTime.Today;
            switch(range)
            {
                case -3: return today.AddDays(-((int)today.DayOfWeek+6)%7);
                case -2: return today.AddDays(1-today.Day);
                case -1: return from;
                case 0: return sessions.SelectMany(s=>s.Days.Keys).DefaultIfEmpty(today).Min();
                default: return today.AddDays(1-range);
            }
        }

        void Dates(Border anchor)
        {
            var menu=Menu(anchor);
            foreach (int n in new[]{-3,-2,90,0,-1})
            {
                var item=new MenuItem { Header=n==-3 ? "本周" : n==-2 ? "本月" : n==90 ? "近 90 天" : n==0 ? "累计" : "自定义" };
                item.Click+=delegate { range=n; picked=null; RedrawStats(); };
                menu.Items.Add(item);
            }
            menu.Closed+=delegate { RefreshAnalysis(); };
            menu.IsOpen=true;
        }

        void Statistics(StackPanel list,bool wide)
        {
            string part=wide ? section : "总览";
            var sessions=scope.Where(s=>statsKey==null || s.Key==statsKey).ToList();
            DateTime start=Start(sessions), last=range==-1 ? through : DateTime.Today;
            DateTime a=picked ?? start, b=(picked ?? last).AddDays(1);
            var u=Sum(sessions,a,b);
            var controls=Line();
            foreach (int days in new[]{1,7,30})
            {
                var button=Chip(days==1 ? "今天" : days+" 天",range==days,delegate {range=days;picked=null;RedrawStats();});
                button.MinWidth=43;
                controls.Children.Add(Gap(button,4));
            }
            var more=Box(Label("•••",TextColor,12,true),"#00000000",14,5);
            controls.Children.Add(Gap(Click(more,delegate {Dates(more);},"更多日期"),5));
            if (!wide) controls.Children.Add(Gap(Click(Stroke(Box(Label("⤢",TextColor,16,true),Alpha(TextColor,.08),14,5),Alpha(TextColor,.18)),ShowAnalysis,"独立分析窗口"),3));
            var card=Stack(Pair(Label(Project(project),TextColor,14,true),controls));
            if (range==-1)
            {
                var left=new DatePicker {SelectedDate=from,DisplayDateEnd=DateTime.Today,Width=134};
                var right=new DatePicker {SelectedDate=through,DisplayDateEnd=DateTime.Today,Width=134};
                card.Children.Add(Gap(Line(left,Gap(Label("至"),7,0,7),right,Gap(Link("应用",delegate
                {
                    if (left.SelectedDate.HasValue && right.SelectedDate.HasValue)
                    {
                        from=left.SelectedDate.Value.Date; through=right.SelectedDate.Value.Date;
                        if (from>through) { var tmp=from; from=through; through=tmp; }
                        picked=null; RedrawStats();
                    }
                }),7)),0,8));
            }
            string dates=a.ToString("yyyy 年 M 月 d 日")+(b>a.AddDays(1) ? " – "+b.AddDays(-1).ToString("yyyy 年 M 月 d 日") : "");
            card.Children.Add(Gap(Pair(Label(dates,Muted,10.5),Label(tool=="全部" ? "全部工具" : tool,Muted,11)),0,10));
            if (statsKey!=null && sessions.Any())
                card.Children.Add(Gap(Link(SessionName(sessions[0])+"  ×",delegate {statsKey=null;RedrawStats();}),0,8));
            double size=wide ? 28 : Width<460 ? 21 : 24;
            var figures=new List<UIElement> { Figure("总 Token",u.Total>0 ? Amount(u.Total) : "—",TextColor,size),
                Figure("缓存命中率",u.Hit,Mint,size) };
            if (!cfg.Privacy) figures.Add(Figure("API 等值 · 非账单",u.Price,Violet,size));
            card.Children.Add(Gap(Row(figures.ToArray()),0,12));
            if (last>start && part!="任务分析") Trend(card,sessions,start,last,wide);
            if (!wide || part=="用量分析" || part=="缓存分析") Composition(card,u,wide);
            list.Children.Add(Tile(card,15));
            if (part=="总览")
            {
                var recent=Usage.Sum(sessions.SelectMany(s=>s.Requests).Where(r=>r.Date>=DateTime.Now.AddMinutes(-5) && r.Date<=DateTime.Now).Select(r=>r.Value));
                var speed=Stack(Pair(Label("实时消耗",TextColor,14,true),Label("近 5 分钟 · 含空闲时间",Muted,11)));
                if (recent.Total>0)
                {
                    var rates=new List<UIElement> {Figure("输入 / 分钟",Amount(recent.Input/5.0),Mint),Figure("输出 / 分钟",Amount(recent.Output/5.0),Violet)};
                    if (!cfg.Privacy) rates.Add(Figure("API 等值 / 小时",recent.Priced==0 ? "—" : (recent.Priced<recent.Total ? "≥" : "≈")+Usage.USD(recent.Cost*12)));
                    speed.Children.Add(Gap(Row(rates.ToArray()),0,10));
                    speed.Children.Add(Gap(Label("缓存命中 "+recent.Hit+"   ·   "+recent.Total.ToString("N0")+" Token",Muted,11),0,8));
                }
                else speed.Children.Add(Gap(Label(board.Indexing ? "正在汇总本机记录" : "近 5 分钟暂无用量记录",Muted,12),0,9));
                list.Children.Add(Gap(Tile(speed),0,12));
            }
            if (part=="缓存分析")
            {
                var today=Sum(sessions,DateTime.Today,DateTime.Today.AddDays(1));
                var yesterday=Sum(sessions,DateTime.Today.AddDays(-1),DateTime.Today);
                list.Children.Add(Gap(Tile(Stack(Label("缓存效率",TextColor,15,true),Gap(Row(
                    Figure("所选区间",u.Hit,Mint),Figure("今日命中率",today.Hit),Figure("昨日命中率",yesterday.Hit),
                    Figure("有效样本未命中",Amount(u.Measured-u.Cached))),0,10))),0,12));
            }
            if (part=="用量分析") Hours(list,sessions,a,b);
            if (cfg.Privacy) return;
            if (part=="总览" || part=="任务分析") Outcomes(list,sessions,a,b);
            Rankings(list,sessions,a,b);
            if (part=="用量分析") Heatmap(list,sessions);
        }

        void Trend(StackPanel card,List<Session> sessions,DateTime start,DateTime last,bool wide)
        {
            var tabs=Line();
            foreach (var t in new[]{"用量","等值费用","缓存率"})
            {
                if (cfg.Privacy && t=="等值费用") continue;
                tabs.Children.Add(Gap(Chip(t,trend==t,delegate {trend=t;RedrawStats();}),4));
            }
            card.Children.Add(Gap(Pair(Label("每日趋势",TextColor,13,true),tabs),0,12));
            var days=sessions.SelectMany(s=>s.Days).Where(d=>d.Key>=start && d.Key<=last)
                .GroupBy(d=>d.Key).ToDictionary(g=>g.Key,g=>Usage.Sum(g.Select(d=>d.Value)));
            int length=(last-start).Days+1;
            double max=trend=="缓存率" ? 1 : days.Values.Select(Value).DefaultIfEmpty(0).Max();
            if (max<=0) max=1;
            var plot=new System.Windows.Controls.Primitives.UniformGrid {Rows=1};
            int height=wide ? 108 : 58;
            // Preserve every day in long ranges and allow horizontal scrolling.
            for (int i=0;i<length;i++)
            {
                var date=start.AddDays(i);
                Usage v;
                days.TryGetValue(date,out v);
                double n=Value(v);
                var bar=PlotBar(n/max,trend=="等值费用" ? Violet : Mint,height, picked==date, length>=30);
                var item=Stack(bar);
                if (length<=10 || length<=31 && wide)
                {
                    var day=Label(date.Day+(length<=10 ? "日" : ""),Muted,10);
                    day.TextAlignment=TextAlignment.Center;
                    item.Children.Add(Gap(day,0,2));
                }
                var hit=Click(Box(item,"#00000000",4,0),delegate
                {
                    picked=picked==date ? (DateTime?)null : date; RedrawStats();
                },date.ToString("MM/dd")+" · "+v.Total.ToString("N0")+" tok · "+v.Hit+(cfg.Privacy ? "" : " · "+v.Price));
                plot.Children.Add(hit);
            }
            var chart=new ScrollViewer {Content=plot,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
            plot.MinWidth=length*5;
            card.Children.Add(Gap(chart,0,8));
            var hint=Label(picked.HasValue ? "再次点选返回区间" : "灰点表示无记录",Soft,10.5);
            hint.TextAlignment=TextAlignment.Center;
            card.Children.Add(Gap(Prefix(Gap(Label(start.ToString("M月d日"),Muted,10.5),0,0,4),
                Pair(hint,Label(last.ToString("M月d日"),Muted,10.5))),0,6));
        }

        double Value(Usage u)
        {
            if (trend=="缓存率") return u.Measured>0 ? (double)u.Cached/u.Measured : 0;
            return trend=="等值费用" && !cfg.Privacy ? u.Cost : u.Total;
        }

        static Grid PlotBar(double ratio,string color,double height,bool selected,bool narrow)
        {
            var slot=new Grid {Height=height,MaxWidth=75};
            var bar=Box(null,Alpha(TextColor,.19),narrow ? 2 : 5,0);
            bar.Height=Math.Max(3,ratio*height);
            if (ratio>0) bar.Background=Gradient(88,Alpha(color,.67),color);
            else bar.Width=3;
            if (selected) Stroke(bar,TextColor,1.5);
            bar.VerticalAlignment=VerticalAlignment.Bottom;
            slot.Children.Add(Gap(bar,narrow ? 1 : 4,0,narrow ? 1 : 4));
            return slot;
        }

        void Composition(StackPanel card,Usage u,bool wide)
        {
            card.Children.Add(Rule(12));
            card.Children.Add(Pair(Label("Token 构成",TextColor,14,true),Link(costs ? "收起详情" : "缓存与计费",
                delegate {costs=!costs;RedrawStats();},Mint,11)));
            var bar=new Grid {Height=7,Background=Ink(Alpha(TextColor,.1))};
            long[] counts={u.Cached,Math.Max(0,u.Input-u.Cached-u.Written),u.Written,u.Output};
            string[] names={"缓存读取","普通输入","缓存写入","输出"};
            string[] colors={Mint,Brand("Antigravity"),Amber,Violet};
            var labels=new List<UIElement>();
            for(int i=0;i<4;i++)
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(counts[i],GridUnitType.Star)});
                var slice=Box(null,colors[i],0,0);
                Grid.SetColumn(slice,i);bar.Children.Add(slice);
                bool missing=u.Total==0 || i==0 && u.Samples==0 || i==2 && u.WriteSamples==0;
                labels.Add(Figure(names[i],missing ? "—" : Amount(counts[i]),colors[i],14));
            }
            card.Children.Add(Gap(bar,0,10,0,10));
            card.Children.Add(Row(labels.ToArray()));
            if (!costs && !wide) return;
            card.Children.Add(Gap(Row(Figure("输入合计",Amount(u.Input)),Figure("有效输入",Amount(u.Measured)),
                Figure("其中推理",u.ReasonSamples>0 ? Amount(u.Reasoning) : "—"),Figure("请求命中率",Usage.Percent(u.Hits,u.Samples),Mint)),0,12));
            card.Children.Add(Gap(Row(Figure("有效请求",Amount(u.Count)),Figure("平均每次",u.Count>0 ? Amount(u.Total/u.Count) : "—"),
                Figure("缓存样本",u.Hits+"/"+u.Samples),Figure("价格覆盖率",Usage.Percent(u.Priced,u.Total))),0,12));
            if (!cfg.Privacy && u.Priced>0)
            {
                card.Children.Add(Gap(Row(Figure("普通输入",Usage.USD(u.InputCost)),Figure("缓存读取",Usage.USD(u.ReadCost),Mint),
                    Figure("缓存写入",Usage.USD(u.WriteCost),Amber),Figure("输出",Usage.USD(u.OutputCost),Violet)),0,12));
                card.Children.Add(Gap(Label("缓存节省估算 "+Usage.USD(u.Savings)+" · 按已定价请求计算",Mint,11),0,9));
            }
            if (u.Measured>0) card.Children.Add(Gap(Note("缓存读取 "+u.Cached.ToString("N0")+" ÷ 有效输入 "+u.Measured.ToString("N0")+" = "+u.Hit),0,8));
            card.Children.Add(Gap(Note("读取和写入计入输入，推理计入输出。请求命中按至少读取一次缓存计算。"),0,5));
        }

        void Outcomes(StackPanel list,List<Session> sessions,DateTime start,DateTime end)
        {
            var items=sessions.Where(s=>s.Parent=="").SelectMany(s=>s.Finished).Where(x=>x.End>=start && x.End<end).ToList();
            var panel=Stack(Label("任务效率",TextColor,14,true),Gap(Row(
                Figure("已完成",items.Count(x=>x.State=="已完成").ToString(),Mint),
                Figure("已停止",items.Count(x=>x.State=="已停止").ToString()),
                Figure("失败",items.Count(x=>x.State=="失败").ToString(),Amber),
                Figure("平均耗时",items.Any() ? Duration(items.Average(x=>x.Seconds)) : "—")),0,10),
                Gap(Note("耗时按区间内已结束的主任务统计"),0,8));
            list.Children.Add(Gap(Tile(panel),0,12));
        }

        void Rankings(StackPanel list,List<Session> rows,DateTime a,DateTime b)
        {
            var tabs=Row(new[]{"项目","模型","工具","会话"}.Select(t=>Chip(t,group==t,delegate {group=t;showRanks=false;RedrawStats();})).ToArray());
            var panel=Stack(Pair(tabs,Gap(Link(byPrice ? "按等值 ↓" : "按用量 ↓",delegate {byPrice=!byPrice;RedrawStats();}),10)));
            var values=new Dictionary<string,Usage>();
            var labels=new Dictionary<string,string>();
            foreach (var s in rows)
            {
                if (group=="模型")
                {
                    foreach(var r in s.Requests.Where(x=>x.Date>=a && x.Date<b))
                    {
                        string model=r.Model=="" ? "未标注模型" : r.Model;
                        Usage prior; values.TryGetValue(model,out prior); values[model]=prior+r.Value; labels[model]=model;
                    }
                }
                else
                {
                    string key=group=="项目" ? s.Project : group=="工具" ? s.Tool : s.Key;
                    labels[key]=group=="项目" ? Project(s.Project) : group=="工具" ? s.Tool : SessionName(s);
                    Usage prior; values.TryGetValue(key,out prior); values[key]=prior+s.Between(a,b);
                }
            }
            var sorted=values.Where(x=>x.Value.Total>0).OrderByDescending(x=>byPrice ? x.Value.Cost : x.Value.Total).ToList();
            if (!sorted.Any()) panel.Children.Add(Gap(Note("这段时间没有可计量的记录"),0,12));
            foreach (var pair in sorted.Take(showRanks ? sorted.Count : 8))
            {
                var u=pair.Value;
                var top=sorted.First().Value;
                var label=Pair(Label(labels[pair.Key],TextColor,12,true),Label(Amount(u.Total)+" tok    命中 "+u.Hit+"    "+u.Price,Mint,11,true));
                var bar=Bar(byPrice ? (top.Cost>0 ? u.Cost/top.Cost : 0) : (double)u.Total/top.Total,Mint,3);
                panel.Children.Add(Gap(Stack(label,Gap(bar,0,5)),0,12));
            }
            if (sorted.Count>8) panel.Children.Add(Gap(Link(showRanks ? "收起" : "显示全部 "+sorted.Count+" 项",delegate {showRanks=!showRanks;RedrawStats();}),0,10));
            list.Children.Add(Gap(Tile(panel),0,12));
        }

        void Hours(StackPanel list,List<Session> rows,DateTime a,DateTime b)
        {
            var hourly=rows.SelectMany(s=>s.Requests).Where(r=>r.Date>=a && r.Date<b).GroupBy(r=>r.Date.Hour)
                .ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Value.Total));
            var bars=new List<UIElement>();
            double peak=Math.Max(1,hourly.Values.DefaultIfEmpty(0).Max());
            for (int i=0;i<24;i++)
            {
                long value; hourly.TryGetValue(i,out value);
                var t=Label(i.ToString(),Muted,10); t.TextAlignment=TextAlignment.Center;
                var slot=Stack(PlotBar(value/peak,Violet,75,false,true),Gap(t,0,4));
                slot.ToolTip=i+" 时 · "+value.ToString("N0")+" tok"; bars.Add(slot);
            }
            list.Children.Add(Gap(Tile(Stack(Label("小时分布 · 本地时间",TextColor,14,true),Gap(Row(bars.ToArray()),0,8))),0,12));
        }

        void Heatmap(StackPanel list,List<Session> rows)
        {
            var days=rows.SelectMany(s=>s.Days).GroupBy(x=>x.Key).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Value.Total));
            double peak=Math.Max(1,days.Values.DefaultIfEmpty(0).Max());
            var grid=new System.Windows.Controls.Primitives.UniformGrid {Columns=53,Rows=7};
            var first=DateTime.Today.AddDays(-364-((int)DateTime.Today.DayOfWeek+6)%7);
            for (int r=0;r<7;r++) for (int c=0;c<53;c++)
            {
                DateTime d=first.AddDays(c*7+r);
                long n; days.TryGetValue(d,out n);
                var cell=Box(null,n==0 ? Alpha(TextColor,.08) : Alpha(Mint,.15+.85*Math.Sqrt(n/peak)),2,0);
                cell.Height=10;
                if (d<=DateTime.Today) Click(cell,delegate {picked=picked==d ? (DateTime?)null : d;RedrawStats();report.ScrollToTop();},
                    d.ToString("yyyy/MM/dd")+" · "+n.ToString("N0")+" tok");
                else cell.Opacity=0;
                grid.Children.Add(Gap(cell,1,1,1,1));
            }
            list.Children.Add(Gap(Tile(Stack(Pair(Label("年度活动",TextColor,14,true),Label("近 53 周",Muted,11)),Gap(grid,0,9),
                Gap(Label("深色为空白日期 · 点选日期查看用量",Muted,11),0,8))),0,12));
        }
    }
}
