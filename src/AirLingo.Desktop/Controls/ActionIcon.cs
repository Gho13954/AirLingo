using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Styling;

namespace AirLingo.Desktop.Controls
{
    public sealed class ActionIcon : TemplatedControl
    {
        public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<ActionIcon, string>(nameof(Kind), "Search");
        public static readonly StyledProperty<double> MotionProperty = AvaloniaProperty.Register<ActionIcon, double>(nameof(Motion));
        private CancellationTokenSource? _animation;
        private double _themeBlend, _themeFrom, _themeTarget;
        private long _themeStarted;
        private int _themeGeneration;
        private bool _changingTheme;
        public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
        public double Motion { get => GetValue(MotionProperty); set => SetValue(MotionProperty, value); }
        private static readonly Dictionary<string, Geometry> Shapes = new Dictionary<string, string>
        {
            ["Check"] = "M5 12 10 17 19 7",
            ["Alert"] = "M12 8 V13 M12 17 H12.01 M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12",
            ["Info"] = "M12 11 V17 M12 7 H12.01 M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12",
            ["Translate"] = "M3 5 H15 M9 3 V5 M13 5 Q12 14 3 17 M5 8 Q7 13 13 16 M14 21 18 11 22 21 M16 17 H20",
            ["History"] = "M3 11 A9 9 0 1 1 5 18 M3 4 V11 H10 M12 7 V12 L16 14",
            ["Settings"] = "M10 3 H14 L15 6 18 7 20 6 22 10 20 12 20 15 22 16 20 20 17 19 14 21 H10 L9 18 6 17 4 18 2 14 4 12 4 9 2 8 4 4 7 5 Z M16 12 A4 4 0 1 1 8 12 A4 4 0 1 1 16 12",
            ["Collapse"] = "M3 5 H21 M11 12 H21 M3 19 H21 M6 9 3 12 6 15",
            ["Expand"] = "M3 5 H21 M3 12 H13 M3 19 H21 M18 9 21 12 18 15",
            ["Moon"] = "M21 13 A9 9 0 1 1 11 3 A7 7 0 0 0 21 13",
            ["Sun"] = "M16 12 A4 4 0 1 1 8 12 A4 4 0 1 1 16 12 M12 2 V4 M12 20 V22 M2 12 H4 M20 12 H22 M5 5 6.5 6.5 M17.5 17.5 19 19 M19 5 17.5 6.5 M6.5 17.5 5 19",
            ["Import"] = "M12 3 V15 M7 10 12 15 17 10 M4 16 V21 H20 V16",
            ["Screenshot"] = "M8 3 H3 V8 M16 3 H21 V8 M21 16 V21 H16 M8 21 H3 V16 M8 9 H16 M8 12 H16 M8 15 H13",
            ["Microphone"] = "M9 5 A3 3 0 0 1 15 5 V12 A3 3 0 0 1 9 12 Z M6 10 V12 A6 6 0 0 0 18 12 V10 M12 18 V22 M8 22 H16",
            ["Swap"] = "M3 7 H21 L17 3 M21 17 H3 L7 21",
            ["Paste"] = "M9 4 H5 V21 H19 V4 H15 M9 2 H15 V6 H9 Z",
            ["Close"] = "M6 6 18 18 M6 18 18 6",
            ["ClearCircle"] = "M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12 M9 9 15 15 M9 15 15 9",
            ["Copy"] = "M9 9 H21 V21 H9 Z M15 5 V3 H3 V15 H5",
            ["Export"] = "M12 16 V3 M7 8 12 3 17 8 M4 16 V21 H20 V16",
            ["Stop"] = "M6 6 H18 V18 H6 Z",
            ["Search"] = "M21 21 16.5 16.5",
            ["Lens"] = "M18 10 A8 8 0 1 1 2 10 A8 8 0 1 1 18 10",
            ["Refresh"] = "M3 10 A9 9 0 1 1 5 18 M3 3 V10 H10",
            ["View"] = "M2 12 Q12 -2 22 12 Q12 26 2 12 M16 12 A4 4 0 1 1 8 12 A4 4 0 1 1 16 12",
            ["Delete"] = "M3 6 H21 M9 6 V3 H15 V6 M5 6 6 21 H18 L19 6 M10 10 V17 M14 10 V17",
            ["Sort"] = "M8 3 V21 L4 17 M16 21 V3 L20 7",
            ["SortAscending"] = "M12 20 V4 M6 10 12 4 18 10",
            ["SortDescending"] = "M12 4 V20 M6 14 12 20 18 14",
            ["Previous"] = "M15 5 8 12 15 19",
            ["Next"] = "M9 5 16 12 9 19",
            ["Save"] = "M4 3 H17 L21 7 V21 H3 V3 Z M7 3 V9 H16 V3 M7 21 V14 H17 V21"
        }.ToDictionary(x => x.Key, x => Geometry.Parse(x.Value));

