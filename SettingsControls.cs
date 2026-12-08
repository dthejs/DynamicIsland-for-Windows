using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DynamicIsland
{
    internal static class UiBrushes
    {
        public static SolidColorBrush Frozen(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>Переключатель в стиле приложения. Toggled вызывается только от клика пользователя.</summary>
    internal sealed class SwitchControl : Border
    {
        private static readonly Color TrackOff = (Color)ColorConverter.ConvertFromString("#363636");
        private static readonly Color TrackOn = Colors.White;
        private static readonly Color KnobOff = (Color)ColorConverter.ConvertFromString("#858585");
        private static readonly Color KnobOn = (Color)ColorConverter.ConvertFromString("#050505");

        private readonly SolidColorBrush track = new(TrackOff);
        private readonly SolidColorBrush knob = new(KnobOff);
        private readonly TranslateTransform shift = new();

        public bool IsOn { get; private set; }

        public event EventHandler? Toggled;

        public SwitchControl()
        {
            Width = 44;
            Height = 24;
            CornerRadius = new CornerRadius(12);
            Background = track;
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;

            Child = new Ellipse
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(3, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Fill = knob,
                RenderTransform = shift
            };
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            e.Handled = true;

            SetOn(!IsOn, animate: true);
            Toggled?.Invoke(this, EventArgs.Empty);
        }

        public void SetOn(bool on, bool animate)
        {
            IsOn = on;

            Color trackColor = on ? TrackOn : TrackOff;
            Color knobColor = on ? KnobOn : KnobOff;
            double x = on ? 20 : 0;

            if (!animate)
            {
                track.BeginAnimation(SolidColorBrush.ColorProperty, null);
                knob.BeginAnimation(SolidColorBrush.ColorProperty, null);
                shift.BeginAnimation(TranslateTransform.XProperty, null);

                track.Color = trackColor;
                knob.Color = knobColor;
                shift.X = x;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            track.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
            {
                To = trackColor,
                Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = ease
            });

            knob.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
            {
                To = knobColor,
                Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = ease
            });

            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation
            {
                To = x,
                Duration = TimeSpan.FromMilliseconds(260),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 }
            });
        }
    }

    /// <summary>Флажок: квадрат со скруглёнными углами и галочкой. Toggled вызывается от клика пользователя.</summary>
    internal sealed class CheckBoxControl : Border
    {
        private static readonly Color BoxOff = (Color)ColorConverter.ConvertFromString("#121212");
        private static readonly Color BoxOn = Colors.White;
        private static readonly Color EdgeOff = (Color)ColorConverter.ConvertFromString("#363636");
        private static readonly Color EdgeHover = (Color)ColorConverter.ConvertFromString("#6A6A6A");
        private static readonly Color EdgeOn = Colors.White;

        private readonly SolidColorBrush fill = new(BoxOff);
        private readonly SolidColorBrush edge = new(EdgeOff);
        private readonly System.Windows.Shapes.Path mark;
        private readonly ScaleTransform markScale = new(0.4, 0.4);

        public bool IsOn { get; private set; }

        public event EventHandler? Toggled;

        public CheckBoxControl()
        {
            Width = 24;
            Height = 24;
            CornerRadius = new CornerRadius(7);
            BorderThickness = new Thickness(1.5);
            Background = fill;
            BorderBrush = edge;
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;

            var stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#050505"));
            stroke.Freeze();

            mark = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,5 L 4,9 L 12,1"),
                Width = 12,
                Height = 10,
                Stretch = Stretch.Fill,
                Stroke = stroke,
                StrokeThickness = 2.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = markScale
            };

            Child = mark;
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);

            if (!IsOn)
                AnimateEdge(EdgeHover, 140);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);

            if (!IsOn)
                AnimateEdge(EdgeOff, 140);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            e.Handled = true;

            Toggle();
        }

        /// <summary>Переключает флажок так, как будто на него нажали.</summary>
        public void Toggle()
        {
            SetOn(!IsOn, animate: true);
            Toggled?.Invoke(this, EventArgs.Empty);
        }

        private void AnimateEdge(Color to, int milliseconds) =>
            edge.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(milliseconds),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

        public void SetOn(bool on, bool animate)
        {
            IsOn = on;

            Color boxColor = on ? BoxOn : BoxOff;
            Color edgeColor = on ? EdgeOn : (IsMouseOver ? EdgeHover : EdgeOff);
            double opacity = on ? 1 : 0;
            double scale = on ? 1 : 0.4;

            if (!animate)
            {
                fill.BeginAnimation(SolidColorBrush.ColorProperty, null);
                edge.BeginAnimation(SolidColorBrush.ColorProperty, null);
                mark.BeginAnimation(OpacityProperty, null);
                markScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                markScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

                fill.Color = boxColor;
                edge.Color = edgeColor;
                mark.Opacity = opacity;
                markScale.ScaleX = scale;
                markScale.ScaleY = scale;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
            {
                To = boxColor,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = ease
            });

            AnimateEdge(edgeColor, 180);

            mark.BeginAnimation(OpacityProperty, new DoubleAnimation
            {
                To = opacity,
                Duration = TimeSpan.FromMilliseconds(on ? 140 : 100),
                EasingFunction = ease
            });

            IEasingFunction scaleEase = on
                ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }
                : ease;

            var scaleAnimation = new DoubleAnimation
            {
                To = scale,
                Duration = TimeSpan.FromMilliseconds(on ? 260 : 120),
                EasingFunction = scaleEase
            };

            markScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation);
            markScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation);
        }
    }

    /// <summary>Выбор одного варианта из нескольких; подсветка плавно «переезжает» между вариантами.</summary>
    internal sealed class SegmentedControl : Border
    {
        private static readonly Color LabelOn = Colors.White;
        private static readonly Color LabelOff = (Color)ColorConverter.ConvertFromString("#858585");

        private readonly Grid grid = new();
        private readonly Border highlight;
        private readonly TranslateTransform highlightShift = new();
        private readonly SolidColorBrush[] labelBrushes;
        private readonly int count;

        public int SelectedIndex { get; private set; }

        /// <summary>Вызывается только когда выбор изменил пользователь.</summary>
        public event EventHandler? SelectionChanged;

        public SegmentedControl(params string[] labels)
        {
            count = labels.Length;
            labelBrushes = new SolidColorBrush[count];

            Height = 38;
            CornerRadius = new CornerRadius(11);
            Background = UiBrushes.Frozen("#0B0B0B");
            BorderBrush = UiBrushes.Frozen("#242424");
            BorderThickness = new Thickness(1);
            Padding = new Thickness(3);
            Cursor = Cursors.Hand;

            highlight = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = UiBrushes.Frozen("#262626"),
                BorderBrush = UiBrushes.Frozen("#343434"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = false,
                RenderTransform = highlightShift
            };

            grid.Children.Add(highlight);

            for (int i = 0; i < count; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                labelBrushes[i] = new SolidColorBrush(i == 0 ? LabelOn : LabelOff);

                var label = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = labelBrushes[i],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };

                Grid.SetColumn(label, i);
                grid.Children.Add(label);
            }

            // Фон нужен, чтобы клик попадал и по пустым местам.
            grid.Background = Brushes.Transparent;

            Child = grid;

            grid.SizeChanged += (_, _) => LayoutHighlight(animate: false);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            if (grid.ActualWidth <= 0)
                return;

            e.Handled = true;

            double x = e.GetPosition(grid).X;
            int index = Math.Clamp((int)(x / (grid.ActualWidth / count)), 0, count - 1);

            if (index == SelectedIndex)
                return;

            SetSelected(index, animate: true);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetSelected(int index, bool animate)
        {
            SelectedIndex = Math.Clamp(index, 0, count - 1);

            for (int i = 0; i < count; i++)
            {
                Color target = i == SelectedIndex ? LabelOn : LabelOff;

                if (animate)
                {
                    labelBrushes[i].BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
                    {
                        To = target,
                        Duration = TimeSpan.FromMilliseconds(220),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                }
                else
                {
                    labelBrushes[i].BeginAnimation(SolidColorBrush.ColorProperty, null);
                    labelBrushes[i].Color = target;
                }
            }

            LayoutHighlight(animate);
        }

        private void LayoutHighlight(bool animate)
        {
            if (grid.ActualWidth <= 0)
                return;

            double width = grid.ActualWidth / count;
            double x = SelectedIndex * width;

            highlight.Width = width;

            if (!animate)
            {
                highlightShift.BeginAnimation(TranslateTransform.XProperty, null);
                highlightShift.X = x;
                return;
            }

            highlightShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation
            {
                To = x,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
            });
        }
    }

    /// <summary>
    /// Широкий ползунок со значениями 1, 5, 10, 15 и 20 секунд. Внутри шкалы — точки.
    /// Возле каждой точки ползунок «залипает» и немного притормаживает;
    /// если вести мышь дальше, он отпускает точку и движется дальше.
    /// </summary>
    internal sealed class StepSlider : Canvas
    {
        // Деления расположены на шкале равномерно, хотя значения идут не с равным шагом.
        private static readonly int[] Values = { 1, 5, 10, 15, 20 };

        private const int Count = 5;

        private const double Pad = 16;          // отступ от краёв до первой и последней точки
        private const double TrackHeight = 22;
        private const double ThumbSize = 18;
        private const double DotSize = 5;
        private const double LabelTop = 30;
        private const double LabelWidth = 36;
        private const double StickRadius = 9;   // зона «залипания» вокруг точки, px

        private static readonly Brush DotAhead = UiBrushes.Frozen("#3A3A3A");
        private static readonly Brush DotPassed = UiBrushes.Frozen("#9A9A9A");

        public static readonly DependencyProperty VisualFractionProperty =
            DependencyProperty.Register(
                nameof(VisualFraction),
                typeof(double),
                typeof(StepSlider),
                new FrameworkPropertyMetadata(0.0, (d, _) => ((StepSlider)d).UpdateVisual()));

        private readonly Border track;
        private readonly Border fill;
        private readonly Border thumb;
        private readonly ScaleTransform thumbScale = new(1, 1);
        private readonly Ellipse[] dots = new Ellipse[Count];
        private readonly TextBlock[] labels = new TextBlock[Count];

        private int index;
        private bool dragging;

        /// <summary>Положение бегунка 0..1 вдоль шкалы (анимируется).</summary>
        public double VisualFraction
        {
            get => (double)GetValue(VisualFractionProperty);
            set => SetValue(VisualFractionProperty, value);
        }

        /// <summary>Значение в секундах.</summary>
        public int Seconds => Values[index];

        /// <summary>Во время перетаскивания, когда ближайшее деление изменилось.</summary>
        public event EventHandler? ValueChanging;

        /// <summary>Пользователь отпустил ползунок.</summary>
        public event EventHandler? ValueCommitted;

        public StepSlider()
        {
            Height = 46;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;

            track = new Border
            {
                Height = TrackHeight,
                CornerRadius = new CornerRadius(TrackHeight / 2),
                Background = UiBrushes.Frozen("#0B0B0B"),
                BorderBrush = UiBrushes.Frozen("#242424"),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            };

            fill = new Border
            {
                Height = TrackHeight,
                CornerRadius = new CornerRadius(TrackHeight / 2),
                Background = UiBrushes.Frozen("#262626"),
                IsHitTestVisible = false
            };

            SetTop(track, 3);
            SetTop(fill, 3);

            Children.Add(track);
            Children.Add(fill);

            for (int i = 0; i < Count; i++)
            {
                dots[i] = new Ellipse
                {
                    Width = DotSize,
                    Height = DotSize,
                    Fill = DotAhead,
                    IsHitTestVisible = false
                };

                SetTop(dots[i], 3 + (TrackHeight - DotSize) / 2);
                Children.Add(dots[i]);

                labels[i] = new TextBlock
                {
                    Text = $"{Values[i]} с",
                    Width = LabelWidth,
                    TextAlignment = TextAlignment.Center,
                    FontSize = 10.5,
                    Foreground = UiBrushes.Frozen("#5A5A5A"),
                    IsHitTestVisible = false
                };

                SetTop(labels[i], LabelTop);
                Children.Add(labels[i]);
            }

            thumb = new Border
            {
                Width = ThumbSize,
                Height = ThumbSize,
                CornerRadius = new CornerRadius(ThumbSize / 2),
                Background = Brushes.White,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = thumbScale
            };

            SetTop(thumb, 3 + (TrackHeight - ThumbSize) / 2);
            Children.Add(thumb);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateVisual();
        }

        private void UpdateVisual()
        {
            double width = ActualWidth;

            if (width <= 0)
                return;

            double span = width - 2 * Pad;
            double center = Pad + VisualFraction * span;

            track.Width = width;
            SetLeft(track, 0);

            fill.Width = Math.Max(0, center);
            SetLeft(fill, 0);

            SetLeft(thumb, center - ThumbSize / 2);

            for (int i = 0; i < Count; i++)
            {
                double x = Pad + span * i / (Count - 1);

                SetLeft(dots[i], x - DotSize / 2);
                SetLeft(labels[i], x - LabelWidth / 2);

                dots[i].Fill = x <= center + 0.5 ? DotPassed : DotAhead;
            }
        }

        private static double FractionOf(int idx) => (double)idx / (Count - 1);

        public void SetSeconds(int seconds, bool animate)
        {
            // Берём ближайшее допустимое значение.
            index = 0;

            for (int i = 1; i < Count; i++)
            {
                if (Math.Abs(Values[i] - seconds) < Math.Abs(Values[index] - seconds))
                    index = i;
            }

            AnimateTo(FractionOf(index), animate);
        }

        private void AnimateTo(double fraction, bool animate)
        {
            if (!animate)
            {
                BeginAnimation(VisualFractionProperty, null);
                VisualFraction = fraction;
                return;
            }

            BeginAnimation(VisualFractionProperty, new DoubleAnimation
            {
                To = fraction,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        // Преобразует положение мыши в положение бегунка с «залипанием» у точек.
        private double MapPointer(double pointerX, out int nearest)
        {
            double span = ActualWidth - 2 * Pad;
            double spacing = span / (Count - 1);
            double radius = Math.Min(StickRadius, spacing / 4);

            double x = Math.Clamp(pointerX - Pad, 0, span);

            int i = Math.Clamp((int)Math.Round(x / spacing), 0, Count - 1);
            double offset = x - i * spacing;

            double displayed;

            if (Math.Abs(offset) <= radius)
            {
                // Внутри зоны притяжения бегунок стоит на точке.
                displayed = i * spacing;
            }
            else
            {
                // Вне зоны ход ускоряется ровно настолько, чтобы к следующей
                // зоне бегунок дошёл без скачка.
                double k = spacing / (spacing - 2 * radius);
                displayed = i * spacing + Math.Sign(offset) * (Math.Abs(offset) - radius) * k;
            }

            nearest = i;
            return displayed / span;
        }

        private void UpdateFromPointer(double pointerX)
        {
            if (ActualWidth <= 2 * Pad)
                return;

            double fraction = MapPointer(pointerX, out int nearest);

            BeginAnimation(VisualFractionProperty, null);
            VisualFraction = fraction;

            if (nearest != index)
            {
                index = nearest;
                Pop();
                ValueChanging?.Invoke(this, EventArgs.Empty);
            }
        }

        // Лёгкая «пульсация» бегунка при проходе через деление.
        private void Pop()
        {
            var pop = new DoubleAnimation
            {
                To = 1.18,
                Duration = TimeSpan.FromMilliseconds(90),
                AutoReverse = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            thumbScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            thumbScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());
        }

        private void Release()
        {
            if (!dragging)
                return;

            dragging = false;

            if (IsMouseCaptured)
                ReleaseMouseCapture();

            AnimateTo(FractionOf(index), animate: true);
            ValueCommitted?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            e.Handled = true;
            dragging = true;

            CaptureMouse();
            UpdateFromPointer(e.GetPosition(this).X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (dragging)
                UpdateFromPointer(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);

            Release();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);

            Release();
        }
    }

    internal enum IconMotion
    {
        Spin,
        Wiggle,
        Nudge
    }

    /// <summary>
    /// Кнопка действия с плавными переходами: цвета, нажатие с пружинкой, движение значка,
    /// смена подписи с затуханием. С ConfirmText первое нажатие только «взводит» кнопку
    /// (она пульсирует и через 3 секунды возвращается), второе — выполняет действие.
    /// </summary>
    internal sealed class ActionButton : Border
    {
        private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        private static readonly Color IdleBg = C("#0B0B0B");
        private static readonly Color HoverBg = C("#161616");
        private static readonly Color PressBg = C("#1D1D1D");
        private static readonly Color DangerHoverBg = C("#1A0C0D");
        private static readonly Color IdleBorder = C("#242424");
        private static readonly Color HoverBorder = C("#3A3A3A");
        private static readonly Color DangerBorder = C("#5A2A2E");
        private static readonly Color ArmLow = C("#4A2326");
        private static readonly Color ArmHigh = C("#A13F46");
        private static readonly Color IdleFg = C("#A8A8A8");
        private static readonly Color HoverFg = Colors.White;
        private static readonly Color DangerFg = C("#E5484D");
        private static readonly Color OkFg = C("#3DDC84");

        private const string CheckGlyph = "\uE73E";

        private readonly bool danger;
        private readonly IconMotion motion;
        private readonly string defaultText;
        private readonly string defaultGlyph;

        private readonly SolidColorBrush background = new(IdleBg);
        private readonly SolidColorBrush border = new(IdleBorder);
        private readonly SolidColorBrush labelBrush = new(IdleFg);
        private readonly SolidColorBrush iconBrush = new(IdleFg);

        private readonly ScaleTransform buttonScale = new(1, 1);
        private readonly ScaleTransform iconScale = new(1, 1);
        private readonly RotateTransform iconRotate = new();
        private readonly TranslateTransform iconShift = new();
        private readonly TranslateTransform labelShift = new();

        private readonly TextBlock iconBlock;
        private readonly TextBlock labelBlock;

        private DispatcherTimer? revertTimer;
        private DispatcherTimer? iconSwapTimer;

        private string pendingLabel;
        private bool hovered;
        private bool pressed;
        private bool armed;
        private bool flashing;

        public string? ConfirmText { get; init; }

        public event EventHandler? Activated;

        public ActionButton(string glyph, string text, IconMotion motion, bool danger = false)
        {
            this.danger = danger;
            this.motion = motion;

            defaultText = text;
            defaultGlyph = glyph;
            pendingLabel = text;

            Height = 38;
            CornerRadius = new CornerRadius(11);
            Background = background;
            BorderBrush = border;
            BorderThickness = new Thickness(1);
            Cursor = Cursors.Hand;
            RenderTransformOrigin = new Point(0.5, 0.5);
            RenderTransform = buttonScale;

            var iconTransform = new TransformGroup();
            iconTransform.Children.Add(iconScale);
            iconTransform.Children.Add(iconRotate);
            iconTransform.Children.Add(iconShift);

            iconBlock = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = iconBrush,
                Margin = new Thickness(0, 1, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = iconTransform
            };

            labelBlock = new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = labelBrush,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = labelShift
            };

            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Children = { iconBlock, labelBlock }
            };
        }

        // ---------- Мышь ----------

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);

            hovered = true;
            AnimateIconScale(1.14, 220);
            ApplyColors();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);

            hovered = false;
            AnimateIconScale(1.0, 220);
            ApplyColors();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            e.Handled = true;
            pressed = true;

            CaptureMouse();

            AnimateButtonScale(0.96, 90, new CubicEase { EasingMode = EasingMode.EaseOut });
            ApplyColors();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);

            if (!pressed)
                return;

            pressed = false;

            Point p = e.GetPosition(this);
            bool inside = p.X >= 0 && p.Y >= 0 && p.X <= ActualWidth && p.Y <= ActualHeight;

            if (IsMouseCaptured)
                ReleaseMouseCapture();

            hovered = inside;

            AnimateButtonScale(1.0, 380, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 });
            ApplyColors();

            if (inside)
                Activate();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);

            if (!pressed)
                return;

            pressed = false;
            hovered = IsMouseOver;

            AnimateButtonScale(1.0, 260, new CubicEase { EasingMode = EasingMode.EaseOut });
            ApplyColors();
        }

        // ---------- Действие ----------

        private void Activate()
        {
            if (ConfirmText != null && !armed)
            {
                Arm();
                return;
            }

            DisarmVisuals();
            PlayIconMotion();

            Activated?.Invoke(this, EventArgs.Empty);
        }

        private void Arm()
        {
            armed = true;
            flashing = false;

            SetLabel(ConfirmText!);
            PlayIconMotion(small: true);

            border.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
            {
                From = ArmLow,
                To = ArmHigh,
                Duration = TimeSpan.FromMilliseconds(650),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });

            ApplyColors();
            RestartRevert(3000);
        }

        private void DisarmVisuals()
        {
            revertTimer?.Stop();
            iconSwapTimer?.Stop();

            if (armed)
            {
                armed = false;
                border.BeginAnimation(SolidColorBrush.ColorProperty, null);
                border.Color = ArmLow;
            }

            flashing = false;
            ApplyColors();
        }

        /// <summary>Показывает короткое подтверждение: подпись меняется, значок превращается в галочку.</summary>
        public void Flash(string text, int milliseconds = 1800)
        {
            DisarmVisuals();

            flashing = true;
            SetLabel(text);

            // Галочка появляется, когда значок закончил своё движение.
            iconSwapTimer ??= new DispatcherTimer();
            iconSwapTimer.Stop();
            iconSwapTimer.Interval = TimeSpan.FromMilliseconds(420);
            iconSwapTimer.Tick -= IconSwapTick;
            iconSwapTimer.Tick += IconSwapTick;
            iconSwapTimer.Start();

            ApplyColors();
            RestartRevert(milliseconds);
        }

        private void IconSwapTick(object? sender, EventArgs e)
        {
            iconSwapTimer?.Stop();

            if (flashing)
                SetIcon(CheckGlyph);

            ApplyColors();
        }

        private void RestartRevert(int milliseconds)
        {
            revertTimer ??= new DispatcherTimer();
            revertTimer.Stop();
            revertTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
            revertTimer.Tick -= RevertTick;
            revertTimer.Tick += RevertTick;
            revertTimer.Start();
        }

        private void RevertTick(object? sender, EventArgs e)
        {
            revertTimer?.Stop();
            iconSwapTimer?.Stop();

            if (armed)
            {
                armed = false;
                border.BeginAnimation(SolidColorBrush.ColorProperty, null);
                border.Color = ArmLow;
            }

            bool hadCheck = flashing;
            flashing = false;

            SetLabel(defaultText);

            if (hadCheck)
                SetIcon(defaultGlyph);

            ApplyColors();
        }

        // ---------- Анимации ----------

        private void ApplyColors()
        {
            Color fg = armed ? DangerFg
                : hovered || pressed ? (danger ? DangerFg : HoverFg)
                : IdleFg;

            Color bg = pressed ? PressBg
                : hovered ? (danger ? DangerHoverBg : HoverBg)
                : IdleBg;

            AnimateColor(background, bg, 160);
            AnimateColor(labelBrush, fg, 180);
            AnimateColor(iconBrush, flashing && iconBlock.Text == CheckGlyph ? OkFg : fg, 180);

            // Во взведённом состоянии рамкой управляет пульсация.
            if (!armed)
            {
                Color br = hovered || pressed ? (danger ? DangerBorder : HoverBorder) : IdleBorder;
                AnimateColor(border, br, 180);
            }
        }

        private static void AnimateColor(SolidColorBrush brush, Color to, int milliseconds)
        {
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(milliseconds),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private void AnimateButtonScale(double to, int milliseconds, IEasingFunction ease)
        {
            var animation = new DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(milliseconds),
                EasingFunction = ease
            };

            buttonScale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            buttonScale.BeginAnimation(ScaleTransform.ScaleYProperty, animation.Clone());
        }

        private void AnimateIconScale(double to, int milliseconds)
        {
            var animation = new DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(milliseconds),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }
            };

            iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, animation.Clone());
        }

        // Подпись уходит вниз с затуханием, новая поднимается снизу.
        private void SetLabel(string text)
        {
            pendingLabel = text;

            if (labelBlock.Text == text)
                return;

            var fadeOut = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(90),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            fadeOut.Completed += (_, _) =>
            {
                labelBlock.Text = pendingLabel;

                labelShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
                {
                    From = 5,
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(260),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });

                labelBlock.BeginAnimation(OpacityProperty, new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(220),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            };

            labelBlock.BeginAnimation(OpacityProperty, fadeOut);
        }

        // Значок «выскакивает» с небольшим перелётом.
        private void SetIcon(string glyph)
        {
            iconBlock.Text = glyph;

            double rest = hovered ? 1.14 : 1.0;

            var pop = new DoubleAnimation
            {
                From = 0.4,
                To = rest,
                Duration = TimeSpan.FromMilliseconds(320),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 1.2 }
            };

            iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());
        }

        private static EasingDoubleKeyFrame Frame(double value, int milliseconds) =>
            new(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)),
                new SineEase { EasingMode = EasingMode.EaseInOut });

        private void PlayIconMotion(bool small = false)
        {
            switch (motion)
            {
                case IconMotion.Spin:
                    iconRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation
                    {
                        From = 0,
                        To = small ? -90 : -360,
                        Duration = TimeSpan.FromMilliseconds(small ? 300 : 650),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                    break;

                case IconMotion.Wiggle:
                {
                    double a = small ? 0.5 : 1.0;

                    var wiggle = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
                    wiggle.KeyFrames.Add(Frame(-16 * a, 80));
                    wiggle.KeyFrames.Add(Frame(16 * a, 200));
                    wiggle.KeyFrames.Add(Frame(-9 * a, 300));
                    wiggle.KeyFrames.Add(Frame(5 * a, 380));
                    wiggle.KeyFrames.Add(Frame(0, 450));

                    iconRotate.BeginAnimation(RotateTransform.AngleProperty, wiggle);
                    break;
                }

                case IconMotion.Nudge:
                {
                    var nudge = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
                    nudge.KeyFrames.Add(Frame(-3, 90));
                    nudge.KeyFrames.Add(Frame(small ? 3 : 7, 280));
                    nudge.KeyFrames.Add(Frame(0, 460));

                    iconShift.BeginAnimation(TranslateTransform.XProperty, nudge);
                    break;
                }
            }
        }
    }
}
