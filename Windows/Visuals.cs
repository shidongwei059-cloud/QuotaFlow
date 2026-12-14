using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Xml;
using Shape = System.Windows.Shapes.Path;

namespace QuotaFlow
{
    partial class Island
    {
        static readonly Dictionary<string, Geometry> marks = new Dictionary<string, Geometry>();
        static readonly Dictionary<string, SolidColorBrush> brushes = new Dictionary<string, SolidColorBrush>();
        static bool light;
        static string TextColor { get { return light ? "#142033" : "#FFFFFF"; } }
        static string Muted { get { return light ? "#43556A" : "#C2C5CB"; } }
        static string Soft { get { return light ? "#586878" : "#969CA6"; } }
        static string Mint { get { return light ? "#00695E" : "#70FFDE"; } }
        static string Violet { get { return light ? "#6635AA" : "#C6B4FF"; } }
        static string Amber { get { return light ? "#9D4A04" : "#FFB460"; } }
        static string Plate { get { return light ? "#71FFFFFF" : "#5B030914"; } }

        internal static SolidColorBrush Ink(string hex)
        {
            SolidColorBrush brush;
            if (brushes.TryGetValue(hex,out brush)) return brush;
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            brushes[hex] = brush;
            return brush;
        }

        static string Alpha(string color, double n)
        {
            return "#" + ((int)(255*Math.Max(0,Math.Min(1,n)))).ToString("X2") + color.Substring(color.Length-6);
        }

        static LinearGradientBrush Gradient(double angle, params string[] colors)
        {
            var brush = new LinearGradientBrush(Ink(colors.First()).Color, Ink(colors.Last()).Color, angle);
            for (int i=1;i<colors.Length-1;i++)
                brush.GradientStops.Add(new GradientStop(Ink(colors[i]).Color,(double)i/(colors.Length-1)));
            brush.Freeze();
            return brush;
        }

        internal static string Stage(string name, bool day)
        {
            switch (name)
            {
                case "运行中": return day ? "#00695E" : "#70FFDE";
                case "思考中": return day ? "#6635AA" : "#C6B4FF";
                case "待确认": return day ? "#9D4A04" : "#FFB460";
                case "已完成": return day ? "#127339" : "#82F59A";
                case "失败": return day ? "#B42332" : "#FF8981";
                default: return day ? "#566275" : "#B5BDC6";
            }
        }

        static string Brand(string name)
        {
            switch (name)
            {
                case "Codex": return Mint;
                case "Claude Code": return light ? "#9E4116" : "#FFAB71";
                case "Antigravity": return light ? "#155CA7" : "#83C3FF";
                case "DSH": return light ? "#274DA7" : "#94B6FF";
                default: return TextColor;
            }
        }

        static FrameworkElement Mark(string tool, double size)
        {
            if (tool == "全部") return Glyph("全部",size*.76, TextColor);
            string name = tool == "Codex" ? "ChatGPT" : tool == "Claude Code" ? "Claude" : tool == "DSH" ? "DeepSeek" : "Antigravity";
            Geometry geo;
            if (!marks.TryGetValue(name,out geo))
            {
                var doc = new XmlDocument { XmlResolver = null };
                using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name+".svg"))
                    doc.Load(resource);
                var path = (XmlElement)doc.GetElementsByTagName("path")[0];
                geo = Geometry.Parse("F1 " + path.GetAttribute("d"));
                geo.Freeze();
                marks[name] = geo;
            }
            Brush fill = Ink(tool=="Claude Code" ? "#E07A51" : TextColor);
            if (name=="Antigravity") fill = Gradient(90,"#FD6656","#FAAC3D","#3EBE8D","#4595FF","#2989FE");
            return new Shape { Width=size,Height=size,Data=geo,Stretch=Stretch.Uniform,Fill=fill,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
        }

