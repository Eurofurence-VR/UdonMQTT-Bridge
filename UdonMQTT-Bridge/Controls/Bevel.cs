using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UdonMQTT_Bridge.Controls
{
    public enum BevelKind
    {
        /// <summary>Push button, scroll bar thumb.</summary>
        Button,
        /// <summary>Push button held down.</summary>
        Pressed,
        /// <summary>Window frame.</summary>
        Window,
        /// <summary>Text box, list, console.</summary>
        Field,
        /// <summary>One pixel deep, for values that cannot be edited.</summary>
        Status,
        /// <summary>One pixel high, for bars.</summary>
        Raised,
        /// <summary>Engraved line around a group.</summary>
        Etched,
    }

    /// <summary>A decorator with the 3D edges of the classic Windows controls.</summary>
    public class Bevel : Decorator
    {
        private static readonly Brush White  = Frozen(0xFF);
        private static readonly Brush Light  = Frozen(0xDF);
        private static readonly Brush Shadow = Frozen(0x80);
        private static readonly Brush Black  = Frozen(0x00);

        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
            nameof(Kind), typeof(BevelKind), typeof(Bevel),
            new FrameworkPropertyMetadata(BevelKind.Button,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty BackgroundProperty = Panel.BackgroundProperty.AddOwner(
            typeof(Bevel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty PaddingProperty = Control.PaddingProperty.AddOwner(
            typeof(Bevel), new FrameworkPropertyMetadata(new Thickness(), FrameworkPropertyMetadataOptions.AffectsMeasure));

        public BevelKind Kind { get => (BevelKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
        public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
        public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }

        private double Edge => Kind is BevelKind.Status or BevelKind.Raised ? 1 : 2;

        protected override Size MeasureOverride(Size constraint)
        {
            double w = 2 * Edge + Padding.Left + Padding.Right;
            double h = 2 * Edge + Padding.Top + Padding.Bottom;
            if (Child == null) return new Size(w, h);
            Child.Measure(new Size(Math.Max(0, constraint.Width - w), Math.Max(0, constraint.Height - h)));
            return new Size(Child.DesiredSize.Width + w, Child.DesiredSize.Height + h);
        }

        protected override Size ArrangeOverride(Size size)
        {
            // the content of a pressed button moves one pixel right and down
            double shift = Kind == BevelKind.Pressed ? 1 : 0;
            Child?.Arrange(new Rect(
                Edge + Padding.Left + shift, Edge + Padding.Top + shift,
                Math.Max(0, size.Width - 2 * Edge - Padding.Left - Padding.Right),
                Math.Max(0, size.Height - 2 * Edge - Padding.Top - Padding.Bottom)));
            return size;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 2 || h < 2) return;
            if (Background != null) dc.DrawRectangle(Background, null, new Rect(0, 0, w, h));

            switch (Kind)
            {
                case BevelKind.Button:
                    Frame(dc, 0, White, Black);
                    Frame(dc, 1, Light, Shadow);
                    break;
                case BevelKind.Pressed:
                    Frame(dc, 0, Black, Black);
                    Frame(dc, 1, Shadow, Shadow);
                    break;
                case BevelKind.Window:
                    Frame(dc, 0, Light, Black);
                    Frame(dc, 1, White, Shadow);
                    break;
                case BevelKind.Field:
                    Frame(dc, 0, Shadow, White);
                    Frame(dc, 1, Black, Light);
                    break;
                case BevelKind.Status:
                    Frame(dc, 0, Shadow, White);
                    break;
                case BevelKind.Raised:
                    Frame(dc, 0, White, Shadow);
                    break;
                case BevelKind.Etched:
                    Frame(dc, 0, Shadow, White);
                    Frame(dc, 1, White, Shadow);
                    break;
            }
        }

        private void Frame(DrawingContext dc, double i, Brush topLeft, Brush bottomRight)
        {
            double w = ActualWidth - 2 * i, h = ActualHeight - 2 * i;
            if (w < 2 || h < 2) return;
            dc.DrawRectangle(topLeft, null, new Rect(i, i, w - 1, 1));
            dc.DrawRectangle(topLeft, null, new Rect(i, i, 1, h - 1));
            dc.DrawRectangle(bottomRight, null, new Rect(i, i + h - 1, w, 1));
            dc.DrawRectangle(bottomRight, null, new Rect(i + w - 1, i, 1, h));
        }

        private static Brush Frozen(byte v)
        {
            var b = new SolidColorBrush(Color.FromRgb(v, v, v));
            b.Freeze();
            return b;
        }
    }
}
