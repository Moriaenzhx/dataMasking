using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenPrivacy
{
    internal sealed class ReviewSurface : FrameworkElement
    {
        internal Picture Document;
        internal IList<Field> Fields;
        internal Field Selected;
        internal bool Preview, Drawing;
        internal BitmapSource Output;
        internal Action<Int32Rect> AddArea;
        internal Action<Field> SelectField;
        private Point? origin;
        private Point cursor;
        private readonly Pen normal = MakePen(26, 177, 153, 1.3);
        private readonly Pen selected = MakePen(255, 170, 62, 2.2);
        private readonly Pen manual = MakePen(74, 130, 235, 1.5);
        private readonly Brush tint = new SolidColorBrush(Color.FromArgb(22, 26, 177, 153));

        private static Pen MakePen(byte r, byte g, byte b, double width)
        {
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(r, g, b)), width);
            pen.Freeze();
            return pen;
        }

        private double ScaleX { get { return ActualWidth / Document.Width; } }
        private double ScaleY { get { return ActualHeight / Document.Height; } }
        private Rect Display(Int32Rect rect)
        {
            return new Rect(rect.X * ScaleX, rect.Y * ScaleY, rect.Width * ScaleX, rect.Height * ScaleY);
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (Document == null || ActualWidth <= 0) return;
            var canvas = new Rect(0, 0, ActualWidth, ActualHeight);
            dc.DrawRectangle(Brushes.White, null, canvas);
            BitmapSource source = Preview ? Output : Document.Image;
            if (source != null) dc.DrawImage(source, canvas);
            if (Preview) return;
            foreach (var f in Fields)
            {
                if (!f.Enabled || f == Selected) continue;
                dc.DrawRectangle(tint, f.Kind == FieldKind.Manual ? manual : normal, Display(f.Bounds));
            }
            if (Selected != null) dc.DrawRectangle(null, selected, Display(Selected.Bounds));
            if (origin.HasValue) dc.DrawRectangle(tint, manual, new Rect(origin.Value, cursor));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (Preview || Document == null) return;
            Point p = e.GetPosition(this);
            if (Drawing)
            {
                origin = cursor = p;
                CaptureMouse();
            }
            else
            {
                Field hit = null;
                foreach (var f in Fields)
                {
                    if (Display(f.Bounds).Contains(p) && (hit == null ||
                        f.Bounds.Width * (long)f.Bounds.Height < hit.Bounds.Width * (long)hit.Bounds.Height)) hit = f;
                }
                if (SelectField != null) SelectField(hit);
            }
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!origin.HasValue) return;
            cursor = Clamp(e.GetPosition(this));
            InvalidateVisual();
        }
        private Point Clamp(Point p)
        {
            return new Point(Math.Max(0, Math.Min(ActualWidth, p.X)), Math.Max(0, Math.Min(ActualHeight, p.Y)));
        }
        internal Int32Rect ToImageArea(Point from, Point to)
        {
            var rect = new Rect(Clamp(from), Clamp(to));
            return Document.Clip((int)Math.Floor(rect.Left / ScaleX), (int)Math.Floor(rect.Top / ScaleY),
                (int)Math.Ceiling(rect.Right / ScaleX), (int)Math.Ceiling(rect.Bottom / ScaleY));
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!origin.HasValue) return;
            var area = ToImageArea(origin.Value, e.GetPosition(this));
            EndDrag();
            if (area.Width >= 2 && area.Height >= 2 && AddArea != null) AddArea(area);
            e.Handled = true;
        }
        internal void EndDrag()
        {
            origin = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
        }
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            origin = null;
            InvalidateVisual();
        }
    }
}
