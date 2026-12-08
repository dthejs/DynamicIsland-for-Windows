using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DynamicIsland
{
    // Островок у левого или правого края «переворачивается» на 90°: 130x30 -> 30x130.
    // Мини-обложка уходит наверх, мини-волна вниз (и тоже поворачивается).
    //
    // Состояния:
    //   islandDock  — куда островок должен прийти (логическое, меняется при перетаскивании);
    //   appliedDock — как капсула выглядит сейчас (размер и раскладка мини-индикаторов).
    // Расхождение гасит EnsureDockApplied: индикаторы гаснут, капсула плавно меняет форму
    // (через круг), индикаторы появляются уже на новых местах.
    public partial class MainWindow
    {
        private IslandDockSide islandDock;
        private IslandDockSide appliedDock;

        private bool dockMorphing;
        private int dockMorphId;

        private static double CollapsedWidthFor(IslandDockSide dock) =>
            dock == IslandDockSide.None ? IslandLongSide : IslandShortSide;

        private static double CollapsedHeightFor(IslandDockSide dock) =>
            dock == IslandDockSide.None ? IslandShortSide : IslandLongSide;

        // Для ToggleIsland (MainWindow.xaml.cs): размер свёрнутого островка в текущей ориентации.
        private double CollapsedIslandWidth => CollapsedWidthFor(islandDock);
        private double CollapsedIslandHeight => CollapsedHeightFor(islandDock);

        /// <summary>Островок свёрнут целиком и не меняет форму (нужно для показа времени и погоды).</summary>
        private bool IsIslandCollapsedSize() =>
            !dockMorphing && Capsule.ActualWidth + Capsule.ActualHeight <= 165;

        // К какому краю относится горизонтальный островок с таким центром по X.
        private IslandDockSide DeriveDock(double centerX)
        {
            double width = RootGrid.ActualWidth;

            if (width <= 0)
                return islandDock;

            double leftGap = centerX - IslandLongSide / 2 - IslandEdgeMargin;
            double rightGap = width - IslandEdgeMargin - (centerX + IslandLongSide / 2);

            if (leftGap <= DockEnterDistance)
                return IslandDockSide.Left;

            if (rightGap <= DockEnterDistance)
                return IslandDockSide.Right;

            return IslandDockSide.None;
        }

        // То же по сохранённому положению (когда мыши нет).
        private IslandDockSide DeriveDockFromPosition()
        {
            double width = RootGrid.ActualWidth;

            if (width <= 0)
                return islandDock;

            Point p = ClampOffset(islandOffset, IslandLongSide / 2, IslandShortSide);

            return DeriveDock(width / 2 + p.X);
        }

        // Вызывается из IdleOnIslandToggled сразу после смены isExpanded.
        private void OnIslandToggledForDock()
        {
            // Любое раскрытие или сворачивание отменяет незаконченный поворот.
            dockMorphId++;
            dockMorphing = false;

            // При раскрытии ориентацию не трогаем: плеер просто вырастает из текущей формы.
            if (isExpanded)
                return;

            // При сворачивании форма зависит от того, где теперь стоит плеер.
            islandDock = DeriveDockFromPosition();

            if (islandDock != appliedDock)
            {
                // Мини-индикаторы сейчас скрыты, поэтому раскладку можно сменить сразу.
                ApplyMiniLayout(islandDock);
                appliedDock = islandDock;
            }

            SaveIslandPosition();
        }

        // Вызывается каждый кадр, пока островок двигается.
        private void EnsureDockApplied()
        {
            if (islandDock == appliedDock || dockMorphing || isExpanded)
                return;

            // Идёт раскрытие или сворачивание плеера.
            if (PlayerContent.Visibility == Visibility.Visible)
                return;

            if (Capsule.ActualWidth + Capsule.ActualHeight > 170)
                return;

            BeginDockMorph(islandDock);
        }

        private void BeginDockMorph(IslandDockSide target)
        {
            int id = ++dockMorphId;
            dockMorphing = true;

            // Когда показаны время или погода, мини-слой и так скрыт.
            bool miniVisible = !idleShown;

            void Resize()
            {
                if (id != dockMorphId)
                    return;

                appliedDock = target;
                ApplyMiniLayout(target);

                double width = CollapsedWidthFor(target);
                double height = CollapsedHeightFor(target);

                // Одинаковая кривая у ширины и высоты: их сумма не меняется,
                // поэтому поворот нигде не выглядит как раскрытие.
                var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };
                var duration = TimeSpan.FromMilliseconds(480);

                var widthAnimation = new DoubleAnimation
                {
                    To = width,
                    Duration = duration,
                    EasingFunction = ease
                };

                var heightAnimation = new DoubleAnimation
                {
                    To = height,
                    Duration = duration,
                    EasingFunction = ease
                };

                widthAnimation.Completed += (_, _) =>
                {
                    if (id != dockMorphId)
                        return;

                    Capsule.BeginAnimation(FrameworkElement.WidthProperty, null);
                    Capsule.BeginAnimation(FrameworkElement.HeightProperty, null);

                    Capsule.Width = width;
                    Capsule.Height = height;

                    dockMorphing = false;

                    // Пока шёл поворот, островок могли повернуть ещё раз.
                    EnsureDockApplied();
                };

                Capsule.BeginAnimation(FrameworkElement.WidthProperty, widthAnimation);
                Capsule.BeginAnimation(FrameworkElement.HeightProperty, heightAnimation);

                if (miniVisible)
                {
                    // Индикаторы возвращаются, когда капсула уже почти приняла форму.
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };

                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();

                        if (id == dockMorphId && !isExpanded)
                            AnimateMiniIndicators(true);
                    };

                    timer.Start();
                }
                else
                {
                    // Время и погода плавно перетекают в раскладку под новую ориентацию.
                    ShowIdleFrame(animate: true);
                }
            }

            if (miniVisible)
                AnimateMiniIndicators(false, Resize);
            else
                Resize();
        }

        // Раскладка мини-обложки и мини-волны.
        //   горизонтально: обложка слева, волна справа;
        //   вертикально:   обложка сверху, волна снизу, полоски волны повёрнуты на 90°.
        private void ApplyMiniLayout(IslandDockSide dock)
        {
            bool vertical = dock != IslandDockSide.None;

            if (vertical)
            {
                MiniAlbumArtContainer.HorizontalAlignment = HorizontalAlignment.Center;
                MiniAlbumArtContainer.VerticalAlignment = VerticalAlignment.Top;
                MiniAlbumArtContainer.Margin = new Thickness(0, 8, 0, 0);

                // Квадрат 30x30: повёрнутые полоски (27,5 в длину) не обрезаются по краям.
                MiniWave.Width = 30;
                MiniWave.Height = 30;
                MiniWave.HorizontalAlignment = HorizontalAlignment.Center;
                MiniWave.VerticalAlignment = VerticalAlignment.Bottom;
                MiniWave.Margin = new Thickness(0, 0, 0, 7);
            }
            else
            {
                MiniAlbumArtContainer.HorizontalAlignment = HorizontalAlignment.Left;
                MiniAlbumArtContainer.VerticalAlignment = VerticalAlignment.Center;
                MiniAlbumArtContainer.Margin = new Thickness(7, 0, 0, 0);

                MiniWave.Width = 30;
                MiniWave.Height = 24;
                MiniWave.HorizontalAlignment = HorizontalAlignment.Right;
                MiniWave.VerticalAlignment = VerticalAlignment.Center;
                MiniWave.Margin = new Thickness(0, 0, 6, 0);
            }

            // Внутри MiniWave лежит StackPanel с пятью полосками.
            if (MiniWave.Children.Count > 0 && MiniWave.Children[0] is FrameworkElement bars)
            {
                bars.RenderTransformOrigin = new Point(0.5, 0.5);
                bars.RenderTransform = vertical ? new RotateTransform(90) : Transform.Identity;
            }
        }
    }
}
