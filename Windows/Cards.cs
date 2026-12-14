using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace QuotaFlow
{
    partial class Island
    {
        bool history, full, follow=true;
        string detailPage="进展";
        string SessionName(Session s)
        {
            string fallback="会话 · "+Id(s.Key);
            if (cfg.Privacy) return fallback;
            return s.Title!="" ? s.Title : cfg.Summary && s.Caption!="" ? s.Caption : fallback;
        }

        readonly System.Collections.Generic.List<string> order=new System.Collections.Generic.List<string>();
        readonly System.Collections.Generic.List<string> slots=new System.Collections.Generic.List<string>();

        System.Collections.Generic.List<Session> Slots()
        {
            var byKey=roots.ToDictionary(s=>s.Key);
            var live=roots.Where(s=>s.Live || (s.Id!="" && board.Items.Any(x=>x.Parent==s.Id && x.Live)))
                .OrderBy(s=>s.Started==DateTime.MinValue ? s.Updated : s.Started).Select(s=>s.Key).ToList();
            order.RemoveAll(k=>!byKey.ContainsKey(k));
            order.AddRange(live.Concat(roots.Select(s=>s.Key)).Except(order).ToArray());
            slots.RemoveAll(k=>!byKey.ContainsKey(k));
            var wanted=new System.Collections.Generic.HashSet<string>(new[]{focus.Key}.Concat(order.Where(live.Contains))
                .Concat(slots).Concat(roots.Select(x=>x.Key)).Distinct().Take(4));
            slots.RemoveAll(k=>!wanted.Contains(k));
            foreach (string k in order.Where(k=>wanted.Contains(k) && !slots.Contains(k))) slots.Add(k);
            return (all ? order : slots).Select(k=>byKey[k]).ToList();
        }

        void Tasks(StackPanel list)
        {
            if (roots.Count==0)
            {
                if (board.Indexing) return;
                var prompt=Stack(Label((tool=="全部" ? "" : tool+" ")+"暂无会话",TextColor,15,true),
                    Gap(Link(project!=null ? "查看全部项目" : "检查本地数据源",delegate
                    {
                        if (project!=null) ChangeScope(tool,null); else ShowSettingsAt("数据源");
                    }),0,8));
                prompt.HorizontalAlignment=HorizontalAlignment.Center;
                list.Children.Add(Tile(prompt,26));
                return;
            }
            var visible=Slots();
            if (!visible.Contains(focus)) visible[visible.Count-1]=focus;
            foreach (var s in visible)
            {
                list.Children.Add(Gap(Card(s),0,0,0,detail==s.Key ? 7 : 10));
                if (detail==s.Key) list.Children.Add(Gap(Details(s),0,0,0,10));
            }
            if (roots.Count>4)
            {
                var more=Link(all ? "收起列表  ⌃" : "全部 "+roots.Count+" 个会话  ﹀",delegate { all=!all; Draw(); },Muted);
                more.HorizontalAlignment=HorizontalAlignment.Center;
                list.Children.Add(Gap(more,0,0,0,7));
            }
            var counts=Line();
            foreach (var status in new[]{"运行中","思考中","待确认","已完成"})
            {
                int n=roots.Count(s=>s.Status==status);
                if (n>0) counts.Children.Add(Gap(Label(n+" "+status,status=="运行中" || status=="已完成" ? Muted : Stage(status,light),11,true),10));
            }
            list.Children.Add(Gap(Pair(Label(roots.Count+" 个会话",Muted,11,true),counts),7,0,7,2));
        }

        void Toggle(Session s,bool arrow)
        {
            bool opening=(arrow || selected==s.Key) && detail!=s.Key;
            Select(s,opening);
            Draw();
        }

        Border Card(Session s)
        {
            bool active=focus==s;
            var u=s.Current;
            string tint=Stage(s.Status,light);
            var tag=Line(Mark(s.Tool,active ? 15 : 14),Gap(Label(s.Tool,Brand(s.Tool),active ? 12 : 11,true),5),
                Gap(new Border {Width=5,Height=5,CornerRadius=new CornerRadius(2.5),VerticalAlignment=VerticalAlignment.Center,Background=Ink(tint)},8,0,6),Label(s.Status,tint,active ? 12 : 11,true));
            if (stars.Contains(s.Key)) tag.Children.Add(Gap(Label("★",Amber,12),5));
            var time=Line();
            if (s.Planned>0) time.Children.Add(Gap(Label(s.Done+"/"+s.Planned+" 步",Mint,11,true),0,0,7));
            if (cfg.Elapsed && s.Started!=DateTime.MinValue) time.Children.Add(Label(Duration(s.Seconds),Muted,12,true));
            var header=Pair(tag,time);
            var content=Stack(header);
            string title=(project==null ? Project(s.Project)+" · " : "")+SessionName(s);
            content.Children.Add(Gap(Label(title,TextColor,active ? 16 : 14,true),0,active ? 7 : 5));
            bool context=s.Capacity>0 && s.Context>0 && cfg.Tokens;
            if (active)
            {
                var summary=Prefix(Gap(Glyph("声波",20,tint),0,0,8),Marquee(Progress(s),tint,12));
                content.Children.Add(Gap(summary,0,7));
                if (context)
                {
                    double frac=(double)s.Context/s.Capacity;
                    string c=frac>.85 ? Stage("失败",light) : frac>.65 ? (light ? Amber : "#FFDC14") : Mint;
                    var bar=Prefix(Gap(Label("上下文约 "+(100*frac).ToString("0.#")+"%",c,10.5,true),0,0,8),
                        Pair(Bar(frac,c,4),Gap(Label(Amount(s.Context)+" / "+Amount(s.Capacity),TextColor,10.5,true),7)));
                    content.Children.Add(Gap(bar,0,5));
                }
                if (!cfg.Privacy)
                {
                    var metrics=new System.Collections.Generic.List<UIElement>();
                    if (cfg.Tokens)
                    {
                        metrics.Add(Figure(s.Started==DateTime.MinValue ? "累计 Token" : "本轮 Token",u.Total>0 ? Amount(u.Total) : "待采样"));
                        metrics.Add(Figure(s.Started==DateTime.MinValue ? "累计命中率" : "本轮命中率",u.Hit,Mint));
                    }
                    if (cfg.SpeedInfo) metrics.Add(Figure(s.Status=="已完成" ? "均速 tok/s" : "最近 tok/s",
                        s.Speed>0 ? s.Speed.ToString("0.0") : "—"));
                    if (metrics.Count>0) content.Children.Add(Gap(Row(metrics.ToArray()),0,7));
                    var prices=Line();
                    if (Width>=510 && u.Savings>0) prices.Children.Add(Gap(Label("缓存节省 "+Usage.USD(u.Savings),Soft,10.5,true),0,0,10));
                    if (u.Total>0) prices.Children.Add(Label("等值 "+u.Price,Soft,10.5,true));
                    content.Children.Add(Gap(Pair(Label(s.Model,Soft,10.5,true),prices),0,6));
                }
            }
            else if (cfg.Tokens && !cfg.Privacy)
            {
                var metrics=Line(Label(u.Total>0 ? Amount(u.Total)+" tok" : "待采样",TextColor,11.5,true),Gap(Label("命中 "+u.Hit,Mint,11.5,true),8));
                content.Children.Add(Gap(Pair(metrics,Label(u.Price,TextColor,11.5,true)),0,4));
            }
            content.VerticalAlignment=VerticalAlignment.Center;
            var orb=Gap(new Orb(s.Status,active ? (Width>470 ? 72 : 58) : 34,cfg,active ? pulse : DateTime.MinValue),
                active ? 16 : 13,0,active ? 17 : 13);
            if (active) activeOrb=orb;
            var arrow=Box(Glyph(detail==s.Key ? "收起" : "下",10,active ? TextColor : Muted),"#00000000",6,0);
            arrow.Width=31; arrow.Height=34; arrow.VerticalAlignment=VerticalAlignment.Center;
            Click(arrow,delegate { Toggle(s,true); },detail==s.Key ? "收起详情" : "展开详情");
            var card=Tile(Pair(Prefix(orb,content),arrow),0,20);
            card.MinHeight=active ? (cfg.Privacy ? 110 : 158)+(context ? 20 : 0) : 87;
            if (active)
            {
                card.Background=Gradient(14,Alpha(tint,.135),Alpha(tint,.036),Alpha(TextColor,.02));
                card.BorderThickness=new Thickness(1);
                card.BorderBrush=Gradient(22,tint,Alpha(TextColor,.4),Alpha(tint,.52));
            }
            card.MouseRightButtonUp+=delegate { OptionsFor(card,s); };
            return Click(card,delegate { Toggle(s,false); },title);
        }

        void Star(Session s) { if (!stars.Add(s.Key)) stars.Remove(s.Key); Draw(); }
        void Inspect(Session s) { statsKey=s.Key; range=0; picked=null; page="统计"; section="总览"; scroll=null; Draw(); }

        void Visit(Session s)
        {
            if (cfg.Privacy) return;
            try
            {
                Guid id;
                string target=null;
                if (s.Tool=="Codex" && Guid.TryParse(s.Id,out id) && Registry.GetValue(@"HKEY_CLASSES_ROOT\codex","URL Protocol",null)!=null)
                    target="codex://threads/"+id;
                string client=s.Tool=="Claude Code" ? "Claude.exe" : s.Tool=="Antigravity" ? "Antigravity.exe" : s.Tool=="DSH" ? "dsh.exe" : "Codex.exe";
                if (target==null)
                {
                    var key=@"\Software\Microsoft\Windows\CurrentVersion\App Paths\"+client;
                    target=(Registry.GetValue("HKEY_CURRENT_USER"+key,"",null) ?? Registry.GetValue("HKEY_LOCAL_MACHINE"+key,"",null)) as string;
                    if (!String.IsNullOrEmpty(target)) target=target.Trim('"');
                    if (!File.Exists(target)) target=null;
                }
                if (target==null && s.Project.Length>2 && s.Project[1]==':' && Directory.Exists(s.Project)) target=s.Project;
                if (target!=null) { Process.Start(new ProcessStartInfo(target) {UseShellExecute=true}); return; }
            }
            catch (Exception) { }
            Notice("未找到对应客户端或项目目录"); Draw();
        }

        void OptionsFor(Border card,Session s)
        {
            var menu=Menu(card);
            Action<string,Action> add=(text,action)=>
            {
                var item=new MenuItem {Header=text};
                item.Click+=delegate { action(); };
                menu.Items.Add(item);
            };
            add(stars.Contains(s.Key) ? "取消优先" : "★  优先接续",delegate { Star(s); });
            add("用量详情",delegate { Inspect(s); });
            if (!cfg.Privacy)
            {
                add("打开客户端或定位项目",delegate { Visit(s); });
                add("复制用量数值",delegate
                {
                    var v=s.Current;
                    try { Clipboard.SetText("输入 "+v.Input+"  输出 "+v.Output+"  缓存读取 "+v.Cached+"  缓存写入 "+v.Written+"  命中率 "+v.Hit+"  API 等值 "+v.Price); }
                    catch (System.Runtime.InteropServices.COMException) { Notice("剪贴板正忙"); }
                });
            }
            menu.IsOpen=true;
        }

        Border Details(Session s)
        {
            var content=Stack();
            var children=board.Items.Where(x=>s.Id!="" && x.Parent==s.Id && x.Tool==s.Tool).ToList();
            var actions=Line();
            if (detailPage!="进展") actions.Children.Add(Link("返回任务",delegate { detailPage="进展"; Draw(); }));
            else
            {
                if (cfg.Children && children.Count>0)
                    actions.Children.Add(Gap(Link("子任务 "+children.Count,delegate {detailPage="子任务";Draw();}),0,0,10));
                if (!cfg.Privacy && s.Events.Any(x=>x.Output!=""))
                    actions.Children.Add(Gap(Link("命令输出",delegate {detailPage="命令输出";Draw();}),0,0,10));
                actions.Children.Add(Link(history ? "最近三条" : "全部记录",delegate {history=!history;follow=true;Draw();},TextColor,11));
                actions.Children.Add(Gap(Circle(follow ? "暂停" : "继续",delegate {follow=!follow;Draw();},true),8));
            }
            content.Children.Add(Pair(Label(detailPage=="进展" ? "任务进展" : detailPage,TextColor,14,true),actions));
            if (detailPage=="子任务")
            {
                foreach (var sub in children)
                    content.Children.Add(Gap(Pair(Label(SessionName(sub)),Label(sub.Status+"   "+Amount(sub.Current.Total)+" tok",Stage(sub.Status,light),12)),0,9));
                return Tile(content);
            }
            if (detailPage=="进展" && cfg.Summary && !cfg.Privacy && s.Summary!="")
            {
                var summary=Note(s.Summary,TextColor,12);
                if (!full) { summary.MaxHeight=40; summary.TextTrimming=TextTrimming.CharacterEllipsis; }
                content.Children.Add(Gap(Click(Box(summary,"#00000000",0,0),delegate {full=!full;Draw();},"展开或收起进度"),0,8));
            }
            content.Children.Add(Rule());
            var log=Stack();
            var events=s.Events.Where(x=>detailPage=="进展" || x.Output!="").ToList();
            if (detailPage=="命令输出" && !OutputEnabled)
                log.Children.Add(Link("仅显示退出码和耗时 · 在设置中允许显示片段",delegate { ShowSettingsAt("内容"); }));
            foreach (var entry in events.Skip(history || detailPage!="进展" ? 0 : Math.Max(0,events.Count-3)))
            {
                string value=detailPage=="进展" ? entry.Text : OutputEnabled ? entry.Output : entry.Output.Split('\n')[0];
                var step=Prefix(Gap(Label(entry.Failed ? "×" : entry==events.Last() ? "●" : "✓",entry.Failed ? Amber : Mint,12,true),0,0,10),
                    Pair(Note(value,Muted,12),Gap(Label(entry.Date.ToString("HH:mm:ss"),Muted,11,true),6)));
                log.Children.Add(Gap(step,0,4,0,5));
            }
            if (events.Count==0) log.Children.Add(Label("暂无可读的动作记录",Muted,11));
            if (history || detailPage=="命令输出")
            {
                var viewer=new ScrollViewer {Content=log,MaxHeight=190,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
                viewer.PreviewMouseWheel+=delegate(object sender,System.Windows.Input.MouseWheelEventArgs e){if(e.Delta>0)follow=false;};
                viewer.ScrollChanged+=delegate { if (!follow) logPosition=viewer.VerticalOffset; };
                if (follow) viewer.ScrollToBottom(); else viewer.ScrollToVerticalOffset(logPosition);
                content.Children.Add(viewer);
            }
            else content.Children.Add(log);
            if (detailPage!="进展") return Tile(content);
            content.Children.Add(Rule());
            var controls=Line(Link(stars.Contains(s.Key) ? "★" : "☆",delegate {Star(s);},Amber,15),
                Gap(Link("用量详情",delegate {Inspect(s);}),9));
            if (!cfg.Privacy) controls.Children.Add(Gap(Link("打开客户端 ↗",delegate {Visit(s);}),9));
            content.Children.Add(Pair(Label(s.Status=="已完成" ? "任务结算" : "本轮用量",TextColor,13,true),controls));
            var u=s.Current;
            if (s.Planned>0) content.Children.Add(Gap(Pair(Bar((double)s.Done/s.Planned),Gap(Label(s.Done+" / "+s.Planned+" 步"),8)),0,9));
            if (cfg.Tokens)
                content.Children.Add(Gap(Row(Figure("本轮 Token",Amount(u.Total)),Figure("会话累计",Amount(s.Total.Total)),
                    Figure("本轮命中率",u.Hit,Mint),Figure(cfg.Privacy ? "缓存读取" : "API 等值",cfg.Privacy ? Amount(u.Cached) : u.Price,Violet)),0,10));
            if (cfg.SpeedInfo) content.Children.Add(Gap(Row(Figure("请求 tok/s",s.Speed>0 ? s.Speed.ToString("0.0") : "—"),
                Figure("整轮 tok/s",s.Seconds>0 ? (u.Output/s.Seconds).ToString("0.0") : "—"),Figure("工具调用",s.Calls+" 次"),Figure("上下文压缩",s.Compactions+" 次")),0,10));
            content.Children.Add(Gap(Label("执行工具  "+Duration(s.ToolSeconds)+"     等待确认  "+Duration(s.WaitSeconds),Muted,11),0,9));
            if (s.TurnCache.Count>0)
            {
                content.Children.Add(Rule());
                content.Children.Add(Row(Figure("最近请求",s.Recent(1).Hit,Mint),Figure("近 5 次",s.Recent(5).Hit,Mint),
                    Figure("近 10 次",s.Recent(10).Hit,Mint),Figure("会话缓存率",s.Total.Hit,Violet)));
                if (s.BeforeCompact>0 && s.BeforeCompact<s.TurnCache.Count)
                    content.Children.Add(Gap(Label("压缩前后   "+s.TurnCache[s.BeforeCompact-1].Hit+"  →  "+s.TurnCache[s.BeforeCompact].Hit,Muted,11),0,8));
            }
            var limits=board.Quota(s.Tool);
            if (limits.Any()) content.Children.Add(Gap(Link("账户余量    "+String.Join("     ",limits.Select(x=>x.Label+" "+x.Left)),
                delegate {page="额度";ChangeScope(s.Tool,project);}),0,8));
            return Tile(content);
        }

        double logPosition;
    }
}