        static Shape Glyph(string kind, double size, string color)
        {
            string path;
            bool filled = false;
            switch (kind)
            {
                case "全部": filled=true; path="M0,0H7V7H0Z M9,0H16V7H9Z M0,9H7V16H0Z M9,9H16V16H9Z"; break;
                case "项目": filled=true; path="M0,3 Q0,1 2,1 H6 L8,3 H17 Q19,3 19,5 V14 Q19,16 17,16 H2 Q0,16 0,14 Z M2,5 V6 H17 V5 Z"; break;
                case "设置": path="M0,2H10 M14,2H18 M0,8H4 M8,8H18 M0,14H9 M13,14H18 M10,2A2,2 0 1 1 14,2 A2,2 0 1 1 10,2 M4,8A2,2 0 1 1 8,8 A2,2 0 1 1 4,8 M9,14A2,2 0 1 1 13,14 A2,2 0 1 1 9,14"; break;
                case "固定": case "取消固定": filled=kind=="取消固定"; path="M3,0H13Q15,1 13,3L11,4V8L15,11V12H9L8,18L7,12H1V11L5,8V4L3,3Q1,1 3,0Z";break;
                case "收起": path="M1,9L9,1L17,9";break;
                case "右": path="M1,1L8,8L1,15";break;
                case "任务": path="M0,10H5L7,0L11,19L14,5L16,10H20";break;
                case "统计": filled=true; path="M0,9Q0,8 1,8H4Q5,8 5,9V17H0Z M7,5Q7,4 8,4H11Q12,4 12,5V17H7Z M14,1Q14,0 15,0H18Q19,0 19,1V17H14Z"; break;
                case "额度": path="M1,10 A9,9 0 1 1 19,10 A9,9 0 1 1 1,10 M10,10L14,5 M5,10H5.5 M6,6H6.5 M10,5H10.5 M15,10H15.5 M10,14H10.5";break;
                case "声波": path="M0,7V9 M3,5V11 M6,1V15 M9,3V13 M12,5V11 M15,7V9"; break;
                case "暂停": filled=true; path="M0,0H4V14H0Z M7,0H11V14H7Z";break;
                case "继续": filled=true; path="M0,0L12,7L0,14Z";break;
                case "刷新": path="M15,6A7,7 0 1 0 15,11 M15,1V6H10";break;
                default: path="M1,1L9,9L17,1";break;
            }
            return new Shape { Width=size, Height=size, Data=Geometry.Parse(path), Stretch=Stretch.Uniform,
                Fill=filled ? Ink(color) : null, Stroke=filled ? null : Ink(color), StrokeLineJoin=PenLineJoin.Round,
                StrokeThickness=kind=="声波" ? 1.8 : 1.4,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center };
        }

        static TextBlock Label(string text,string color=null,double size=13,bool bold=false)
        {
            return new TextBlock { Text=text, Foreground=Ink(color ?? TextColor), FontSize=size, TextTrimming=TextTrimming.CharacterEllipsis,
                VerticalAlignment=VerticalAlignment.Center,FontWeight=bold ? FontWeights.SemiBold : FontWeights.Medium };
        }

        static TextBlock Note(string text,string color=null,double size=11)
        {
            var t=Label(text,color ?? Muted,size);
            t.TextWrapping=TextWrapping.Wrap;
            return t;
        }

        static T Gap<T>(T item,double left=0,double top=0,double right=0,double bottom=0) where T:FrameworkElement
        {
            item.Margin=new Thickness(left,top,right,bottom);
            return item;
        }

        static StackPanel Stack(params UIElement[] children)
        {
            var stack=new StackPanel();
            foreach (var child in children) if (child!=null) stack.Children.Add(child);
            return stack;
        }

        static StackPanel Line(params UIElement[] children)
        {
            var line=Stack(children);
            line.Orientation=Orientation.Horizontal;
            line.VerticalAlignment=VerticalAlignment.Center;
            return line;
        }

        static DockPanel Pair(UIElement left, UIElement right)
        {
            var dock = new DockPanel();
            DockPanel.SetDock(right,Dock.Right);
            dock.Children.Add(right); dock.Children.Add(left);
            return dock;
        }

        static DockPanel Prefix(UIElement left, UIElement right)
        {
            var dock=new DockPanel();
            DockPanel.SetDock(left,Dock.Left);
            dock.Children.Add(left); dock.Children.Add(right);
            return dock;
        }

        static Grid Row(params UIElement[] children)
        {
            var g=new Grid();
            foreach(var child in children)
            {
                Grid.SetColumn(child,g.ColumnDefinitions.Count);
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(child);
            }
            return g;
        }

        static Border Box(UIElement child,string color,double radius,double pad)
        {
            return new Border { Child=child, Background=Ink(color),CornerRadius=new CornerRadius(radius),Padding=new Thickness(pad) };
        }

        static Border Stroke(Border box,string color,double width=.8)
        {
            box.BorderBrush=Ink(color); box.BorderThickness=new Thickness(width);
            return box;
        }

        static Border Tile(UIElement content,double pad=14,double radius=18)
        {
            return Stroke(Box(content,Plate,radius,pad),Alpha(TextColor,.19));
        }

        static Border Rule(double margin=10)
        {
            return Gap(new Border { Background=Ink(Alpha(TextColor,.19)), Height=1 },0,margin,0,margin);
        }

