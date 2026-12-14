using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace QuotaFlow
{
    partial class Island
    {
        string settingsPage="布局";
        ScrollViewer optionScroll;
        StackPanel form, diagnostics;
        bool desktopMoved;
        Point desktopPress;
        static readonly string[] SettingPages={"布局","外观","内容","监控","数据源","通用"};

        Window Auxiliary(string title,double width,double height)
        {
            var area=WorkArea();
            return new Window {Title=title, Width=Math.Min(width,area.Width),Height=Math.Min(height,area.Height-25),
                MinWidth=520,MinHeight=380,FontFamily=FontFamily,FontSize=13,Background=Surface(),Foreground=Ink(TextColor),
                WindowStartupLocation=WindowStartupLocation.CenterScreen,UseLayoutRounding=true};
        }

        void Apply(bool recreate=true)
        {
            if (cfg.Privacy)
            {
                if (trend=="等值费用") trend="用量";
                if (detailPage=="命令输出") detailPage="进展";
            }
            Save(); Draw(); RefreshAnalysis(); UpdateDesktop();
            if (recreate && options!=null) RenderOptions();
        }

        void ShowSettings() { ShowSettingsAt(settingsPage); }

        void ShowSettingsAt(string tab)
        {
            settingsPage=tab;
            if (options==null)
            {
                options=Auxiliary("余量 · 设置",640,580);
                options.Closed+=delegate { options=null; optionScroll=null; diagnostics=null; };
                RenderOptions(); options.Show();
            }
            else { RenderOptions(); options.Activate(); }
            if (expanded && !pinned) ClosePanel();
        }

        void ToggleOption(string label,bool value,Action<bool> set,bool enabled=true)
        {
            var track=Box(null,Alpha(value ? Mint : TextColor,value ? .86 : .15),10,2);
            track.Width=35;track.Height=20;
            track.Child=new Border { CornerRadius=new CornerRadius(8),Width=16,Height=16,
                Background=Ink(value ? light ? "#FFFFFF" : "#153638" : Muted),
                HorizontalAlignment=value ? HorizontalAlignment.Right : HorizontalAlignment.Left };
            var row=Box(Pair(Label(label,TextColor,13,true),track),"#00000000",8,4);
            if (enabled) Click(row,delegate {set(!value);Apply();},label);
            else row.Opacity=.45;
            form.Children.Add(Gap(row,0,4,0,4));
        }

        void Pick(string label,string[] choices,string value,Action<string> set)
        {
            var tabs=Row(choices.Select(x=>Gap(Chip(x,value==x,delegate {set(x);Apply();}),2)).ToArray());
            var title=Label(label,TextColor,13,true);
            if (choices.Length>4) form.Children.Add(Gap(Stack(title,Gap(tabs,0,7)),4,8,4,8));
            else
            {
                title.Width=136;
                form.Children.Add(Gap(Prefix(title,tabs),4,7,4,7));
            }
        }

        static ControlTemplate sliderTemplate;
        static ControlTemplate GlassSlider()
        {
            if (sliderTemplate!=null) return sliderTemplate;
            const string xaml=@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type Slider}'>
              <Grid Height='22' Background='Transparent'>
                <Grid.Resources>
                  <ControlTemplate x:Key='rail' TargetType='RepeatButton'>
                    <Border Height='5' CornerRadius='2.5' Background='{TemplateBinding Background}'/>
                  </ControlTemplate>
                </Grid.Resources>
                <Border Height='5' CornerRadius='2.5' Background='{TemplateBinding Background}'/>
                <Track x:Name='PART_Track' Height='20'>
                  <Track.DecreaseRepeatButton>
                    <RepeatButton Command='Slider.DecreaseLarge' Background='{TemplateBinding Foreground}'
                         Focusable='False' Template='{StaticResource rail}'/>
                  </Track.DecreaseRepeatButton>
                  <Track.Thumb>
                    <Thumb Width='17' Height='17' Cursor='Hand'>
                      <Thumb.Template>
                        <ControlTemplate TargetType='Thumb'>
                          <Ellipse Fill='#FAFCFF' Stroke='#4F748591' StrokeThickness='1'/>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                  <Track.IncreaseRepeatButton>
                    <RepeatButton Command='Slider.IncreaseLarge' Background='Transparent'
                        Focusable='False' Template='{StaticResource rail}'/>
                  </Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate>";
            sliderTemplate=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
            return sliderTemplate;
        }

        void SliderOption(string label,double value,double min,double max,double step,Action<double> set,string unit=" pt")
        {
            var name=Label(label,TextColor,13,true); name.Width=145;
            Func<double,string> format=n=>unit=="%" ? (100*n).ToString("0")+"%" : n.ToString("0.#")+unit;
            var number=Label(format(value),Mint,12,true); number.Width=65;number.TextAlignment=TextAlignment.Right;
            var slider=new Slider {Minimum=min,Maximum=max,Value=value,TickFrequency=step,IsSnapToTickEnabled=true,
                Template=GlassSlider(),Foreground=Ink(Mint),Background=Ink(Alpha(TextColor,.14)),
                IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center};
            slider.ValueChanged+=delegate { number.Text=format(slider.Value);set(slider.Value);Draw(); };
            slider.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler(delegate {Apply();}));
            slider.PreviewMouseLeftButtonUp+=delegate {Save();};
            slider.KeyUp+=delegate {Save();};
            form.Children.Add(Gap(Prefix(name,Pair(slider,number)),4,8,4,8));
        }

        void RenderOptions()
        {
            double offset=optionScroll==null ? 0 : optionScroll.VerticalOffset;
            options.Background=Surface();
            var tabs=Row(SettingPages.Select(t=>Segment(Centered(t),settingsPage==t,t,delegate
            { settingsPage=t;optionScroll=null;RenderOptions(); },true)).ToArray());
            var dock=new DockPanel { Margin=new Thickness(18,14,18,14) };
            var nav=Gap(Strip(tabs,true),0,0,0,12);
            DockPanel.SetDock(nav,Dock.Top); dock.Children.Add(nav);
            var bottom=Gap(Pair(Label("余量   ·   QuotaFlow     /     Windows",Soft,11,true),Link("恢复默认",delegate
            {
                cfg=new Settings();tool="全部";project=selected=detail=null;restoring=false; Filter();Apply();Rescan();
            })),4,12,4,0);
            DockPanel.SetDock(bottom,Dock.Bottom);dock.Children.Add(bottom);
            form=Stack();diagnostics=null;
            switch (settingsPage)
            {
                case "布局":
                    Pick("收起显示",new[]{"极简","标准","实时输出"},cfg.Mode,x=>cfg.Mode=x);
                    ToggleOption("收起时智能伸缩",cfg.Smart,x=>cfg.Smart=x);
                    if (cfg.Smart)
                    {
                        SliderOption("最小宽度",cfg.Minimum,280,700,1,x=>cfg.Minimum=x);
                        SliderOption("最大宽度",cfg.Maximum,330,900,1,x=>cfg.Maximum=x);
                    }
                    else SliderOption("收起宽度",cfg.Compact,280,900,1,x=>cfg.Compact=x);
                    SliderOption("展开宽度",cfg.Width,420,1000,1,x=>cfg.Width=x);
                    SliderOption("展开高度上限",cfg.Height,260,900,1,x=>cfg.Height=x);
                    form.Children.Add(Rule());
                    ToggleOption("显示额度胶囊",cfg.Badge,x=>cfg.Badge=x);
                    if(cfg.Badge) SliderOption("胶囊宽度",cfg.BadgeWidth,160,480,1,x=>cfg.BadgeWidth=x);
                    form.Children.Add(Gap(Note("拖动浮岛两侧调宽，双击恢复默认。"),4,10));
                    break;
                case "外观":
                    Pick("外观",new[]{"透明玻璃","跟随系统","浅色","深色"},cfg.Appearance,x=>cfg.Appearance=x);
                    Pick("浮岛形态",new[]{"贴合屏幕上沿","悬浮胶囊"},cfg.Pill ? "悬浮胶囊" : "贴合屏幕上沿",x=>cfg.Pill=x=="悬浮胶囊");
                    Pick("运行状态球",new[]{"绸带","微粒","雾光"},cfg.Effect,x=>cfg.Effect=x);
                    ToggleOption("启用动效",cfg.Animate,x=>cfg.Animate=x);
                    SliderOption("动效与滚动速度",cfg.Speed,.3,2,.1,x=>cfg.Speed=x,"×");
                    SliderOption("玻璃通透度",cfg.Clarity,0,1,.01,x=>cfg.Clarity=x,"%");
                    SliderOption("边缘高光",cfg.Edge,0,1,.01,x=>cfg.Edge=x,"%");
                    SliderOption("展开圆角",cfg.Radius,12,44,1,x=>cfg.Radius=x);
                    form.Children.Add(Gap(Note("系统关闭动画后，状态球和文字会保持静止。"),4,10));
                    break;
                case "内容":
                    ToggleOption("隐私模式",cfg.Privacy,x=>{cfg.Privacy=x;Rescan();});
                    form.Children.Add(Gap(Note("隐藏项目名、会话标题、公开进度、命令片段、积分和用量分布。"),4,0,0,5));
                    form.Children.Add(Rule());
                    ToggleOption("项目名",cfg.Project,x=>cfg.Project=x,!cfg.Privacy);
                    ToggleOption("任务耗时",cfg.Elapsed,x=>cfg.Elapsed=x);
                    ToggleOption("最新公开进度",cfg.Summary,x=>cfg.Summary=x,!cfg.Privacy);
                    ToggleOption("本轮 Token",cfg.Tokens,x=>cfg.Tokens=x);
                    ToggleOption("请求输出速度",cfg.SpeedInfo,x=>cfg.SpeedInfo=x);
                    ToggleOption("子任务入口",cfg.Children,x=>cfg.Children=x);
                    ToggleOption("命令输出片段",cfg.Output,x=>
                    {
                        if (x && MessageBox.Show(options,"允许显示本地命令输出的前 600 个字符？自动遮盖可能遗漏敏感信息。",
                            "余量 · 命令输出",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                        cfg.Output=x; Rescan();
                    },!cfg.Privacy);
                    break;
                case "监控":
                    ToggleOption("任务结束后接续未完成任务",cfg.Next,x=>cfg.Next=x);
                    form.Children.Add(Gap(Note("结算保留 3 秒，优先选择当前范围内待确认的会话。右键会话可设为优先。"),4,0,0,5));
                    form.Children.Add(Rule());
                    ToggleOption("显示胶囊",cfg.Badge,x=>cfg.Badge=x);
                    Pick("指标组合",Modes,cfg.BadgeMode,x=>cfg.BadgeMode=x);
                    if (cfg.BadgeMode=="自定义")
                    {
                        for (int i=0;i<cfg.Custom.Length;i++)
                        {
                            int index=i;
                            var combo=new ComboBox {ItemsSource=Metrics,SelectedItem=cfg.Custom[i],Width=220};
                            combo.SelectionChanged+=delegate {cfg.Custom[index]=(string)combo.SelectedItem;Apply(false);};
                            form.Children.Add(Gap(Pair(Label("指标 "+(i+1)),combo),4,5,4,5));
                        }
                        form.Children.Add(Link(cfg.Custom.Length==2 ? "添加第三项" : "移除第三项",delegate
                        {cfg.Custom=cfg.Custom.Length==2 ? cfg.Custom.Concat(new[]{"短周期"}).ToArray() : cfg.Custom.Take(2).ToArray();Apply();}));
                    }
                    form.Children.Add(Rule());
                    Pick("实时桌面面板",new[]{"关闭","小号","中号"},cfg.Desktop,x=>cfg.Desktop=x);
                    form.Children.Add(Gap(Note("桌面面板可拖动，点击查看完整分析。"),4,6));
                    break;
                case "数据源":
                    form.Children.Add(Pair(Label("本地数据",TextColor,15,true), Link("重新检查",delegate {Rescan();RefreshDiagnostics();})));
                    form.Children.Add(Gap(Note("本地只读，按本机日期汇总。各工具的账户额度分别显示。"),0,7,0,8));
                    diagnostics=Stack();form.Children.Add(diagnostics);RefreshDiagnostics();
                    break;
                default:
                    ToggleOption("悬停展开，移开收起",cfg.Hover,x=>cfg.Hover=x);
                    ToggleOption("任务状态和低额度提醒",cfg.Alerts,x=>cfg.Alerts=x);
                    var displays=new[]{"主显示器"}.Concat(Forms.Screen.AllScreens.Select(s=>s.DeviceName)).ToArray();
                    Pick("显示器",displays,cfg.Screen=="" ? "主显示器" : cfg.Screen,x=>cfg.Screen=x=="主显示器" ? "" : x);
                    ToggleOption("登录时启动",persist && LoginEnabled(),SetLogin,persist);
                    break;
            }
            optionScroll=new ScrollViewer {Content=Tile(form,16),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            dock.Children.Add(optionScroll);
            optionScroll.ScrollToVerticalOffset(offset); options.Content=dock;
        }

        const string LoginKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        bool LoginEnabled()
        {
            using (var key=Registry.CurrentUser.OpenSubKey(LoginKey))
                return key!=null && (key.GetValue("QuotaFlow") as string)=="\""+Forms.Application.ExecutablePath+"\"";
        }
        void SetLogin(bool value)
        {
            if (!persist) return;
            try
            {
                using (var key=Registry.CurrentUser.CreateSubKey(LoginKey))
                {
                    if (value) key.SetValue("QuotaFlow","\""+Forms.Application.ExecutablePath+"\"");
                    else if (LoginEnabled()) key.DeleteValue("QuotaFlow",false);
                }
            }
            catch (Exception) { MessageBox.Show(options,"无法修改当前用户的登录启动项。","余量"); }
        }

        static TextBlock Centered(string name)
        {
            var label=Label(name,TextColor,13,true);
            label.TextAlignment=TextAlignment.Center;
            return label;
        }

        void RefreshDiagnostics()
        {
            if (diagnostics==null) return;
            diagnostics.Children.Clear();
            if (board.Indexing) diagnostics.Children.Add(Label("索引中  "+board.Read+" / "+board.Files,Mint,12,true));
            foreach (var name in Tools.Skip(1))
            {
                var sessions=board.Items.Where(s=>s.Tool==name).ToList();
                var latest=sessions.Select(s=>s.Updated).DefaultIfEmpty().Max();
                var q=board.Quota(name);
                var panel=Stack(Pair(Line(Mark(name,16),Gap(Label(name,Brand(name),13,true),6)),
                    Label(latest==DateTime.MinValue ? "无记录" : "最近记录 "+latest.ToString("M 月 d 日 HH:mm"),Muted,11)));
                panel.Children.Add(Gap(Label("会话 "+sessions.Count+" 条     可计量 "+sessions.Count(s=>s.Days.Count>0)+" 条     额度 · "+
                    (!q.Any() ? "暂无快照" : q.Any(x=>!x.Expired) ? "有效" : "待更新"),TextColor,12),0,6));
                if (board.HasIssue(name)) panel.Children.Add(Note("部分记录不可读，请检查文件格式和访问权限。",Amber));
                if (name=="DSH" && board.MissingZstd) panel.Children.Add(Note("未找到 zstd.exe。",Amber));
                if (name=="Claude Code" && q.Any()) panel.Children.Add(Note("额度来自 Claude 桌面账户，CLI 账号可能不同。"));
                diagnostics.Children.Add(Gap(Tile(panel,10,13),0,6));
            }
        }

        void UpdateDesktop()
        {
            if (cfg.Desktop=="关闭") { if (desktop!=null) desktop.Close();return; }
            if (desktop==null)
            {
                var area=WorkArea();
                desktop=new Window { WindowStyle=WindowStyle.None, AllowsTransparency=true, Background=Brushes.Transparent,
                    ResizeMode=ResizeMode.NoResize, SizeToContent=SizeToContent.Height, ShowInTaskbar=false,ShowActivated=false,
                    FontFamily=FontFamily, Title="余量 · 实时面板", Left=cfg.DesktopX<0 ? area.Right-340 : cfg.DesktopX,
                    Top=cfg.DesktopY<0 ? area.Top+90 : cfg.DesktopY };
                desktop.Closed+=delegate {desktop=null;};
                desktop.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e)
                {
                    desktopPress=e.GetPosition(desktop);desktopMoved=false;desktop.CaptureMouse();
                };
                desktop.MouseMove+=delegate(object sender,MouseEventArgs e)
                {
                    if (!desktop.IsMouseCaptured) return;
                    var delta=e.GetPosition(desktop)-desktopPress;
                    if (!desktopMoved && delta.Length<4) return;
                    desktopMoved=true; desktop.Left+=delta.X;desktop.Top+=delta.Y;
                };
                desktop.MouseLeftButtonUp+=delegate
                {
                    desktop.ReleaseMouseCapture();
                    if (desktopMoved) {cfg.DesktopX=desktop.Left;cfg.DesktopY=desktop.Top;Save();}
                    else ShowAnalysis();
                };
            }
            bool medium=cfg.Desktop=="中号";
            desktop.Width=medium ? 316 : 224;
            var today=Sum(scope.Where(x=>x.Tool==CurrentTool),DateTime.Today,DateTime.Today.AddDays(1));
            var rows=Stack(Pair(Line(Mark(CurrentTool,17),Gap(Label(CurrentTool,Brand(CurrentTool),13,true),6)),Label("今日",Muted,11)),
                Gap(Row(Figure("Token",Amount(today.Total),TextColor,18),Figure("缓存命中",today.Hit,Mint,18)),0,10));
            var limits=board.Quota(CurrentTool).ToArray();
            if (limits.Length>0) rows.Children.Add(Gap(Row(limits.Select((q,i)=>Prefix(Gap(Ring(q,i==0 ? Mint : Violet,39),0,0,6),
                Label(q.Label,Muted,11,true))).ToArray()),0,12));
            if (medium) rows.Children.Add(Gap(Label(roots.Count(x=>x.Live)+" 进行中     "+roots.Count(x=>x.Status=="待确认")+" 待确认",Muted,11,true),0,10));
            var surface=Tile(rows,14,20);surface.Background=Surface();desktop.Content=surface;
            if (!desktop.IsVisible) desktop.Show();
        }
    }
}
