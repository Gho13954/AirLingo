using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AirLingo.Desktop.Controls
{
    // A short-lived picture of the old theme covers the live page while the new
    // theme expands from the switch. No screenshots or frame timers are kept idle.
    public sealed class ThemeReveal : Control
    {
        private const double DurationSeconds = 0.48;
        private const double MaxSnapshotPixels = 4_000_000;
        private RenderTargetBitmap? _snapshot;
        private Size _size;
        private Rect _sourcePixels;
        private Point _origin;
        private double _radius, _maximumRadius;
        private long _started;
        private int _generation;

        public ThemeReveal() { IsHitTestVisible = false; IsVisible = false; ClipToBounds = true; }

        public void Prepare(Control page, Point origin, double renderScaling)
        {
            Size size = page.Bounds.Size;
            if (size.Width < 1 || size.Height < 1) { Clear(); return; }
            double scale = Math.Min(renderScaling, Math.Sqrt(MaxSnapshotPixels / (size.Width * size.Height)));
            var pixels = new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scale)), Math.Max(1, (int)Math.Ceiling(size.Height * scale)));
            var snapshot = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
            try { snapshot.Render(page); }
            catch { snapshot.Dispose(); throw; }
            // A second toggle captures the current reveal too, so it starts from
            // exactly what is on screen rather than flashing to a finished theme.
            Clear();
            _snapshot = snapshot;
            _size = size;
            // Bitmap source rectangles use physical pixels; the destination uses
            // logical units. Exclude the fractional padding from pixel rounding.
            _sourcePixels = new Rect(0, 0, size.Width * scale, size.Height * scale);
            _origin = new Point(Math.Clamp(origin.X, 0, size.Width), Math.Clamp(origin.Y, 0, size.Height));
            double x = Math.Max(_origin.X, size.Width - _origin.X), y = Math.Max(_origin.Y, size.Height - _origin.Y);
            _maximumRadius = Math.Sqrt(x * x + y * y) + 2;
            _radius = 0;
            IsVisible = true;
            InvalidateVisual();
        }

        public void Start()
        {
            if (_snapshot == null) return;
            if (TopLevel.GetTopLevel(this) is not { } top) { Clear(); return; }
            _started = Stopwatch.GetTimestamp();
            int generation = _generation;
            top.RequestAnimationFrame(_ => Advance(top, generation));
        }

        private void Advance(TopLevel top, int generation)
        {
            if (generation != _generation || _snapshot == null) return;
            double progress = Stopwatch.GetElapsedTime(_started).TotalSeconds / DurationSeconds;
            if (progress >= 1 || !top.IsVisible) { Clear(); return; }
            // Smooth acceleration/deceleration, with a clearly visible sweep across the page.
            double eased = progress * progress * (3 - 2 * progress);
            _radius = _maximumRadius * eased;
            InvalidateVisual();
            top.RequestAnimationFrame(_ => Advance(top, generation));
        }

        public override void Render(DrawingContext context)
        {
            if (_snapshot == null) return;
            var bounds = new Rect(Bounds.Size);
            if (_radius <= 0) { context.DrawImage(_snapshot, _sourcePixels, bounds); return; }
            var remaining = new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(bounds), new EllipseGeometry(new Rect(_origin.X - _radius, _origin.Y - _radius, _radius * 2, _radius * 2)));
            using (context.PushGeometryClip(remaining))
                context.DrawImage(_snapshot, _sourcePixels, bounds);
        }

        public void Clear()
        {
            _generation++;
            _snapshot?.Dispose(); _snapshot = null;
            IsVisible = false;
            InvalidateVisual();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == BoundsProperty && _snapshot != null && Bounds.Size != _size) Clear();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            Clear();
            base.OnDetachedFromVisualTree(e);
        }
    }
}
