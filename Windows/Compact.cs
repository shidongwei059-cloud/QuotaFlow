using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QuotaFlow
{
    partial class Island
    {
        static readonly string[] Modes={"额度","消耗","缓存","速度","风险","自定义"};
        static readonly string[] Metrics={"短周期","周额度","今日用量","今日等值","缓存率","缓存读取","请求速度","本轮用量","预计耗尽"};
        string CurrentTool { get { return tool=="全部" ? focus==null ? "Codex" : focus.Tool : tool; } }
        string CompactStatus
        {
            get
            {
                return focus==null || (!focus.Live && project==null && (DateTime.Now-focus.Updated).TotalSeconds>16) ? "空闲" : focus.Status;
            }
        }

        string Progress(Session s)
        {
            if (cfg.Privacy) return s.Status;
            if (s.Status=="待确认") return "请在 "+s.Tool+" 中回复";
            if (!s.Live) return s.Status=="已完成" ? "任务已完成" : s.Status;
            if (s.Status=="运行中" && s.Action!="") return s.Action;
            if (cfg.Summary && s.Summary!="") return s.Summary.Substring(0,Math.Min(120,s.Summary.Length)).Replace('\n',' ');
            return s.Action!="" ? s.Action : s.Status;
        }

        string CompactText()
        {
            if (noticeEnd>DateTime.Now) return notice;
            if (board.Indexing && focus==null) return "正在读取";
            if (CompactStatus=="空闲") return board.Issues>0 && focus==null ? "暂无记录" : "待机";
            return cfg.Mode=="实时输出" && focus.Live ? Progress(focus) : CompactStatus;
        }

        string Heading()
        {
            if (focus!=null && cfg.Project && !cfg.Privacy && (CompactStatus!="空闲" || project!=null)) return Project(focus.Project);
            return tool=="全部" && focus==null ? "余量" : CurrentTool;
        }

        double CompactWidth()
        {
            if (!cfg.Smart) return cfg.Compact;
            double left=Heading().Length*12+(cfg.Elapsed && CompactStatus!="空闲" ? 75 : 12);
            double half=cfg.Mode=="极简" ? 68 : Math.Max(left,CompactText().Length*12)+58;
            return Math.Max(cfg.Minimum,Math.Min(cfg.Maximum,half*2));
        }

        FrameworkElement Compact()
        {
            bool small=cfg.Mode=="极简" && noticeEnd<=DateTime.Now;
            string state=CompactStatus, color=Stage(state,light);
            activeOrb=new Orb(state,24,cfg,pulse);
            var left=Line(activeOrb);
            var right=Line(Glyph("声波",20,color));
            if (!small)
            {
                var name=Gap(Label(Heading(),TextColor,12,true),7);
                name.MaxWidth=Math.Max(42,Width/2-155);
                left.Children.Add(name);
                if (focus!=null && cfg.Mode=="实时输出" && focus.Live && CompactText()!=state)
                    left.Children.Add(Gap(Label(state,color,11,true),7));
                if (focus!=null && cfg.Elapsed && focus.Seconds>0 && state!="空闲")
                    left.Children.Add(Gap(Label(Duration(focus.Seconds),Muted,11,true),7));
                int others=roots.Count(x=>x.Live && x!=focus);
                if (Width>310 && focus!=null && focus.Background>0) left.Children.Add(Gap(Label("›_ "+focus.Background,Mint,11,true),6));
                if (Width>310 && others>0) left.Children.Add(Gap(Label("◫ "+others,Mint,11,true),6));
            }
            var slot=small ? (FrameworkElement)right : Prefix(Gap(right,8,0,7),Marquee(CompactText(),color,12));
            if (small) right.HorizontalAlignment=HorizontalAlignment.Right;
            var grid=Row(new Viewbox {Child=left,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left},slot);
            grid.Height=36;
            return grid;
        }

        string BadgeText(string metric,Usage today,Limit[] limits)
        {
            switch (metric)
            {
                case "短周期": case "周额度":
                    var q=metric=="周额度" ? limits.FirstOrDefault(x=>x.Minutes==10080) : limits.FirstOrDefault(x=>x.Minutes!=10080) ?? limits.FirstOrDefault();
                    if (q==null) return "余量 —";
                    return (q.Minutes==10080 ? "7d" : q.Minutes==0 ? "余量" : q.Minutes%60==0 ? q.Minutes/60+"h" : q.Minutes+"m")+" "+q.Left;
                case "今日用量": return "今日 "+(today.Total>0 ? Amount(today.Total) : board.Indexing ? "汇总中" : "—");
                case "今日等值": return today.Price;
                case "缓存率": return "今日命中 "+today.Hit;
                case "缓存读取": return "读 "+(today.Samples>0 ? Amount(today.Cached) : "—");
                case "请求速度": return (focus!=null && focus.Speed>0 ? focus.Speed.ToString("0") : "—")+" tok/s";
                case "本轮用量": return (focus!=null && focus.Current.Total>0 ? Amount(focus.Current.Total) : "—")+" tok";
                default:
                    var f=Forecast.Calculate(board,CurrentTool,limits.FirstOrDefault(),DateTime.Now);
                    return !f.Rate.HasValue ? "暂无预测" : f.Left>0 ? "预计够用" : Interval(f.Exhaustion-DateTime.Now)+"耗尽";
            }
        }

        Border Badge()
        {
            var limits=board.Quota(CurrentTool).ToArray();
            var today=Sum(scope.Where(x=>x.Tool==CurrentTool),DateTime.Today,DateTime.Today.AddDays(1));
            string[] names;
            switch (cfg.BadgeMode)
            {
                case "消耗": names=new[]{"今日用量","今日等值"}; break;
                case "缓存": names=new[]{"缓存率","缓存读取"}; break;
                case "速度": names=new[]{"请求速度","本轮用量"}; break;
                case "风险": names=new[]{"短周期","预计耗尽"}; break;
                case "自定义": names=cfg.Custom; break;
                default: names=limits.Length==0 ? new[]{"今日用量","缓存率"} :
                    cfg.BadgeWidth>=248 && limits.Length>1 ? new[]{"短周期","周额度","缓存率"} : new[]{"短周期","缓存率"}; break;
            }
            var line=Line(Mark(CurrentTool,16));
            int i=0;
            foreach (var name in names.Where(n=>!cfg.Privacy || n!="今日等值"))
            {
                if (i>0) line.Children.Add(Gap(new Border {Width=1,Height=12,Background=Ink(Alpha(TextColor,.18))},6));
                line.Children.Add(Gap(Label(BadgeText(name,today,limits),i++==0 ? Mint : TextColor,
                    names.Length>2 || cfg.BadgeWidth<230 ? 11 : 12,true),6));
            }
            if (!cfg.Privacy && cfg.BadgeWidth>=295 && cfg.BadgeMode=="额度" && limits.Length==1 && limits[0].Credits!="")
                line.Children.Add(Gap(Label("积分 "+limits[0].Credits,Violet,11,true),8));
            var b=Box(new Viewbox {Child=line,StretchDirection=StretchDirection.DownOnly},Plate,17,5);
            b.Background=Surface();
            b.BorderThickness=new Thickness(1);
            b.BorderBrush=Gradient(35,Alpha(TextColor,.8),Alpha(TextColor,.2),Alpha(TextColor,.55));
            b.Width=Math.Min(cfg.BadgeWidth,WorkArea().Width); b.Height=34;
            b.HorizontalAlignment=HorizontalAlignment.Center;
            b.MouseWheel+=delegate(object sender,System.Windows.Input.MouseWheelEventArgs e)
            {
                cfg.BadgeMode=Modes[(Array.IndexOf(Modes,cfg.BadgeMode)+Modes.Length+(e.Delta<0 ? 1 : -1))%Modes.Length];
                Save(); Draw(); e.Handled=true;
            };
            return Click(b,delegate { page=cfg.BadgeMode=="额度" || cfg.BadgeMode=="风险" ? "额度" : "统计"; scroll=null; Open(true); },
                CurrentTool+" · 点击查看详情，滚轮切换指标");
        }
    }
}
