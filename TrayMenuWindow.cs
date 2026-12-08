using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace DynamicIsland
{
    /// <summary>
    /// Меню трея: чёрная скруглённая панель 220x180 в стиле плеера.
    /// Сверху вниз: «Запуск с Windows» (с флажком), «Сбросить настройки», «Очистить кэш», «Выйти».
    /// Открывается над значком (или под ним, если панель задач сверху), закрывается при клике вне меню или по Esc.
    /// </summary>
    internal sealed class TrayMenuWindow : Window
    {
        private const double PanelWidth = 220;
        private const double PanelHeight = 180;

        // Прозрачное поле вокруг панели: в нём помещаются тень и «перелёт» анимации.
        private const double Pad = 16;

        private const double EdgeGap = 6;
        private const double IconHalf = 14; // примерно половина высоты значка в трее

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private readonly StartupRow startupRow = new();
        private readonly ActionButton resetButton;
        private readonly ActionButton clearButton;

        private readonly Border panel;
        private readonly ScaleTransform panelScale = new(1, 1);
        private readonly TranslateTransform panelShift = new();
        private readonly List<(Border Host, TranslateTransform Shift)> rows = new();

        private DateTime lastHiddenUtc = DateTime.MinValue;
        private bool allowClose;
        private bool hiding;
        private int hideId;

        public TrayMenuWindow(Action reset, Action clearCache, Action exit, Action startupChanged)
        {
            Title = "Dynamic Island";
            Width = PanelWidth + Pad * 2;
            Height = PanelHeight + Pad * 2;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = true;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.Manual;

            // ----- Кнопки -----
            resetButton = new ActionButton("\uE72C", "Сбросить настройки", IconMotion.Spin)
            {
                ConfirmText = "Нажмите ещё раз"
            };

            clearButton = new ActionButton("\uE74D", "Очистить кэш", IconMotion.Wiggle);

            var exitButton = new ActionButton("\uE7E8", "Выйти", IconMotion.Nudge, danger: true);

            resetButton.Activated += (_, _) =>
            {
                reset();
                RefreshStartup(); // общий сброс выключает автозапуск
                resetButton.Flash("Настройки сброшены");
            };

            clearButton.Activated += (_, _) =>
            {
                clearCache();
                clearButton.Flash("Кэш очищен");
            };

            exitButton.Activated += (_, _) =>
            {
                HideMenu(animate: false);
                exit();
            };

            startupRow.Box.Toggled += (_, _) =>
            {
                bool wanted = startupRow.Box.IsOn;

                // Не удалось записать в реестр: флажок возвращается назад.
                if (!StartupManager.SetEnabled(wanted))
                    startupRow.Box.SetOn(!wanted, animate: true);

                startupChanged();
            };

            // ----- Раскладка: каждая строка в своей обёртке, чтобы появляться по очереди -----
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            FrameworkElement[] items = { startupRow, resetButton, clearButton, exitButton };

            for (int i = 0; i < items.Length; i++)
            {
                var shift = new TranslateTransform();

                var host = new Border
                {
                    Child = items[i],
                    Margin = new Thickness(0, 0, 0, i < items.Length - 1 ? 3 : 0),
                    RenderTransform = shift
                };

                rows.Add((host, shift));
                stack.Children.Add(host);
            }

            panel = new Border
            {
                Width = PanelWidth,
                Height = PanelHeight,
                Margin = new Thickness(Pad),
                Background = UiBrushes.Frozen("#050505"),
                BorderBrush = UiBrushes.Frozen("#242424"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(8, 0, 8, 0),
                Child = stack,
                RenderTransform = new TransformGroup { Children = { panelScale, panelShift } },
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 14,
                    ShadowDepth = 2,
                    Direction = 270,
                    Opacity = 0.55
                }
            };

            Content = panel;

            Deactivated += (_, _) => HideMenu();

            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    HideMenu();
            };
        }

        /// <summary>Подтягивает флажок из реестра (источник правды для автозапуска).</summary>
        public void RefreshStartup() =>
            startupRow.Box.SetOn(StartupManager.IsEnabled(), animate: false);

        /// <summary>Клик по значку: открыть меню над значком или закрыть, если оно открыто.</summary>
        public void ToggleAt(Drawing.Point cursor)
        {
            if (IsVisible && !hiding)
            {
                HideMenu();
                return;
            }

            // Клик по значку, пока меню открыто, сначала снимает фокус (меню прячется),
            // а потом приходит как отпускание кнопки. Без этой проверки меню тут же открылось бы снова.
            if (hiding || (DateTime.UtcNow - lastHiddenUtc).TotalMilliseconds < 350)
                return;

            RefreshStartup();

            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;

            WinForms.Screen screen = WinForms.Screen.FromPoint(cursor);
            Drawing.Rectangle bounds = screen.Bounds;
            Drawing.Rectangle area = screen.WorkingArea;

            double w = PanelWidth * sx;
            double h = PanelHeight * sy;
            double gx = EdgeGap * sx;
            double gy = EdgeGap * sy;

            double x, y;
            bool above;

            bool verticalTaskbar = area.Width < bounds.Width;

            if (verticalTaskbar)
            {
                // Панель задач слева или справа: меню рядом с ней, по высоте у значка.
                above = true;
                x = cursor.X < bounds.Left + bounds.Width / 2.0
                    ? area.Left + gx
                    : area.Right - w - gx;
                y = cursor.Y - h / 2;
            }
            else
            {
                // Нижняя половина экрана: меню над значком. Верхняя: под значком.
                above = cursor.Y >= bounds.Top + bounds.Height / 2.0;
                x = cursor.X - w / 2;

                if (above)
                {
                    // Над значком, но не ниже рабочей области (иначе перекроет панель задач).
                    double bottom = Math.Min(area.Bottom, cursor.Y - IconHalf * sy);
                    y = bottom - h - gy;
                }
                else
                {
                    double top = Math.Max(area.Top, cursor.Y + IconHalf * sy);
                    y = top + gy;
                }
            }

            x = Math.Max(area.Left + gx, Math.Min(x, area.Right - w - gx));
            y = Math.Max(area.Top + gy, Math.Min(y, area.Bottom - h - gy));

            // Окно больше панели на Pad с каждой стороны.
            Left = x / sx - Pad;
            Top = y / sy - Pad;

            PrepareShow(above);

            Show();
            Activate();
            SetForegroundWindow(hwnd);

            PlayShow(above);
        }

        // ------------------------------------------------------------
        // Анимации
        // ------------------------------------------------------------

        private void PrepareShow(bool above)
        {
            hideId++;
            hiding = false;

            // Масштаб растёт от стороны, обращённой к значку.
            panel.RenderTransformOrigin = new Point(0.5, above ? 1.0 : 0.0);

            panel.BeginAnimation(OpacityProperty, null);
            panelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            panelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            panelShift.BeginAnimation(TranslateTransform.YProperty, null);

            panel.Opacity = 0;
            panelScale.ScaleX = 0.9;
            panelScale.ScaleY = 0.9;
            panelShift.Y = above ? Pad - 2 : -(Pad - 2);

            foreach (var (host, shift) in rows)
            {
                host.BeginAnimation(OpacityProperty, null);
                shift.BeginAnimation(TranslateTransform.YProperty, null);
                host.Opacity = 0;
                shift.Y = above ? 10 : -10;
            }
        }

        private void PlayShow(bool above)
        {
            // Панель: выезжает от значка с лёгкой пружинкой и проявляется.
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(150),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

            var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };

            var grow = new DoubleAnimation
            {
                From = 0.9,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(320),
                EasingFunction = spring
            };

            panelScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            panelScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow.Clone());

            panelShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
            {
                From = above ? Pad - 2 : -(Pad - 2),
                To = 0,
                Duration = TimeSpan.FromMilliseconds(340),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
            });

            // Пункты: по очереди, начиная с ближайшего к значку.
            for (int i = 0; i < rows.Count; i++)
            {
                int order = above ? rows.Count - 1 - i : i;
                var begin = TimeSpan.FromMilliseconds(50 + order * 38);

                var (host, shift) = rows[i];

                host.BeginAnimation(OpacityProperty, new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    BeginTime = begin,
                    Duration = TimeSpan.FromMilliseconds(200),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });

                shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
                {
                    From = above ? 10 : -10,
                    To = 0,
                    BeginTime = begin,
                    Duration = TimeSpan.FromMilliseconds(300),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
        }

        private void HideMenu(bool animate = true)
        {
            if (!IsVisible || hiding)
                return;

            lastHiddenUtc = DateTime.UtcNow;

            if (!animate)
            {
                hideId++;
                Hide();
                return;
            }

            hiding = true;
            int id = ++hideId;

            var fade = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(110),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            fade.Completed += (_, _) =>
            {
                if (id != hideId)
                    return; // за это время меню успели открыть снова

                hiding = false;
                Hide();
            };

            var shrink = new DoubleAnimation
            {
                To = 0.96,
                Duration = TimeSpan.FromMilliseconds(110),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            panelScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            panelScale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink.Clone());
            panel.BeginAnimation(OpacityProperty, fade);
        }

        // Alt+F4 только прячет меню: настоящее закрытие делает CloseForReal.
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!allowClose)
            {
                e.Cancel = true;
                HideMenu();
                return;
            }

            base.OnClosing(e);
        }

        public void CloseForReal()
        {
            allowClose = true;
            Close();
        }

        // ------------------------------------------------------------
        // Строка «Запуск с Windows» с флажком справа
        // ------------------------------------------------------------

        private sealed class StartupRow : Border
        {
            private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

            private static readonly Color IdleBg = C("#0B0B0B");
            private static readonly Color HoverBg = C("#161616");
            private static readonly Color IdleBorder = C("#242424");
            private static readonly Color HoverBorder = C("#3A3A3A");
            private static readonly Color IdleFg = C("#A8A8A8");
            private static readonly Color HoverFg = Colors.White;

            private readonly SolidColorBrush background = new(IdleBg);
            private readonly SolidColorBrush border = new(IdleBorder);
            private readonly SolidColorBrush foreground = new(IdleFg);

            public CheckBoxControl Box { get; } = new();

            public StartupRow()
            {
                Height = 38;
                CornerRadius = new CornerRadius(11);
                Background = background;
                BorderBrush = border;
                BorderThickness = new Thickness(1);
                Cursor = Cursors.Hand;

                var icon = new TextBlock
                {
                    Text = "\uE945",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = foreground,
                    Margin = new Thickness(0, 1, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };

                var label = new TextBlock
                {
                    Text = "Запуск с Windows",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = foreground,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var grid = new Grid { Margin = new Thickness(12, 0, 8, 0) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(icon, 0);
                Grid.SetColumn(label, 1);
                Grid.SetColumn(Box, 2);

                grid.Children.Add(icon);
                grid.Children.Add(label);
                grid.Children.Add(Box);

                Child = grid;
            }

            protected override void OnMouseEnter(MouseEventArgs e)
            {
                base.OnMouseEnter(e);
                Paint(hovered: true);
            }

            protected override void OnMouseLeave(MouseEventArgs e)
            {
                base.OnMouseLeave(e);
                Paint(hovered: false);
            }

            // Нажатие в любом месте строки переключает флажок.
            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                base.OnMouseLeftButtonDown(e);

                if (e.Handled)
                    return;

                e.Handled = true;
                Box.Toggle();
            }

            private void Paint(bool hovered)
            {
                Animate(background, hovered ? HoverBg : IdleBg, 160);
                Animate(border, hovered ? HoverBorder : IdleBorder, 180);
                Animate(foreground, hovered ? HoverFg : IdleFg, 180);
            }

            private static void Animate(SolidColorBrush brush, Color to, int milliseconds)
            {
                brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
                {
                    To = to,
                    Duration = TimeSpan.FromMilliseconds(milliseconds),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
        }
    }
}
