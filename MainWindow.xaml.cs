using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Windows.Storage.Streams;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Controls.Primitives;

namespace DynamicIsland
{
    public partial class MainWindow : Window
    {
        // ------------------------------------------------------------
        // Состояние
        // ------------------------------------------------------------

        private bool isExpanded = false;
        private bool isPlaying = false;
        private bool isClosing = false;

        // Пока true, команда Play/Pause ещё выполняется:
        // повторные нажатия и фоновая синхронизация состояния пропускаются.
        private bool isPlayPauseBusy = false;
        private bool isMusicTimerBusy = false;

        private readonly MusicController musicController = new();

        // Единые часы позиции воспроизведения.
        private readonly PlaybackClock clock = new();

        private DispatcherTimer? musicTimer;
        private DispatcherTimer? progressTimer;
        private DispatcherTimer? albumArtTimer;
        private DispatcherTimer? waveTimer;
        private DispatcherTimer? progressSyncTimer;

        // ------------------------------------------------------------
        // Волна
        // ------------------------------------------------------------

        private readonly Rectangle[] largeBars;
        private readonly Rectangle[] miniBars;

        private readonly SolidColorBrush[] largeWaveBrushes = CreateWhiteBrushes();
        private readonly SolidColorBrush[] miniWaveBrushes = CreateWhiteBrushes();

        private Color currentWaveColor = Colors.White;
        private double wavePhase = 0;

        private readonly double[] currentWaveHeights = { 5, 10, 16, 9, 5 };
        private readonly double[] miniWaveHeights = { 3, 7, 14, 7, 3 };
        private readonly double[] targetWaveHeights = new double[5];

        // ------------------------------------------------------------
        // Флаги операций и идентификаторы анимаций
        // ------------------------------------------------------------

        private bool isSeeking = false;
        private bool isDraggingProgress = false;

        private bool isTrackTransitioning = false;
        private bool isProgressResetAnimating = false;

        private int islandAnimationId = 0;
        private int miniAnimationId = 0;
        private int titleMarqueeAnimationId = 0;
        private int trackInfoFadeId = 0;
        private int playIconAnimationId = 0;
        private int progressAnimationId = 0;
        private int seekSequence = 0;

        private bool? playIconTarget = null;

        private DateTime progressAnimationDeadline = DateTime.MinValue;
        private TimeSpan progressAnimationTarget = TimeSpan.Zero;

        // ------------------------------------------------------------
        // Константы
        // ------------------------------------------------------------

        // Настройки прокрутки названия трека.
        private const double TitleMarqueeSpeed = 35.0;
        private const double TitleMarqueeTrigger = 0.4;
        private const double TitleGap = 10.0;
        private const int TitleMarqueeDelay = 1750;

        private static readonly TimeSpan TrackFadeDuration =
            TimeSpan.FromMilliseconds(750);

        private static readonly TimeSpan AlbumArtFadeDuration =
            TimeSpan.FromMilliseconds(180);

        private static readonly TimeSpan ProgressResetDuration =
            TimeSpan.FromMilliseconds(220);

        private static readonly TimeSpan IslandSizeDuration =
            TimeSpan.FromMilliseconds(520);

        private static readonly TimeSpan IslandContentDuration =
            TimeSpan.FromMilliseconds(280);

        private const double TimelineChangeThreshold = 0.001;

        private const int SeekSyncTimeoutMs = 2500;
        private const double SeekPositionToleranceSeconds = 0.5;

        // Сколько ждать, пока плеер покажет результат «предыдущий / следующий»:
        // смену трека или перезапуск. Если за это время ничего не произошло, команда не подействовала.
        private const int SkipOutcomeTimeoutMs = 2500;
        private const int TrackChangePollMs = 100;
        private const int PlayStateConfirmTimeoutMs = 600;
        private const int MaxAlbumArtAttempts = 40;
        private const int MaxCachedAlbumArts = 30;

        // ------------------------------------------------------------
        // Синхронизация Timeline
        // ------------------------------------------------------------

        private TimeSpan lastTimelinePosition = TimeSpan.Zero;
        private bool hasTimelineSample = false;

        private bool isWaitingForSeekPosition = false;
        private TimeSpan expectedSeekPosition = TimeSpan.Zero;
        private DateTime seekRequestTime = DateTime.MinValue;

        // ------------------------------------------------------------
        // Информация о треке и обложки
        // ------------------------------------------------------------

        private string lastTrackTitle = "";
        private string lastTrackArtist = "";
        private string lastSessionId = "";

        private readonly LruCache<string, BitmapImage> albumArtCache =
            new(MaxCachedAlbumArts);

        private readonly LruCache<string, BitmapImage> albumArtContentCache =
            new(MaxCachedAlbumArts);

        private int albumArtRequestId = 0;
        private int albumArtDisplayRequestId = 0;
        private int albumArtAttempts = 0;

        private string currentAlbumArtKey = "";
        private string loadingAlbumArtKey = "";

        private bool isAlbumArtLoaded = false;

        // Браузерные плееры (YouTube Music, SoundCloud) часто сначала отдают название
        // нового трека и ещё какое-то время — обложку предыдущего. Поэтому после смены
        // трека обложка перепроверяется, пока не пройдёт это окно.
        private const int AlbumArtSettleSeconds = 8;

        private DateTime albumArtSettleUntilUtc = DateTime.MinValue;
        private string currentArtHash = "";
        private BitmapImage? currentArtImage;
        private bool currentArtCached;

        // Идентификатор запроса обложки, который сейчас выполняется. Запрос прошлого
        // трека больше не блокирует загрузку обложки нового.
        private int albumArtBusyRequestId = -1;

        // Объединение параллельных запросов обновления трека.
        private readonly SemaphoreSlim trackUpdateGate = new(1, 1);
        private int trackUpdateRequestCounter = 0;
        private int trackUpdateServedCounter = 0;

        // Кэш иконок Play/Pause.
        private BitmapImage? playIcon;
        private BitmapImage? pauseIcon;

        public MainWindow()
        {
            InitializeComponent();

            largeBars = new[]
            {
                WaveBar1, WaveBar2, WaveBar3, WaveBar4, WaveBar5
            };

            miniBars = new[]
            {
                MiniWaveBar1, MiniWaveBar2, MiniWaveBar3,
                MiniWaveBar4, MiniWaveBar5
            };

            for (int i = 0; i < 5; i++)
            {
                largeBars[i].Fill = largeWaveBrushes[i];
                miniBars[i].Fill = miniWaveBrushes[i];
            }

            Capsule.SizeChanged += Capsule_SizeChanged;
            ProgressTrack.SizeChanged += ProgressTrack_SizeChanged;
            ProgressTrack.LostMouseCapture += ProgressTrack_LostMouseCapture;

            UpdateCapsuleShape();
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();

            style |= WS_EX_TOOLWINDOW;
            style &= ~WS_EX_APPWINDOW;

            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
        }

        private bool allowClose = false;

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!allowClose)
            {
                e.Cancel = true;
                return;
            }

