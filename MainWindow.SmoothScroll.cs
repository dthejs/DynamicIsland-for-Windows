using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland
{
    // Плавная и «живая» прокрутка колёсиком в панели настроек.
    public partial class MainWindow
    {
        // Расстояние за одну «щелчок» колеса и пределы разгона при быстром вращении.
        private const double WheelStep = 96;
        private const double WheelBoostStep = 0.4;
        private const double WheelBoostMax = 3.4;
        private const double WheelBoostWindowMs = 150;

        private static readonly DependencyProperty ScrollAnimOffsetProperty =
            DependencyProperty.Register(
                "ScrollAnimOffset",
                typeof(double),
                typeof(MainWindow),
                new PropertyMetadata(0.0, (d, e) => ((MainWindow)d).OnScrollAnimOffsetChanged((double)e.NewValue)));

        private double scrollTarget;
        private bool scrollAnimating;
        private int scrollAnimId;
        private double wheelBoost = 1;
        private DateTime lastWheelUtc = DateTime.MinValue;

        // Вызывается из InitializeIdleSettings.
        private void InitializeSmoothScroll()
        {
            SettingsScroll.PreviewMouseWheel += SettingsScroll_PreviewMouseWheel;

            // Перетаскивание бегунка вручную прерывает анимацию колеса.
            SettingsScroll.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (scrollAnimating && e.OriginalSource is DependencyObject source && IsInsideScrollBar(source))
                    StopSmoothScroll();
            };

            SettingsScroll.ScrollChanged += (_, e) =>
            {
                if (!scrollAnimating)
                {
                    // Прокрутка сделана не нами (бегунок, изменение высоты списка) — запоминаем позицию.
                    scrollTarget = SettingsScroll.VerticalOffset;
                }
                else if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
                {
                    // Список раскрылся или свернулся прямо во время прокрутки.
                    scrollTarget = Math.Clamp(scrollTarget, 0, SettingsScroll.ScrollableHeight);
                }
            };
        }

        private static bool IsInsideScrollBar(DependencyObject element)
        {
            while (element != null)
            {
                if (element is System.Windows.Controls.Primitives.ScrollBar)
                    return true;

                element = VisualTreeHelper.GetParent(element);
            }

            return false;
        }

        private void OnScrollAnimOffsetChanged(double value)
        {
            if (scrollAnimating)
                SettingsScroll.ScrollToVerticalOffset(value);
        }

        private void StopSmoothScroll()
        {
            scrollAnimId++;
            scrollAnimating = false;

            BeginAnimation(ScrollAnimOffsetProperty, null);

            scrollTarget = SettingsScroll.VerticalOffset;
        }

        private void SettingsScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            double max = SettingsScroll.ScrollableHeight;

            // Нечего прокручивать — пусть колесо работает как обычно.
            if (max <= 0)
                return;

            e.Handled = true;

            // Чем быстрее крутят колесо, тем дальше уезжает каждый следующий щелчок.
            DateTime now = DateTime.UtcNow;
            double sinceLast = (now - lastWheelUtc).TotalMilliseconds;
            lastWheelUtc = now;

            wheelBoost = sinceLast < WheelBoostWindowMs
                ? Math.Min(wheelBoost + WheelBoostStep, WheelBoostMax)
                : 1.0;

            double notches = e.Delta / 120.0;
            double from = scrollAnimating ? (double)GetValue(ScrollAnimOffsetProperty) : SettingsScroll.VerticalOffset;
            double start = scrollAnimating ? scrollTarget : from;

            double target = Math.Clamp(start - notches * WheelStep * wheelBoost, 0, max);

            if (Math.Abs(target - from) < 0.5)
            {
                scrollTarget = target;
                return;
            }

            scrollTarget = target;

            int id = ++scrollAnimId;
            scrollAnimating = true;

            // Стартуем с текущего положения, а не с цели прошлой анимации — без рывков.
            BeginAnimation(ScrollAnimOffsetProperty, null);
            SetCurrentValue(ScrollAnimOffsetProperty, from);

            double distance = Math.Abs(target - from);

            var animation = new DoubleAnimation
            {
                From = from,
                To = target,
                Duration = TimeSpan.FromMilliseconds(Math.Clamp(240 + distance * 0.85, 280, 700)),
                // Быстрый старт и длинный мягкий хвост.
                EasingFunction = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut }
            };

            animation.Completed += (_, _) =>
            {
                if (id != scrollAnimId)
                    return;

                scrollAnimating = false;
                scrollTarget = SettingsScroll.VerticalOffset;

                BeginAnimation(ScrollAnimOffsetProperty, null);
            };

            BeginAnimation(ScrollAnimOffsetProperty, animation);
        }
    }
}
