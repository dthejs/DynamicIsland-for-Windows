using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland
{
    // Перетаскивание островка и плеера при зажатых Ctrl+Alt.
    //
    //  * Двигается только капсула (RenderTransform на Capsule). Панель настроек от неё не зависит.
    //  * Положение хранится как смещение свёрнутого островка от стандартной точки
    //    (по центру сверху) и сохраняется в настройках вместе с краем, к которому он прижат.
    //  * Раскрытый плеер всегда целиком на экране: если островок у края, плеер раскрывается
    //    от этого края.
    //  * Свёрнутый островок можно подвести вплотную к левому или правому краю: он прилипает
    //    к нему и становится вертикальным (см. MainWindow.IslandDock.cs).
    //  * Раскрытый плеер можно «вдавить» в левый или правый край: он сопротивляется (слегка
    //    сжимается), а потом сворачивается в вертикальный островок на этом краю.
    //  * Ctrl+Alt + двойной щелчок возвращает островок в стандартную точку.
    public partial class MainWindow
    {
        private const double IslandLongSide = 130;
        private const double IslandShortSide = 30;

        // Должны совпадать с размерами раскрытого плеера в ToggleIsland.
        private const double IslandExpandedWidth = 350;
        private const double IslandExpandedHeight = 180;

        // Отступ от краёв экрана.
        private const double IslandEdgeMargin = 5;

        // Насколько близко к краю островок прилипает к нему и становится вертикальным.
        private const double DockEnterDistance = 22;

        // Насколько сильно надо вдавить раскрытый плеер в край, чтобы он свернулся в островок.
        private const double DockPushOutDistance = 64;

        // Постоянные времени сглаживания, мс: за мышью и при «доезде» / возврате домой.
        private const double IslandFollowMs = 55;
        private const double IslandGlideMs = 110;

        private TranslateTransform islandTranslate = null!;
        private ScaleTransform islandSqueeze = null!;
        private bool islandSqueezeActive;

        // Желаемое смещение свёрнутого островка (центр по X, верх по Y) от стандартной точки.
        private Point islandOffset;

        // То, что сейчас показано (сглаженное).
        private Point islandVisual;

        private Point islandGrab;
        private bool islandDragging;
        private bool islandUserMoved;
        private bool islandRenderHooked;
        private TimeSpan islandLastRender = TimeSpan.Zero;

        // Панель настроек: куда она должна прийти (смещение TranslateTransform) и как схвачена.
        private Point menuPanelTarget;
        private Point menuPanelGrab;
        private Point menuPanelDragStart;
        private bool menuPanelDragging;
        private bool menuPanelRenderHooked;
        private TimeSpan menuPanelLastRender = TimeSpan.Zero;

        // Вызывается из OnInitialized.
        private void InitializeIslandDrag()
        {
            // Сначала сжатие (нужно при вдавливании в край), потом сдвиг.
            islandSqueeze = new ScaleTransform(1, 1);
            islandTranslate = new TranslateTransform();

            var group = new TransformGroup();
            group.Children.Add(islandSqueeze);
            group.Children.Add(islandTranslate);

            // Лёгкое смещение за пальцем при жесте (см. MainWindow.IslandGestures.cs).
            gestureNudge = new TranslateTransform();
            group.Children.Add(gestureNudge);

            Capsule.RenderTransform = group;

            islandOffset = new Point(settings.IslandOffsetX, settings.IslandOffsetY);

            // Сохранённый край: островок сразу стартует вертикальным.
            islandDock = settings.IslandDock;
            appliedDock = islandDock;

            if (islandDock != IslandDockSide.None)
            {
                Capsule.Width = CollapsedWidthFor(islandDock);
                Capsule.Height = CollapsedHeightFor(islandDock);

                ApplyMiniLayout(islandDock);
            }

            // Preview, чтобы перехватить нажатие раньше кнопок плеера и раскрытия островка.
            Capsule.PreviewMouseLeftButtonDown += Capsule_PreviewMouseLeftButtonDownDrag;
            Capsule.MouseMove += Capsule_MouseMoveDrag;
            Capsule.MouseLeftButtonUp += (_, _) => EndIslandDrag();
            Capsule.LostMouseCapture += (_, _) => EndIslandDrag();

            // Положение зависит от текущего размера капсулы (идёт анимация раскрытия).
            Capsule.SizeChanged += (_, _) => ApplyIslandTransform();

            RootGrid.SizeChanged += (_, _) =>
            {
                if (islandUserMoved)
                    HookIslandRendering();   // плавно вернём в границы
                else
                    SnapIsland();            // старт: сразу на сохранённое место
            };

            InitializeIslandGestures();

            // Раздел настроек «Системные клавиши».
            InitializeSystemKeys();

            // Подписи времени у шкалы прогресса не должны менять ширину вместе с цифрами.
            InitializeTimeLabels();

            // Кнопка вывода звука и меню сбоку от плеера.
            InitializeAudioMenu();

            // Клик по островку не должен забирать фокус у игры.
            InitializeNoActivate();

            // Ручка панели: плавное следование за мышью.
            MenuPanelDragThumb.DragStarted += (_, _) => BeginMenuPanelDrag();
            MenuPanelDragThumb.DragCompleted += (_, _) => EndMenuPanelDrag();

            // Панель настроек появляется рядом с плеером.
            MenuPanel.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true)
                    PlaceMenuPanelNearPlayer();
            };
        }

        // Какие клавиши нужно держать для перетаскивания, задаётся в настройках
        // («Системные клавиши», см. MainWindow.SystemKeys.cs).

        private static double ClampRange(double value, double min, double max) =>
            max < min ? (min + max) / 2 : Math.Clamp(value, min, max);

        // ---------- Перетаскивание ----------

        private void Capsule_PreviewMouseLeftButtonDownDrag(object sender, MouseButtonEventArgs e)
        {
            if (!IsDragKeysHeld())
                return;

            // Нажатие не должно дойти ни до кнопок плеера, ни до Capsule_MouseLeftButtonDown.
            e.Handled = true;

            if (e.ClickCount >= 2)
            {
                MoveIslandHome();
                return;
            }

            double width = RootGrid.ActualWidth;
            double height = RootGrid.ActualHeight;

            if (width <= 0 || height <= 0)
                return;

            // Положение (центр по X, верх по Y), которое сейчас занимает капсула.
            Point target = IslandTargetOffset();
            double x = width / 2 + target.X;
            double y = Capsule.Margin.Top + target.Y;

            // Раскрытый плеер может стоять сдвинутым от места свёрнутого островка.
            if (isExpanded)
            {
                x = ClampRange(x,
                    IslandEdgeMargin + IslandExpandedWidth / 2,
                    width - IslandEdgeMargin - IslandExpandedWidth / 2);

                y = ClampRange(y,
                    IslandEdgeMargin,
                    height - IslandEdgeMargin - IslandExpandedHeight);
            }

            Point mouse = e.GetPosition(RootGrid);

            islandGrab = new Point(x - mouse.X, y - mouse.Y);
            islandDragging = true;
            islandUserMoved = true;

            // Меню сбоку от плеера стояло бы на старом месте.
            CloseAudioMenu();

            Capsule.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeAll;

            HookIslandRendering();
        }

        private void Capsule_MouseMoveDrag(object sender, MouseEventArgs e)
        {
            if (!islandDragging)
                return;

            double width = RootGrid.ActualWidth;

            if (width <= 0)
                return;

            Point mouse = e.GetPosition(RootGrid);

            // Куда «хочет» попасть центр и верх, без учёта границ.
            double wantedCx = mouse.X + islandGrab.X;
            double wantedTop = mouse.Y + islandGrab.Y;
            double baseTop = Capsule.Margin.Top;

            if (isExpanded)
            {
                DragExpandedPlayer(mouse, wantedCx, wantedTop, width);
                return;
            }

            // Свёрнутый островок: у края прилипает и становится вертикальным.
            islandDock = DeriveDock(wantedCx);

            islandOffset = ClampOffset(
                new Point(wantedCx - width / 2, wantedTop - baseTop),
                CollapsedWidthFor(islandDock) / 2,
                CollapsedHeightFor(islandDock),
                islandDock);
        }

        private void DragExpandedPlayer(Point mouse, double wantedCx, double wantedTop, double width)
        {
            double baseTop = Capsule.Margin.Top;

            double minCx = IslandEdgeMargin + IslandExpandedWidth / 2;
            double maxCx = width - IslandEdgeMargin - IslandExpandedWidth / 2;

            double overLeft = minCx - wantedCx;
            double overRight = wantedCx - maxCx;

            // Плеер вдавили в край достаточно сильно: сворачиваем в вертикальный островок.
            if (overLeft >= DockPushOutDistance || overRight >= DockPushOutDistance)
            {
                PushPlayerIntoDock(
                    overLeft >= DockPushOutDistance ? IslandDockSide.Left : IslandDockSide.Right,
                    mouse,
                    wantedTop,
                    width);

                return;
            }

            // Пока не вдавили, плеер упирается в край и сопротивляется.
            if (overLeft > 0)
                SetIslandSqueeze(IslandDockSide.Left, overLeft / DockPushOutDistance);
            else if (overRight > 0)
                SetIslandSqueeze(IslandDockSide.Right, overRight / DockPushOutDistance);
            else
                SetIslandSqueeze(IslandDockSide.None, 0);

            islandOffset = ClampOffset(
                new Point(wantedCx - width / 2, wantedTop - baseTop),
                IslandExpandedWidth / 2,
                IslandExpandedHeight);
        }

        private void PushPlayerIntoDock(IslandDockSide side, Point mouse, double wantedTop, double width)
        {
            SetIslandSqueeze(IslandDockSide.None, 0);

            double dockCx = side == IslandDockSide.Left
                ? IslandEdgeMargin + IslandShortSide / 2
                : width - IslandEdgeMargin - IslandShortSide / 2;

            islandDock = side;

            islandOffset = ClampOffset(
                new Point(dockCx - width / 2, wantedTop - Capsule.Margin.Top),
                IslandShortSide / 2,
                IslandLongSide,
                side);

            // Островок продолжает следовать за той же рукой, но уже у края:
            // иначе он сразу «отклеился» бы, потому что курсор уехал за край.
            islandGrab = new Point(
                dockCx - mouse.X,
                Math.Max(islandGrab.Y, -(IslandLongSide - 10)));

            // Сворачивание плеера: форма берётся из islandDock (см. OnIslandToggledForDock).
            ToggleIsland();
        }

        private void EndIslandDrag()
        {
            if (!islandDragging)
                return;

            islandDragging = false;

            Mouse.OverrideCursor = null;
            Capsule.ReleaseMouseCapture();

            ReleaseIslandSqueeze();
            SaveIslandPosition();
        }

        // Возврат в стандартную точку (по центру сверху).
        private void MoveIslandHome()
        {
            CloseAudioMenu();

            islandUserMoved = true;
            islandOffset = new Point(0, 0);
            islandDock = IslandDockSide.None;

            SaveIslandPosition();
            HookIslandRendering();
        }

        /// <summary>Возвращает островок в стандартную точку (для «Сбросить настройки»).</summary>
        public void ResetIslandPosition()
        {
            if (islandTranslate == null)
                return;

            CloseAudioMenu();

            islandUserMoved = true;
            islandOffset = new Point(0, 0);
            islandDock = IslandDockSide.None;

            HookIslandRendering();

            // Открытая панель тоже возвращается к плееру.
            if (MenuPanel.Visibility == Visibility.Visible)
                ReturnMenuPanelToPlayer();
        }

        private void SaveIslandPosition()
        {
            // Пока плеер раскрыт и его двигали, форма определяется по положению.
            IslandDockSide dock = isExpanded ? DeriveDockFromPosition() : islandDock;

            if (settings.IslandOffsetX == islandOffset.X &&
                settings.IslandOffsetY == islandOffset.Y &&
                settings.IslandDock == dock)
                return;

            settings.IslandOffsetX = islandOffset.X;
            settings.IslandOffsetY = islandOffset.Y;
            settings.IslandDock = dock;
            settings.Save();
        }

        // ---------- Сопротивление у края ----------

        // side — край, в который упёрся плеер; amount — от 0 до 1 (1 — вот-вот свернётся).
        private void SetIslandSqueeze(IslandDockSide side, double amount)
        {
            if (side == IslandDockSide.None || amount <= 0)
            {
                ReleaseIslandSqueeze();
                return;
            }

            if (!islandSqueezeActive)
            {
                islandSqueezeActive = true;

                islandSqueeze.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                islandSqueeze.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }

            // Сжимается к стене, в которую упирается.
            Capsule.RenderTransformOrigin = side == IslandDockSide.Left
                ? new Point(0, 0.5)
                : new Point(1, 0.5);

            // Сначала поддаётся легко, ближе к порогу сопротивляется сильнее.
            double eased = 1 - Math.Pow(1 - Math.Min(amount, 1), 2);

            islandSqueeze.ScaleX = 1 - 0.12 * eased;
            islandSqueeze.ScaleY = 1 + 0.04 * eased;
        }

        private void ReleaseIslandSqueeze()
        {
            if (!islandSqueezeActive)
                return;

            islandSqueezeActive = false;

            double fromX = islandSqueeze.ScaleX;
            double fromY = islandSqueeze.ScaleY;

            islandSqueeze.ScaleX = 1;
            islandSqueeze.ScaleY = 1;

            var ease = new ElasticEase
            {
                EasingMode = EasingMode.EaseOut,
                Oscillations = 2,
                Springiness = 6
            };

            DoubleAnimation Spring(double from) => new()
            {
                From = from,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(520),
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop
            };

            islandSqueeze.BeginAnimation(ScaleTransform.ScaleXProperty, Spring(fromX));
            islandSqueeze.BeginAnimation(ScaleTransform.ScaleYProperty, Spring(fromY));
        }

        // ---------- Границы и положение ----------

        // Ограничивает смещение так, чтобы прямоугольник шириной halfWidth*2 и высотой height
        // (центр по X, верх по Y в этой точке) целиком помещался в окно с отступом от краёв.
        // Если указан край, островок прижат к нему по X.
        private Point ClampOffset(
            Point offset,
            double halfWidth,
            double height,
            IslandDockSide dock = IslandDockSide.None)
        {
            double width = RootGrid.ActualWidth;
            double screenHeight = RootGrid.ActualHeight;

            if (width <= 0 || screenHeight <= 0)
                return offset;

            double baseTop = Capsule.Margin.Top;

            double minX = IslandEdgeMargin + halfWidth - width / 2;
            double maxX = width / 2 - IslandEdgeMargin - halfWidth;

            double x = dock switch
            {
                IslandDockSide.Left => minX,
                IslandDockSide.Right => maxX,
                _ => ClampRange(offset.X, minX, maxX)
            };

            double y = ClampRange(offset.Y,
                IslandEdgeMargin - baseTop,
                screenHeight - IslandEdgeMargin - height - baseTop);

            return new Point(x, y);
        }

        // Куда должен прийти свёрнутый островок (в его текущей форме).
        // Раскрытый плеер к краю не прижимается: его положение держит сам пользователь.
        private Point IslandTargetOffset() =>
            ClampOffset(
                islandOffset,
                CollapsedWidthFor(islandDock) / 2,
                CollapsedHeightFor(islandDock),
                isExpanded ? IslandDockSide.None : islandDock);

        private void SnapIsland()
        {
            islandVisual = IslandTargetOffset();
            ApplyIslandTransform();
        }

        // Ставит капсулу по текущему размеру: между положением свёрнутого островка
        // и положением раскрытого плеера (прижатого к краям экрана).
        private void ApplyIslandTransform()
        {
            double w = Capsule.ActualWidth;
            double h = Capsule.ActualHeight;
            double width = RootGrid.ActualWidth;
            double height = RootGrid.ActualHeight;

            if (w <= 0 || h <= 0 || width <= 0 || height <= 0)
                return;

            double baseTop = Capsule.Margin.Top;

            // Центр и верх свёрнутого островка.
            double cx = width / 2 + islandVisual.X;
            double cy = baseTop + islandVisual.Y;

            // Центр и верх раскрытого плеера: если не помещается, сдвигается от края.
            double expandedCx = ClampRange(cx,
                IslandEdgeMargin + IslandExpandedWidth / 2,
                width - IslandEdgeMargin - IslandExpandedWidth / 2);

            double expandedTop = ClampRange(cy,
                IslandEdgeMargin,
                height - IslandEdgeMargin - IslandExpandedHeight);

            // 0 — свёрнут, 1 — раскрыт. Берётся сумма сторон: у свёрнутого островка она 160
            // в любой ориентации, поэтому поворот на 90° раскрытием не считается. При пружинке
            // значение чуть выходит за 0..1, и у края плеер не «отрывается» от него.
            double progress = (w + h - (IslandLongSide + IslandShortSide)) /
                              (IslandExpandedWidth + IslandExpandedHeight - (IslandLongSide + IslandShortSide));

            double centerX = cx + (expandedCx - cx) * progress;
            double top = cy + (expandedTop - cy) * progress;

            // Капсула в разметке стоит по центру окна у верхнего отступа.
            islandTranslate.X = centerX - width / 2;
            islandTranslate.Y = top - baseTop;
        }

        // ---------- Плавное движение ----------

        private void HookIslandRendering()
        {
            if (islandRenderHooked)
                return;

            islandRenderHooked = true;
            islandLastRender = TimeSpan.Zero;

            CompositionTarget.Rendering += IslandRendering;
        }

        private void UnhookIslandRendering()
        {
            if (!islandRenderHooked)
                return;

            islandRenderHooked = false;

            CompositionTarget.Rendering -= IslandRendering;
        }

        private void IslandRendering(object? sender, EventArgs e)
        {
            if (isClosing)
            {
                UnhookIslandRendering();
                return;
            }

            // Форма островка (горизонтальный / вертикальный) догоняет положение.
            EnsureDockApplied();

            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;

            double dt = islandLastRender == TimeSpan.Zero
                ? 16
                : (now - islandLastRender).TotalMilliseconds;

            // За один кадр событие может прийти несколько раз с тем же временем.
            if (dt <= 0)
                return;

            islandLastRender = now;

            Point target = IslandTargetOffset();

            // Экспоненциальное сглаживание не зависит от частоты кадров.
            double tau = islandDragging ? IslandFollowMs : IslandGlideMs;
            double k = 1 - Math.Exp(-dt / tau);

            double x = islandVisual.X + (target.X - islandVisual.X) * k;
            double y = islandVisual.Y + (target.Y - islandVisual.Y) * k;

            bool settled =
                Math.Abs(target.X - x) < 0.1 &&
                Math.Abs(target.Y - y) < 0.1;

            if (settled)
            {
                x = target.X;
                y = target.Y;
            }

            islandVisual = new Point(x, y);
            ApplyIslandTransform();

            // Пока форма не совпала с положением, цикл продолжает работать.
            bool dockPending = !isExpanded && islandDock != appliedDock;

            if (settled && !islandDragging && !dockPending)
                UnhookIslandRendering();
        }

        // ---------- Панель настроек ----------

        // Диапазон смещений панели, при которых она целиком на экране (с отступом).
        // Считается от положения панели в разметке: по центру окна под раскрытым плеером.
        private Point ClampMenuPanelTranslate(Point translate)
        {
            double width = RootGrid.ActualWidth;
            double height = RootGrid.ActualHeight;

            if (width <= 0 || height <= 0)
                return translate;

            double panelWidth = double.IsNaN(MenuPanel.Width) ? MenuPanel.ActualWidth : MenuPanel.Width;
            double panelHeight = MenuPanelHeight;

            double layoutLeft = width / 2 - panelWidth / 2;
            double layoutTop = Capsule.Margin.Top + IslandExpandedHeight + MenuPanel.Margin.Top;

            return new Point(
                ClampRange(translate.X,
                    IslandEdgeMargin - layoutLeft,
                    width - IslandEdgeMargin - panelWidth - layoutLeft),
                ClampRange(translate.Y,
                    IslandEdgeMargin - layoutTop,
                    height - IslandEdgeMargin - panelHeight - layoutTop));
        }

        // Смещение панели, при котором она стоит под плеером (или над ним, если снизу не помещается)
        // и целиком видна на экране. Плеер берётся в раскрытом виде.
        private Point ComputeMenuPanelTranslate()
        {
            double width = RootGrid.ActualWidth;
            double height = RootGrid.ActualHeight;

            if (width <= 0 || height <= 0)
                return new Point(0, 0);

            double baseTop = Capsule.Margin.Top;
            Point target = IslandTargetOffset();

            double playerCx = ClampRange(width / 2 + target.X,
                IslandEdgeMargin + IslandExpandedWidth / 2,
                width - IslandEdgeMargin - IslandExpandedWidth / 2);

            double playerTop = ClampRange(baseTop + target.Y,
                IslandEdgeMargin,
                height - IslandEdgeMargin - IslandExpandedHeight);

            double panelWidth = double.IsNaN(MenuPanel.Width) ? MenuPanel.ActualWidth : MenuPanel.Width;
            double panelHeight = MenuPanelHeight;
            double gap = MenuPanel.Margin.Top;

            double left = ClampRange(playerCx - panelWidth / 2,
                IslandEdgeMargin, width - IslandEdgeMargin - panelWidth);

            double top = playerTop + IslandExpandedHeight + gap;

            if (top + panelHeight > height - IslandEdgeMargin)
            {
                double above = playerTop - gap - panelHeight;

                top = above >= IslandEdgeMargin
                    ? above
                    : ClampRange(top, IslandEdgeMargin, height - IslandEdgeMargin - panelHeight);
            }

            // Где панель стоит в разметке без смещения.
            double layoutLeft = width / 2 - panelWidth / 2;
            double layoutTop = baseTop + IslandExpandedHeight + gap;

            return new Point(left - layoutLeft, top - layoutTop);
        }

        // Мгновенно ставит панель при открытии: туда, где её оставил пользователь,
        // а если она не двигалась, то рядом с плеером.
        private void PlaceMenuPanelNearPlayer()
        {
            Point to = settings.MenuPanelMoved
                ? ClampMenuPanelTranslate(new Point(settings.MenuPanelOffsetX, settings.MenuPanelOffsetY))
                : ComputeMenuPanelTranslate();

            StopMenuPanelAnimations();

            menuPanelTarget = to;
            MenuPanelTranslate.X = to.X;
            MenuPanelTranslate.Y = to.Y;
        }

        // Двойной щелчок по ручке панели: плавно вернуть её к плееру.
        private void ReturnMenuPanelToPlayer()
        {
            StopMenuPanelAnimations();

            menuPanelTarget = new Point(MenuPanelTranslate.X, MenuPanelTranslate.Y);

            SetMenuPanelTarget(ComputeMenuPanelTranslate());

            // Снова автоматическая расстановка: панель открывается рядом с плеером.
            SaveMenuPanelPosition(false, new Point(0, 0));
        }

        private void SaveMenuPanelPosition(bool moved, Point offset)
        {
            if (settings.MenuPanelMoved == moved &&
                settings.MenuPanelOffsetX == offset.X &&
                settings.MenuPanelOffsetY == offset.Y)
                return;

            settings.MenuPanelMoved = moved;
            settings.MenuPanelOffsetX = offset.X;
            settings.MenuPanelOffsetY = offset.Y;
            settings.Save();
        }

        // Старые анимации смещения мешают: пока они висят, присвоенное значение не действует.
        private void StopMenuPanelAnimations()
        {
            MenuPanelTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            MenuPanelTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        }

        private void SetMenuPanelTarget(Point target)
        {
            menuPanelTarget = ClampMenuPanelTranslate(target);

            HookMenuPanelRendering();
        }

        // ---------- Перетаскивание панели за ручку ----------

        private void BeginMenuPanelDrag()
        {
            StopMenuPanelAnimations();

            // Начинаем с того места, где панель стоит сейчас.
            menuPanelTarget = new Point(MenuPanelTranslate.X, MenuPanelTranslate.Y);
            menuPanelDragStart = menuPanelTarget;

            Point mouse = Mouse.GetPosition(RootGrid);

            menuPanelGrab = new Point(
                menuPanelTarget.X - mouse.X,
                menuPanelTarget.Y - mouse.Y);

            menuPanelDragging = true;

            HookMenuPanelRendering();
        }

        private void EndMenuPanelDrag()
        {
            if (!menuPanelDragging)
                return;

            menuPanelDragging = false;

            // Просто щелчок по ручке положение не меняет и не запоминается.
            if (Math.Abs(menuPanelTarget.X - menuPanelDragStart.X) < 0.5 &&
                Math.Abs(menuPanelTarget.Y - menuPanelDragStart.Y) < 0.5)
                return;

            // Панель доедет до последней точки, останется там и будет открываться там же.
            SaveMenuPanelPosition(true, menuPanelTarget);
        }

        // Вызывается из DragDelta ручки. Сами сдвиги (dx, dy) не используются: Thumb считает их
        // от текущего положения панели, а оно отстаёт от мыши, и сдвиги накапливались бы.
        // Вместо этого берётся положение мыши и запоминается, где она схватила панель.
        private void MoveMenuPanelBy(double dx, double dy)
        {
            if (MenuPanel.Visibility != Visibility.Visible)
                return;

            if (!menuPanelDragging)
                BeginMenuPanelDrag();

            Point mouse = Mouse.GetPosition(RootGrid);

            SetMenuPanelTarget(new Point(
                mouse.X + menuPanelGrab.X,
                mouse.Y + menuPanelGrab.Y));
        }

        // ---------- Плавное движение панели ----------

        private void HookMenuPanelRendering()
        {
            if (menuPanelRenderHooked)
                return;

            menuPanelRenderHooked = true;
            menuPanelLastRender = TimeSpan.Zero;

            CompositionTarget.Rendering += MenuPanelRendering;
        }

        private void UnhookMenuPanelRendering()
        {
            if (!menuPanelRenderHooked)
                return;

            menuPanelRenderHooked = false;

            CompositionTarget.Rendering -= MenuPanelRendering;
        }

        private void MenuPanelRendering(object? sender, EventArgs e)
        {
            if (isClosing)
            {
                UnhookMenuPanelRendering();
                return;
            }

            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;

            double dt = menuPanelLastRender == TimeSpan.Zero
                ? 16
                : (now - menuPanelLastRender).TotalMilliseconds;

            if (dt <= 0)
                return;

            menuPanelLastRender = now;

            // Окно могло измениться.
            menuPanelTarget = ClampMenuPanelTranslate(menuPanelTarget);

            double tau = menuPanelDragging ? IslandFollowMs : IslandGlideMs;
            double k = 1 - Math.Exp(-dt / tau);

            double x = MenuPanelTranslate.X + (menuPanelTarget.X - MenuPanelTranslate.X) * k;
            double y = MenuPanelTranslate.Y + (menuPanelTarget.Y - MenuPanelTranslate.Y) * k;

            bool settled =
                Math.Abs(menuPanelTarget.X - x) < 0.1 &&
                Math.Abs(menuPanelTarget.Y - y) < 0.1;

            if (settled)
            {
                x = menuPanelTarget.X;
                y = menuPanelTarget.Y;
            }

            MenuPanelTranslate.X = x;
            MenuPanelTranslate.Y = y;

            if (settled && !menuPanelDragging)
                UnhookMenuPanelRendering();
        }
    }
}
