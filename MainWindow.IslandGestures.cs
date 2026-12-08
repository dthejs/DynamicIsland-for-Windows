using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland
{
    // Управление жестами на свёрнутом островке при зажатом Alt (только Alt, без Ctrl:
    // Ctrl+Alt занято перетаскиванием).
    //
    //   горизонтальный островок:  справа налево  — следующий трек,
    //                             слева направо  — предыдущий;
    //   вертикальный островок:    снизу вверх    — следующий трек,
    //                             сверху вниз    — предыдущий;
    //   одиночное нажатие        — пауза / воспроизведение.
    //
    // «Предыдущий» жестом всегда ведёт к предыдущему треку, а не в начало текущего.
    public partial class MainWindow
    {
        // Сколько нужно проехать вдоль островка, чтобы жест засчитался.
        private const double SwipeDistance = 26;

        // Нажатие, сдвинувшееся меньше чем на это, считается щелчком.
        private const double SwipeClickTolerance = 5;

        // Насколько островок «идёт» за мышью во время жеста.
        private const double GestureNudgeMax = 9;

        // Сглаживание, мс: следование за мышью и мягкий возврат на место.
        private const double GestureFollowMs = 45;
        private const double GestureReturnMs = 130;

        private TranslateTransform gestureNudge = null!;

        private bool gestureActive;
        private bool gestureSwiped;
        private bool gestureVertical;
        private double gestureMaxDistance;
        private Point gestureStart;

        // Куда должно прийти смещение и как быстро (см. GestureRendering).
        private double gestureNudgeTargetX;
        private double gestureNudgeTargetY;
        private double gestureTauMs = GestureFollowMs;
        private DateTime gestureFlickUntilUtc = DateTime.MinValue;
        private bool gestureRenderHooked;
        private TimeSpan gestureLastRender = TimeSpan.Zero;
        private bool gesturePressed;

        // Вызывается из InitializeIslandDrag.
        private void InitializeIslandGestures()
        {
            // Preview, чтобы нажатие не дошло до раскрытия островка и кнопок.
            Capsule.PreviewMouseLeftButtonDown += Capsule_PreviewMouseLeftButtonDownGesture;
            Capsule.MouseMove += Capsule_MouseMoveGesture;
            Capsule.MouseLeftButtonUp += Capsule_MouseLeftButtonUpGesture;
            Capsule.LostMouseCapture += (_, _) => CancelGesture();
        }

        // Какие клавиши нужно держать для жестов, задаётся в настройках
        // («Системные клавиши», см. MainWindow.SystemKeys.cs).

        private void Capsule_PreviewMouseLeftButtonDownGesture(object sender, MouseButtonEventArgs e)
        {
            // Раскрытый плеер управляется как обычно.
            if (isExpanded || !IsGestureKeysHeld())
                return;

            // Alt+щелчок на островке не должен его раскрывать.
            e.Handled = true;

            // Второй щелчок серии игнорируется: иначе пауза тут же снималась бы.
            if (e.ClickCount > 1)
                return;

            gestureStart = e.GetPosition(RootGrid);
            gestureVertical = appliedDock != IslandDockSide.None;
            gestureMaxDistance = 0;
            gestureSwiped = false;
            gestureActive = true;

            Capsule.CaptureMouse();

            PressIsland();
        }

        private void Capsule_MouseMoveGesture(object sender, MouseEventArgs e)
        {
            if (!gestureActive || gestureSwiped)
                return;

            Point position = e.GetPosition(RootGrid);

            double dx = position.X - gestureStart.X;
            double dy = position.Y - gestureStart.Y;

            // Вдоль островка (по его длинной стороне) и поперёк.
            double along = gestureVertical ? dy : dx;
            double cross = gestureVertical ? dx : dy;

            gestureMaxDistance = Math.Max(gestureMaxDistance, Math.Sqrt(dx * dx + dy * dy));

            SetGestureNudge(along);

            if (Math.Abs(along) < SwipeDistance || Math.Abs(along) < Math.Abs(cross))
                return;

            gestureSwiped = true;

            // В обеих ориентациях «следующий» — это движение в сторону уменьшения координаты:
            // справа налево у горизонтального, снизу вверх у вертикального.
            bool next = along < 0;

            // Островок делает короткий толчок в сторону жеста и плавно возвращается,
            // пока трек переключается.
            FlickGestureNudge(next);
            ReleasePress();

            if (!IsIslandCollapsedSize())
                return;

            if (next)
                NextButton_Click(this, new RoutedEventArgs());
            else
                _ = SwitchTrackAsync(false, animateTransition: true, skipRestart: true);
        }

        private void Capsule_MouseLeftButtonUpGesture(object sender, MouseButtonEventArgs e)
        {
            if (!gestureActive)
                return;

            bool click = !gestureSwiped && gestureMaxDistance < SwipeClickTolerance;

            EndGesture();

            if (!click || !IsIslandCollapsedSize())
                return;

            PlayButton_Click(this, new RoutedEventArgs());
        }

        private void EndGesture()
        {
            gestureActive = false;

            Capsule.ReleaseMouseCapture();

            ReleaseGestureNudge();
            ReleasePress();
        }

        // Потеря захвата мыши: жест отменяется без действия.
        private void CancelGesture()
        {
            if (!gestureActive)
                return;

            gestureActive = false;

            ReleaseGestureNudge();
            ReleasePress();
        }

        // ---------- Отклик островка ----------

        // Островок следует за мышью с сопротивлением: чем дальше, тем труднее.
        private void SetGestureNudge(double along)
        {
            double nudge = Math.Sign(along) * GestureNudgeMax * (1 - Math.Exp(-Math.Abs(along) / 18));

            if (gestureVertical)
                gestureNudgeTargetY = nudge;
            else
                gestureNudgeTargetX = nudge;

            gestureTauMs = GestureFollowMs;
            HookGestureRendering();
        }

        // Короткий толчок в сторону жеста, затем мягкий возврат.
        private void FlickGestureNudge(bool next)
        {
            double flick = (next ? -1 : 1) * (GestureNudgeMax + 7);

            gestureNudgeTargetX = gestureVertical ? 0 : flick;
            gestureNudgeTargetY = gestureVertical ? flick : 0;

            gestureTauMs = 50;
            gestureFlickUntilUtc = DateTime.UtcNow.AddMilliseconds(70);

            HookGestureRendering();
        }

        private void ReleaseGestureNudge()
        {
            gestureNudgeTargetX = 0;
            gestureNudgeTargetY = 0;
            gestureFlickUntilUtc = DateTime.MinValue;
            gestureTauMs = GestureReturnMs;

            HookGestureRendering();
        }

        private void HookGestureRendering()
        {
            if (gestureRenderHooked)
                return;

            gestureRenderHooked = true;
            gestureLastRender = TimeSpan.Zero;

            CompositionTarget.Rendering += GestureRendering;
        }

        private void UnhookGestureRendering()
        {
            if (!gestureRenderHooked)
                return;

            gestureRenderHooked = false;

            CompositionTarget.Rendering -= GestureRendering;
        }

        // Смещение каждый кадр приближается к цели. Это убирает ступеньки от шагов мыши
        // и даёт возврат без отскока.
        private void GestureRendering(object? sender, EventArgs e)
        {
            if (isClosing)
            {
                UnhookGestureRendering();
                return;
            }

            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;

            double dt = gestureLastRender == TimeSpan.Zero
                ? 16
                : (now - gestureLastRender).TotalMilliseconds;

            if (dt <= 0)
                return;

            gestureLastRender = now;

            // Толчок закончился: цель возвращается в ноль.
            if (gestureFlickUntilUtc != DateTime.MinValue && DateTime.UtcNow >= gestureFlickUntilUtc)
            {
                gestureFlickUntilUtc = DateTime.MinValue;
                gestureNudgeTargetX = 0;
                gestureNudgeTargetY = 0;
                gestureTauMs = GestureReturnMs;
            }

            double k = 1 - Math.Exp(-dt / gestureTauMs);

            double x = gestureNudge.X + (gestureNudgeTargetX - gestureNudge.X) * k;
            double y = gestureNudge.Y + (gestureNudgeTargetY - gestureNudge.Y) * k;

            bool settled =
                Math.Abs(gestureNudgeTargetX - x) < 0.05 &&
                Math.Abs(gestureNudgeTargetY - y) < 0.05;

            if (settled)
            {
                x = gestureNudgeTargetX;
                y = gestureNudgeTargetY;
            }

            gestureNudge.X = x;
            gestureNudge.Y = y;

            if (settled && !gestureActive && gestureFlickUntilUtc == DateTime.MinValue)
                UnhookGestureRendering();
        }

        // Островок слегка вдавливается под рукой, а при отпускании мягко возвращается
        // с небольшим перелётом: это и есть «хлопок» при щелчке.
        private void PressIsland()
        {
            // Не мешаем сжатию у края, когда оно активно.
            if (islandSqueezeActive)
                return;

            gesturePressed = true;

            Capsule.RenderTransformOrigin = new Point(0.5, 0.5);

            double fromX = islandSqueeze.ScaleX;
            double fromY = islandSqueeze.ScaleY;

            islandSqueeze.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            islandSqueeze.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            islandSqueeze.ScaleX = fromX;
            islandSqueeze.ScaleY = fromY;

            DoubleAnimation Press() => new()
            {
                To = 0.95,
                Duration = TimeSpan.FromMilliseconds(100),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            islandSqueeze.BeginAnimation(ScaleTransform.ScaleXProperty, Press());
            islandSqueeze.BeginAnimation(ScaleTransform.ScaleYProperty, Press());
        }

        private void ReleasePress()
        {
            if (!gesturePressed)
                return;

            gesturePressed = false;

            double fromX = islandSqueeze.ScaleX;
            double fromY = islandSqueeze.ScaleY;

            islandSqueeze.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            islandSqueeze.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            islandSqueeze.ScaleX = 1;
            islandSqueeze.ScaleY = 1;

            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 };

            DoubleAnimation Release(double from) => new()
            {
                From = from,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(380),
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop
            };

            islandSqueeze.BeginAnimation(ScaleTransform.ScaleXProperty, Release(fromX));
            islandSqueeze.BeginAnimation(ScaleTransform.ScaleYProperty, Release(fromY));
        }
    }
}
