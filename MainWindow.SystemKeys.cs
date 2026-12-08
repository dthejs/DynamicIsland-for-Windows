using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland
{
    // Меню настроек: «Системные клавиши».
    //
    // Клавиши, которые нужно удерживать, чтобы управлять островком мышью:
    //   * «Жесты и пауза» (по умолчанию Alt): свайп и щелчок по свёрнутому островку;
    //   * «Перемещение»   (по умолчанию Ctrl+Alt): перетаскивание островка и плеера.
    //
    // Секция без переключателя: справа стрелка «>», повёрнутая остриём вниз, которая
    // при раскрытии списка разворачивается остриём вверх.
    //
    // Здесь же общий помощник «Сбросить» для секций настроек.
    public partial class MainWindow
    {
        private const double SystemKeyRowHeight = 56;
        private const double SectionResetRowHeight = 54;
        private const int MaxSystemKeys = 3;
        private const string DefaultSystemKeyHint = "Зажмите клавиши…";

        private enum SystemKeyKind
        {
            Gesture,
            Drag
        }

        private static readonly (SystemKeyKind Kind, string Title, string Subtitle, string Glyph)[]
            SystemKeyDefinitions =
            {
                (SystemKeyKind.Gesture, "Жесты и пауза",
                    "Свайп: следующий и предыдущий трек. Щелчок: пауза.", "\uE8AB"),
                (SystemKeyKind.Drag, "Перемещение",
                    "Перетаскивание островка и плеера мышью.", "\uE7C2"),
            };

        private sealed class SystemKeyRow
        {
            public SystemKeyRow(SystemKeyKind kind) => Kind = kind;

            public SystemKeyKind Kind { get; }
            public StackPanel Chips { get; set; } = null!;
            public Border ChipHost { get; set; } = null!;

            public bool IsRecording { get; set; }
            public string Hint { get; set; } = DefaultSystemKeyHint;

            // Что зажато сейчас и что было зажато одновременно в пике (его и запоминаем).
            public HashSet<int> Pressed { get; } = new();
            public HashSet<int> Peak { get; } = new();
        }

        private readonly List<SystemKeyRow> systemKeyRows = new();
        private SystemKeyRow? recordingSystemRow;

        private Border systemKeysListHost = null!;
        private TextBlock systemKeysChevron = null!;
        private readonly RotateTransform systemKeysChevronRotate = new(90);
        private bool systemKeysOpen;

        // Вызывается из InitializeIslandDrag (то есть из OnInitialized).
        private void InitializeSystemKeys()
        {
            var iconFont = new FontFamily(IconFont);

            // ----- Заголовок секции -----
            var icon = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(10),
                Background = SurfaceIcon,
                BorderBrush = LineBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "\uE713",
                    FontFamily = iconFont,
                    FontSize = 16,
                    Foreground = TextMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var titles = new StackPanel
            {
                Margin = new Thickness(14, 0, 16, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Системные клавиши",
                        Foreground = TextPrimary,
                        FontSize = 15,
                        FontWeight = FontWeights.SemiBold
                    },
                    new TextBlock
                    {
                        Text = "Какие клавиши зажимать, чтобы управлять островком мышью.",
                        Foreground = TextMuted,
                        FontSize = 11.5,
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            };

            // Шеврон «>», повёрнутый остриём вниз (90°). У раскрытой секции смотрит вверх.
            systemKeysChevron = new TextBlock
            {
                Text = "\uE76C",
                FontFamily = iconFont,
                FontSize = 13,
                Foreground = TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = systemKeysChevronRotate
            };

            var chevronHost = new Border
            {
                Width = 34,
                Height = 34,
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center,
                Child = systemKeysChevron
            };

            var headerGrid = new Grid { MinHeight = 64 };

            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(icon, 0);
            Grid.SetColumn(titles, 1);
            Grid.SetColumn(chevronHost, 2);

            headerGrid.Children.Add(icon);
            headerGrid.Children.Add(titles);
            headerGrid.Children.Add(chevronHost);

            // Вся строка нажимается. Фон нужен, чтобы клик попадал и по пустым местам.
            var header = new Border
            {
                BorderBrush = LineSoft,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(0, 12, 0, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = headerGrid
            };

            header.MouseEnter += (_, _) => systemKeysChevron.Foreground = TextPrimary;
            header.MouseLeave += (_, _) => systemKeysChevron.Foreground = TextMuted;

            header.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                SetSystemKeysOpen(!systemKeysOpen, animate: true);
            };

            // ----- Список -----
            var list = new StackPanel();

            foreach (var (kind, title, subtitle, glyph) in SystemKeyDefinitions)
                list.Children.Add(BuildSystemKeyRow(kind, title, subtitle, glyph, iconFont));

            list.Children.Add(CreateSectionResetRow(ResetSystemKeysSection));

            systemKeysListHost = new Border
            {
                Height = 0,
                Opacity = 0,
                ClipToBounds = true,
                IsHitTestVisible = false,
                Child = list
            };

            // Секция вставляется перед кнопками «Сбросить настройки / Очистить кэш / Выйти».
            if (SettingsActions.Parent is Panel parent)
            {
                int index = parent.Children.IndexOf(SettingsActions);

                parent.Children.Insert(index, header);
                parent.Children.Insert(index + 1, systemKeysListHost);
            }

            // Закрыли панель настроек: запись клавиш прерывается.
            MenuPanel.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is false)
                    CancelSystemKeyRecording();
            };
        }

        private FrameworkElement BuildSystemKeyRow(
            SystemKeyKind kind, string title, string subtitle, string glyph, FontFamily iconFont)
        {
            var row = new SystemKeyRow(kind);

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

            var texts = new StackPanel
            {
                Margin = new Thickness(12, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        Foreground = TextPrimary,
                        FontSize = 14,
                        FontWeight = FontWeights.SemiBold
                    },
                    new TextBlock
                    {
                        Text = subtitle,
                        Foreground = TextMuted,
                        FontSize = 11,
                        Margin = new Thickness(0, 2, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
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
                BeginSystemKeyRecording(row);
            };

            row.ChipHost.PreviewKeyDown += (_, e) => OnSystemKeyDown(row, e);
            row.ChipHost.PreviewKeyUp += (_, e) => OnSystemKeyUp(row, e);

            row.ChipHost.LostKeyboardFocus += (_, _) =>
            {
                if (recordingSystemRow == row)
                    EndSystemKeyRecording(clearFocus: false);
            };

            var grid = new Grid();

            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(icon, 0);
            Grid.SetColumn(texts, 1);
            Grid.SetColumn(row.ChipHost, 2);

            grid.Children.Add(icon);
            grid.Children.Add(texts);
            grid.Children.Add(row.ChipHost);

            systemKeyRows.Add(row);
            RefreshSystemKeyRow(row);

            return new Border
            {
                Height = SystemKeyRowHeight,
                BorderBrush = LineSoft,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = grid
            };
        }

        // ---------- Раскрытие секции ----------

        private void SetSystemKeysOpen(bool open, bool animate)
        {
            systemKeysOpen = open;

            if (!open)
                CancelSystemKeyRecording();

            double height = open
                ? SystemKeyDefinitions.Length * SystemKeyRowHeight + SectionResetRowHeight
                : 0;

            double angle = open ? -90 : 90;

            systemKeysListHost.IsHitTestVisible = open;

            if (!animate)
            {
                systemKeysListHost.BeginAnimation(FrameworkElement.HeightProperty, null);
                systemKeysListHost.BeginAnimation(OpacityProperty, null);
                systemKeysChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);

                systemKeysListHost.Height = height;
                systemKeysListHost.Opacity = open ? 1 : 0;
                systemKeysChevronRotate.Angle = angle;
                return;
            }

            Animate(systemKeysListHost, FrameworkElement.HeightProperty, height,
                open ? 420 : 280,
                new QuarticEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseInOut });

            Animate(systemKeysListHost, OpacityProperty, open ? 1 : 0,
                open ? 320 : 180,
                new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn },
                open ? 80 : 0);

            Animate(systemKeysChevronRotate, RotateTransform.AngleProperty, angle, 340,
                new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 });
        }

        // ---------- Запись клавиш ----------

        private void BeginSystemKeyRecording(SystemKeyRow row)
        {
            if (recordingSystemRow == row)
                return;

            // Фокус при переключении между строками не сбрасываем: иначе окно отдало бы его игре
            // и новая строка не получила бы клавиатуру.
            CancelSystemKeyRecording(clearFocus: false);
            CancelHotkeyRecording();

            recordingSystemRow = row;

            row.IsRecording = true;
            row.Hint = DefaultSystemKeyHint;
            row.Pressed.Clear();
            row.Peak.Clear();

            // Пока идёт запись, глобальные сочетания не должны перехватывать зажатые клавиши.
            hotkeys.UnregisterAll();

            RefreshSystemKeyRow(row);

            Keyboard.Focus(row.ChipHost);
        }

        private void CancelSystemKeyRecording(bool clearFocus = true)
        {
            if (recordingSystemRow != null)
                EndSystemKeyRecording(clearFocus);
        }

        private void EndSystemKeyRecording(bool clearFocus = true)
        {
            var row = recordingSystemRow;

            if (row == null)
                return;

            recordingSystemRow = null;

            row.IsRecording = false;
            row.Pressed.Clear();
            row.Peak.Clear();

            RefreshSystemKeyRow(row);

            // Запись закончена: фокус уходит, и окно, которое было активно до ввода, получает его назад.
            if (clearFocus)
                Keyboard.ClearFocus();

            ApplyHotkeyRegistrations();
        }

        // Виртуальный код клавиши: модификаторы без различия левой и правой, 0 — не подходит.
        private static int NormalizeSystemKey(Key key)
        {
            switch (key)
            {
                case Key.LeftCtrl:
                case Key.RightCtrl:
                    return 0x11;

                case Key.LeftAlt:
                case Key.RightAlt:
                    return 0x12;

                case Key.LeftShift:
                case Key.RightShift:
                    return 0x10;

                // Win открывает меню «Пуск», перехватить её нельзя.
                case Key.LWin:
                case Key.RWin:
                // Служебные.
                case Key.None:
                case Key.System:
                case Key.ImeProcessed:
                case Key.DeadCharProcessed:
                case Key.Tab:
                case Key.Escape:
                    return 0;
            }

            return KeyInterop.VirtualKeyFromKey(key);
        }

        private static Key RealKey(KeyEventArgs e) => e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key
        };

        private void OnSystemKeyDown(SystemKeyRow row, KeyEventArgs e)
        {
            if (recordingSystemRow != row)
                return;

            e.Handled = true;

            Key key = RealKey(e);

            if (key == Key.Escape)
            {
                EndSystemKeyRecording();
                return;
            }

            int vk = NormalizeSystemKey(key);

            if (vk == 0)
            {
                if (key is Key.LWin or Key.RWin)
                {
                    row.Hint = "Клавиша Win не подходит";
                    RefreshSystemKeyRow(row);
                }

                return;
            }

            row.Pressed.Add(vk);

            if (!row.Peak.Contains(vk))
            {
                if (row.Peak.Count >= MaxSystemKeys)
                {
                    row.Hint = $"Не больше {MaxSystemKeys} клавиш";
                    RefreshSystemKeyRow(row);
                    return;
                }

                row.Peak.Add(vk);
                RefreshSystemKeyRow(row);
            }
        }

        // Комбинация фиксируется, когда отпущены все клавиши: так можно набрать Ctrl+Alt целиком.
        private void OnSystemKeyUp(SystemKeyRow row, KeyEventArgs e)
        {
            if (recordingSystemRow != row)
                return;

            e.Handled = true;

            int vk = NormalizeSystemKey(RealKey(e));

            if (vk == 0)
                return;

            row.Pressed.Remove(vk);

            if (row.Pressed.Count == 0 && row.Peak.Count > 0)
                CommitSystemKeys(row);
        }

        private void CommitSystemKeys(SystemKeyRow row)
        {
            int[] keys = OrderSystemKeys(row.Peak);

            // Две функции с одной и той же комбинацией различить нельзя.
            int[] other = row.Kind == SystemKeyKind.Gesture ? settings.DragKeys : settings.GestureKeys;

            if (SameKeys(keys, other))
            {
                row.Hint = "Уже используется";
                row.Peak.Clear();
                row.Pressed.Clear();
                RefreshSystemKeyRow(row);
                return;
            }

            if (row.Kind == SystemKeyKind.Gesture)
                settings.GestureKeys = keys;
            else
                settings.DragKeys = keys;

            settings.Save();

            EndSystemKeyRecording();
        }

        private static bool SameKeys(int[] a, int[] b) =>
            a.Length == b.Length && !a.Except(b).Any();

        // Ctrl, Alt, Shift, затем остальные: так комбинация читается привычно.
        private static int[] OrderSystemKeys(IEnumerable<int> keys) =>
            keys.OrderBy(vk => vk switch { 0x11 => 0, 0x12 => 1, 0x10 => 2, _ => 3 })
                .ThenBy(vk => vk)
                .ToArray();

        private static string SystemKeyName(int vk) => vk switch
        {
            0x11 => "Ctrl",
            0x12 => "Alt",
            0x10 => "Shift",
            0x5B or 0x5C => "Win",
            _ => KeyName(vk)
        };

        // ---------- Отображение ----------

        private void RefreshSystemKeyRow(SystemKeyRow row)
        {
            row.Chips.Children.Clear();

            row.ChipHost.BorderBrush = row.IsRecording ? LineActive : LineBorder;

            if (row.IsRecording)
            {
                // Во время записи показываем то, что зажато, а если ничего, то подсказку.
                if (row.Peak.Count == 0)
                {
                    AddSystemKeyHint(row, row.Hint);
                    return;
                }

                foreach (int vk in OrderSystemKeys(row.Peak))
                    AddSystemKeyChip(row, SystemKeyName(vk));

                return;
            }

            int[] keys = row.Kind == SystemKeyKind.Gesture ? settings.GestureKeys : settings.DragKeys;

            foreach (int vk in OrderSystemKeys(keys))
                AddSystemKeyChip(row, SystemKeyName(vk));
        }

        private static void AddSystemKeyHint(SystemKeyRow row, string text)
        {
            row.Chips.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMuted,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        private static void AddSystemKeyChip(SystemKeyRow row, string text)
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

        // Находится ли этот элемент полем системной клавиши (нужна клавиатура).
        private bool IsSystemKeyChip(Border border)
        {
            foreach (var row in systemKeyRows)
            {
                if (ReferenceEquals(row.ChipHost, border))
                    return true;
            }

            return false;
        }

        // ---------- Сброс ----------

        private void ResetSystemKeysSection()
        {
            CancelSystemKeyRecording();

            settings.ResetSystemKeys();
            settings.Save();

            foreach (var row in systemKeyRows)
                RefreshSystemKeyRow(row);
        }

        // Для общего «Сбросить настройки»: значения в settings уже сброшены, обновляем строки.
        private void RefreshSystemKeysUi()
        {
            CancelSystemKeyRecording();

            foreach (var row in systemKeyRows)
                RefreshSystemKeyRow(row);
        }

        // Строка с кнопкой «Сбросить» внизу секции. Нужно нажать дважды, чтобы не сбросить случайно.
        private FrameworkElement CreateSectionResetRow(Action reset)
        {
            var button = new ActionButton("\uE72C", "Сбросить", IconMotion.Spin)
            {
                ConfirmText = "Нажмите ещё раз",
                Width = 190,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            button.Activated += (_, _) =>
            {
                reset();
                button.Flash("Сброшено");
            };

            return new Border
            {
                Height = SectionResetRowHeight,
                Child = button
            };
        }

        // ---------- Какие клавиши зажаты ----------

        // Модификаторы (Ctrl, Alt, Shift, Win) должны совпасть точно: иначе при привязке Alt
        // жест срабатывал бы и при Ctrl+Alt. Остальные клавиши комбинации должны быть зажаты.
        private static bool AreKeysHeld(int[] keys)
        {
            bool ctrl = false, alt = false, shift = false, win = false;

            foreach (int vk in keys)
            {
                switch (vk)
                {
                    case 0x11: ctrl = true; break;
                    case 0x12: alt = true; break;
                    case 0x10: shift = true; break;
                    case 0x5B:
                    case 0x5C: win = true; break;
                }
            }

            if (IsCtrlDown() != ctrl || IsAltDown() != alt ||
                IsShiftDown() != shift || IsWinDown() != win)
            {
                return false;
            }

            foreach (int vk in keys)
            {
                bool modifier = vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C;

                if (!modifier && !IsKeyPhysicallyDown(vk))
                    return false;
            }

            return true;
        }

        private bool IsGestureKeysHeld() => AreKeysHeld(settings.GestureKeys);

        private bool IsDragKeysHeld() => AreKeysHeld(settings.DragKeys);
    }
}
