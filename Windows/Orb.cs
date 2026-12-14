using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuotaFlow
{
    // The original StatusOrb uses a 72-point sphere with 16 points of bloom on each side.
    sealed class Orb : FrameworkElement
    {
        readonly string state, effect;
        readonly double speed;
        readonly bool small;
        readonly Color tint, companion;
        readonly DispatcherTimer timer;
        readonly DateTime flash;
        static readonly DateTime epoch = DateTime.UtcNow;

        public Orb(string status, double size, Settings cfg, DateTime pulse)
        {
            state = status;
            flash = pulse;
            effect = cfg.Effect;
            Width = Height = size;
            IsHitTestVisible = false;
            small = size < 42;
            speed = cfg.Motion ? cfg.Speed : 0;
            tint = Island.Ink(Island.Stage(state, false)).Color;
            companion = state == "思考中" ? Color.FromRgb(122,74,255) : state == "运行中" ? Color.FromRgb(10,140,255) :
                state == "已完成" ? Colors.LimeGreen : state == "待确认" || state == "失败" ? Colors.Red : Colors.Gray;
            if (speed == 0 || (state != "运行中" && state != "思考中" && (DateTime.Now - flash).TotalSeconds > 1.4)) return;
            timer = new DispatcherTimer(DispatcherPriority.Render);
            timer.Interval = TimeSpan.FromMilliseconds(small ? 42 : 34);
            timer.Tick += delegate
            {
                if (state != "运行中" && state != "思考中" && (DateTime.Now - flash).TotalSeconds * speed > 1.4) timer.Stop();
                if (IsVisible) InvalidateVisual();
            };
            Loaded += delegate { timer.Start(); };
            Unloaded += delegate { timer.Stop(); };
        }

        static SolidColorBrush Paint(Color c, double alpha = 1)
        {
            return new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Min(1,Math.Max(0,alpha))), c.R,c.G,c.B));
        }

        static void Glow(DrawingContext dc, Color c, double x, double y, double r, double opacity)
        {
            dc.DrawEllipse(new RadialGradientBrush(Paint(c,opacity).Color, Paint(c,0).Color),null,new Point(x,y),r,r);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double time = (DateTime.UtcNow - epoch).TotalSeconds * speed;
            double age = speed == 0 ? 2 : (DateTime.Now - flash).TotalSeconds * speed;
            var zero = new Point();
            dc.PushTransform(new TranslateTransform(Width/2,Height/2));
            dc.PushTransform(new ScaleTransform(Width/72,Height/72));
            Glow(dc,tint,0,0,52,.42);
            if (age >= 0 && age < 1.4)
                dc.DrawEllipse(null,new Pen(Paint(tint,1-age/1.4),2),zero,36+age*9,36+age*9);
            dc.PushClip(new EllipseGeometry(zero,36,36));
            var glass = new RadialGradientBrush { Center = new Point(.53,.43), GradientOrigin = new Point(.53,.43), RadiusX = .625, RadiusY = .625 };
            glass.GradientStops.Add(new GradientStop(Color.FromRgb(5,15,31),0));
            glass.GradientStops.Add(new GradientStop(Color.FromRgb(9,23,41),.58));
            glass.GradientStops.Add(new GradientStop(Paint(companion,.72).Color,.85));
            glass.GradientStops.Add(new GradientStop(tint,1));
            dc.DrawEllipse(glass,null,zero,36,36);
            Glow(dc,tint,-15 + 6*Math.Cos(time),-13 + 7*Math.Sin(time),36,.55);
            Glow(dc,companion,18*Math.Cos(time),14,30,.59);
            if (state == "运行中") Ribbons(dc,time);
            else if (state == "思考中")
            {
                Glow(dc,tint,0,0,25,.8);
                for (int i=0;i<3;i++)
                {
                    dc.PushTransform(new RotateTransform(i*60 + time*35));
                    dc.DrawEllipse(null,new Pen(Paint(Colors.White,.9),1.7),zero,26,11+4*Math.Sin(time*1.7+i));
                    double a = time*2.4+i*2;
                    dc.DrawEllipse(Brushes.White,null,new Point(26*Math.Cos(a),(11+4*Math.Sin(time*1.7+i))*Math.Sin(a)),2.7,2.7);
                    dc.Pop();
                }
                dc.DrawEllipse(Brushes.White,null,zero,3,3);
            }
            else
            {
                dc.DrawEllipse(Paint(Colors.Black,.38), new Pen(Paint(tint,.75),1.2),zero,17,17);
                var line = new Pen(Brushes.White,5) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round };
                string path = state == "待确认" ? "M -5,-6 L -5,6 M 5,-6 L 5,6" :
                    state == "已完成" ? "M -8,0 L -2,6 L 9,-7" : state == "失败" ? "M -6,-6 L6,6 M -6,6 L6,-6" :
                    state == "已停止" ? "M -6,-6 L6,-6 6,6 -6,6 Z" : "M -8,0 L8,0";
                dc.DrawGeometry(null,line,Geometry.Parse(path));
            }
            dc.PushTransform(new RotateTransform(-30));
            dc.DrawEllipse(new LinearGradientBrush(Paint(Colors.White,.54).Color,Paint(Colors.White,0).Color,70),null,new Point(0,-20),28,13);
            dc.Pop();
            var rim = new LinearGradientBrush(Colors.White,tint,48);
            rim.GradientStops.Add(new GradientStop(Paint(tint,.48).Color,.33));
            rim.GradientStops.Add(new GradientStop(Paint(Colors.White,.12).Color,.68));
            dc.DrawEllipse(null,new Pen(rim,small ? 2 : 1.3),zero,35.1,35.1);
            dc.DrawGeometry(null,new Pen(Paint(Colors.White,.78),small ? 1.7 : .94),Geometry.Parse("M -28.8,-15.3 A 32.6,32.6 0 0 1 -5,-32.2"));
            dc.Pop(); dc.Pop(); dc.Pop();
        }

        void Ribbons(DrawingContext dc, double t)
        {
            Glow(dc,tint,18*Math.Sin(t*1.6),11*Math.Cos(t*1.3),effect == "雾光" ? 31 : 19,.57);
            dc.PushTransform(new RotateTransform(-24 + 8.6*Math.Sin(t*.6)));
            int lines = effect == "绸带" ? (small ? 6 : 16) : 3, steps = small ? 18 : 44;
            for (int sheet=0;sheet<2;sheet++)
            {
                double phase = sheet*Math.PI*.84;
                Color color = sheet == 0 ? tint : companion;
                for (int i=0;i<lines;i++)
                {
                    double offset = (double)i/(lines-1)-.5;
                    double wave = Math.Cos(offset*2.6-t*.72+phase)*7.9;
                    var path = new StreamGeometry();
                    using (var g = path.Open())
                    {
                        for (int j=0;j<=steps;j++)
                        {
                            double u = (double)j/steps;
                            double y = offset*15+Math.Sin(u*5.55-t*1.53+offset*1.75+phase)*10.9+
                                Math.Sin(u*8.2+t*1.4+phase)*3.7+Math.Sin(u*Math.PI)*wave;
                            var p = new Point(88*u-44,y);
                            if (j==0) g.BeginFigure(p,false,false); else g.LineTo(p,true,false);
                        }
                    }
                    bool edge = i == 0 || i == lines-1;
                    dc.DrawGeometry(null,new Pen(Paint(edge && sheet == 0 ? Colors.White : color,
                        effect != "绸带" ? .22 : edge ? .91 : .46),edge ? 1 : .5),path);
                }
            }
            for (int i=0;i<(effect=="微粒" ? 55 : small ? 10 : 24);i++)
            {
                double angle=t*(1+i%4*.12)+i*2.39;
                double r=8+i*11%28;
                dc.DrawEllipse(Paint(i%3==0 ? Colors.White : tint,.68+.31*Math.Sin(i+t)),null,
                    new Point(Math.Cos(angle)*r,Math.Sin(angle*.87)*r*.72),.95,.95);
            }
            dc.Pop();
        }
    }
}
