using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DynamicIsland
{
    // Кнопка вывода звука (значок AirPlay) правее кнопок управления и выезжающее меню
    // сбоку от плеера: справа или слева, где больше места.
    //
    // Меню квадратное, его сторона равна высоте плеера (меньшей стороне), углы скруглены
    // так же, как у плеера. Лежит под плеером по слоям и выезжает из-за его края, поэтому
    // никогда не заходит на плеер.
    //
    // В меню выбирается источник звука: программа или сервис в браузере. Выбранный источник
    // обведён белым контуром. Приложение реагирует только на него, остальные игнорируются.
    // Источники запоминаются (см. AudioSources.cs).
    public partial class MainWindow
    {
        // Сторона квадрата: меньшая сторона плеера (350 x 180).
        private const double AudioMenuSize = IslandExpandedHeight;

        private const double AudioMenuGap = 8;
        private const double AudioMenuCornerRadius = 30;

        private const double AudioButtonSize = 30;

        private Border audioMenu = null!;
        private TranslateTransform audioMenuShift = null!;

        private bool audioMenuOpen;
        private bool audioMenuOnRight;
        private double audioMenuFinalX;
        private int audioMenuVersion;

        // Источники звука.
        private AudioSourceTracker audioSources = null!;
        private StackPanel audioSourceList = null!;
        private readonly Dictionary<string, SolidColorBrush> audioRowOutlines = new();

        private Image? audioButtonImage;
        private readonly ScaleTransform audioButtonScale = new(1, 1);
        private DropShadowEffect? audioButtonGlow;
        private bool audioButtonHover;
        private bool audioButtonPressed;

        // Вызывается из InitializeIslandDrag (то есть из OnInitialized).
        private void InitializeAudioMenu()
        {
            audioSources = new AudioSourceTracker(musicController, settings);

            BuildAudioButton();
            BuildAudioMenu();

            RebuildAudioSourceList();

            audioSources.SourcesChanged += (_, _) => RebuildAudioSourceList();

            // Раз в секунду: какие сессии сейчас есть, не появился ли новый источник.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

            timer.Tick += async (_, _) =>
            {
                if (isClosing)
                    return;

                await audioSources.RefreshAsync();
            };

            timer.Start();

            Closed += (_, _) => timer.Stop();
        }

        // ---------- Кнопка ----------

        private void BuildAudioButton()
        {
            // Кнопки управления лежат в сетке из пяти колонок: 1, 2, 3 заняты, 4 свободна.
            if (PreviousButton.Parent is not Grid controls)
                return;

            var button = new Button
            {
                Style = (Style)FindResource("PlayerButtonStyle"),
                ToolTip = "Вывод звука"
            };

            Grid.SetColumn(button, 4);

            try
            {
                // Значок 512x512 уменьшается заранее до 96 px (с запасом под высокий DPI):
                // так линии получаются чётче, чем при сжатии «на лету».
                var bitmap = new BitmapImage();

                bitmap.BeginInit();
                bitmap.UriSource = new Uri("pack://application:,,,/Images/airplay.png");
                bitmap.DecodePixelWidth = 96;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();

                audioButtonGlow = new DropShadowEffect
                {
                    Color = Colors.White,
                    BlurRadius = 12,
                    ShadowDepth = 0,
                    Opacity = 0,
                    RenderingBias = RenderingBias.Quality
                };

                audioButtonImage = new Image
                {
                    Source = bitmap,
                    Width = AudioButtonSize,
                    Height = AudioButtonSize,
                    Stretch = Stretch.Uniform,
                    Opacity = 0.78,
                    UseLayoutRounding = true,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = audioButtonScale,
                    Effect = audioButtonGlow
                };

                RenderOptions.SetBitmapScalingMode(audioButtonImage, BitmapScalingMode.Fant);

                button.Content = audioButtonImage;
            }
            catch (Exception ex)
            {
                // Картинка не добавлена в проект как Resource: показываем значок шрифта.
                Log("AudioButton", ex);

                button.Content = new TextBlock
                {
                    Text = "\uE767",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 20,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            // Наведение, нажатие и «включённое» состояние (меню открыто).
            button.MouseEnter += (_, _) =>
            {
                audioButtonHover = true;
                UpdateAudioButtonVisual();
            };

            button.MouseLeave += (_, _) =>
            {
                audioButtonHover = false;
                audioButtonPressed = false;
                UpdateAudioButtonVisual();
            };

            button.PreviewMouseLeftButtonDown += (_, _) =>
            {
                audioButtonPressed = true;
                UpdateAudioButtonVisual();
            };

            button.PreviewMouseLeftButtonUp += (_, _) =>
            {
                audioButtonPressed = false;
                UpdateAudioButtonVisual();
            };

            button.Click += (_, _) => ToggleAudioMenu();

            controls.Children.Add(button);
        }

        // Масштаб, яркость и свечение значка по состоянию.
        private void UpdateAudioButtonVisual()
        {
            if (audioButtonImage == null)
                return;

            double scale = audioButtonPressed ? 0.88
                         : audioButtonHover ? 1.12
                         : audioMenuOpen ? 1.06
                         : 1.0;

            double opacity = audioButtonPressed || audioButtonHover || audioMenuOpen ? 1.0 : 0.78;
            double glow = audioMenuOpen ? 0.55 : audioButtonHover ? 0.3 : 0;

            // При нажатии значок быстро «проседает», при отпускании мягко возвращается с пружинкой.
            IEasingFunction ease = audioButtonPressed
                ? new CubicEase { EasingMode = EasingMode.EaseOut }
                : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 };

            int milliseconds = audioButtonPressed ? 90 : 320;

            Animate(audioButtonScale, ScaleTransform.ScaleXProperty, scale, milliseconds, ease);
            Animate(audioButtonScale, ScaleTransform.ScaleYProperty, scale, milliseconds, ease);

            var soft = new CubicEase { EasingMode = EasingMode.EaseOut };

            Animate(audioButtonImage, OpacityProperty, opacity, 180, soft);

            if (audioButtonGlow != null)
                Animate(audioButtonGlow, DropShadowEffect.OpacityProperty, glow, 260, soft);
        }

        // Короткий «импульс» значка при открытии меню: рывок вверх и плавное оседание.
        private void PulseAudioButton()
        {
            if (audioButtonImage == null)
                return;

            DoubleAnimationUsingKeyFrames Pulse() => new()
            {
                KeyFrames =
                {
                    new EasingDoubleKeyFrame(1.26, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120)),
                        new CubicEase { EasingMode = EasingMode.EaseOut }),
                    new EasingDoubleKeyFrame(1.06, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(460)),
                        new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 })
                }
            };

            audioButtonScale.BeginAnimation(ScaleTransform.ScaleXProperty, Pulse());
            audioButtonScale.BeginAnimation(ScaleTransform.ScaleYProperty, Pulse());
        }

        // ---------- Меню ----------

        private void BuildAudioMenu()
        {
            audioMenuShift = new TranslateTransform();

            var content = new Grid();

            content.Children.Add(new TextBlock
            {
                Text = "Источник звука",
                Foreground = TextPrimary,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 9, 0, 0)
            });

            // Полоса прокрутки скрыта, но колесо мыши работает.
            audioSourceList = new StackPanel();

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(10, 36, 10, 44),
                Content = audioSourceList,

                // Строки мягко гаснут у верхнего и нижнего края списка, а не обрезаются.
                OpacityMask = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0),
                        new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.09),
                        new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.91),
                        new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0)
                    },
                    new Point(0, 0),
                    new Point(0, 1))
            };

            // Плавная прокрутка колесом.
            _ = new SmoothScroller(scroll);

            content.Children.Add(scroll);

            content.Children.Add(BuildClearHistoryButton());

            // Те же цвета, что у капсулы плеера.
            var background = new SolidColorBrush(Color.FromRgb(0x05, 0x05, 0x05));
            var border = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24));

            background.Freeze();
            border.Freeze();

            audioMenu = new Border
            {
                Width = AudioMenuSize,
                Height = AudioMenuSize,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Background = background,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(AudioMenuCornerRadius),
                ClipToBounds = true,
                Opacity = 0,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                RenderTransform = audioMenuShift,
                Child = content
            };

            // Ниже плеера по слоям (у плеера слой по умолчанию, 0): меню выезжает из-за него
            // и не может оказаться поверх.
            Panel.SetZIndex(audioMenu, -1);

            RootGrid.Children.Add(audioMenu);
        }

        // ---------- Список источников ----------

        // Внизу меню: «Очистить историю». Первое нажатие просит подтвердить, второе очищает.
        private FrameworkElement BuildClearHistoryButton()
        {
            const string normal = "Очистить историю";

            var label = new TextBlock
            {
                Text = normal,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMuted,
                VerticalAlignment = VerticalAlignment.Center
            };

            var button = new Border
            {
                Height = 26,
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = label
            };

            var revert = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            bool armed = false;

            void Reset()
            {
                revert.Stop();
                armed = false;
                label.Text = normal;
                label.Foreground = TextMuted;
                button.BorderBrush = Brushes.Transparent;
            }

            revert.Tick += (_, _) => Reset();

            button.MouseEnter += (_, _) =>
            {
                if (!armed)
                    label.Foreground = TextPrimary;
            };

            button.MouseLeave += (_, _) =>
            {
                if (!armed)
                    label.Foreground = TextMuted;
            };

            button.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;

                if (!armed)
                {
                    // Подтверждение, чтобы не стереть историю случайно.
                    armed = true;
                    label.Text = "Нажмите ещё раз";
                    label.Foreground = TextPrimary;
                    button.BorderBrush = LineActive;

                    revert.Stop();
                    revert.Start();
                    return;
                }

                revert.Stop();
                armed = false;

                ClearAudioSourceHistory();

                label.Text = "Очищено";
                label.Foreground = TextMuted;
                button.BorderBrush = Brushes.Transparent;

                // Через секунду надпись возвращается.
                revert.Interval = TimeSpan.FromSeconds(1.2);
                revert.Tick -= OnRevertTick;
                revert.Tick += OnRevertTick;
                revert.Start();

                void OnRevertTick(object? sender, EventArgs args)
                {
                    revert.Interval = TimeSpan.FromSeconds(2.5);
                    revert.Tick -= OnRevertTick;
                    Reset();
                }
            };

            return button;
        }

        private void ClearAudioSourceHistory()
        {
            bool hadSelection = audioSources.SelectedId != null;

            audioSources.ClearHistory();

            // Список перестроился по событию SourcesChanged; контур снова на «Все источники».
            UpdateAudioSourceOutlines();

            // Играющее сейчас вернётся в список уже при ближайшем обновлении.
            _ = audioSources.RefreshAsync();

            if (hadSelection)
                _ = RefreshAfterAudioSourceChangeAsync();
        }

        private bool IsSelectedAudioSource(string? id) =>
            string.Equals(audioSources.SelectedId, id, StringComparison.OrdinalIgnoreCase);

        // Строка списка живёт внутри «слота»: слот меняет высоту, поэтому соседние строки
        // плавно раздвигаются или смыкаются, когда источник появляется или пропадает.
        private const double AudioRowSlotHeight = 38; // строка 34 + отступ 4

        private const string AudioRowDyingTag = "dying";

        private sealed class AudioRowEntry
        {
            public AudioRowEntry(Border slot, string name, ImageSource? icon)
            {
                Slot = slot;
                Name = name;
                Icon = icon;
            }

            public Border Slot { get; }
            public string Name { get; set; }
            public ImageSource? Icon { get; set; }
        }

        private readonly Dictionary<string, AudioRowEntry> audioRows = new();
        private TextBlock? audioEmptyHint;

        // Список обновляется «по разнице»: существующие строки остаются на месте, новые плавно
        // появляются, убранные плавно исчезают. Пока меню закрыто, всё меняется без анимации.
        private void RebuildAudioSourceList()
        {
            bool animate = audioMenuOpen && audioMenu.Visibility == Visibility.Visible;

            var wanted = new List<(string Key, string? Id, string Name, ImageSource? Icon)>
            {
                ("", null, "Все источники", null)
            };

            var seen = new HashSet<string> { "" };

            foreach (KnownAudioSource source in audioSources.Sources)
            {
                if (seen.Add(source.Id))
                    wanted.Add((source.Id, source.Id, source.Name, audioSources.GetIcon(source)));
            }

            // Пропавшие источники уходят плавно.
            foreach (string key in audioRows.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                AudioRowEntry gone = audioRows[key];

                audioRows.Remove(key);
                audioRowOutlines.Remove(key);

                RemoveAudioSlot(gone.Slot, animate);
            }

            Border? previous = null;

            foreach (var item in wanted)
            {
                int position = previous == null ? 0 : audioSourceList.Children.IndexOf(previous) + 1;

                if (audioRows.TryGetValue(item.Key, out AudioRowEntry? entry))
                {
                    // Название или значок изменились: строка заменяется на месте, без анимации.
                    if (entry.Name != item.Name || !ReferenceEquals(entry.Icon, item.Icon))
                    {
                        entry.Name = item.Name;
                        entry.Icon = item.Icon;
                        entry.Slot.Child = BuildAudioSourceRow(item.Id, item.Name, item.Icon);
                    }

                    // Порядок изменился: слот переезжает на нужное место.
                    while (position < audioSourceList.Children.Count &&
                           audioSourceList.Children[position] is Border dying &&
                           Equals(dying.Tag, AudioRowDyingTag))
                    {
                        position++;
                    }

                    if (position >= audioSourceList.Children.Count ||
                        !ReferenceEquals(audioSourceList.Children[position], entry.Slot))
                    {
                        int current = audioSourceList.Children.IndexOf(entry.Slot);

                        audioSourceList.Children.Remove(entry.Slot);

                        if (current < position)
                            position--;

                        audioSourceList.Children.Insert(
                            Math.Min(position, audioSourceList.Children.Count), entry.Slot);
                    }
                }
                else
                {
                    var slot = new Border
                    {
                        Child = BuildAudioSourceRow(item.Id, item.Name, item.Icon)
                    };

                    entry = new AudioRowEntry(slot, item.Name, item.Icon);
                    audioRows[item.Key] = entry;

                    audioSourceList.Children.Insert(
                        Math.Min(position, audioSourceList.Children.Count), slot);

                    if (animate)
                        AnimateAudioSlotIn(slot);
                }

                previous = entry.Slot;
            }

            UpdateAudioEmptyHint(animate);
        }

        private void AnimateAudioSlotIn(Border slot)
        {
            var shift = new TranslateTransform(0, -8);

            if (slot.Child is UIElement row)
                row.RenderTransform = shift;

            slot.ClipToBounds = true;
            slot.Opacity = 0;
            slot.Height = 0;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            Animate(slot, HeightProperty, AudioRowSlotHeight, 300, ease);
            Animate(shift, TranslateTransform.YProperty, 0, 300, ease);

            // Прозрачность стартует чуть позже, когда для строки уже есть место.
            Animate(slot, OpacityProperty, 1, 260, ease, 70, (_, _) =>
            {
                if (Equals(slot.Tag, AudioRowDyingTag))
                    return;

                // Анимации сняты: дальше слот живёт с обычной высотой по содержимому.
                slot.BeginAnimation(HeightProperty, null);
                slot.BeginAnimation(OpacityProperty, null);

                slot.ClearValue(HeightProperty);
                slot.Opacity = 1;
                slot.ClipToBounds = false;

                if (slot.Child is UIElement child)
                {
                    shift.BeginAnimation(TranslateTransform.YProperty, null);
                    child.RenderTransform = Transform.Identity;
                }
            });
        }

        private void RemoveAudioSlot(Border slot, bool animate)
        {
            slot.Tag = AudioRowDyingTag;
            slot.IsHitTestVisible = false;

            if (!animate || slot.ActualHeight <= 0)
            {
                audioSourceList.Children.Remove(slot);
                return;
            }

            double height = slot.ActualHeight;

            slot.BeginAnimation(HeightProperty, null);
            slot.BeginAnimation(OpacityProperty, null);

            slot.ClipToBounds = true;
            slot.Height = height;

            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };

            Animate(slot, OpacityProperty, 0, 160, ease);

            Animate(slot, HeightProperty, 0, 260, ease, 60, (_, _) =>
                audioSourceList.Children.Remove(slot));
        }

        // Подсказка «Включите музыку…» плавно появляется и исчезает вместе с пустым списком.
        private void UpdateAudioEmptyHint(bool animate)
        {
            bool needed = audioSources.Sources.Count == 0;

            if (needed && audioEmptyHint == null)
            {
                audioEmptyHint = new TextBlock
                {
                    Text = "Включите музыку, и источник появится здесь",
                    Foreground = TextMuted,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(6, 14, 6, 0)
                };

                audioSourceList.Children.Add(audioEmptyHint);

                if (animate)
                {
                    audioEmptyHint.Opacity = 0;

                    Animate(audioEmptyHint, OpacityProperty, 1, 260,
                        new CubicEase { EasingMode = EasingMode.EaseOut }, 120);
                }
            }
            else if (!needed && audioEmptyHint != null)
            {
                TextBlock hint = audioEmptyHint;

                audioEmptyHint = null;

                if (!animate)
                {
                    audioSourceList.Children.Remove(hint);
                    return;
                }

                hint.IsHitTestVisible = false;

                Animate(hint, OpacityProperty, 0, 140,
                    new CubicEase { EasingMode = EasingMode.EaseOut }, 0,
                    (_, _) => audioSourceList.Children.Remove(hint));
            }
        }

        // Строка списка: значок и название. Выбранный источник обведён белым контуром.
        private FrameworkElement BuildAudioSourceRow(string? id, string name, ImageSource? icon)
        {
            var outline = new SolidColorBrush(Colors.White)
            {
                Opacity = IsSelectedAudioSource(id) ? 1 : 0
            };

            audioRowOutlines[id ?? ""] = outline;

            FrameworkElement iconElement;

            if (icon != null)
            {
                var image = new Image
                {
                    Source = icon,
                    Width = 20,
                    Height = 20,
                    Stretch = Stretch.Uniform
                };

                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Fant);

                iconElement = image;
            }
            else
            {
                iconElement = new TextBlock
                {
                    Text = "\uE767",
                    FontFamily = new FontFamily(IconFont),
                    FontSize = 15,
                    Foreground = TextMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            var label = new TextBlock
            {
                Text = name,
                Foreground = TextPrimary,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 8, 0)
            };

            var grid = new Grid { Margin = new Thickness(10, 0, 0, 0) };

            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });

            Grid.SetColumn(iconElement, 0);
            Grid.SetColumn(label, 1);

            grid.Children.Add(iconElement);
            grid.Children.Add(label);

            // Крестик «убрать из списка» появляется при наведении (у «Всех источников» его нет).
            TextBlock? remove = null;

            if (id != null)
            {
                remove = new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = new FontFamily(IconFont),
                    FontSize = 11,
                    Foreground = TextMuted,
                    Opacity = 0,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Убрать из списка",
                    Background = Brushes.Transparent,
                    Padding = new Thickness(6),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                remove.MouseEnter += (_, _) => remove.Foreground = TextPrimary;
                remove.MouseLeave += (_, _) => remove.Foreground = TextMuted;

                remove.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    RemoveAudioSource(id);
                };

                Grid.SetColumn(remove, 2);
                grid.Children.Add(remove);
            }

            var hover = new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x17));

            var row = new Border
            {
                Height = 34,
                Margin = new Thickness(0, 0, 0, 4),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1.5),
                BorderBrush = outline,
                Background = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = name,
                Child = grid
            };

            var soft = new CubicEase { EasingMode = EasingMode.EaseOut };

            row.MouseEnter += (_, _) =>
            {
                row.Background = hover;

                if (remove != null)
                    Animate(remove, OpacityProperty, 1, 140, soft);
            };

            row.MouseLeave += (_, _) =>
            {
                row.Background = Brushes.Transparent;

                if (remove != null)
                    Animate(remove, OpacityProperty, 0, 140, soft);
            };

            row.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                SelectAudioSource(id);
            };

            return row;
        }

        // Источник убран из списка: больше не показывается, и на него приложение не реагирует.
        private void RemoveAudioSource(string id)
        {
            bool wasSelected = IsSelectedAudioSource(id);

            audioSources.Remove(id);

            // Список перестраивается по событию SourcesChanged.
            UpdateAudioSourceOutlines();

            if (wasSelected)
                _ = RefreshAfterAudioSourceChangeAsync();
        }

        private void SelectAudioSource(string? id)
        {
            if (IsSelectedAudioSource(id))
                return;

            audioSources.Select(id);

            UpdateAudioSourceOutlines();

            // Сразу показать трек выбранного источника (или «Ничего не играет»).
            _ = RefreshAfterAudioSourceChangeAsync();
        }

        private async System.Threading.Tasks.Task RefreshAfterAudioSourceChangeAsync()
        {
            try
            {
                await UpdateTrackInfo();
            }
            catch (Exception ex)
            {
                Log("AudioSource/Refresh", ex);
            }
        }

        // Белый контур плавно переходит на выбранную строку.
        private void UpdateAudioSourceOutlines()
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            foreach (var pair in audioRowOutlines)
            {
                string? id = pair.Key.Length == 0 ? null : pair.Key;

                Animate(pair.Value, Brush.OpacityProperty, IsSelectedAudioSource(id) ? 1 : 0, 220, ease);
            }
        }

        /// <summary>После общего сброса настроек: выбор источника снова «Все источники».</summary>
        public void ApplyAudioSourceSelection()
        {
            if (audioSources == null)
                return;

            audioSources.Reload();
            UpdateAudioSourceOutlines();

            _ = RefreshAfterAudioSourceChangeAsync();
        }

        // Раскрытый плеер в том месте, где он стоит (с учётом прижатия к краям экрана).
        private Rect ExpandedPlayerRect()
        {
            double width = RootGrid.ActualWidth;
            double height = RootGrid.ActualHeight;

            Point target = IslandTargetOffset();

            double centerX = ClampRange(width / 2 + target.X,
                IslandEdgeMargin + IslandExpandedWidth / 2,
                width - IslandEdgeMargin - IslandExpandedWidth / 2);

            double top = ClampRange(Capsule.Margin.Top + target.Y,
                IslandEdgeMargin,
                height - IslandEdgeMargin - IslandExpandedHeight);

            return new Rect(
                centerX - IslandExpandedWidth / 2,
                top,
                IslandExpandedWidth,
                IslandExpandedHeight);
        }

        private void ToggleAudioMenu()
        {
            if (audioMenuOpen)
                CloseAudioMenu(340);
            else
                OpenAudioMenu();
        }

        // Позиция, в которой меню целиком скрыто за плеером: внутренний край меню
        // совпадает с краем плеера.
        private double HiddenAudioMenuX() =>
            audioMenuFinalX + (audioMenuOnRight ? -1 : 1) * (AudioMenuSize + AudioMenuGap);

        private void OpenAudioMenu()
        {
            double width = RootGrid.ActualWidth;
            double height = RootGrid.ActualHeight;

            if (audioMenu == null || !isExpanded || width <= 0 || height <= 0)
                return;

            Rect player = ExpandedPlayerRect();

            // Справа или слева: туда, где есть место. Если места хватает с обеих сторон,
            // по умолчанию справа, а слева только когда плеер стоит правее центра экрана,
            // то есть ближе к правому краю. Плеер по центру экрана тоже даёт «справа».
            double room = AudioMenuSize + AudioMenuGap + IslandEdgeMargin;
            double spaceLeft = player.Left;
            double spaceRight = width - player.Right;

            double playerCenter = player.Left + player.Width / 2;

            bool onRight = spaceLeft >= room && spaceRight >= room
                ? playerCenter <= width / 2 + 1
                : spaceRight >= spaceLeft;

            double x = onRight
                ? player.Right + AudioMenuGap
                : player.Left - AudioMenuGap - AudioMenuSize;

            x = ClampRange(x, IslandEdgeMargin, width - IslandEdgeMargin - AudioMenuSize);

            double y = ClampRange(player.Top,
                IslandEdgeMargin,
                height - IslandEdgeMargin - AudioMenuSize);

            // Список мог измениться, пока меню было закрыто.
            RebuildAudioSourceList();

            audioMenuOpen = true;
            audioMenuOnRight = onRight;
            audioMenuFinalX = x;

            // Закрытие проверяет номер: если меню успели открыть снова, оно не прячется.
            audioMenuVersion++;

            audioMenu.IsHitTestVisible = true;
            audioMenuShift.Y = y;

            // Выезжает из-за плеера: стартует спрятанным под ним.
            if (audioMenu.Visibility != Visibility.Visible || audioMenu.Opacity < 0.05)
            {
                audioMenuShift.BeginAnimation(TranslateTransform.XProperty, null);
                audioMenu.BeginAnimation(OpacityProperty, null);

                audioMenuShift.X = HiddenAudioMenuX();
                audioMenu.Opacity = 0;
            }

            audioMenu.Visibility = Visibility.Visible;

            // Мягкое выезжание с лёгким перелётом наружу, не в сторону плеера.
            Animate(audioMenuShift, TranslateTransform.XProperty, x, 480,
                new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 });

            Animate(audioMenu, OpacityProperty, 1, 140,
                new CubicEase { EasingMode = EasingMode.EaseOut });

            UpdateAudioButtonVisual();
            PulseAudioButton();
        }

        /// <summary>
        /// Закрывает меню источников. duration: сколько оно уходит за плеер (мс). completed
        /// вызывается, когда меню полностью скрыто (или сразу, если оно и так закрыто).
        /// </summary>
        public void CloseAudioMenu(int duration = 170, Action? completed = null)
        {
            if (audioMenu == null || !audioMenuOpen)
            {
                completed?.Invoke();
                return;
            }

            audioMenuOpen = false;
            audioMenu.IsHitTestVisible = false;

            int version = ++audioMenuVersion;

            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

            // Уходит обратно за плеер; прозрачность убирается во второй половине пути.
            Animate(audioMenuShift, TranslateTransform.XProperty, HiddenAudioMenuX(), duration, ease);

            Animate(audioMenu, OpacityProperty, 0, duration / 2, ease, duration / 2, (_, _) =>
            {
                // Если за это время меню открыли снова, прятать его не нужно.
                if (version == audioMenuVersion)
                    audioMenu.Visibility = Visibility.Collapsed;

                completed?.Invoke();
            });

            UpdateAudioButtonVisual();
        }

        // Перед сворачиванием плеера: сначала закрываются боковое меню и панель настроек
        // (одновременно), и только когда обе скрыты, плеер сворачивается.
        private void CloseSideMenusThen(Action completed)
        {
            int pending = 2;

            void Done()
            {
                if (--pending == 0)
                    completed();
            }

            CloseAudioMenu(260, Done);
            CloseMenuPanelThen(Done);
        }
    }
}
