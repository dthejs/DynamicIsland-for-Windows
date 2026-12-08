using System;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland
{
    /// <summary>
    /// Плавная прокрутка колесом для ScrollViewer: каждый щелчок задаёт цель, а позиция каждый кадр
    /// приближается к ней (экспоненциальное сглаживание, не зависит от частоты кадров).
    /// Быстрое вращение колеса копит ход: цель сдвигается от прежней цели, а не от текущего места.
    /// Используется только из UI-потока.
    /// </summary>
    internal sealed class SmoothScroller
    {
        private readonly ScrollViewer viewer;
        private readonly double step;
        private readonly double tauMs;

        private double target;
        private bool animating;
        private bool hooked;
        private TimeSpan lastRender = TimeSpan.Zero;

        // step: на сколько пикселей уходит один щелчок колеса. tauMs: «инерция»: чем больше, тем мягче.
        public SmoothScroller(ScrollViewer viewer, double step = 44, double tauMs = 95)
        {
            this.viewer = viewer;
            this.step = step;
            this.tauMs = tauMs;

            viewer.PreviewMouseWheel += OnWheel;

            viewer.ScrollChanged += (_, e) =>
            {
                if (!animating)
                {
                    // Прокрутка не наша (список перестроился и т. п.): запоминаем позицию.
                    target = viewer.VerticalOffset;
                }
                else if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
                {
                    target = Math.Clamp(target, 0, viewer.ScrollableHeight);
                }
            };
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            double max = viewer.ScrollableHeight;

            // Нечего прокручивать: пусть колесо работает как обычно.
            if (max <= 0)
                return;

            e.Handled = true;

            double start = animating ? target : viewer.VerticalOffset;

            target = Math.Clamp(start - e.Delta / 120.0 * step, 0, max);
            animating = true;

            Hook();
        }

        private void Hook()
        {
            if (hooked)
                return;

            hooked = true;
            lastRender = TimeSpan.Zero;

            CompositionTarget.Rendering += OnRendering;
        }

        private void Unhook()
        {
            if (!hooked)
                return;

            hooked = false;

            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;

            double dt = lastRender == TimeSpan.Zero ? 16 : (now - lastRender).TotalMilliseconds;

            // За один кадр событие может прийти несколько раз с тем же временем.
            if (dt <= 0)
                return;

            lastRender = now;

            target = Math.Clamp(target, 0, viewer.ScrollableHeight);

            double current = viewer.VerticalOffset;
            double k = 1 - Math.Exp(-dt / tauMs);

            double next = current + (target - current) * k;

            if (Math.Abs(target - next) < 0.4)
            {
                next = target;
                animating = false;
                Unhook();
            }

            viewer.ScrollToVerticalOffset(next);
        }
    }
}
