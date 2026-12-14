using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace QuotaFlow
{
    // Attached top corners curve out to the display edge instead of clipping the header.
    sealed class SurfaceShape : FrameworkElement
    {
        public Brush Fill, Rim;
        public double Radius;
        public bool Pill;
        protected override void OnRender(DrawingContext dc)
        {
            double w=ActualWidth,h=ActualHeight,r=Math.Min(Radius,h/2);
            if (w<32 || h<10) return;
            var pen=new Pen(Rim,1.25);
            if (Pill) { dc.DrawRoundedRectangle(Fill,pen,new Rect(.7,.7,w-1.4,h-1.4),r,r);return; }
            var outline=new StreamGeometry();
            using (var p=outline.Open())
            {
                p.BeginFigure(new Point(0,.5),true,true);
                p.LineTo(new Point(w,.5),true,false);
                p.QuadraticBezierTo(new Point(w-9,.5),new Point(w-9,9),true,false);
                p.LineTo(new Point(w-9,h-r),true,false);
                p.QuadraticBezierTo(new Point(w-9,h-.7),new Point(w-9-r,h-.7),true,false);
                p.LineTo(new Point(9+r,h-.7),true,false);
                p.QuadraticBezierTo(new Point(9,h-.7),new Point(9,h-r),true,false);
                p.LineTo(new Point(9,9),true,false);
                p.QuadraticBezierTo(new Point(9,.5),new Point(0,.5),true,false);
            }
            dc.DrawGeometry(Fill,pen,outline);
        }
    }

    sealed class IslandCurve : EasingFunctionBase
    {
        protected override double EaseInCore(double f)
        {
            double x=f*7.5;
            return (1-(1+x)*Math.Exp(-x))/(1-8.5*Math.Exp(-7.5));
        }
        protected override Freezable CreateInstanceCore() {return new IslandCurve();}
    }

    partial class Island
    {
        Orb activeOrb;
        DateTime motionEnd;

        void Transition(Grid panel,double oldWidth,double oldHeight,Point? origin,double oldDiameter)
        {
            if (!IsLoaded || oldWidth<=0 || oldHeight<=0) return;
            var interval=TimeSpan.FromSeconds(.34/cfg.Speed);
            motionEnd=DateTime.Now+interval;
            var curve=new IslandCurve {EasingMode=EasingMode.EaseIn};
            panel.Loaded+=delegate
            {
                if (panel.ActualHeight<1) return;
                var zoom=new ScaleTransform(1,1);
                panel.RenderTransformOrigin=new Point(.5,0);
                panel.RenderTransform=zoom;
                double x=Math.Min(1,oldWidth/Width),y=Math.Min(1,oldHeight/panel.ActualHeight);
                if (!expanded) { x=.98;y=.92; }
                if (origin.HasValue && activeOrb!=null && activeOrb.IsLoaded && page=="任务")
                {
                    var center=activeOrb.TranslatePoint(new Point(activeOrb.Width/2,activeOrb.Height/2),panel);
                    var to=new Point(center.X-Width/2,center.Y);
                    if (to.Y>0 && to.Y<panel.ActualHeight)
                    {
                        var offset=new TranslateTransform();
                        var scale=new ScaleTransform();
                        var motion=new TransformGroup();
                        motion.Children.Add(scale);motion.Children.Add(offset);
                        activeOrb.RenderTransformOrigin=new Point(.5,.5);
                        activeOrb.RenderTransform=motion;
                        double ratio=oldDiameter/activeOrb.Width;
                        offset.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(origin.Value.X/x-to.X,0,interval) { EasingFunction=curve });
                        offset.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(origin.Value.Y/y-to.Y,0,interval) { EasingFunction=curve });
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(ratio/x,1,interval) { EasingFunction=curve });
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(ratio/y,1,interval) { EasingFunction=curve });
                    }
                }
                zoom.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(x,1,interval) {EasingFunction=curve});
                zoom.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(y,1,interval) {EasingFunction=curve});
                panel.BeginAnimation(OpacityProperty,new DoubleAnimation(.62,1,interval));
            };
        }
    }
}
