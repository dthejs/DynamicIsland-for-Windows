using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DynamicIsland
{
    // Свёрнутый островок: время / дата и погода вместо мини-обложки и мини-волны.
    public partial class MainWindow
    {
        // Должно совпадать с заголовком в MusicController.GetCurrentTrackInfoAsync.
        private const string NothingPlayingTitle = "Ничего не играет";

        private const double IdleListHeight = 312 + SectionResetRowHeight;

        // Время крупнее, чем дата с погодой: у него нет значка, и оно читается как главный кадр.
        private const double TimeFontSize = 15.5;
        private const double DateWeatherFontSize = 12.5;
        private const int CityDebounceMilliseconds = 800;
        private const int FrameCycleSeconds = 10;

        private static readonly string[] ShortMonths =
        {
            "янв.", "фев.", "мар.", "апр.", "мая", "июн.",
            "июл.", "авг.", "сен.", "окт.", "ноя.", "дек."
        };

        private static readonly Dictionary<string, ImageSource?> WeatherIconCache = new();

        private readonly WeatherService weather = new();

        // ----- Элементы настроек -----
        private SwitchControl idleSwitch = null!;
        private SegmentedControl pausedModeControl = null!;
        private SegmentedControl nothingModeControl = null!;
        private StepSlider pausedDelaySlider = null!;
        private TextBlock pausedDelayValue = null!;
        private TextBox cityBox = null!;
        private TextBlock cityPlaceholder = null!;
        private Border cityBoxHost = null!;
        private TextBlock cityStatus = null!;

        // ----- Состояние островка -----
        private readonly IdleSlot[] idleSlots = new IdleSlot[2];
        private int activeIdleSlot;
        private IdleContent? activeIdleContent;

        private bool idleShown;
        private bool defaultLayerHidden;
        private IdleDisplayMode shownMode;
        private int idleFrameIndex;      // 0 = время, 1 = дата и погода (для режима «всё вместе»)
        private DateTime? pausedSince;
        private int idleTickCount;

        private DispatcherTimer? idleTimer;
        private DispatcherTimer? idleCycleTimer;
        private DispatcherTimer? cityDebounceTimer;

        private bool weatherBusy;
        private DateTime nextWeatherAttemptUtc = DateTime.MinValue;

        private enum IdleKind
        {
            Time,
            DateWeather
        }

        // Готовые к показу данные кадра. Vertical входит в сравнение: при повороте островка
        // кадр пересобирается под новую ориентацию.
        private readonly record struct IdleContent(
            IdleKind Kind,
            bool Vertical,
            string Text,       // готовая строка для горизонтального островка, как раньше
            string Hours,      // дальше только для вертикального

            string Minutes,
            string Suffix,
            string Day,
            string Month,
            string Weekday,
            string? Temperature,
            string? IconName);

        private sealed class IdleSlot
        {
            public IdleSlot(StackPanel root, TranslateTransform shift)
            {
                Root = root;
                Shift = shift;
            }

            public StackPanel Root { get; }
            public TranslateTransform Shift { get; }
        }

        // Вызывается из OnInitialized (MainWindow.Menu.cs).
        private void InitializeIdleSettings()
        {
            BuildIdleSettingsUi();
            BuildIdleSlots();
            BuildSettingsActions();
            InitializeSmoothScroll();

            Loaded += (_, _) =>
            {
                ApplySettingsToIdleUi();

                idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                idleTimer.Tick += IdleTick;
                idleTimer.Start();

                idleCycleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(FrameCycleSeconds) };
                idleCycleTimer.Tick += IdleCycleTick;

                _ = EnsureWeatherAsync(force: false);
            };

            Closed += (_, _) =>
            {
                idleTimer?.Stop();
                idleCycleTimer?.Stop();
                cityDebounceTimer?.Stop();
            };
        }

        // Вызывается из ToggleIsland (MainWindow.xaml.cs) сразу после смены isExpanded.
        private void IdleOnIslandToggled()
        {
            // Форма свёрнутого островка (горизонтальный / вертикальный) зависит от положения.
            OnIslandToggledForDock();

            // При раскрытии убираем время/погоду; мини-обложку не возвращаем —
            // это сделает таймер после того, как островок снова свернётся.
            if (isExpanded && idleShown)
                SetIdleVisible(false, restoreDefault: false);
        }

        // ---------- Построение настроек ----------

        private void BuildIdleSettingsUi()
        {
            idleSwitch = IdleToggle;
            idleSwitch.Toggled += (_, _) =>
            {
                settings.IslandInfoEnabled = idleSwitch.IsOn;
                settings.Save();

                ApplyIdleListVisual(idleSwitch.IsOn, animate: true);

                if (idleSwitch.IsOn)
                    _ = EnsureWeatherAsync(force: false);
            };

            string[] modeLabels = { "Время", "Дата и погода", "Время + дата и погода" };

            // --- Город ---
            cityStatus = new TextBlock
            {
                FontSize = 11,
                Foreground = TextMuted,
                Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var cityLeft = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Город",
                        Foreground = TextPrimary,
                        FontSize = 14,
                        FontWeight = FontWeights.SemiBold
                    },
                    cityStatus
                }
            };

            cityBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = TextPrimary,
                CaretBrush = TextPrimary,
                SelectionBrush = LineActive,
                FontSize = 13,
                MaxLength = 60,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };

            cityPlaceholder = new TextBlock
            {
                Text = "Например, Москва",
                Foreground = TextDim,
                FontSize = 13,
                Margin = new Thickness(11, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            cityBoxHost = new Border
            {
                Width = 230,
                Height = 34,
                CornerRadius = new CornerRadius(10),
                Background = SurfaceChipHost,
                BorderBrush = LineBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Grid { Children = { cityPlaceholder, cityBox } }
            };

            cityBox.GotKeyboardFocus += (_, _) => cityBoxHost.BorderBrush = LineActive;
            cityBox.LostKeyboardFocus += (_, _) =>
            {
                cityBoxHost.BorderBrush = LineBorder;
                CommitCity();
            };

            cityBox.TextChanged += (_, _) =>
            {
                cityPlaceholder.Visibility = cityBox.Text.Length == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                RestartCityDebounce();
            };

            cityBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CommitCity();
                    Keyboard.ClearFocus();
                }
            };

            var cityRow = new Grid { Height = 56 };
            cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(cityLeft, 0);
            Grid.SetColumn(cityBoxHost, 1);

            cityRow.Children.Add(cityLeft);
            cityRow.Children.Add(cityBoxHost);

            IdleList.Children.Add(cityRow);

            // --- Трек на паузе ---
            IdleList.Children.Add(CreateGroupTitle("Когда трек на паузе"));

            pausedModeControl = new SegmentedControl(modeLabels);
            pausedModeControl.SelectionChanged += (_, _) =>
            {
                settings.PausedMode = (IdleDisplayMode)pausedModeControl.SelectedIndex;
                settings.Save();
            };

            IdleList.Children.Add(WrapRow(pausedModeControl, 50));

            pausedDelayValue = new TextBlock
            {
                Foreground = TextPrimary,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var delayHeader = new Grid { Height = 20 };

            delayHeader.Children.Add(new TextBlock
            {
                Text = "Заменять обложку и волну через",
                Foreground = TextMuted,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            });

            delayHeader.Children.Add(pausedDelayValue);

            pausedDelaySlider = new StepSlider { Margin = new Thickness(0, 6, 0, 0) };

            pausedDelaySlider.ValueChanging += (_, _) => UpdatePausedDelayLabel();
            pausedDelaySlider.ValueCommitted += (_, _) =>
            {
                settings.PausedDelaySeconds = pausedDelaySlider.Seconds;
                settings.Save();
                UpdatePausedDelayLabel();
            };

            var delayBlock = new StackPanel
            {
                Height = 78,
                Children = { delayHeader, pausedDelaySlider }
            };

            IdleList.Children.Add(delayBlock);

            // --- Ничего не играет ---
            IdleList.Children.Add(CreateGroupTitle("Когда ничего не играет"));

            nothingModeControl = new SegmentedControl(modeLabels);
            nothingModeControl.SelectionChanged += (_, _) =>
            {
                settings.NothingPlayingMode = (IdleDisplayMode)nothingModeControl.SelectedIndex;
                settings.Save();
            };

            IdleList.Children.Add(WrapRow(nothingModeControl, 50));

            IdleList.Children.Add(new Border { Height = 10 });

            // Внизу секции: сбросить город и режимы к значениям по умолчанию.
            IdleList.Children.Add(CreateSectionResetRow(ResetIdleSection));
        }

        // «Сбросить» в секции: город и режимы возвращаются к значениям по умолчанию.
        // Сам переключатель секции остаётся как есть.
        private void ResetIdleSection()
        {
            settings.ResetIdleSettings();
            settings.Save();

            // Прогноз прежнего города больше не нужен.
            weather.Clear();
            nextWeatherAttemptUtc = DateTime.MinValue;

            ApplySettingsToIdleUi(animate: true);
        }

        private static FrameworkElement CreateGroupTitle(string text) =>
            new Border
            {
                Height = 34,
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = TextMuted,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 8)
                }
            };

        private static FrameworkElement WrapRow(FrameworkElement child, double height)
        {
            child.VerticalAlignment = VerticalAlignment.Top;

            return new Grid { Height = height, Children = { child } };
        }

        private void ApplySettingsToIdleUi(bool animate = false)
        {
            idleSwitch.SetOn(settings.IslandInfoEnabled, animate);
            ApplyIdleListVisual(settings.IslandInfoEnabled, animate);

            cityBox.Text = settings.City;
            cityPlaceholder.Visibility = settings.City.Length == 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            pausedModeControl.SetSelected((int)settings.PausedMode, animate);
            nothingModeControl.SetSelected((int)settings.NothingPlayingMode, animate);

            pausedDelaySlider.SetSeconds(settings.PausedDelaySeconds, animate);
            UpdatePausedDelayLabel();

            UpdateCityStatus(null);
        }

        private void UpdatePausedDelayLabel() =>
            pausedDelayValue.Text = $"{pausedDelaySlider.Seconds} с";

        private void ApplyIdleListVisual(bool open, bool animate)
        {
            double height = open ? IdleListHeight : 0;

            IdleListHost.IsHitTestVisible = open;

            if (!animate)
            {
                IdleListHost.BeginAnimation(FrameworkElement.HeightProperty, null);
                IdleListHost.BeginAnimation(OpacityProperty, null);

                IdleListHost.Height = height;
                IdleListHost.Opacity = open ? 1 : 0;
                return;
            }

            Animate(IdleListHost, FrameworkElement.HeightProperty, height,
                open ? 440 : 280,
                new QuarticEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseInOut });

            Animate(IdleListHost, OpacityProperty, open ? 1 : 0,
                open ? 320 : 180,
                new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn },
                open ? 80 : 0);
        }

        // ---------- Город и погода ----------

        private void RestartCityDebounce()
        {
            cityDebounceTimer ??= new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(CityDebounceMilliseconds)
            };

            cityDebounceTimer.Tick -= CityDebounceTick;
            cityDebounceTimer.Tick += CityDebounceTick;

            cityDebounceTimer.Stop();
            cityDebounceTimer.Start();
        }

        private void CityDebounceTick(object? sender, EventArgs e)
        {
            cityDebounceTimer?.Stop();
            CommitCity();
        }

        private void CommitCity()
        {
            cityDebounceTimer?.Stop();

            string city = cityBox.Text.Trim();

            if (string.Equals(city, settings.City, StringComparison.Ordinal))
                return;

            settings.City = city;
            settings.Save();

            // Прогноз прежнего города больше не нужен: стираем сразу,
            // не дожидаясь ответа сервера, и качаем прогноз для нового.
            weather.ClearIfOtherCity(city);

            nextWeatherAttemptUtc = DateTime.MinValue;

            _ = EnsureWeatherAsync(force: true);
        }

        private void UpdateCityStatus(WeatherStatus? status)
        {
            string city = settings.City.Trim();

            if (city.Length == 0)
            {
                cityStatus.Text = "Нужен для погоды (данные Open-Meteo)";
                cityStatus.Foreground = TextMuted;
                return;
            }

            switch (status)
            {
                case WeatherStatus.NotFound:
                    cityStatus.Text = "Город не найден";
                    cityStatus.Foreground = StatusError;
                    break;

                case WeatherStatus.NetworkError:
                    cityStatus.Text = "Не удалось загрузить прогноз, повторим позже";
                    cityStatus.Foreground = StatusError;
                    break;

                default:
                    if (weather.HasValidForecast(city))
                    {
                        cityStatus.Text = $"Прогноз на 3 дня: {weather.CityDisplayName}";
                        cityStatus.Foreground = TextMuted;
                    }
                    else
                    {
                        cityStatus.Text = "Загрузка прогноза…";
                        cityStatus.Foreground = TextMuted;
                    }
                    break;
            }
        }

        private async Task EnsureWeatherAsync(bool force)
        {
            if (weatherBusy || isClosing)
                return;

            string city = settings.City.Trim();

            if (!settings.IslandInfoEnabled || city.Length == 0)
            {
                UpdateCityStatus(null);
                return;
            }

            if (!force)
            {
                if (weather.HasValidForecast(city))
                {
                    UpdateCityStatus(null);
                    return;
                }

                if (DateTime.UtcNow < nextWeatherAttemptUtc)
                    return;
            }

            weatherBusy = true;
            UpdateCityStatus(null);

            WeatherStatus status;

            try
            {
                status = await weather.RefreshAsync(city);
            }
            finally
            {
                weatherBusy = false;
            }

            if (isClosing)
                return;

            // При ошибке не долбим сервер: следующая попытка через 5 минут.
            nextWeatherAttemptUtc = status == WeatherStatus.Ok
                ? DateTime.MinValue
                : DateTime.UtcNow.AddMinutes(5);

            UpdateCityStatus(status);

            // Пока шёл запрос, город могли поменять.
            if (!string.Equals(city, settings.City.Trim(), StringComparison.OrdinalIgnoreCase))
                await EnsureWeatherAsync(force: true);
        }

        // ---------- Слои в капсуле ----------

        private void BuildIdleSlots()
        {
            for (int i = 0; i < idleSlots.Length; i++)
            {
                var shift = new TranslateTransform();

                // Содержимое собирается в ApplyIdleContent под текущую ориентацию.
                var root = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0,
                    RenderTransform = shift
                };

                IdleInfoLayer.Children.Add(root);

                idleSlots[i] = new IdleSlot(root, shift);
            }
        }

        private static ImageSource? LoadWeatherIcon(string name)
        {
            if (WeatherIconCache.TryGetValue(name, out var cached))
                return cached;

            ImageSource? image = null;

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri($"pack://application:,,,/Images/{name}.png");
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();

                image = bitmap;
            }
            catch (Exception ex)
            {
                // Нет файла значка — показываем только текст.
                Log($"WeatherIcon {name}", ex);
            }

            WeatherIconCache[name] = image;
            return image;
        }

        // Коды погоды WMO (Open-Meteo) → имя файла в папке Images.
        private static string WeatherIconName(int code, bool isDay) => code switch
        {
            0 => isDay ? "weather_clear_day" : "weather_clear_night",
            1 or 2 => isDay ? "weather_partly_cloudy_day" : "weather_partly_cloudy_night",
            3 => "weather_cloudy",
            45 or 48 => "weather_fog",
            >= 51 and <= 57 => "weather_drizzle",
            >= 61 and <= 67 => "weather_rain",
            >= 80 and <= 82 => "weather_rain",
            >= 71 and <= 77 => "weather_snow",
            85 or 86 => "weather_snow",
            >= 95 => "weather_thunderstorm",
            _ => "weather_cloudy"
        };

        private static string FormatTemperature(double value)
        {
            int rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);

            string sign = rounded > 0 ? "+" : rounded < 0 ? "−" : "";

            return $"{sign}{Math.Abs(rounded)}℃";
        }

        // Для узкого вертикального островка: без «C», иначе не помещается.
        private static string FormatTemperatureShort(double value)
        {
            int rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);

            string sign = rounded > 0 ? "+" : rounded < 0 ? "−" : "";

            return $"{sign}{Math.Abs(rounded)}°";
        }

        private bool IsDateWeatherFrame() => shownMode switch
        {
            IdleDisplayMode.Time => false,
            IdleDisplayMode.DateWeather => true,
            _ => idleFrameIndex == 1
        };

        private static readonly string[] ShortWeekdays =
        {
            "вс", "пн", "вт", "ср", "чт", "пт", "сб"
        };

        private static readonly Regex TimeParts =
            new(@"^\D*(\d{1,2})\D+(\d{2})\D*(.*)$", RegexOptions.Compiled);

        private static SolidColorBrush IdleBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        // Цвета вертикального островка: главный текст, второстепенный и разделители.
        private static readonly Brush IdleStrongBrush = IdleBrush(0xFF, 0xFF, 0xFF);
        private static readonly Brush IdleDimBrush = IdleBrush(0x8E, 0x8E, 0x96);
        private static readonly Brush IdleLineBrush = IdleBrush(0x3A, 0x3A, 0x42);

        private IdleContent BuildIdleContent(bool dateWeather)
        {
            DateTime now = DateTime.Now;

            // Форма, которую капсула имеет (или принимает) прямо сейчас.
            bool vertical = appliedDock != IslandDockSide.None;

            if (!dateWeather)
            {
                string time = now.ToString("t", CultureInfo.CurrentCulture);
                var match = TimeParts.Match(time);

                return match.Success
                    ? new IdleContent(IdleKind.Time, vertical, time,
                        match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value.Trim(),
                        "", "", "", null, null)
                    : new IdleContent(IdleKind.Time, vertical, time,
                        time, "", "", "", "", "", null, null);
            }

            string date = $"{now.Day} {ShortMonths[now.Month - 1]}";

            string? temperature = null;
            string? iconName = null;
            string text = date;

            string city = settings.City.Trim();

            if (city.Length > 0 && weather.TryGetNow(city, out var current))
            {
                text = $"{date} {FormatTemperature(current.Temperature)}";
                temperature = FormatTemperatureShort(current.Temperature);
                iconName = WeatherIconName(current.Code, current.IsDay);
            }

            return new IdleContent(
                IdleKind.DateWeather,
                vertical,
                text,
                "", "", "",
                now.Day.ToString(CultureInfo.CurrentCulture),
                ShortMonths[now.Month - 1],
                ShortWeekdays[(int)now.DayOfWeek],
                temperature,
                iconName);
        }

        private static TextBlock IdleText(string text, double size, FontWeight weight, Brush brush) => new()
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Foreground = brush,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };

        // Тонкая чёрточка между частями: горизонтальная в столбике, вертикальная в строке.
        private static Border IdleDivider(bool horizontalBar, Thickness margin) => new()
        {
            Width = horizontalBar ? 10 : 1,
            Height = horizontalBar ? 2 : 12,
            CornerRadius = new CornerRadius(1),
            Background = IdleLineBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
            SnapsToDevicePixels = true
        };

        private static Image? IdleIcon(string? name, double size)
        {
            if (name == null)
                return null;

            ImageSource? source = LoadWeatherIcon(name);

            if (source == null)
                return null;

            var image = new Image
            {
                Source = source,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true
            };

            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            return image;
        }

        private void ApplyIdleContent(IdleSlot slot, IdleContent content)
        {
            var root = slot.Root;

            root.Children.Clear();
            root.Orientation = content.Vertical ? Orientation.Vertical : Orientation.Horizontal;

            if (!content.Vertical)
            {
                BuildIdleHorizontal(root, content);
                return;
            }

            if (content.Kind == IdleKind.Time)
                BuildTimeVertical(root, content);
            else
                BuildDateWeatherVertical(root, content);
        }

        // Горизонтальный островок: как и раньше, значок и одна строка текста.
        private static void BuildIdleHorizontal(StackPanel root, IdleContent c)
        {
            var icon = IdleIcon(c.IconName, 22);

            if (icon != null)
            {
                icon.Margin = new Thickness(0, 0, 6, 0);
                root.Children.Add(icon);
            }

            root.Children.Add(new TextBlock
            {
                Text = c.Text,
                FontSize = c.Kind == IdleKind.Time ? TimeFontSize : DateWeatherFontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        // Часы над минутами, между ними тонкая чёрточка.
        private static void BuildTimeVertical(StackPanel root, IdleContent c)
        {
            root.Children.Add(IdleText(c.Hours, TimeFontSize, FontWeights.SemiBold, IdleStrongBrush));

            if (c.Minutes.Length > 0)
            {
                root.Children.Add(IdleDivider(true, new Thickness(0, 3, 0, 3)));
                root.Children.Add(IdleText(c.Minutes, TimeFontSize, FontWeights.SemiBold, IdleDimBrush));
            }

            if (c.Suffix.Length > 0)
                root.Children.Add(IdleText(c.Suffix, 8.5, FontWeights.Normal, IdleDimBrush));
        }

        // Столбик: значок, температура, чёрточка, число, месяц.
        // Без города: день недели, число, месяц.
        private static void BuildDateWeatherVertical(StackPanel root, IdleContent c)
        {
            if (c.Temperature == null)
            {
                root.Children.Add(IdleText(c.Weekday.ToUpperInvariant(), 9, FontWeights.SemiBold, IdleDimBrush));
                root.Children.Add(IdleText(c.Day, 18, FontWeights.SemiBold, IdleStrongBrush));
                root.Children.Add(IdleText(c.Month, 10, FontWeights.Normal, IdleDimBrush));
                return;
            }

            var icon = IdleIcon(c.IconName, 20);

            if (icon != null)
                root.Children.Add(icon);

            root.Children.Add(IdleText(c.Temperature, 11.5, FontWeights.SemiBold, IdleStrongBrush));
            root.Children.Add(IdleDivider(true, new Thickness(0, 5, 0, 5)));
            root.Children.Add(IdleText(c.Day, 15, FontWeights.SemiBold, IdleStrongBrush));
            root.Children.Add(IdleText(c.Month, 9.5, FontWeights.Normal, IdleDimBrush));
        }

        // Плавная смена кадра: старый уходит вверх и гаснет, новый поднимается снизу.
        private void ShowIdleFrame(bool animate)
        {
            var content = BuildIdleContent(IsDateWeatherFrame());
            activeIdleContent = content;

            if (!animate)
            {
                for (int i = 0; i < idleSlots.Length; i++)
                {
                    var slot = idleSlots[i];

                    slot.Root.BeginAnimation(OpacityProperty, null);
                    slot.Shift.BeginAnimation(TranslateTransform.YProperty, null);

                    slot.Shift.Y = 0;
                    slot.Root.Opacity = i == activeIdleSlot ? 1 : 0;
                }

                ApplyIdleContent(idleSlots[activeIdleSlot], content);
                return;
            }

            var outgoing = idleSlots[activeIdleSlot];

            activeIdleSlot = 1 - activeIdleSlot;

            var incoming = idleSlots[activeIdleSlot];

            ApplyIdleContent(incoming, content);

            incoming.Root.BeginAnimation(OpacityProperty, null);
            incoming.Shift.BeginAnimation(TranslateTransform.YProperty, null);

            incoming.Root.Opacity = 0;
            incoming.Shift.Y = 6;

            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

            Animate(incoming.Root, OpacityProperty, 1, 650, easeOut, 150);
            Animate(incoming.Shift, TranslateTransform.YProperty, 0, 700, easeOut, 100);

            Animate(outgoing.Root, OpacityProperty, 0, 450, easeIn);
            Animate(outgoing.Shift, TranslateTransform.YProperty, -6, 500, easeIn);
        }

        private void SetIdleVisible(bool visible, bool restoreDefault)
        {
            idleShown = visible;

            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

            if (visible)
            {
                defaultLayerHidden = true;

                Animate(IdleInfoLayer, OpacityProperty, 1, 450, easeOut, 120);
                Animate(IdleLayerShift, TranslateTransform.YProperty, 0, 500, easeOut, 120);

                Animate(MiniDefaultLayer, OpacityProperty, 0, 280, easeIn);
                Animate(MiniDefaultShift, TranslateTransform.YProperty, -6, 300, easeIn);
            }
            else
            {
                Animate(IdleInfoLayer, OpacityProperty, 0, 300, easeIn);
                Animate(IdleLayerShift, TranslateTransform.YProperty, 6, 300, easeIn);

                if (restoreDefault)
                {
                    defaultLayerHidden = false;

                    Animate(MiniDefaultLayer, OpacityProperty, 1, 450, easeOut, 150);
                    Animate(MiniDefaultShift, TranslateTransform.YProperty, 0, 500, easeOut, 150);
                }
            }

            UpdateCycleTimer();
        }

        private void UpdateCycleTimer()
        {
            if (idleCycleTimer == null)
                return;

            if (idleShown && shownMode == IdleDisplayMode.Both)
            {
                if (!idleCycleTimer.IsEnabled)
                    idleCycleTimer.Start();
            }
            else
            {
                idleCycleTimer.Stop();
            }
        }

        private void IdleCycleTick(object? sender, EventArgs e)
        {
            if (!idleShown || shownMode != IdleDisplayMode.Both)
                return;

            idleFrameIndex ^= 1;
            ShowIdleFrame(animate: true);
        }

        // ---------- Выбор режима ----------

        private IdleDisplayMode? DesiredIdleMode()
        {
            if (!settings.IslandInfoEnabled)
                return null;

            if (lastTrackTitle == NothingPlayingTitle)
                return settings.NothingPlayingMode;

            if (!string.IsNullOrEmpty(lastTrackTitle) &&
                !isPlaying &&
                pausedSince is { } since &&
                DateTime.UtcNow - since >= TimeSpan.FromSeconds(settings.PausedDelaySeconds))
            {
                return settings.PausedMode;
            }

            return null;
        }

        private void IdleTick(object? sender, EventArgs e)
        {
            if (isClosing)
                return;

            // Сколько трек стоит на паузе.
            if (isPlaying)
                pausedSince = null;
            else
                pausedSince ??= DateTime.UtcNow;

            // Раз в минуту проверяем, не истёк ли прогноз.
            if (++idleTickCount % 240 == 0)
                _ = EnsureWeatherAsync(force: false);

            if (isExpanded)
            {
                if (idleShown)
                    SetIdleVisible(false, restoreDefault: false);

                return;
            }

            // Ждём, пока островок полностью свернётся и мини-содержимое станет видимым.
            if (MiniIslandContent.Visibility != Visibility.Visible || !IsIslandCollapsedSize())
                return;

            if (DesiredIdleMode() is not { } mode)
            {
                if (idleShown || defaultLayerHidden)
                    SetIdleVisible(false, restoreDefault: true);

                return;
            }

            if (!idleShown)
            {
                shownMode = mode;
                idleFrameIndex = mode == IdleDisplayMode.DateWeather ? 1 : 0;

                ShowIdleFrame(animate: false);
                SetIdleVisible(true, restoreDefault: false);

                if (mode != IdleDisplayMode.Time)
                    _ = EnsureWeatherAsync(force: false);

                return;
            }

            if (mode != shownMode)
            {
                shownMode = mode;
                idleFrameIndex = mode == IdleDisplayMode.DateWeather ? 1 : 0;

                UpdateCycleTimer();
                ShowIdleFrame(animate: true);
                return;
            }

            // Тот же кадр: обновляем текст, если сменилась минута или пришла погода.
            var content = BuildIdleContent(IsDateWeatherFrame());

            if (activeIdleContent != content)
            {
                activeIdleContent = content;
                ApplyIdleContent(idleSlots[activeIdleSlot], content);
            }
        }
    }
}
