using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace QuotaFlow
{
    partial class Island
    {
        readonly Dictionary<string,int> chosenPeriod=new Dictionary<string,int>();
        bool cyclesOpen;

        static Grid Ring(Limit q,string color,double size=45)
        {
            var g=new Grid { Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center };
            double stroke=size*.112, c=size/2,r=c-stroke/2;
            g.Children.Add(new Ellipse {Stroke=Ink(Alpha(TextColor,.2)),StrokeThickness=stroke});
            if (!q.Expired && q.Used<100)
            {
                double a=Math.Min(.999999,(100-q.Used)/100)*2*Math.PI;
                var path=new PathFigure {StartPoint=new Point(c,c-r)};
                path.Segments.Add(new ArcSegment(new Point(c+r*Math.Sin(a),c-r*Math.Cos(a)),new Size(r,r),0,a>Math.PI,
                    SweepDirection.Clockwise,true));
                g.Children.Add(new Path {Data=new PathGeometry(new[]{path}),Stroke=Ink(color),StrokeThickness=stroke,
                    StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
            }
            var text=Label(q.Expired ? "—" : q.Left,TextColor,q.Left.Length>3 ? 10.5 : 12,true);
            text.TextAlignment=TextAlignment.Center;
            g.Children.Add(text);
            return g;
        }

        Border Period(string name,Limit q,bool first,bool on)
        {
            string color=q.Used>=90 ? Amber : first ? Mint : Violet;
            var labels=Stack(Label(q.Label+(q.Expired ? " 待更新" : " 剩余"),TextColor,13,true));
            if (q.Reset!=DateTime.MinValue && !q.Expired)
            {
                labels.Children.Add(Gap(Label(Interval(q.Reset-DateTime.Now)+"后重置",color,10.5,true),0,3));
                labels.Children.Add(Gap(Label(q.Reset.ToString("M 月 d 日 HH:mm"),Muted,10.5,true),0,3));
            }
            else labels.Children.Add(Gap(Label(q.Expired ? "等待新快照" : "未提供重置时间",Muted,11),0,4));
            labels.VerticalAlignment=VerticalAlignment.Center;
            var row=Prefix(Gap(Ring(q,color),0,0,9),labels);
            var card=Stroke(Box(row,Alpha(color,on ? .1 : .026),14,Width<460 ? 6 : 9),Alpha(on ? color : TextColor,on ? .65 : .14),1);
            card.MinHeight=78;
            return Click(card,delegate {chosenPeriod[name]=q.Minutes;Draw();RefreshAnalysis();},q.Label);
        }

        void Quotas(StackPanel list,bool wide=false)
        {
            string source=tool;
            var visible=Tools.Skip(1).Where(t=>source=="全部" || t==source).ToArray();
            foreach (string name in visible)
            {
                var limits=board.Quota(name).ToArray();
                var sample=limits.FirstOrDefault();
                var rows=board.Items.Where(s=>s.Tool==name && (project==null || s.Project==project));
                var today=Sum(rows,DateTime.Today,DateTime.Today.AddDays(1));
                var title=Line(Mark(name,19),Gap(Label(name,Brand(name),14,true),6));
                if (!cfg.Privacy && sample!=null && sample.Plan!="") title.Children.Add(Gap(Label(sample.Plan,Muted,12),6));
                string stamp=sample!=null ? "账户快照 · "+sample.Sample.ToString("M 月 d 日 HH:mm") :
                    board.Indexing ? "正在读取本机记录" : name=="DSH" || name=="Antigravity" ? "仅记录本机用量" :
                    board.HasIssue(name) ? "读取异常" : rows.Any() ? "暂无额度快照" : "本机未找到记录";
                var content=Stack(Pair(title,Label(stamp,Muted,10.5,true)));
                if (limits.Any())
                {
                    int minutes;
                    chosenPeriod.TryGetValue(name,out minutes);
                    var selectedLimit=limits.FirstOrDefault(q=>q.Minutes==minutes) ?? sample;
                    content.Children.Add(Gap(Row(limits.Select((q,i)=>Gap(Period(name,q,i==0,q==selectedLimit),i==0 ? 0 : 4,0,i==limits.Length-1 ? 0 : 4)).ToArray()),0,12));
                    ForecastRow(content,name,selectedLimit);
                    if (name=="Codex" && !cfg.Privacy && !selectedLimit.Expired && selectedLimit.Reset!=DateTime.MinValue && selectedLimit.Minutes>0)
                        Equivalent(content,selectedLimit);
                    if (sample.Credits!="" && !cfg.Privacy)
                        content.Children.Add(Gap(Pair(Label("积分余额",Muted,11),Label(sample.Credits,TextColor,11,true)),0,10));
                }
                else if (!board.Indexing && (rows.Any() || source!="全部"))
                {
                    string hint=name=="Claude Code" ? "额度来自 Claude 桌面端的本地账户记录，CLI 用量单独统计。" :
                        name=="Codex" ? "等待 Codex 写入额度快照。订阅余量不能从 Token 数反推。" :
                        "该来源不提供订阅百分比，可在统计中查看 Token 和缓存。";
                    content.Children.Add(Gap(Note(hint),0,10));
                }
                content.Children.Add(Rule(11));
                var usage=Line(Label(today.Total>0 ? Amount(today.Total)+" tok" : board.Indexing ? "汇总中" : "暂无用量",TextColor,13,true));
                if (today.Total>0 && !cfg.Privacy) usage.Children.Add(Gap(Label(today.Price,Brand(name),12,true),6));
                usage.Children.Add(Gap(Glyph("右",9,Muted),8));
                var foot=Pair(Label(Project(project)+" · 今日",TextColor,12,true),usage);
                content.Children.Add(Click(Box(foot,"#00000000",0,0),delegate
                {
                    section="总览"; range=1; picked=null; statsKey=null;
                    if (wide) {ChangeScope(name,project);}
                    else { page="统计"; ChangeScope(name,project); }
                },"查看今日统计"));
                list.Children.Add(Gap(Tile(content),0,0,0,name==visible.Last() ? 0 : 10));
            }
        }

        static string Change(double? n) { return n.HasValue ? n.Value.ToString("0.#")+" 个百分点" : "—"; }

        void ForecastRow(StackPanel content,string name,Limit q)
        {
            var f=Forecast.Calculate(board,name,q,DateTime.Now);
            var age=DateTime.Now-q.Sample;
            string update=age.TotalSeconds<0 ? "请检查系统时间" : age.TotalMinutes<1 ? "刚刚更新" : Interval(age)+"前更新";
            content.Children.Add(Gap(Pair(Label(q.Label+" · 消耗",TextColor,11,true),
                Label("近 30 分 "+Change(f.Half)+"    近 1 时 "+Change(f.Hour),TextColor,10.5,true)),0,11));
            content.Children.Add(Gap(Label(update+(age.TotalMinutes>10 ? " · 快照已过 10 分钟" : " · 同周期 "+f.Count+" 个样本"),
                age.TotalMinutes>10 ? Amber : Muted,10.5),0,6));
            if (f.Rate.HasValue)
            {
                content.Children.Add(Gap(Label(String.Format("当前 {0:0.00}   ·   可用预算 {1:0.00} 个百分点 / 小时",f.Rate,f.Budget),TextColor,11),0,6));
                if (f.Exhaustion<q.Reset)
                    content.Children.Add(Gap(Label("预计 "+f.Exhaustion.ToString("M 月 d 日 HH:mm")+" 耗尽 · 比重置早 "+Interval(q.Reset-f.Exhaustion),Amber,11),0,6));
                string text=f.Left>0 ? "按当前速度，重置前约剩 "+f.Left.Value.ToString("0.#")+"%" : "约 "+Interval(f.Exhaustion-DateTime.Now)+"后耗尽";
                content.Children.Add(Gap(Pair(Label(text,TextColor,11,true),Label(f.Left>0 ? "预计够用" : "有耗尽风险",f.Left>0 ? Mint : Amber,11,true)),0,6));
            }
            else content.Children.Add(Gap(Label(board.Indexing ? "正在汇总本机记录" : "样本不足、波动较大或缺少重置时间时暂停预测",Muted,10.5),0,6));
        }

        Usage CycleUsage(Limit q,string path)
        {
            var start=q.Reset.AddMinutes(-Math.Min(q.Minutes,525600));
            return Usage.Sum(board.Items.Where(s=>s.Tool=="Codex" && (path==null || s.Project==path) &&
                s.History.Any(x=>Forecast.Same(x,q))).SelectMany(s=>s.Requests)
                .Where(r=>r.Date>=start && r.Date<q.Reset && r.Date<=q.Sample).Select(r=>r.Value));
        }

        double? Estimate(Usage used,Limit q)
        {
            if (board.Indexing || board.HasIssue("Codex") || used.Total==0 || used.Priced!=used.Total || q.Used<1) return null;
            var samples=board.Trend("Codex").Where(x=>Forecast.Same(x,q)).ToList();
            if (samples.Count==0 || samples.Min(x=>x.Used)>1 || samples.Max(x=>x.Used)>q.Used+1) return null;
            return used.Cost*100/q.Used;
        }

        static StackPanel CenterFigure(string name,string value,string color)
        {
            var panel=Figure(name,value,color,14);
            foreach (TextBlock label in panel.Children) label.TextAlignment=TextAlignment.Center;
            return panel;
        }

        void Equivalent(StackPanel content,Limit q)
        {
            var used=CycleUsage(q,null);
            var total=Estimate(used,q);
            var header=Pair(Label("周期 API 等值估算 · 非余额",TextColor,12,true),
                Label(project!=null && cfg.Project ? Project(project)+"  "+CycleUsage(q,project).Price : "",Mint,11,true));
            var figures=Row(CenterFigure("已用",used.Price,TextColor),
                CenterFigure("预计剩余",total.HasValue ? "≈"+Usage.USD(Math.Max(0,total.Value-used.Cost)) : "—",Mint),
                CenterFigure("预计总额",total.HasValue ? "≈"+Usage.USD(total.Value) : "—",Violet));
            var panel=Stack(header,Gap(figures,0,9));
            if (!total.HasValue)
                panel.Children.Add(Gap(Label(board.Indexing ? "正在汇总本机记录" : used.Priced<used.Total ? "部分用量缺少单价" : "本周期数据不足",Muted,10.5),0,7));
            content.Children.Add(Gap(Box(panel,Alpha(TextColor,.075),12,10),0,12));
            content.Children.Add(Gap(Link((cyclesOpen ? "⌄  " : "›  ")+"历史周期 · 账户 API 等值",delegate
            { cyclesOpen=!cyclesOpen; Draw(); RefreshAnalysis(); },Muted,11),0,8));
            if (!cyclesOpen) return;
            var past=new List<Limit>();
            foreach (var x in board.Trend("Codex").Where(x=>x.Minutes==q.Minutes && x.Reset!=DateTime.MinValue &&
                x.Reset<q.Reset.AddSeconds(-60)).OrderByDescending(x=>x.Reset))
            {
                var last=past.LastOrDefault();
                if (last!=null && Forecast.Same(x,last))
                {
                    if (x.Used>last.Used) past[past.Count-1]=x;
                }
                else if (past.Count<3) past.Add(x); else break;
            }
            if (past.Count==0) content.Children.Add(Gap(Label("暂无可比较的历史周期",Muted,11),0,6));
            foreach (var previous in past)
            {
                var prior=CycleUsage(previous,null);
                double? estimated=Estimate(prior,previous);
                content.Children.Add(Gap(Pair(Label(previous.Reset.ToString("M 月 d 日 HH:mm"),Muted,11),
                    Label("已用 "+prior.Price+"    预计总额 "+(estimated.HasValue ? Usage.USD(estimated.Value) : "样本不足"),TextColor,11,true)),0,6));
            }
        }
    }
}
