using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace DynamicIsland
{
    // Меню настроек: «Глобальные горячие клавиши».
    public partial class MainWindow
    {
        private const double HotkeyRowHeight = 48;
        private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
        private const string DefaultRecordHint = "Нажмите сочетание…";

        private static readonly (HotkeyAction Action, string Title, string Glyph)[] HotkeyDefinitions =
        {
            (HotkeyAction.PlayPause,  "Пауза / воспроизведение", "\uE768"),
            (HotkeyAction.Next,       "Следующий трек",          "\uE893"),
            (HotkeyAction.Previous,   "Предыдущий трек",         "\uE892"),
        };

        // Палитра в стиле основного окна.
        private static readonly SolidColorBrush TextPrimary = Frozen("#FFFFFF");
        private static readonly SolidColorBrush TextMuted = Frozen("#858585");
        private static readonly SolidColorBrush TextDim = Frozen("#5A5A5A");
        private static readonly SolidColorBrush TextChip = Frozen("#D0D0D0");
        private static readonly SolidColorBrush SurfaceIcon = Frozen("#121212");
        private static readonly SolidColorBrush SurfaceChipHost = Frozen("#0B0B0B");
        private static readonly SolidColorBrush SurfaceChip = Frozen("#1E1E1E");
        private static readonly SolidColorBrush LineSoft = Frozen("#161616");
        private static readonly SolidColorBrush LineBorder = Frozen("#242424");
        private static readonly SolidColorBrush LineChip = Frozen("#303030");
        private static readonly SolidColorBrush LineActive = Frozen("#858585");
        private static readonly SolidColorBrush StatusIdle = Frozen("#3A3A3A");
        private static readonly SolidColorBrush StatusOk = Frozen("#3DDC84");
        private static readonly SolidColorBrush StatusError = Frozen("#E5484D");

        private readonly AppSettings settings = AppSettings.Load();
        private readonly HotkeyManager hotkeys = new();
        private readonly Dictionary<HotkeyAction, HotkeyRow> hotkeyRows = new();

        private HotkeyAction? recordingAction;
        private bool hotkeysToggleOn;

        private sealed class HotkeyRow
        {
            public HotkeyRow(HotkeyAction action) => Action = action;

            public HotkeyAction Action { get; }
            public Ellipse Status { get; set; } = null!;
            public StackPanel Chips { get; set; } = null!;
            public Border ChipHost { get; set; } = null!;
            public Button ClearButton { get; set; } = null!;

            public bool IsRecording { get; set; }
            public string Hint { get; set; } = DefaultRecordHint;
        }

        private static SolidColorBrush Frozen(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        // Вызывается из OnInitialized (MainWindow.Menu.cs).
        private void InitializeHotkeys()
        {
            BuildHotkeyRows();

            hotkeys.Pressed += Hotkeys_Pressed;

            SourceInitialized += (_, _) =>
                hotkeys.Attach(new WindowInteropHelper(this).Handle);

            Loaded += (_, _) =>
                SetHotkeysEnabled(settings.HotkeysEnabled, animate: false);

            Closed += (_, _) => hotkeys.Dispose();
        }

        // ---------- Переключатель ----------

        private void HotkeysToggle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;

            settings.HotkeysEnabled = !hotkeysToggleOn;
            settings.Save();

            SetHotkeysEnabled(settings.HotkeysEnabled, animate: true);
        }

        private void SetHotkeysEnabled(bool enabled, bool animate)
        {
            hotkeysToggleOn = enabled;

            if (!enabled)
                CancelHotkeyRecording();

            ApplyHotkeyRegistrations();
            ApplyHotkeysToggleVisual(enabled, animate);
            ApplyHotkeysListVisual(enabled, animate);
        }

        private void ApplyHotkeysToggleVisual(bool on, bool animate)
        {
            Color track = on ? Colors.White : (Color)ColorConverter.ConvertFromString("#363636");
            Color knob = on
                ? (Color)ColorConverter.ConvertFromString("#050505")
                : (Color)ColorConverter.ConvertFromString("#858585");
            double shift = on ? 20 : 0;

            if (!animate)
            {
                HotkeysToggleTrack.BeginAnimation(SolidColorBrush.ColorProperty, null);
                HotkeysToggleKnobBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                HotkeysToggleShift.BeginAnimation(TranslateTransform.XProperty, null);

                HotkeysToggleTrack.Color = track;
                HotkeysToggleKnobBrush.Color = knob;
                HotkeysToggleShift.X = shift;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            HotkeysToggleTrack.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation { To = track, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease });

            HotkeysToggleKnobBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation { To = knob, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease });

            Animate(HotkeysToggleShift, TranslateTransform.XProperty, shift, 260,
                new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 });
        }

        private void ApplyHotkeysListVisual(bool open, bool animate)
        {
            double height = open
                ? HotkeyDefinitions.Length * HotkeyRowHeight + SectionResetRowHeight
                : 0;

            HotkeysListHost.IsHitTestVisible = open;

            if (!animate)
            {
                HotkeysListHost.BeginAnimation(FrameworkElement.HeightProperty, null);
                HotkeysListHost.BeginAnimation(OpacityProperty, null);

                HotkeysListHost.Height = height;
                HotkeysListHost.Opacity = open ? 1 : 0;
                return;
            }

            Animate(HotkeysListHost, FrameworkElement.HeightProperty, height,
                open ? 420 : 280,
                new QuarticEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseInOut });

            Animate(HotkeysListHost, OpacityProperty, open ? 1 : 0,
                open ? 320 : 180,
                new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn },
                open ? 80 : 0);
        }

        // ---------- Регистрация и действия ----------

        private void ApplyHotkeyRegistrations()
        {
            hotkeys.UnregisterAll();

            foreach (var row in hotkeyRows.Values)
            {
                settings.Hotkeys.TryGetValue(row.Action, out var binding);

                if (binding == null)
                {
                    row.Status.Fill = StatusIdle;
                    row.Status.ToolTip = "Сочетание не назначено";
                    continue;
                }

                if (!hotkeysToggleOn || recordingAction != null)
                {
                    row.Status.Fill = StatusIdle;
                    row.Status.ToolTip = null;
                    continue;
                }

                bool ok = hotkeys.Register(row.Action, binding);

                row.Status.Fill = ok ? StatusOk : StatusError;
                row.Status.ToolTip = ok
                    ? "Сочетание активно"
                    : "Сочетание занято другим приложением";
            }
        }

        private void Hotkeys_Pressed(HotkeyAction action)
        {
            if (isClosing || recordingAction != null)
                return;

            switch (action)
            {
                case HotkeyAction.PlayPause:
                    PlayButton_Click(this, new RoutedEventArgs());
                    break;

                case HotkeyAction.Next:
                    NextButton_Click(this, new RoutedEventArgs());
                    break;

                case HotkeyAction.Previous:
                    PreviousButton_Click(this, new RoutedEventArgs());
                    break;
            }
        }

        // ---------- Назначение сочетаний ----------

        private void BeginHotkeyRecording(HotkeyRow row)
        {
            if (!hotkeysToggleOn)
                return;

            if (recordingAction == row.Action)
                return;

            CancelHotkeyRecording();

            recordingAction = row.Action;

            // Пока идёт запись, снимаем все сочетания, иначе система
            // перехватит нажатие раньше окна.
            hotkeys.UnregisterAll();

            row.IsRecording = true;
            row.Hint = DefaultRecordHint;
            RefreshHotkeyRow(row);

            Keyboard.Focus(row.ChipHost);
        }

        private void CancelHotkeyRecording()
        {
            if (recordingAction != null)
                EndHotkeyRecording();
        }

        private void EndHotkeyRecording()
        {
            if (recordingAction is not { } action)
                return;

            recordingAction = null;

            if (hotkeyRows.TryGetValue(action, out var row))
            {
                row.IsRecording = false;
                row.Hint = DefaultRecordHint;
                RefreshHotkeyRow(row);
            }

            ApplyHotkeyRegistrations();
        }

        private static bool IsModifierKey(Key key) =>
            key is Key.LeftCtrl or Key.RightCtrl
                or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin
                or Key.System or Key.None
                or Key.ImeProcessed or Key.DeadCharProcessed;

        private void OnHotkeyRecordKey(HotkeyRow row, KeyEventArgs e)
        {
            if (recordingAction != row.Action)
                return;

            e.Handled = true;

            Key key = e.Key switch
            {
                Key.System => e.SystemKey,
                Key.ImeProcessed => e.ImeProcessedKey,
                _ => e.Key
            };

            if (key == Key.Escape)
            {
                EndHotkeyRecording();
                return;
            }

            // Ждём основную клавишу — одни модификаторы не считаются.
            if (IsModifierKey(key))
                return;

            uint modifiers = 0;
            var pressed = Keyboard.Modifiers;

            if (pressed.HasFlag(ModifierKeys.Control)) modifiers |= HotkeyBinding.ModControl;
            if (pressed.HasFlag(ModifierKeys.Alt)) modifiers |= HotkeyBinding.ModAlt;
            if (pressed.HasFlag(ModifierKeys.Shift)) modifiers |= HotkeyBinding.ModShift;

            if (modifiers == 0)
            {
                row.Hint = "Добавьте Ctrl, Alt или Shift";
                RefreshHotkeyRow(row);
                return;
            }

            int virtualKey = KeyInterop.VirtualKeyFromKey(key);

            foreach (var (otherAction, other) in settings.Hotkeys)
            {
                if (otherAction != row.Action &&
                    other != null &&
                    other.Modifiers == modifiers &&
                    other.VirtualKey == virtualKey)
                {
                    row.Hint = "Уже используется";
                    RefreshHotkeyRow(row);
                    return;
                }
            }

            settings.Hotkeys[row.Action] = new HotkeyBinding(modifiers, virtualKey);
            settings.Save();

            EndHotkeyRecording();
        }

        // «Сбросить» в секции: сочетания возвращаются к значениям по умолчанию.
        // Сам переключатель секции остаётся как есть.
        private void ResetHotkeysSection()
        {
            CancelHotkeyRecording();

            settings.ResetHotkeyBindings();
            settings.Save();

            foreach (var row in hotkeyRows.Values)
                RefreshHotkeyRow(row);

            ApplyHotkeyRegistrations();
        }

        private void ClearHotkey(HotkeyRow row)
        {
            CancelHotkeyRecording();

            settings.Hotkeys[row.Action] = null;
            settings.Save();

            RefreshHotkeyRow(row);
            ApplyHotkeyRegistrations();
        }

        // ---------- Построение строк ----------

        private void BuildHotkeyRows()
        {
            var iconFont = new FontFamily(IconFont);
            var buttonStyle = (Style)FindResource("PlayerButtonStyle");

            foreach (var (action, title, glyph) in HotkeyDefinitions)
            {
                var row = new HotkeyRow(action);

                var icon = new Border
                {
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(9),
                    Background = SurfaceIcon,
                    BorderBrush = LineBorder,
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = glyph,
                        FontFamily = iconFont,
                        FontSize = 14,
                        Foreground = TextMuted,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

                row.Status = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Margin = new Thickness(9, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = StatusIdle
                };

                var titleBlock = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 0, 0),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = title,
                            Foreground = TextPrimary,
                            FontSize = 14,
                            FontWeight = FontWeights.SemiBold,
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        row.Status
                    }
                };

                row.Chips = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                row.ChipHost = new Border
                {
                    MinWidth = 150,
                    Height = 34,
                    CornerRadius = new CornerRadius(10),
                    Background = SurfaceChipHost,
                    BorderBrush = LineBorder,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 0, 8, 0),
                    Cursor = Cursors.Hand,
                    Focusable = true,
                    FocusVisualStyle = null,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = row.Chips
                };

                row.ChipHost.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    BeginHotkeyRecording(row);
                };

                row.ChipHost.PreviewKeyDown += (_, e) => OnHotkeyRecordKey(row, e);

                row.ChipHost.LostKeyboardFocus += (_, _) =>
                {
                    if (recordingAction == row.Action)
                        EndHotkeyRecording();
                };

                var clearGlyph = new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = iconFont,
                    FontSize = 11,
                    Foreground = TextMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                row.ClearButton = new Button
                {
                    Width = 28,
                    Height = 28,
                    Margin = new Thickness(10, 0, 0, 0),
                    Style = buttonStyle,
                    Content = clearGlyph,
                    ToolTip = "Убрать сочетание",
                    VerticalAlignment = VerticalAlignment.Center
                };

                row.ClearButton.MouseEnter += (_, _) => clearGlyph.Foreground = TextPrimary;
                row.ClearButton.MouseLeave += (_, _) => clearGlyph.Foreground = TextMuted;
                row.ClearButton.Click += (_, _) => ClearHotkey(row);

                var grid = new Grid();

                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(icon, 0);
                Grid.SetColumn(titleBlock, 1);
                Grid.SetColumn(row.ChipHost, 2);
                Grid.SetColumn(row.ClearButton, 3);

                grid.Children.Add(icon);
                grid.Children.Add(titleBlock);
                grid.Children.Add(row.ChipHost);
                grid.Children.Add(row.ClearButton);

                HotkeysList.Children.Add(new Border
                {
                    Height = HotkeyRowHeight,
                    BorderBrush = LineSoft,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Child = grid
                });

                hotkeyRows[action] = row;
                RefreshHotkeyRow(row);
            }

            // Внизу секции: сбросить сочетания к значениям по умолчанию.
            HotkeysList.Children.Add(CreateSectionResetRow(ResetHotkeysSection));
        }

        private void RefreshHotkeyRow(HotkeyRow row)
        {
            row.Chips.Children.Clear();

            settings.Hotkeys.TryGetValue(row.Action, out var binding);

            row.ChipHost.BorderBrush = row.IsRecording ? LineActive : LineBorder;
            row.ClearButton.Visibility = binding != null && !row.IsRecording
                ? Visibility.Visible
                : Visibility.Hidden;

            if (row.IsRecording)
            {
                AddHint(row, row.Hint, TextMuted);
                return;
            }

            if (binding == null)
            {
                AddHint(row, "Не назначено", TextDim);
                return;
            }

            if ((binding.Modifiers & HotkeyBinding.ModControl) != 0) AddChip(row, "Ctrl");
            if ((binding.Modifiers & HotkeyBinding.ModAlt) != 0) AddChip(row, "Alt");
            if ((binding.Modifiers & HotkeyBinding.ModShift) != 0) AddChip(row, "Shift");

            AddChip(row, KeyName(binding.VirtualKey));
        }

        private static void AddHint(HotkeyRow row, string text, Brush foreground)
        {
            row.Chips.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        private static void AddChip(HotkeyRow row, string text)
        {
            row.Chips.Children.Add(new Border
            {
                Background = SurfaceChip,
                BorderBrush = LineChip,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 3),
                Margin = new Thickness(2, 0, 2, 0),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextChip
                }
            });
        }

        private static string KeyName(int virtualKey)
        {
            Key key = KeyInterop.KeyFromVirtualKey(virtualKey);

            return key switch
            {
                Key.Space => "Space",
                Key.Up => "↑",
                Key.Down => "↓",
                Key.Left => "←",
                Key.Right => "→",
                Key.Return => "Enter",
                Key.Back => "Backspace",
                Key.OemPlus => "+",
                Key.OemMinus => "-",
                >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
                _ => key.ToString()
            };
        }
    }
}