            base.OnClosing(e);
        }

        // Единственный способ по-настоящему закрыть окно из кода.
        private void ExitApplication()
        {
            allowClose = true;
            Close();
        }

        private static SolidColorBrush[] CreateWhiteBrushes()
        {
            var brushes = new SolidColorBrush[5];

            for (int i = 0; i < brushes.Length; i++)
                brushes[i] = new SolidColorBrush(Colors.White);

            return brushes;
        }

        private static void Log(string context, Exception ex)
        {
            Debug.WriteLine($"[DynamicIsland] {context}: {ex}");
        }

        private static string BuildTrackKey(
            string sessionId, string title, string artist)
        {
            return sessionId + "|" + title + "|" + artist;
        }

        // ------------------------------------------------------------
        // Закрытие окна
        // ------------------------------------------------------------

        protected override void OnClosed(EventArgs e)
        {
            isClosing = true;

            StopTimer(ref waveTimer);
            StopTimer(ref musicTimer);
            StopTimer(ref albumArtTimer);
            StopTimer(ref progressTimer);
            StopTimer(ref progressSyncTimer);

            musicController.MediaPropertiesChanged -=
                MusicController_MediaPropertiesChanged;

            musicController.PlaybackStateChanged -=
                MusicController_PlaybackStateChanged;

            musicController.Dispose();

            // Обесцениваем все отложенные продолжения анимаций.
            islandAnimationId++;
            miniAnimationId++;
            titleMarqueeAnimationId++;
            trackInfoFadeId++;
            playIconAnimationId++;
            progressAnimationId++;
            seekSequence++;

            base.OnClosed(e);
        }

        private static void StopTimer(ref DispatcherTimer? timer)
        {
            timer?.Stop();
            timer = null;
        }

        // Обновление скругления и обрезки при изменении размера капсулы.
        private void Capsule_SizeChanged(
            object sender, SizeChangedEventArgs e)
        {
            UpdateCapsuleShape();
        }

        // ------------------------------------------------------------
        // Перетаскивание дополнительной панели
        // ------------------------------------------------------------

        private void MenuPanelDragThumb_DragDelta(
            object sender, DragDeltaEventArgs e)
        {
            MoveMenuPanelBy(e.HorizontalChange, e.VerticalChange);
        }

        // Двойное нажатие возвращает панель под плеер.
        private void MenuPanelDragThumb_PreviewMouseLeftButtonDown(
            object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2)
                return;

            ReturnMenuPanelToPlayer();

            // Не запускаем перетаскивание при двойном нажатии.
            e.Handled = true;
        }

        // ------------------------------------------------------------
        // Мини-индикаторы
        // ------------------------------------------------------------

        private static DoubleAnimationUsingKeyFrames CreateMiniScaleAnimation(
            bool appearing)
        {
            var animation = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(250)
            };

            if (appearing)
            {
                // Появление: 0 -> 1.2 -> 1.
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1.2, KeyTime.FromPercent(0.75)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)));
            }
            else
            {
                // Исчезновение: 1 -> 1.2 -> 0.
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1.2, KeyTime.FromPercent(0.25)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            }

            return animation;
        }

        private static DoubleAnimationUsingKeyFrames CreateMiniOpacityAnimation(
            bool appearing)
        {
            var animation = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(250)
            };

            if (appearing)
            {
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.75)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)));
            }
            else
            {
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.25)));
                animation.KeyFrames.Add(
                    new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            }

            return animation;
        }

        private void AnimateMiniIndicators(bool appearing, Action? completed = null)
        {
            int id = ++miniAnimationId;

            ScaleTransform albumScale =
                (ScaleTransform)MiniAlbumArtContainer.RenderTransform;

            ScaleTransform waveScale =
                (ScaleTransform)MiniWave.RenderTransform;

            // Очищаем предыдущие анимации.
            albumScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            albumScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            waveScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            waveScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            MiniAlbumArtContainer.BeginAnimation(UIElement.OpacityProperty, null);
            MiniWave.BeginAnimation(UIElement.OpacityProperty, null);

            double start = appearing ? 0 : 1;

            albumScale.ScaleX = start;
            albumScale.ScaleY = start;

            waveScale.ScaleX = start;
            waveScale.ScaleY = start;

            MiniAlbumArtContainer.Opacity = appearing ? 0 : 1;
            MiniWave.Opacity = appearing ? 0 : 1;

            // Для каждого свойства и каждого элемента создаётся
            // собственный экземпляр анимации. Callback привязан
            // только к одной анимации и вызывается не более одного раза.
            albumScale.BeginAnimation(
                ScaleTransform.ScaleXProperty, CreateMiniScaleAnimation(appearing));

            albumScale.BeginAnimation(
                ScaleTransform.ScaleYProperty, CreateMiniScaleAnimation(appearing));

            waveScale.BeginAnimation(
                ScaleTransform.ScaleXProperty, CreateMiniScaleAnimation(appearing));

            waveScale.BeginAnimation(
                ScaleTransform.ScaleYProperty, CreateMiniScaleAnimation(appearing));

            var albumOpacity = CreateMiniOpacityAnimation(appearing);
            bool callbackFired = false;

            albumOpacity.Completed += (s, e) =>
            {
                if (callbackFired || id != miniAnimationId)
                    return;

                callbackFired = true;
                completed?.Invoke();
            };

            MiniAlbumArtContainer.BeginAnimation(
                UIElement.OpacityProperty, albumOpacity);

            MiniWave.BeginAnimation(
                UIElement.OpacityProperty, CreateMiniOpacityAnimation(appearing));
        }

        private void UpdateCapsuleShape()
        {
            double width = Capsule.ActualWidth;
            double height = Capsule.ActualHeight;

            if (width <= 0 || height <= 0)
                return;

            // В свёрнутом состоянии радиус равен половине меньшей стороны (и у горизонтального,
            // и у вертикального островка это полная «таблетка»). При раскрытии он плавно
            // уменьшается до 30. Прогресс считается по сумме сторон: у свёрнутого островка
            // она равна 160 в любой ориентации, поэтому поворот на 90° раскрытием не считается.
            double progress = Math.Clamp(
                (width + height - 160.0) / (530.0 - 160.0),
                0,
                1
            );

            double collapsedRadius = Math.Min(width, height) / 2.0;

            double radius = collapsedRadius +
                            (30.0 - collapsedRadius) * progress;

            Capsule.CornerRadius = new CornerRadius(radius);

            Capsule.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, 0, width, height),
                RadiusX = radius,
                RadiusY = radius
            };
        }

        // ------------------------------------------------------------
        // Прокрутка названия трека
        // ------------------------------------------------------------

        private void ResetTitleMarquee()
        {
            titleMarqueeAnimationId++;

            TrackTitle.BeginAnimation(
                Canvas.LeftProperty, null);

            TrackTitleCopy.BeginAnimation(
                Canvas.LeftProperty, null);

            TrackTitle.Opacity = 1;
            TrackTitleCopy.Opacity = 1;

            Canvas.SetLeft(TrackTitle, 0);
            Canvas.SetLeft(TrackTitleCopy, 0);

            TrackTitle.Visibility = Visibility.Visible;
            TrackTitleCopy.Visibility = Visibility.Collapsed;

            TrackTitleCopy.Text = TrackTitle.Text;
        }

        private async void StartTitleMarquee()
        {
            int animationId = ++titleMarqueeAnimationId;

            try
            {
                // Останавливаем предыдущие анимации.
                TrackTitle.BeginAnimation(
                    Canvas.LeftProperty, null);

                TrackTitleCopy.BeginAnimation(
                    Canvas.LeftProperty, null);

                TrackTitle.Opacity = 1;
                TrackTitleCopy.Opacity = 1;

                Canvas.SetLeft(TrackTitle, 0);
                Canvas.SetLeft(TrackTitleCopy, 0);

                TrackTitle.Visibility = Visibility.Visible;
                TrackTitleCopy.Visibility = Visibility.Collapsed;

                TrackTitleCopy.Text = TrackTitle.Text;

                // Ждём, пока WPF рассчитает размеры элементов.
                await Dispatcher.InvokeAsync(() => { },
                    DispatcherPriority.Loaded);

                if (animationId != titleMarqueeAnimationId ||
                    !isExpanded)
                    return;

                double viewportWidth = TrackTitleViewport.ActualWidth;

                if (viewportWidth <= 0)
                    return;

                // Измеряем полную ширину названия без обрезки.
                TrackTitle.Measure(
                    new Size(double.PositiveInfinity, double.PositiveInfinity));

                double textWidth = TrackTitle.DesiredSize.Width;

                // Если название помещается, прокрутка не нужна.
                if (textWidth <= viewportWidth)
                    return;

                // Начальная пауза.
                await Task.Delay(TitleMarqueeDelay);

                if (animationId != titleMarqueeAnimationId ||
                    !isExpanded)
                    return;

                // Первое название проходит 40% своей длины.
                double firstShift = textWidth * TitleMarqueeTrigger;

                TimeSpan firstDuration = TimeSpan.FromSeconds(
                    firstShift / TitleMarqueeSpeed
                );

                var firstAnimation = new DoubleAnimation
                {
                    From = 0,
                    To = -firstShift,
                    Duration = firstDuration
                };

                firstAnimation.Completed += (s, e) =>
                {
                    if (animationId != titleMarqueeAnimationId ||
                        !isExpanded)
                        return;

                    // Расстояние, которое должны пройти обе копии,
                    // чтобы вторая встала на место первой.
                    // Начальная позиция копии: правый край первого названия + зазор.
                    double remainingDistance =
                        textWidth - firstShift + TitleGap;

                    TimeSpan secondDuration = TimeSpan.FromSeconds(
                        remainingDistance / TitleMarqueeSpeed
                    );

                    TrackTitleCopy.Visibility = Visibility.Visible;
                    Canvas.SetLeft(TrackTitleCopy, remainingDistance);

                    var firstContinue = new DoubleAnimation
                    {
                        From = -firstShift,
                        To = -firstShift - remainingDistance,
                        Duration = secondDuration
                    };

                    // Копия проходит то же расстояние за то же время,
                    // поэтому скорость обеих частей одинакова.
                    var secondAnimation = new DoubleAnimation
                    {
                        From = remainingDistance,
                        To = 0,
                        Duration = secondDuration
                    };

                    secondAnimation.Completed += (s2, e2) =>
                    {
                        if (animationId != titleMarqueeAnimationId)
                            return;

                        // Копия достигла исходной позиции. Оставляем её на месте.
                        TrackTitleCopy.BeginAnimation(
                            Canvas.LeftProperty, null);

                        Canvas.SetLeft(TrackTitleCopy, 0);

                        // Первую копию скрываем.
                        TrackTitle.Visibility = Visibility.Collapsed;
                        TrackTitleCopy.Visibility = Visibility.Visible;
                    };

                    TrackTitle.BeginAnimation(
                        Canvas.LeftProperty,
                        firstContinue
                    );

                    TrackTitleCopy.BeginAnimation(
                        Canvas.LeftProperty,
                        secondAnimation
                    );
                };

                TrackTitle.BeginAnimation(
                    Canvas.LeftProperty,
                    firstAnimation
                );
            }
            catch (Exception ex)
            {
                Log("StartTitleMarquee", ex);
            }
        }

        // ------------------------------------------------------------
        // Инициализация
        // ------------------------------------------------------------

        private async void Window_Loaded(
            object sender, RoutedEventArgs e)
        {
            // Используем всю рабочую область экрана.
            // Островок останется по центру благодаря StackPanel.
            Rect workArea = SystemParameters.WorkArea;

            Width = workArea.Width;
            Height = workArea.Height;

            Left = workArea.Left;
            Top = workArea.Top;

            try
            {
                await musicController.InitializeAsync();

                if (isClosing)
                    return;

                musicController.MediaPropertiesChanged +=
                    MusicController_MediaPropertiesChanged;

                musicController.PlaybackStateChanged +=
                    MusicController_PlaybackStateChanged;

                isPlaying = await musicController.IsPlayingAsync();

                waveTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(30)
                };

                waveTimer.Tick += (s, args) =>
                {
                    UpdateMusicWave();
                };

                waveTimer.Start();

                await UpdateTrackInfo();

                if (isClosing)
                    return;

                var progress = musicController.GetProgress();

                clock.Duration = progress.Duration;
                clock.SetPosition(progress.Position, isPlaying);

                lastTimelinePosition = progress.Position;
                hasTimelineSample = true;

                progressSyncTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(200)
                };

                progressSyncTimer.Tick += (s, args) =>
                {
                    try
                    {
                        SyncTimelinePosition();
                    }
                    catch (Exception ex)
                    {
                        Log("SyncTimelinePosition", ex);
                    }
                };

                progressSyncTimer.Start();

                _ = SetPlayIconAsync(isPlaying, animate: false);

                UpdateProgressDisplay();

                musicTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1)
                };

                // Новый тик не начинается, пока не завершился предыдущий.
                musicTimer.Tick += async (s, args) =>
                {
                    if (isMusicTimerBusy || isClosing)
                        return;

                    isMusicTimerBusy = true;

                    try
                    {
                        await UpdateTrackInfo();
                        await SyncPlaybackStateAsync();

                        if (!isDraggingProgress)
                        {
                            var latestProgress = musicController.GetProgress();

                            if (latestProgress.Duration > TimeSpan.Zero)
                                clock.Duration = latestProgress.Duration;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("musicTimer", ex);
                    }
                    finally
                    {
                        isMusicTimerBusy = false;
                    }
                };

                musicTimer.Start();

                albumArtTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(150)
                };

                // Опрос обложки ограничен по числу попыток,
                // чтобы не работать вечно, если у трека нет изображения.
                albumArtTimer.Tick += async (s, args) =>
                {
                    if (isAlbumArtLoaded ||
                        albumArtAttempts >= MaxAlbumArtAttempts ||
                        isClosing)
                    {
                        albumArtTimer?.Stop();
                        return;
                    }

                    albumArtAttempts++;

                    await PollAlbumArtAsync();
                };

                albumArtTimer.Start();

                progressTimer = new DispatcherTimer(DispatcherPriority.Render)
                {
                    Interval = TimeSpan.FromMilliseconds(16)
                };

                progressTimer.Tick += (s, args) =>
                {
                    // Страховка: флаг анимации не может зависнуть навсегда.
                    if (isProgressResetAnimating &&
                        DateTime.UtcNow > progressAnimationDeadline)
                    {
                        FinishProgressAnimation(progressAnimationId);
                    }

                    if (!isSeeking && !isProgressResetAnimating)
                        UpdateProgressDisplay();
                };

                progressTimer.Start();
            }
            catch (Exception ex)
            {
                Log("Window_Loaded", ex);

                TrackTitle.Text = "Ошибка подключения";
                ArtistName.Text = ex.Message;
            }
        }

        private void MusicController_MediaPropertiesChanged(
            object? sender, EventArgs e)
        {
            if (isClosing)
                return;

            Dispatcher.BeginInvoke(new Action(async () =>
            {
                if (isClosing)
                    return;

                try
                {
                    RestartAlbumArtPolling();

                    await UpdateTrackInfo();

                    // Источник выбран: сессия браузера принимается, только когда определён сервис.
                    // Не ждём секундного таймера, определяем сразу и обновляем плеер.
                    if (audioSources.SelectedId != null)
                    {
                        await audioSources.RefreshAsync();
                        await UpdateTrackInfo();
                    }
                }
                catch (Exception ex)
                {
                    Log("MediaPropertiesChanged", ex);
                }
            }));
        }

        private void MusicController_PlaybackStateChanged(
            object? sender, EventArgs e)
        {
            if (isClosing)
                return;

            Dispatcher.BeginInvoke(new Action(async () =>
            {
                if (isClosing)
                    return;

                try
                {
                    await SyncPlaybackStateAsync();
                }
                catch (Exception ex)
                {
                    Log("PlaybackStateChanged", ex);
                }
            }));
        }

        private void RestartAlbumArtPolling()
        {
            albumArtAttempts = 0;

            if (!isAlbumArtLoaded)
                albumArtTimer?.Start();
        }

        // ------------------------------------------------------------
        // Состояние воспроизведения
        // ------------------------------------------------------------

        // Единственное место, где меняется isPlaying и запускаются часы.
        private void ApplyPlaybackState(bool playing)
        {
            if (isPlaying == playing)
                return;

            isPlaying = playing;
            clock.SetRunning(playing);
        }

        private async Task SyncPlaybackStateAsync()
        {
            if (isPlayPauseBusy || isClosing)
                return;

            bool actual = await musicController.IsPlayingAsync();

            // Пока выполнялся запрос, могла начаться команда Play/Pause.
            if (isPlayPauseBusy || isClosing)
                return;

            ApplyPlaybackState(actual);

            if (playIconTarget != actual)
                await SetPlayIconAsync(actual, animate: false);
        }

        private async Task<bool> WaitForPlaybackStateAsync(bool expected)
        {
            var stopwatch = Stopwatch.StartNew();

            bool actual = await musicController.IsPlayingAsync();

            while (actual != expected &&
                   stopwatch.ElapsedMilliseconds < PlayStateConfirmTimeoutMs)
            {
                await Task.Delay(50);
                actual = await musicController.IsPlayingAsync();
            }

            return actual;
        }

        // ------------------------------------------------------------
        // Информация о треке
        // ------------------------------------------------------------

        // Запросы объединяются: если во время обновления пришёл новый запрос,
        // после завершения текущего выполняется ещё один проход.
        // Метод завершается только после прохода, начатого не раньше запроса.
        private async Task UpdateTrackInfo(bool fromTransition = false)
        {
            // Пока идёт переключение кнопкой, текст и обложка меняются только в его ходе,
            // после затухания старого трека. Событие плеера и секундный таймер откладываются,
            // иначе новый трек мелькнёт раньше, чем погаснет старый.
            if (isTrackTransitioning && !fromTransition)
            {
                trackUpdateDeferred = true;
                skipSignal?.TrySetResult(true);
                return;
            }

            int requested = ++trackUpdateRequestCounter;

            await trackUpdateGate.WaitAsync();

            try
            {
                // Другой проход уже учёл этот запрос.
                if (requested <= trackUpdateServedCounter)
                    return;

                int coveredUpTo = trackUpdateRequestCounter;

                await UpdateTrackInfoCoreAsync();

                trackUpdateServedCounter = coveredUpTo;
            }
            finally
            {
                trackUpdateGate.Release();
            }
        }

        private async Task UpdateTrackInfoCoreAsync()
        {
            if (isClosing)
                return;

            try
            {
                var track =
                    await musicController.GetCurrentTrackInfoAsync();

                if (isClosing)
                    return;

                bool trackChanged =
                    track.Title != lastTrackTitle ||
                    track.Artist != lastTrackArtist ||
                    track.SessionId != lastSessionId;

                if (trackChanged)
                {
                    TransitionWavesToWhite();

                    lastTrackTitle = track.Title;
                    lastTrackArtist = track.Artist;
                    lastSessionId = track.SessionId;

                    TrackTitle.Text = track.Title;
                    TrackTitleCopy.Text = track.Title;

                    ArtistName.Text = track.Artist;

                    ResetTitleMarquee();

                    if (isExpanded)
                        StartTitleMarquee();

                    var progress = musicController.GetProgress();

                    clock.Duration = progress.Duration;

                    // Если анимация ещё не запущена кнопкой переключения,
                    // запускаем её и при внешней смене трека.
                    if (!isProgressResetAnimating)
                    {
                        StartTrackProgressReset();
                    }
                    else
                    {
                        // Анимация уже идёт — просто сохраняем новое состояние.
                        clock.SetPosition(TimeSpan.Zero, false);
                        SampleTimelineReference();
                    }

                    albumArtRequestId++;
                    albumArtDisplayRequestId++;

                    AlbumArtImage.BeginAnimation(
                        UIElement.OpacityProperty, null);

                    AlbumArtImage.Opacity = 1;
                    AlbumArtImage.Source = null;
                    MiniAlbumArtImage.Source = null;

                    currentAlbumArtKey = BuildTrackKey(
                        track.SessionId, track.Title, track.Artist);

                    isAlbumArtLoaded = false;
                    loadingAlbumArtKey = "";
                    albumArtAttempts = 0;

                    currentArtHash = "";
                    currentArtImage = null;
                    currentArtCached = false;
                    albumArtBusyRequestId = -1;
                    albumArtSettleUntilUtc =
                        DateTime.UtcNow.AddSeconds(AlbumArtSettleSeconds);

                    if (string.IsNullOrWhiteSpace(track.SessionId))
                    {
                        isAlbumArtLoaded = true;
                        albumArtSettleUntilUtc = DateTime.MinValue;
                        albumArtTimer?.Stop();
                    }
                    else if (albumArtCache.TryGet(
                        currentAlbumArtKey, out var cachedImage))
                    {
                        ShowAlbumArt(cachedImage, currentAlbumArtKey);

                        // В кэш попадают только уже проверенные обложки.
                        currentArtImage = cachedImage;
                        currentArtCached = true;
                        albumArtSettleUntilUtc = DateTime.MinValue;

                        isAlbumArtLoaded = true;

                        albumArtTimer?.Stop();
                    }
                    else
                    {
                        albumArtTimer?.Start();
                    }
                }

                bool settling = DateTime.UtcNow < albumArtSettleUntilUtc;

                if (!isAlbumArtLoaded || settling)
                {
                    await TryShowAlbumArtAsync(track.Thumbnail);
                }
                else if (!currentArtCached &&
                         currentArtImage != null &&
                         !string.IsNullOrWhiteSpace(currentAlbumArtKey))
                {
                    // Окно проверки закончилось: обложка надёжна, её можно кэшировать.
                    albumArtCache.Set(currentAlbumArtKey, currentArtImage);
                    currentArtCached = true;
                }
            }
            catch (Exception ex)
            {
                Log("UpdateTrackInfo", ex);
            }
        }

        // Опрос обложки по таймеру: запрашивает свежие данные трека.
        private async Task PollAlbumArtAsync()
        {
            if (isAlbumArtLoaded || isClosing)
                return;

            try
            {
                var track =
                    await musicController.GetCurrentTrackInfoAsync();

                string key = BuildTrackKey(
                    track.SessionId, track.Title, track.Artist);

                // Трек уже сменился — обложку загрузит обработчик смены трека.
                if (key != currentAlbumArtKey)
                    return;

                await TryShowAlbumArtAsync(track.Thumbnail);
            }
            catch (Exception ex)
            {
                Log("PollAlbumArt", ex);
            }
        }

        private async Task TryShowAlbumArtAsync(
            IRandomAccessStreamReference? thumbnail)
        {
            if (thumbnail == null ||
                isClosing ||
                string.IsNullOrWhiteSpace(currentAlbumArtKey))
                return;

            string cacheKey = currentAlbumArtKey;
            int requestId = albumArtRequestId;

            // Для этого трека запрос уже идёт. Зависший запрос прошлого трека
            // не мешает: у него другой requestId.
            if (albumArtBusyRequestId == requestId)
                return;

            albumArtBusyRequestId = requestId;

            try
            {
                await LoadAlbumArtAsync(thumbnail, cacheKey, requestId);
            }
            catch (Exception ex)
            {
                Log("TryShowAlbumArt", ex);
            }
            finally
            {
                if (albumArtBusyRequestId == requestId)
                    albumArtBusyRequestId = -1;
            }
        }

        private async Task LoadAlbumArtAsync(
            IRandomAccessStreamReference thumbnail,
            string cacheKey,
            int requestId)
        {
            byte[]? imageBytes =
                await musicController.GetAlbumArtAsync(thumbnail);

            if (imageBytes == null || imageBytes.Length == 0)
                return;

            if (isClosing ||
                requestId != albumArtRequestId ||
                cacheKey != currentAlbumArtKey)
                return;

            string imageHash = Convert.ToHexString(
                SHA256.HashData(imageBytes)
            );

            // Эта обложка уже показана — ничего не меняем.
            if (isAlbumArtLoaded && imageHash == currentArtHash)
                return;

            if (!albumArtContentCache.TryGet(imageHash, out var bitmap))
            {
                bitmap = await Task.Run(() =>
                {
                    using var stream = new MemoryStream(imageBytes);

                    var image = new BitmapImage();

                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 96;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();

                    return image;
                });

                // После асинхронной загрузки снова проверяем актуальность запроса.
                if (isClosing ||
                    requestId != albumArtRequestId ||
                    cacheKey != currentAlbumArtKey)
                    return;

                albumArtContentCache.Set(imageHash, bitmap);
            }

            currentArtHash = imageHash;
            currentArtImage = bitmap;

            // Кэш по ключу трека заполняется позже, когда обложка проверена.
            currentArtCached = false;

            ShowAlbumArt(bitmap, cacheKey);

            isAlbumArtLoaded = true;

            albumArtTimer?.Stop();
        }

        // expectedKey защищает от показа обложки уже сменившегося трека.
        private void ShowAlbumArt(BitmapImage image, string expectedKey)
        {
            if (expectedKey != currentAlbumArtKey)
                return;

            int displayRequestId = ++albumArtDisplayRequestId;

            MiniAlbumArtImage.Source = image;

            try
            {
                UpdateWaveColor(image);
            }
            catch (Exception ex)
            {
                Log("UpdateWaveColor", ex);
            }

            AlbumArtImage.BeginAnimation(
                UIElement.OpacityProperty, null);

            if (AlbumArtImage.Source == null)
            {
                AlbumArtImage.Source = image;
                AlbumArtImage.Opacity = 0;

                var fadeIn = new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = AlbumArtFadeDuration,
                    EasingFunction = new CubicEase
                    {
                        EasingMode = EasingMode.EaseOut
                    }
                };

                AlbumArtImage.BeginAnimation(
                    UIElement.OpacityProperty,
                    fadeIn
                );

                return;
            }

            var fadeOut = new DoubleAnimation
            {
                To = 0,
                Duration = AlbumArtFadeDuration,
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            };

            fadeOut.Completed += (s, e) =>
            {
                if (displayRequestId != albumArtDisplayRequestId ||
                    expectedKey != currentAlbumArtKey)
                    return;

                AlbumArtImage.Source = image;

                var fadeIn = new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = AlbumArtFadeDuration,
                    EasingFunction = new CubicEase
                    {
                        EasingMode = EasingMode.EaseIn
                    }
                };

                AlbumArtImage.BeginAnimation(
                    UIElement.OpacityProperty,
                    fadeIn
                );
            };

            AlbumArtImage.BeginAnimation(
                UIElement.OpacityProperty,
                fadeOut
            );
        }

        // ------------------------------------------------------------
        // Цвет волны
        // ------------------------------------------------------------

        private void UpdateWaveColor(BitmapSource image)
        {
            var converted = new FormatConvertedBitmap(
                image,
                PixelFormats.Bgra32,
                null,
                0
            );

            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = width * 4;

            byte[] pixels = new byte[height * stride];

            converted.CopyPixels(pixels, stride, 0);

            // Группируем цвета по 5 бит на канал.
            const int binCount = 32 * 32 * 32;

            int[] counts = new int[binCount];
            long[] sumR = new long[binCount];
            long[] sumG = new long[binCount];
            long[] sumB = new long[binCount];

            int colorfulPixels = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];

                if (a < 128)
                    continue;

                int brightness =
                    (int)(0.299 * r + 0.587 * g + 0.114 * b);

                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));

                int saturation = max - min;

                // Пропускаем слишком тёмные, светлые
                // и малонасыщенные пиксели.
                if (brightness < 35 ||
                    brightness > 235 ||
                    saturation < 35)
                    continue;

                int index =
                    ((r >> 3) << 10) |
                    ((g >> 3) << 5) |
                    (b >> 3);

                counts[index]++;

                sumR[index] += r;
                sumG[index] += g;
                sumB[index] += b;

                colorfulPixels++;
            }

            // Если насыщенных цветов практически нет,
            // используем белый цвет.
            if (colorfulPixels == 0)
            {
                SetWaveBrush(Colors.White);
                return;
            }

            int dominantIndex = 0;
            int maxCount = 0;

            for (int i = 0; i < binCount; i++)
            {
                if (counts[i] > maxCount)
                {
                    maxCount = counts[i];
                    dominantIndex = i;
                }
            }

            if (maxCount == 0)
            {
                SetWaveBrush(Colors.White);
                return;
            }

            byte red = (byte)(sumR[dominantIndex] / maxCount);
            byte green = (byte)(sumG[dominantIndex] / maxCount);
            byte blue = (byte)(sumB[dominantIndex] / maxCount);

            SetWaveBrush(Color.FromRgb(red, green, blue));
        }

        private void TransitionWavesToWhite()
        {
            Color white = Colors.White;

            currentWaveColor = white;

            for (int i = 0; i < 5; i++)
            {
                AnimateWaveColor(largeWaveBrushes[i], white, 0);
                AnimateWaveColor(miniWaveBrushes[i], white, 0);
            }
        }

        private void SetWaveBrush(Color targetColor)
        {
            // Если цвет не изменился — ничего не делаем.
            if (currentWaveColor == targetColor)
                return;

            currentWaveColor = targetColor;

            for (int i = 0; i < 5; i++)
            {
                AnimateWaveColor(largeWaveBrushes[i], targetColor, 4 - i);
                AnimateWaveColor(miniWaveBrushes[i], targetColor, 4 - i);
            }
        }

        private static void AnimateWaveColor(
            SolidColorBrush brush,
            Color targetColor,
            int index)
        {
            var animation = new ColorAnimation
            {
                To = targetColor,
                BeginTime = TimeSpan.FromMilliseconds(index * 110),
                Duration = TimeSpan.FromMilliseconds(550),
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseInOut
                }
            };

            brush.BeginAnimation(
                SolidColorBrush.ColorProperty,
                animation
            );
        }

        // ------------------------------------------------------------
        // Переключение трека
        // ------------------------------------------------------------

        // Смена трека: блок с обложкой и названием уходит со сдвигом, прозрачностью и лёгким
        // размытием в сторону нажатой кнопки, а новый приходит с противоположной стороны.
        // direction: +1 «вперёд» (старый уходит влево, новый приходит справа), -1 «назад».
        // Если Completed не придёт (анимация заменена или прервана), метод всё равно завершится,
        // а итоговое значение будет выставлено.
        private const double TrackSlideDistance = 16;
        private const double TrackBlurRadius = 3.5;

        private TranslateTransform? trackInfoShift;

        private async Task AnimateTrackInfoAsync(bool visible, TimeSpan duration, int direction)
        {
            int id = ++trackInfoFadeId;

            trackInfoShift ??= new TranslateTransform();
            TrackInfoContent.RenderTransform = trackInfoShift;

            var blur = TrackInfoContent.Effect as BlurEffect;

            if (blur == null)
            {
                blur = new BlurEffect
                {
                    Radius = 0,
                    RenderingBias = RenderingBias.Performance
                };

                TrackInfoContent.Effect = blur;
            }

            // Берём то, что показано сейчас, и снимаем прежние анимации: так новая
            // стартует с текущего положения, без рывка.
            double currentOpacity = TrackInfoContent.Opacity;
            double currentShift = trackInfoShift.X;
            double currentBlur = blur.Radius;

            TrackInfoContent.BeginAnimation(UIElement.OpacityProperty, null);
            trackInfoShift.BeginAnimation(TranslateTransform.XProperty, null);
            blur.BeginAnimation(BlurEffect.RadiusProperty, null);

            TrackInfoContent.Opacity = currentOpacity;
            trackInfoShift.X = currentShift;
            blur.Radius = currentBlur;

            // Появление начинается с противоположной стороны, пока блок ещё не виден.
            if (visible && currentOpacity < 0.05)
            {
                trackInfoShift.X = direction * TrackSlideDistance;
                blur.Radius = TrackBlurRadius;
            }

            // Уход ускоряется, появление замедляется к концу.
            IEasingFunction ease = new CubicEase
            {
                EasingMode = visible ? EasingMode.EaseOut : EasingMode.EaseIn
            };

            var completion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            DoubleAnimation Make(double to) => new()
            {
                To = to,
                Duration = duration,
                EasingFunction = ease
            };

            var opacityAnimation = Make(visible ? 1 : 0);

            opacityAnimation.Completed += (s, e) => completion.TrySetResult(true);

            TrackInfoContent.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);

            trackInfoShift.BeginAnimation(
                TranslateTransform.XProperty,
                Make(visible ? 0 : -direction * TrackSlideDistance));

            blur.BeginAnimation(
                BlurEffect.RadiusProperty,
                Make(visible ? 0 : TrackBlurRadius));

            await Task.WhenAny(
                completion.Task,
                Task.Delay(duration + TimeSpan.FromMilliseconds(300)));

            // Появился более новый вызов — итоговым значением управляет он.
            if (id != trackInfoFadeId)
                return;

            TrackInfoContent.BeginAnimation(UIElement.OpacityProperty, null);
            trackInfoShift.BeginAnimation(TranslateTransform.XProperty, null);
            blur.BeginAnimation(BlurEffect.RadiusProperty, null);

            TrackInfoContent.Opacity = visible ? 1 : 0;
            trackInfoShift.X = visible ? 0 : -direction * TrackSlideDistance;
            blur.Radius = visible ? 0 : TrackBlurRadius;

            // На видимом блоке эффект не нужен: он только тратит ресурсы.
            if (visible)
                TrackInfoContent.Effect = null;
        }

        private enum SkipOutcome
        {
            None,          // плеер принял команду, но ничего не изменилось
            TrackChanged,  // начался другой трек
            Restarted      // тот же трек начался заново
        }

        // При переключении текст гасится быстро, а появляется дольше: так мягче.
        private static readonly TimeSpan TrackFadeOutDuration = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan TrackFadeInDuration = TimeSpan.FromMilliseconds(440);

        // Сколько ждать загрузки обложки перед появлением блока, чтобы она не выплывала позже текста.
        private const int AlbumArtReadyWaitMs = 300;

        // +1 после «вперёд», -1 после «назад».
        private int lastSkipDirection = 1;

        // Будит ожидание результата, как только плеер прислал новые метаданные
        // (вместо опроса раз в 100 мс).
        private TaskCompletionSource<bool>? skipSignal;

        // Сколько должно быть «тихо» (ни нажатий, ни смены трека), чтобы считать,
        // что серия быстрых нажатий закончилась.
        private const int SkipSettleQuietMs = 350;
        private const int SkipSettleMaxMs = 2500;

        // Если плеер так и не ответил, текст возвращается раньше полного тайм-аута.
        private const int SkipSlowReturnMs = 1000;

        // Время последнего принятого плеером нажатия «вперёд / назад».
        private DateTime lastSkipPressUtc = DateTime.MinValue;

        // Момент, когда текст последний раз заменили в ходе переключения.
        private DateTime lastTrackSwapUtc = DateTime.MinValue;

        // Во время переключения приходили обновления (событие плеера, таймер).
        private bool trackUpdateDeferred;

        // Ждёт, что плеер покажет результат команды: другой трек или перезапуск.
        // Трек считается другим по названию и исполнителю либо по заметно изменившейся длительности
        // (у соседних треков название бывает одинаковым). Перезапуск определяется по заметно меньшей
        // позиции, чем плеер сообщал до команды: локальные часы для этого не годятся, потому что
        // Windows сама позицию не продвигает.
        private async Task<SkipOutcome> WaitForSkipOutcomeAsync(
            string previousKey,
            TimeSpan positionBefore,
            TimeSpan durationBefore,
            Action? onSlow = null)
        {
            var stopwatch = Stopwatch.StartNew();
            bool slowReported = false;

            while (stopwatch.ElapsedMilliseconds < SkipOutcomeTimeoutMs)
            {
                await WaitForPlayerSignalAsync();

                if (isClosing)
                    return SkipOutcome.None;

                if (!slowReported && stopwatch.ElapsedMilliseconds >= SkipSlowReturnMs)
                {
                    slowReported = true;
                    onSlow?.Invoke();
                }

                try
                {
                    var track = await musicController.GetCurrentTrackInfoAsync();

                    string newKey = BuildTrackKey(
                        track.SessionId, track.Title, track.Artist);

                    if (newKey != previousKey &&
                        !string.IsNullOrWhiteSpace(track.SessionId))
                    {
                        return SkipOutcome.TrackChanged;
                    }

                    var progress = musicController.GetProgress();

                    if (durationBefore > TimeSpan.Zero &&
                        progress.Duration > TimeSpan.Zero &&
                        (progress.Duration - durationBefore).Duration() > TimeSpan.FromSeconds(1))
                    {
                        return SkipOutcome.TrackChanged;
                    }

                    if (progress.Duration > TimeSpan.Zero &&
                        progress.Position + TimeSpan.FromSeconds(1.5) < positionBefore)
                    {
                        return SkipOutcome.Restarted;
                    }
                }
                catch (Exception ex)
                {
                    Log("WaitForSkipOutcome", ex);
                }
            }

            return SkipOutcome.None;
        }

        // Плеер возвращает трек в начало, если «назад» нажали позже ~3 секунд, и переходит
        // к предыдущему, если позиция в начале. Чтобы «назад» всегда вело к предыдущему,
        // сначала перематываем в начало. Возвращает true, если перемотка была выполнена.
        private async Task<bool> RewindBeforePreviousAsync()
        {
            TimeSpan position = musicController.GetProgress().Position;

            if (position < TimeSpan.FromSeconds(2) &&
                clock.Position < TimeSpan.FromSeconds(2))
            {
                return false;
            }

            bool sought = await musicController.SeekAsync(TimeSpan.Zero);

            // Плееру нужно время, чтобы учесть новую позицию до команды «назад».
            if (sought)
                await Task.Delay(150);

            return sought;
        }

        // Ждёт короткий интервал или раньше, если плеер прислал новые метаданные.
        private async Task WaitForPlayerSignalAsync()
        {
            var signal = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            skipSignal = signal;

            await Task.WhenAny(signal.Task, Task.Delay(TrackChangePollMs));

            if (ReferenceEquals(skipSignal, signal))
                skipSignal = null;
        }

        // Обложка новой песни грузится чуть позже названия. Ждём её недолго, чтобы блок
        // появлялся целиком, а не обложкой вдогонку.
        private async Task WaitForAlbumArtAsync()
        {
            var stopwatch = Stopwatch.StartNew();

            while (!isAlbumArtLoaded &&
                   !isClosing &&
                   stopwatch.ElapsedMilliseconds < AlbumArtReadyWaitMs)
            {
                await Task.Delay(30);
            }
        }

        // После серии быстрых нажатий ждёт, пока трек перестанет меняться.
        // Возвращает ключ трека, на котором всё остановилось.
        private async Task<string> WaitForSkipSettleAsync(string startKey)
        {
            var stopwatch = Stopwatch.StartNew();

            string key = startKey;
            DateTime stableSince = DateTime.UtcNow;

            while (stopwatch.ElapsedMilliseconds < SkipSettleMaxMs)
            {
                await WaitForPlayerSignalAsync();

                if (isClosing)
                    break;

                try
                {
                    var track = await musicController.GetCurrentTrackInfoAsync();

                    string newKey = BuildTrackKey(
                        track.SessionId, track.Title, track.Artist);

                    if (newKey != key)
                    {
                        key = newKey;
                        stableSince = DateTime.UtcNow;
                    }
                }
                catch (Exception ex)
                {
                    Log("WaitForSkipSettle", ex);
                }

                DateTime quietSince = lastSkipPressUtc > stableSince
                    ? lastSkipPressUtc
                    : stableSince;

                if ((DateTime.UtcNow - quietSince).TotalMilliseconds >= SkipSettleQuietMs)
                    break;
            }

            return key;
        }

        // skipRestart: «назад» всегда переходит к предыдущему треку, даже если текущий
        // проигран больше трёх секунд (плеер в этом случае сам вернул бы его в начало).
        private async Task SwitchTrackAsync(
            bool next,
            bool animateTransition = true,
            bool skipRestart = false)
        {
            // Нажатие во время уже идущего переключения: команда уходит плееру сразу,
            // а анимация остаётся одна. Её цикл дождётся всех нажатий и покажет итоговый трек.
            if (isTrackTransitioning)
            {
                try
                {
                    if (!next && skipRestart)
                        await RewindBeforePreviousAsync();

                    bool accepted = next
                        ? await musicController.NextAsync()
                        : await musicController.PreviousAsync();

                    if (accepted)
                    {
                        lastSkipPressUtc = DateTime.UtcNow;
                        lastSkipDirection = next ? 1 : -1;
                    }
                }
                catch (Exception ex)
                {
                    Log("SwitchTrack/extra", ex);
                }

                return;
            }

            isTrackTransitioning = true;

            try
            {
                bool sendCommand = true;
                int cycles = 0;

                while (true)
                {
                    await SwitchTrackCycleAsync(sendCommand, next, animateTransition, skipRestart);

                    sendCommand = false;
                    animateTransition = true;

                    // Нажатие пришло уже после замены текста (пока он появлялся):
                    // команда плееру ушла, значит нужен ещё один цикл показа.
                    if (isClosing || ++cycles >= 4 || lastSkipPressUtc <= lastTrackSwapUtc)
                        break;
                }
            }
            finally
            {
                isTrackTransitioning = false;

                // Обновления, пришедшие во время переключения, применяются теперь.
                if (trackUpdateDeferred)
                {
                    trackUpdateDeferred = false;

                    try
                    {
                        await UpdateTrackInfo();
                    }
                    catch (Exception ex)
                    {
                        Log("SwitchTrack/Deferred", ex);
                    }
                }
            }
        }

        // Один цикл: команда -> текст гаснет -> плеер показывает результат ->
        // текст меняется, пока невидим -> текст появляется.
        private async Task SwitchTrackCycleAsync(
            bool sendCommand, bool next, bool animateTransition, bool skipRestart)
        {
            bool fadedOut = false;
            Task fadeTask = Task.CompletedTask;

            try
            {
                // Перемотка в начало идёт до измерения: иначе падение позиции от самой
                // перемотки выглядело бы как перезапуск трека.
                bool rewound = sendCommand && !next && skipRestart &&
                               await RewindBeforePreviousAsync();

                // Состояние до команды: ключ трека и то, что сам плеер сообщает о позиции.
                var before = musicController.GetProgress();

                string previousKey = currentAlbumArtKey;

                // Если информация о треке в окне ещё не загрузилась, берём её у плеера:
                // пустой ключ заставил бы считать любой ответ «сменой трека».
                if (string.IsNullOrWhiteSpace(previousKey))
                {
                    var current = await musicController.GetCurrentTrackInfoAsync();

                    previousKey = BuildTrackKey(
                        current.SessionId, current.Title, current.Artist);
                }

                if (sendCommand)
                {
                    bool accepted = next
                        ? await musicController.NextAsync()
                        : await musicController.PreviousAsync();

                    // Команда не принята (нет сессии, на первом треке «назад» недоступно):
                    // ничего не меняем и текст не трогаем.
                    if (!accepted)
                    {
                        Debug.WriteLine(
                            "[DynamicIsland] Команда переключения трека отклонена.");
                        return;
                    }

                    lastSkipPressUtc = DateTime.UtcNow;
                    lastSkipDirection = next ? 1 : -1;
                }

                DateTime firstPress = lastSkipPressUtc;

                // «Предыдущий» после первых секунд обычно перезапускает тот же трек.
                // Предположение нужно только для анимации: текст начинает гаснуть сразу,
                // если вероятнее всего сменится трек. Что произошло на самом деле,
                // определяется ниже по результату.
                if (!sendCommand || next || animateTransition)
                {
                    fadedOut = true;
                    fadeTask = AnimateTrackInfoAsync(false, TrackFadeOutDuration, lastSkipDirection);
                }

                SkipOutcome outcome = await WaitForSkipOutcomeAsync(
                    previousKey, before.Position, before.Duration,
                    onSlow: () =>
                    {
                        // Плеер всё не отвечает: не держим текст погасшим.
                        if (!fadedOut)
                            return;

                        fadedOut = false;
                        fadeTask = AnimateTrackInfoAsync(true, TrackFadeInDuration, lastSkipDirection);
                    });

                // Были ещё нажатия: ждём, пока трек перестанет меняться,
                // и показываем сразу итоговый, без промежуточных.
                if (lastSkipPressUtc > firstPress)
                {
                    string settledKey = await WaitForSkipSettleAsync(previousKey);

                    if (outcome == SkipOutcome.None && settledKey != previousKey)
                        outcome = SkipOutcome.TrackChanged;
                }

                // Предыдущего трека нет, но мы сами вернули этот в начало:
                // для шкалы это перезапуск.
                if (outcome == SkipOutcome.None && rewound)
                    outcome = SkipOutcome.Restarted;

                // Трек сменился уже после того, как текст вернули: гасим его снова.
                // Перезапуск того же трека сюда не относится: текст остаётся на месте,
                // сбрасывается только шкала.
                if (outcome == SkipOutcome.TrackChanged && !fadedOut)
                {
                    fadedOut = true;
                    fadeTask = AnimateTrackInfoAsync(false, TrackFadeOutDuration, lastSkipDirection);
                }

                // Подмена текста идёт только после его полного затухания.
                await fadeTask;

                lastTrackSwapUtc = DateTime.UtcNow;
                trackUpdateDeferred = false;

                if (outcome != SkipOutcome.None)
                {
                    // Трек сменился либо перезапущен — прогресс в начало.
                    StartTrackProgressReset();
                }
                else
                {
                    // Плеер принял команду, но ничего не сделал: шкалу не трогаем,
                    // иначе она покажет начало, а музыка пойдёт дальше.
                    Debug.WriteLine(
                        "[DynamicIsland] Трек не сменился и не перезапущен: шкала оставлена как есть.");
                }

                // Ждём завершения обновления, начатого не раньше этого момента.
                await UpdateTrackInfo(fromTransition: true);

                // Пока блок невидим, даём обложке загрузиться.
                await WaitForAlbumArtAsync();

                UpdateProgressDisplay();
            }
            catch (Exception ex)
            {
                Log("SwitchTrack", ex);

                // Иначе внешний цикл мог бы повторять неудачный цикл бесконечно.
                lastTrackSwapUtc = DateTime.UtcNow;

                try
                {
                    await UpdateTrackInfo(fromTransition: true);
                }
                catch (Exception ex2)
                {
                    Log("SwitchTrack/UpdateTrackInfo", ex2);
                }
            }
            finally
            {
                if (fadedOut)
                    await AnimateTrackInfoAsync(true, TrackFadeInDuration, lastSkipDirection);
            }
        }

        // ------------------------------------------------------------
        // Синхронизация позиции
        // ------------------------------------------------------------

        // Запоминает текущее значение Timeline как «опорное»:
        // принимаются только его последующие изменения.
        private void SampleTimelineReference()
        {
            var progress = musicController.GetProgress();

            lastTimelinePosition = progress.Position;
            hasTimelineSample = true;
        }

        private void RestoreActualPosition()
        {
            var progress = musicController.GetProgress();

            if (progress.Duration > TimeSpan.Zero)
                clock.Duration = progress.Duration;

            clock.SetPosition(progress.Position, isPlaying);

            lastTimelinePosition = progress.Position;
            hasTimelineSample = true;
        }

        private void SyncTimelinePosition()
        {
            if (isSeeking ||
                isDraggingProgress ||
                isProgressResetAnimating)
                return;

            var progress = musicController.GetProgress();

            TimeSpan actualPosition = progress.Position;
            clock.Duration = progress.Duration;

            if (actualPosition < TimeSpan.Zero)
                actualPosition = TimeSpan.Zero;

            if (clock.Duration > TimeSpan.Zero &&
                actualPosition > clock.Duration)
            {
                actualPosition = clock.Duration;
            }

            DateTime now = DateTime.UtcNow;

            // После перемотки ждём, пока Windows сообщит новую позицию.
            if (isWaitingForSeekPosition)
            {
                TimeSpan sinceRequest = now - seekRequestTime;

                // Если трек играет, ожидаемая позиция успела уйти вперёд.
                TimeSpan projected = expectedSeekPosition +
                    (isPlaying ? sinceRequest : TimeSpan.Zero);

                bool positionConfirmed =
                    Math.Abs((actualPosition - projected).TotalSeconds) <=
                        SeekPositionToleranceSeconds ||
                    Math.Abs((actualPosition - expectedSeekPosition).TotalSeconds) <=
                        SeekPositionToleranceSeconds;

                if (positionConfirmed)
                {
                    isWaitingForSeekPosition = false;

                    clock.SetPosition(actualPosition, isPlaying);

                    lastTimelinePosition = actualPosition;
                    hasTimelineSample = true;

                    return;
                }

                if (sinceRequest.TotalMilliseconds >= SeekSyncTimeoutMs)
                {
                    // Windows так и не подтвердила новую позицию.
                    // Устаревшее значение НЕ принимается: локальные часы
                    // продолжают отсчёт от выбранной точки, а устаревшая
                    // позиция становится опорной — принято будет только
                    // её настоящее изменение.
                    isWaitingForSeekPosition = false;

                    lastTimelinePosition = actualPosition;
                    hasTimelineSample = true;
                }

                if (isPlaying)
                    clock.SetRunning(true);

                return;
            }

            if (!hasTimelineSample)
            {
                clock.SetPosition(actualPosition, isPlaying);

                lastTimelinePosition = actualPosition;
                hasTimelineSample = true;

                return;
            }

            double difference =
                (actualPosition - lastTimelinePosition).TotalSeconds;

            // Источник сообщил новую позицию.
            if (Math.Abs(difference) >= TimelineChangeThreshold)
            {
                clock.SetPosition(actualPosition, isPlaying);

                lastTimelinePosition = actualPosition;

                return;
            }

            // Позиция не менялась. На паузе просто останавливаем часы,
            // на воспроизведении — продолжаем локальный отсчёт.
            clock.SetRunning(isPlaying);
        }

        private void UpdateProgressDisplay()
        {
            if (isDraggingProgress || isProgressResetAnimating)
                return;

            TimeSpan position = clock.Position;

            CurrentTimeText.Text = FormatTime(position);
            DurationText.Text = FormatTime(clock.Duration);

            double ratio = 0;

            if (clock.Duration.TotalSeconds > 0)
                ratio = position.TotalSeconds / clock.Duration.TotalSeconds;

            ratio = Math.Clamp(ratio, 0, 1);

            UpdateProgressVisual(ratio);
        }

        private void StartTrackProgressReset()
        {
            // Если анимация уже идёт, не запускаем её повторно.
            if (isProgressResetAnimating)
                return;

            // Сбрасываем локальную позицию и часы.
            clock.SetPosition(TimeSpan.Zero, false);

            // Сбрасываем ожидание предыдущей перемотки и перетаскивание.
            isWaitingForSeekPosition = false;
            isSeeking = false;
            isDraggingProgress = false;
            seekSequence++;

            if (ProgressTrack.IsMouseCaptured)
                ProgressTrack.ReleaseMouseCapture();

            SampleTimelineReference();

            // Анимируем текущую полосу до самого начала.
            AnimateProgressToPosition(TimeSpan.Zero);
        }

        // Единый способ прервать анимацию прогресса:
        // флаг и анимации сбрасываются вместе.
        private void CancelProgressAnimation()
        {
            progressAnimationId++;
            isProgressResetAnimating = false;

            ProgressBar.BeginAnimation(
                FrameworkElement.WidthProperty, null);

            SeekThumb.BeginAnimation(
                Canvas.LeftProperty, null);
        }

        private void FinishProgressAnimation(int id)
        {
            if (id != progressAnimationId || !isProgressResetAnimating)
                return;

            ProgressBar.BeginAnimation(
                FrameworkElement.WidthProperty, null);

            SeekThumb.BeginAnimation(
                Canvas.LeftProperty, null);

            isProgressResetAnimating = false;

            // Конечные значения пересчитываются по актуальной ширине.
            UpdateProgressDisplay();
        }

        private void AnimateProgressToPosition(TimeSpan position)
        {
            progressAnimationTarget = position;

            if (clock.Duration <= TimeSpan.Zero)
            {
                CancelProgressAnimation();
                SetProgressVisualImmediately(0);

                CurrentTimeText.Text = "0:00";
                DurationText.Text = FormatTime(clock.Duration);
                return;
            }

            double targetRatio =
                position.TotalSeconds / clock.Duration.TotalSeconds;

            targetRatio = Math.Clamp(targetRatio, 0, 1);

            double trackWidth = ProgressTrack.ActualWidth;
            double thumbSize = SeekThumb.Width;

            double targetWidth = trackWidth * targetRatio;

            double targetThumbLeft = targetWidth - thumbSize / 2;

            targetThumbLeft = Math.Clamp(
                targetThumbLeft,
                0,
                Math.Max(0, trackWidth - thumbSize)
            );

            // Сначала считываем текущие отображаемые значения,
            // пока предыдущая анимация ещё не остановлена.
            double currentWidth = double.IsNaN(ProgressBar.Width)
                ? ProgressBar.ActualWidth
                : ProgressBar.Width;

            double currentThumbLeft = Canvas.GetLeft(SeekThumb);

            if (double.IsNaN(currentThumbLeft) ||
                double.IsInfinity(currentThumbLeft))
            {
                currentThumbLeft = 0;
            }

            // Останавливаем предыдущие анимации. Новый идентификатор
            // делает устаревшие Completed безвредными.
            int id = ++progressAnimationId;

            ProgressBar.BeginAnimation(
                FrameworkElement.WidthProperty, null);

            SeekThumb.BeginAnimation(
                Canvas.LeftProperty, null);

            isProgressResetAnimating = true;

            progressAnimationDeadline =
                DateTime.UtcNow + ProgressResetDuration +
                TimeSpan.FromMilliseconds(300);

            var widthAnimation = new DoubleAnimation
            {
                From = currentWidth,
                To = targetWidth,
                Duration = ProgressResetDuration,
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            };

            var thumbAnimation = new DoubleAnimation
            {
                From = currentThumbLeft,
                To = targetThumbLeft,
                Duration = ProgressResetDuration,
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            };

            widthAnimation.Completed += (s, e) =>
            {
                FinishProgressAnimation(id);
            };

            ProgressBar.BeginAnimation(
                FrameworkElement.WidthProperty,
                widthAnimation
            );

            SeekThumb.BeginAnimation(
                Canvas.LeftProperty,
                thumbAnimation
            );

            CurrentTimeText.Text = FormatTime(position);
            DurationText.Text = FormatTime(clock.Duration);
        }

        private void SetProgressVisualImmediately(double ratio)
        {
            ratio = Math.Clamp(ratio, 0, 1);

            ProgressBar.BeginAnimation(
                FrameworkElement.WidthProperty, null);

            SeekThumb.BeginAnimation(
                Canvas.LeftProperty, null);

            UpdateProgressVisual(ratio);
        }

        private void UpdateProgressVisual(double ratio)
        {
            ratio = Math.Clamp(ratio, 0, 1);

            double trackWidth = ProgressTrack.ActualWidth;
            double thumbSize = SeekThumb.Width;

            double progressWidth = trackWidth * ratio;

            ProgressBar.Width = progressWidth;

            double thumbLeft = progressWidth - thumbSize / 2;

            thumbLeft = Math.Clamp(
                thumbLeft,
                0,
                Math.Max(0, trackWidth - thumbSize)
            );

            Canvas.SetLeft(SeekThumb, thumbLeft);
        }

        // Размер шкалы меняется, например, при раскрытии островка.
        private void ProgressTrack_SizeChanged(
            object sender, SizeChangedEventArgs e)
        {
            if (isDraggingProgress)
            {
                double ratio = clock.Duration.TotalSeconds > 0
                    ? clock.Position.TotalSeconds / clock.Duration.TotalSeconds
                    : 0;

                UpdateProgressVisual(ratio);
            }
            else if (isProgressResetAnimating)
            {
                // Пересчитываем цель анимации по новой ширине.
                AnimateProgressToPosition(progressAnimationTarget);
            }
            else
            {
                UpdateProgressDisplay();
            }
        }

        private static string FormatTime(TimeSpan time)
        {
            if (time < TimeSpan.Zero)
                time = TimeSpan.Zero;

            // Общее число часов, а не часы внутри суток.
            int totalHours = (int)time.TotalHours;

            if (totalHours >= 1)
                return $"{totalHours}:{time.Minutes:00}:{time.Seconds:00}";

            return $"{time.Minutes}:{time.Seconds:00}";
        }

        // ------------------------------------------------------------
        // Ползунок перемотки
        // ------------------------------------------------------------

        private void ShowSeekThumb()
        {
            var scale = (ScaleTransform)SeekThumb.RenderTransform;

            var scaleAnimation = new DoubleAnimation
            {
                To = 1,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            };

            scale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                scaleAnimation
            );

            scale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                scaleAnimation
            );

            var opacityAnimation = new DoubleAnimation
            {
                To = 1,
                Duration = TimeSpan.FromMilliseconds(140)
            };

            SeekThumb.BeginAnimation(
                UIElement.OpacityProperty,
                opacityAnimation
            );
        }

        private void HideSeekThumb()
        {
            var scale = (ScaleTransform)SeekThumb.RenderTransform;

            var scaleAnimation = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(150),
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseIn
                }
            };

            scale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                scaleAnimation
            );

            scale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                scaleAnimation
            );

            var opacityAnimation = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(130)
            };

            SeekThumb.BeginAnimation(
                UIElement.OpacityProperty,
                opacityAnimation
            );
        }

        private void ProgressTrack_MouseEnter(
            object sender, MouseEventArgs e)
        {
            ShowSeekThumb();
        }

        private void ProgressTrack_MouseLeave(
            object sender, MouseEventArgs e)
        {
            if (!isDraggingProgress)
                HideSeekThumb();
        }

        private void ProgressTrack_MouseLeftButtonDown(
            object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;

            if (ProgressTrack.ActualWidth <= 0 ||
                clock.Duration <= TimeSpan.Zero)
                return;

            // Прерываем анимацию сброса вместе с её флагом.
            CancelProgressAnimation();

            // Новое перетаскивание обесценивает результат прежней перемотки.
            seekSequence++;

            isDraggingProgress = true;
            isSeeking = true;

            ProgressTrack.CaptureMouse();
            ShowSeekThumb();

            double ratio =
                e.GetPosition(ProgressTrack).X /
                ProgressTrack.ActualWidth;

            ratio = Math.Clamp(ratio, 0, 1);

            clock.SetPosition(
                TimeSpan.FromSeconds(clock.Duration.TotalSeconds * ratio),
                false
            );

            UpdateProgressVisual(ratio);
            CurrentTimeText.Text = FormatTime(clock.Position);
        }

        private void ProgressTrack_MouseMove(
            object sender, MouseEventArgs e)
        {
            if (!isDraggingProgress)
                return;

            e.Handled = true;

            UpdatePositionFromMouse(
                e.GetPosition(ProgressTrack).X
            );
        }

        private async void ProgressTrack_MouseLeftButtonUp(
            object sender, MouseButtonEventArgs e)
        {
            if (!isDraggingProgress)
                return;

            e.Handled = true;

            isDraggingProgress = false;
            ProgressTrack.ReleaseMouseCapture();

            int seekId = ++seekSequence;

            // Запоминаем выбранную пользователем позицию.
            TimeSpan target = clock.Position;

            expectedSeekPosition = target;
            seekRequestTime = DateTime.UtcNow;
            isWaitingForSeekPosition = true;

            bool accepted = false;

            try
            {
                accepted = await musicController.SeekAsync(target);
            }
            catch (Exception ex)
            {
                Log("Seek", ex);
            }

            // За время ожидания началось новое перетаскивание или смена трека.
            if (seekId != seekSequence)
                return;

            isSeeking = false;

            if (accepted)
            {
                // Продолжаем локальный отсчёт от выбранной позиции.
                clock.SetPosition(target, isPlaying);
            }
            else
            {
                // Команда отклонена: возвращаем реальную позицию.
                isWaitingForSeekPosition = false;
                RestoreActualPosition();
            }

            UpdateProgressDisplay();

            if (ProgressTrack.IsMouseOver)
                ShowSeekThumb();
            else
                HideSeekThumb();
        }

        // Потеря захвата мыши во время перетаскивания (например, окно
        // потеряло фокус): отменяем перетаскивание, чтобы флаги не зависли.
        private void ProgressTrack_LostMouseCapture(
            object sender, MouseEventArgs e)
        {
            if (!isDraggingProgress)
                return;

            isDraggingProgress = false;
            isSeeking = false;
            isWaitingForSeekPosition = false;
            seekSequence++;

            RestoreActualPosition();
            UpdateProgressDisplay();

            if (!ProgressTrack.IsMouseOver)
                HideSeekThumb();
        }

        private void UpdatePositionFromMouse(double mouseX)
        {
            if (ProgressTrack.ActualWidth <= 0 ||
                clock.Duration <= TimeSpan.Zero)
                return;

            double ratio = mouseX / ProgressTrack.ActualWidth;
            ratio = Math.Clamp(ratio, 0, 1);

            clock.SetPosition(
                TimeSpan.FromSeconds(clock.Duration.TotalSeconds * ratio),
                false
            );

            UpdateProgressVisual(ratio);
            CurrentTimeText.Text = FormatTime(clock.Position);
        }

        // ------------------------------------------------------------
        // Волна
        // ------------------------------------------------------------

        private void UpdateMusicWave()
        {
            wavePhase += 0.13;

            if (isPlaying)
            {
                targetWaveHeights[0] = 4 + (Math.Sin(wavePhase) + 1) * 6;
                targetWaveHeights[1] = 4 + (Math.Sin(wavePhase + 1.2) + 1) * 7;
                targetWaveHeights[2] = 4 + (Math.Sin(wavePhase + 2.4) + 1) * 8;
                targetWaveHeights[3] = 4 + (Math.Sin(wavePhase + 3.6) + 1) * 7;
                targetWaveHeights[4] = 4 + (Math.Sin(wavePhase + 4.8) + 1) * 6;
            }
            else
            {
                Array.Fill(targetWaveHeights, 5.0);
            }

            for (int i = 0; i < largeBars.Length; i++)
            {
                // Большая волна
                currentWaveHeights[i] +=
                    (targetWaveHeights[i] - currentWaveHeights[i]) * 0.18;

                largeBars[i].Height = currentWaveHeights[i];

                // Мини-волна
                double miniTarget = isPlaying
                    ? Math.Clamp(targetWaveHeights[i] * 0.7, 4, 13)
                    : 3;

                miniWaveHeights[i] +=
                    (miniTarget - miniWaveHeights[i]) * 0.18;

                miniBars[i].Height = miniWaveHeights[i];
            }
        }

        // ------------------------------------------------------------
        // Раскрытие островка
        // ------------------------------------------------------------

        private void Capsule_MouseLeftButtonDown(
            object sender, MouseButtonEventArgs e)
        {
            ToggleIsland();
        }

        private void ToggleIsland()
        {
            isExpanded = !isExpanded;

            IdleOnIslandToggled();

            int animationId = ++islandAnimationId;

            // Свёрнутый островок бывает горизонтальным (130x30) и вертикальным (30x130):
            // это зависит от того, у какого края он стоит (см. MainWindow.IslandDock.cs).
            double targetWidth = isExpanded ? IslandExpandedWidth : CollapsedIslandWidth;
            double targetHeight = isExpanded ? IslandExpandedHeight : CollapsedIslandHeight;

            if (isExpanded)
            {
                // Мини-индикаторы остаются видимыми,
                // пока полностью не завершится их исчезновение.
                MiniIslandContent.Visibility = Visibility.Visible;

                // Подготавливаем плеер, но пока не показываем его.
                PlayerContent.Visibility = Visibility.Visible;
                PlayerContent.IsHitTestVisible = false;

                ResetTitleMarquee();

                PlayerContent.Opacity = 0;

                var translate =
                    (TranslateTransform)PlayerContent.RenderTransform;

                translate.Y = 12;

                // Сначала полностью исчезают мини-индикаторы.
                AnimateMiniIndicators(false, () =>
                {
                    // Проверяем, не было ли за это время
                    // повторного нажатия на островок.
                    if (animationId != islandAnimationId)
                        return;

                    // Теперь скрываем мини-индикаторы.
                    MiniIslandContent.Visibility = Visibility.Collapsed;

                    // И только теперь начинаем раскрытие плеера.
                    PlayerContent.IsHitTestVisible = true;

                    AnimateIsland(
                        targetWidth,
                        targetHeight,
                        true,
                        animationId
                    );

                    UpdateProgressDisplay();
                });
            }
            else
            {
                // Блокируем взаимодействие с плеером.
                PlayerContent.IsHitTestVisible = false;

                HideSeekThumb();

                // Сначала полностью закрываем боковое меню и панель настроек.
                CloseSideMenusThen(() =>
                {
                    if (animationId != islandAnimationId)
                        return;

                    // Только после закрытия меню сворачиваем плеер.
                    AnimateIsland(
                        targetWidth,
                        targetHeight,
                        false,
                        animationId
                    );
                });
            }
        }

        private void CloseMenuPanelThen(Action completed)
        {
            // Если панель уже закрыта — сразу переходим дальше.
            if (MenuPanel.Visibility != Visibility.Visible ||
                (MenuPanel.ActualHeight <= 0 && MenuPanel.Opacity <= 0))
            {
                MenuPanel.Visibility = Visibility.Collapsed;
                MenuPanel.Height = 0;
                MenuPanel.Opacity = 0;

                completed.Invoke();
                return;
            }

            var duration = TimeSpan.FromMilliseconds(220);

            // Анимация уменьшения высоты панели.
            var heightAnimation = new DoubleAnimation
            {
                From = MenuPanel.ActualHeight,
                To = 0,
                Duration = duration,
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseIn
                }
            };

            // Анимация исчезновения.
            var opacityAnimation = new DoubleAnimation
            {
                From = MenuPanel.Opacity,
                To = 0,
                Duration = duration,
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseIn
                }
            };

            // Ждём полного завершения закрытия панели.
            heightAnimation.Completed += (s, e) =>
            {
                MenuPanel.BeginAnimation(
                    FrameworkElement.HeightProperty, null);

                MenuPanel.BeginAnimation(
                    UIElement.OpacityProperty, null);

                MenuPanel.Height = 0;
                MenuPanel.Opacity = 0;
                MenuPanel.Visibility = Visibility.Collapsed;

                // Передаём управление следующей анимации.
                completed?.Invoke();
            };

            MenuPanel.BeginAnimation(
                FrameworkElement.HeightProperty,
                heightAnimation);

            MenuPanel.BeginAnimation(
                UIElement.OpacityProperty,
                opacityAnimation);
        }

        private void AnimateIsland(
            double targetWidth,
            double targetHeight,
            bool opening,
            int animationId)
        {
            var sizeEase = new BackEase
            {
                EasingMode = EasingMode.EaseOut,
                Amplitude = 0.12
            };

            var widthAnimation = new DoubleAnimation
            {
                To = targetWidth,
                Duration = IslandSizeDuration,
                EasingFunction = sizeEase
            };

            var heightAnimation = new DoubleAnimation
            {
                To = targetHeight,
                Duration = IslandSizeDuration,
                EasingFunction = sizeEase
            };

            var translate =
                (TranslateTransform)PlayerContent.RenderTransform;

            var contentOpacity = new DoubleAnimation
            {
                To = opening ? 1 : 0,
                Duration = IslandContentDuration,
                BeginTime = opening
                    ? TimeSpan.FromMilliseconds(250)
                    : TimeSpan.Zero,
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            };

            var contentMovement = new DoubleAnimation
            {
                To = opening ? 0 : 12,
                Duration = IslandContentDuration,
                BeginTime = opening
                    ? TimeSpan.FromMilliseconds(100)
                    : TimeSpan.Zero,
                EasingFunction = new CubicEase
                {
                    EasingMode = opening
                        ? EasingMode.EaseOut
                        : EasingMode.EaseIn
                }
            };

            widthAnimation.Completed += (s, e) =>
            {
                if (animationId != islandAnimationId)
                    return;

                Capsule.BeginAnimation(
                    FrameworkElement.WidthProperty, null);

                Capsule.BeginAnimation(
                    FrameworkElement.HeightProperty, null);

                Capsule.Width = targetWidth;
                Capsule.Height = targetHeight;

                UpdateCapsuleShape();

                PlayerContent.BeginAnimation(
                    UIElement.OpacityProperty, null);

                translate.BeginAnimation(
                    TranslateTransform.YProperty, null);

                PlayerContent.Opacity = opening ? 1 : 0;
                translate.Y = opening ? 0 : 12;

                if (!opening)
                {
                    PlayerContent.Visibility = Visibility.Collapsed;

                    MiniIslandContent.Visibility = Visibility.Visible;
                    AnimateMiniIndicators(true);
                }
                else
                {
                    StartTitleMarquee();
                }
            };

            Capsule.BeginAnimation(
                FrameworkElement.WidthProperty,
                widthAnimation
            );

            Capsule.BeginAnimation(
                FrameworkElement.HeightProperty,
                heightAnimation
            );

            PlayerContent.BeginAnimation(
                UIElement.OpacityProperty,
                contentOpacity
            );

            translate.BeginAnimation(
                TranslateTransform.YProperty,
                contentMovement
            );
        }

        // ------------------------------------------------------------
        // Кнопки управления
        // ------------------------------------------------------------

        // Простая анимация нажатия Previous и Next.
        private void AnimateButtonPress(Image image)
        {
            var scale = (ScaleTransform)image.RenderTransform;

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            scale.ScaleX = 1;
            scale.ScaleY = 1;

            var animation = new DoubleAnimation
            {
                From = 1,
                To = 1.1,
                Duration = TimeSpan.FromMilliseconds(90),
                AutoReverse = true,
                EasingFunction = new CubicEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            };

            scale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                animation);

            scale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                animation);
        }

        private BitmapImage GetPlayIcon(bool playing)
        {
            if (playing)
                return pauseIcon ??= LoadIcon("pause");

            return playIcon ??= LoadIcon("play");
        }

        private static BitmapImage LoadIcon(string name)
        {
            var image = new BitmapImage(
                new Uri($"pack://application:,,,/Images/{name}.png"));

            if (image.CanFreeze)
                image.Freeze();

            return image;
        }

        private static void ResetScale(ScaleTransform scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }

        // Анимация масштаба. Для X и Y создаются отдельные экземпляры
        // анимации, а Completed привязан только к одному из них.
        // Тайм-аут гарантирует, что ожидание не зависнет.
        private static async Task AnimateScaleAsync(
            ScaleTransform scale,
            double from,
            double to,
            int milliseconds,
            EasingMode easingMode)
        {
            var duration = TimeSpan.FromMilliseconds(milliseconds);

            var completion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            var xAnimation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = duration,
                EasingFunction = new CubicEase { EasingMode = easingMode }
            };

            var yAnimation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = duration,
                EasingFunction = new CubicEase { EasingMode = easingMode }
            };

            xAnimation.Completed += (s, e) =>
            {
                completion.TrySetResult(true);
            };

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, xAnimation);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, yAnimation);

            await Task.WhenAny(
                completion.Task,
                Task.Delay(duration + TimeSpan.FromMilliseconds(150))
            );
        }

        // Меняет иконку Play/Pause. Новый вызов отменяет предыдущую анимацию,
        // поэтому иконки не могут поменяться в неправильном порядке.
        private async Task SetPlayIconAsync(bool playing, bool animate)
        {
            try
            {
                var scale = (ScaleTransform)PlayButtonImage.RenderTransform;

                if (!animate)
                {
                    playIconAnimationId++;
                    playIconTarget = playing;

                    ResetScale(scale);
                    PlayButtonImage.Source = GetPlayIcon(playing);

                    return;
                }

                // Эта иконка уже показана или уже анимируется.
                if (playIconTarget == playing)
                    return;

                int id = ++playIconAnimationId;
                playIconTarget = playing;

                ResetScale(scale);

                // Первая фаза: увеличение текущей иконки.
                await AnimateScaleAsync(scale, 1, 1.1, 80, EasingMode.EaseOut);
                if (id != playIconAnimationId) return;

                // Вторая фаза: исчезновение текущей иконки.
                await AnimateScaleAsync(scale, 1.1, 0, 100, EasingMode.EaseIn);
                if (id != playIconAnimationId) return;

                // Меняем изображение в момент исчезновения.
                PlayButtonImage.Source = GetPlayIcon(playing);

                // Третья фаза: появление новой иконки.
                await AnimateScaleAsync(scale, 0, 1.1, 130, EasingMode.EaseOut);
                if (id != playIconAnimationId) return;

                // Четвёртая фаза: возвращение к обычному размеру.
                await AnimateScaleAsync(scale, 1.1, 1, 90, EasingMode.EaseOut);
                if (id != playIconAnimationId) return;

                ResetScale(scale);
            }
            catch (Exception ex)
            {
                Log("SetPlayIcon", ex);
            }
        }

        private async void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            // Пока предыдущая команда не завершилась, новые нажатия игнорируются.
            if (isPlayPauseBusy)
                return;

            isPlayPauseBusy = true;

            bool expectedPlayingState = !isPlaying;

            // Сразу запускаем анимацию и меняем иконку.
            _ = SetPlayIconAsync(expectedPlayingState, animate: true);

            try
            {
                bool accepted = await musicController.TogglePlayPauseAsync();

                if (!accepted)
                {
                    // Команда не выполнена — возвращаем прежнюю иконку.
                    Debug.WriteLine(
                        "[DynamicIsland] Команда Play/Pause отклонена.");

                    await SetPlayIconAsync(isPlaying, animate: true);
                    return;
                }

                // Ждём, пока источник сообщит новое состояние.
                bool actualPlayingState =
                    await WaitForPlaybackStateAsync(expectedPlayingState);

                ApplyPlaybackState(actualPlayingState);

                // Если реальное состояние отличается от ожидаемого,
                // иконка приводится к фактическому состоянию.
                await SetPlayIconAsync(actualPlayingState, animate: true);
            }
            catch (Exception ex)
            {
                Log("PlayButton_Click", ex);

                await SetPlayIconAsync(isPlaying, animate: true);
            }
            finally
            {
                isPlayPauseBusy = false;

                UpdateProgressDisplay();
            }
        }

        private async void PreviousButton_Click(
            object sender, RoutedEventArgs e)
        {
            AnimateButtonPress(PreviousButtonImage);

            // Проверяем, сколько прошло с начала текущего трека.
            TimeSpan elapsed = clock.Position;

            // Анимация разрешена только в первые 2,995 секунды.
            bool animateTransition =
                elapsed < TimeSpan.FromMilliseconds(2995);

            await SwitchTrackAsync(false, animateTransition);
        }

        private async void NextButton_Click(
            object sender, RoutedEventArgs e)
        {
            AnimateButtonPress(NextButtonImage);

            await SwitchTrackAsync(true);
        }
    }
}