        static ActionIcon() => AffectsRender<ActionIcon>(KindProperty, MotionProperty, ForegroundProperty);
        public ActionIcon() { Width = 20; Height = 20; IsHitTestVisible = false; }

        public override void Render(DrawingContext context)
        {
            if (!Shapes.TryGetValue(Kind, out var shape)) return;
            var pen = new Pen(Foreground, 1.7, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            using (context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24)))
            {
                if (Kind is "Sun" or "Moon")
                {
                    // Keep both shapes at their original size and cross-fade with
                    // only a slight turn. Reversals continue from the current blend.
                    using (context.PushOpacity(1 - _themeBlend))
                    using (context.PushTransform(ThemeTransform(-_themeBlend * Math.PI / 12)))
                        context.DrawGeometry(null, pen, Shapes["Moon"]);
                    using (context.PushOpacity(_themeBlend))
                    using (context.PushTransform(ThemeTransform((1 - _themeBlend) * Math.PI / 12)))
                        context.DrawGeometry(null, pen, Shapes["Sun"]);
                    return;
                }
                double pulse = Math.Sin(Math.PI * Motion);
                var transform = Matrix.CreateTranslation(-12, -12) *
                    (Kind == "Refresh" ? Matrix.CreateRotation(Motion * 2 * Math.PI) : Matrix.CreateScale(1 + pulse * 0.08, 1 + pulse * 0.08)) * Matrix.CreateTranslation(12, 12);
                using (context.PushTransform(transform)) context.DrawGeometry(null, pen, shape);
                if (Kind == "Search")
                {
                    using (context.PushTransform(Matrix.CreateTranslation(-10, -10) * Matrix.CreateScale(1 + pulse * 0.16, 1 + pulse * 0.16) * Matrix.CreateTranslation(10, 10)))
                        context.DrawGeometry(null, pen, Shapes["Lens"]);
                }
            }
        }

        private static Matrix ThemeTransform(double angle) => Matrix.CreateTranslation(-12, -12) *
            Matrix.CreateRotation(angle) * Matrix.CreateTranslation(12, 12);

        public void ChangeTheme(string kind, bool animate)
        {
            if (Kind == kind) return;
            _animation?.Cancel();
            _animation = null;
            int generation = ++_themeGeneration;
            _changingTheme = true;
            try { Kind = kind; }
            finally { _changingTheme = false; }
            _themeTarget = kind == "Sun" ? 1 : 0;
            if (!animate || TopLevel.GetTopLevel(this) is not { IsVisible: true } top)
            {
                _themeBlend = _themeTarget; InvalidateVisual(); return;
            }
            _themeFrom = _themeBlend;
            _themeStarted = Stopwatch.GetTimestamp();
            top.RequestAnimationFrame(_ => AdvanceTheme(top, generation));
        }

        private void AdvanceTheme(TopLevel top, int generation)
        {
            if (generation != _themeGeneration) return;
            double progress = Math.Clamp(Stopwatch.GetElapsedTime(_themeStarted).TotalMilliseconds / 400, 0, 1);
            double eased = (1 - Math.Cos(progress * Math.PI)) / 2;
            _themeBlend = top.IsVisible ? _themeFrom + (_themeTarget - _themeFrom) * eased : _themeTarget;
            InvalidateVisual();
            if (progress < 1 && top.IsVisible) top.RequestAnimationFrame(_ => AdvanceTheme(top, generation));
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == KindProperty && !_changingTheme)
            {
                _themeGeneration++;
                _themeBlend = _themeTarget = Kind == "Sun" ? 1 : 0;
            }
        }

        public async void Animate()
        {
            if (_animation != null || Kind is "Sun" or "Moon") return;
            var pending = new CancellationTokenSource();
            _animation = pending;
            try
            {
                var animation = new Animation
                {
                    Duration = TimeSpan.FromMilliseconds(420), Easing = new SineEaseOut(),
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = { new Setter(MotionProperty, 0d) } },
                        new KeyFrame { Cue = new Cue(1), Setters = { new Setter(MotionProperty, 1d) } }
                    }
                };
                await animation.RunAsync(this, pending.Token);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (ReferenceEquals(_animation, pending))
                {
                    _animation = null; InvalidateVisual();
                }
                pending.Dispose();
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _themeGeneration++; _themeBlend = _themeTarget;
            _animation?.Cancel(); base.OnDetachedFromVisualTree(e);
        }
    }
}