        static Border Click(Border box,Action run,string name=null)
        {
            if (name!=null) { AutomationProperties.SetName(box,name); box.ToolTip=name; }
            box.Cursor=Cursors.Hand;
            box.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) { e.Handled=true; run(); };
            box.MouseEnter+=delegate { box.Opacity=.82; };
            box.MouseLeave+=delegate { box.Opacity=1; };
            return box;
        }

        static Border Link(string text,Action run,string color=null,double size=12)
        {
            return Click(Box(Label(text,color ?? Mint,size,true),"#00000000",5,1),run,text);
        }

        static Border Circle(string name,Action run,bool active=false)
        {
            var box=Box(Glyph(name,name=="设置" ? 13 : 12,active ? Mint : TextColor),Alpha(active ? Mint : TextColor,active ? .19 : .1),14,0);
            box.Width=box.Height=28;
            return Click(Stroke(box,Alpha(active ? Mint : TextColor,active ? .65 : .26)),run,name);
        }

        static Border Chip(string text, bool on, Action action)
        {
            var t=Label(text,on ? TextColor : Muted,12,on);
            t.TextAlignment=TextAlignment.Center;
            var chip=Box(t,Alpha(TextColor,on ? .18 : .025),14,4);
            return Click(Stroke(chip,Alpha(TextColor,on ? .26 : .08)),action,text);
        }

        static Border Segment(UIElement content, bool on, string name, Action action, bool nav=false)
        {
            string color=nav ? TextColor : Brand(name);
            var box=Box(content,Alpha(color,on ? (nav ? .20 : .16) : 0),18,0);
            box.Height=nav ? 32 : 28;
            return Click(Stroke(box,Alpha(color,on ? .32 : 0)),action,name);
        }

        static Border Strip(UIElement content,bool nav=false)
        {
            var track=Box(content,Plate,22,nav ? 3 : 2.3);
            if (nav) track.Background=Gradient(82,Alpha(TextColor,.10),Alpha(TextColor,.056),Alpha(TextColor,.083));
            return Stroke(track,Alpha(TextColor,nav ? .24 : .13),.75);
        }

        static Border Bar(double fraction,string color=null,double h=5)
        {
            fraction=Math.Min(1,Math.Max(0,fraction));
            var grid=new Grid {Height=h,VerticalAlignment=VerticalAlignment.Center};
            grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(fraction,GridUnitType.Star)});
            grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1-fraction,GridUnitType.Star)});
            grid.Children.Add(new Border {Background=Ink(color ?? Mint),CornerRadius=new CornerRadius(h/2)});
            var box=Box(grid,Alpha(TextColor,.15),h/2,0);
            box.VerticalAlignment=VerticalAlignment.Center;
            return box;
        }

        static StackPanel Figure(string name,string value,string color=null,double size=15)
        {
            return Stack(Label(name,Muted,11,true),Gap(Label(value,color,size,true),0,3));
        }

        static string Amount(double n)
        {
            return n>=1e9 ? (n/1e9).ToString("0.##")+"B" : n>=1e6 ? (n/1e6).ToString("0.##")+"M" :
                n>=1000 ? (n/1000).ToString("0.#")+"K" : n.ToString("0");
        }

        static string Duration(double seconds)
        {
            var span=TimeSpan.FromSeconds(Math.Max(0,seconds));
            return (span.TotalHours>=1 ? ((int)span.TotalHours).ToString("00")+":" : "")+
                span.Minutes.ToString("00")+":"+span.Seconds.ToString("00");
        }

        static string Interval(TimeSpan span)
        {
            return span.TotalDays>=1 ? span.Days+" 天 "+span.Hours+" 时" : span.TotalHours>=1 ?
                span.Hours+" 时 "+span.Minutes+" 分" : span.TotalMinutes>=1 ? span.Minutes+" 分" : "不到 1 分钟";
        }

        string lyric="";
        DateTime lyricStart;
        FrameworkElement Marquee(string text,string color,double size)
        {
            var label=Label(text,color,size,true);
            label.TextTrimming=TextTrimming.None;
            var clip=new Grid { ClipToBounds=true, Height=size+7,VerticalAlignment=VerticalAlignment.Center };
            var line=Line(label);
            var host=new Canvas { ClipToBounds=true,Height=size+5 };
            host.Children.Add(line);
            clip.Children.Add(host);
            if (lyric=="" || !text.StartsWith(lyric,StringComparison.Ordinal)) lyricStart=DateTime.Now;
            lyric=text;
            host.Loaded+=delegate
            {
                double length=label.ActualWidth;
                if (!cfg.Motion || length<=host.ActualWidth+1) return;
                line.Children.Add(Gap(Label(text,color,size,true),34));
                var offset=new TranslateTransform();
                line.RenderTransform=offset;
                var seconds=.75+(length+34)/(34*cfg.Speed);
                var move=new DoubleAnimationUsingKeyFrames {RepeatBehavior=RepeatBehavior.Forever,Duration=TimeSpan.FromSeconds(seconds)};
                move.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.75))));
                move.KeyFrames.Add(new LinearDoubleKeyFrame(-length-34,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
                move.BeginTime=TimeSpan.FromSeconds(-((DateTime.Now-lyricStart).TotalSeconds%seconds));
                offset.BeginAnimation(TranslateTransform.XProperty,move);
            };
            return clip;
        }
    }
}
