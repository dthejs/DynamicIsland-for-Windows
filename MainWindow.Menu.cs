using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace DynamicIsland
{
    // Волна → троеточие при наведении и выезжающее окно 600x350 под плеером.
    public partial class MainWindow
    {
        private const double MenuPanelHeight = 350;
        private const double DotSpread = 9;     // расстояние между центрами точек
        private const double BlurRadius = 4;

        private bool isMoreHovered;
        private bool isMenuOpen;
        private bool isMoreShownAsDots;
        private int morphVersion;

        private static void Animate(
            IAnimatable target,
            DependencyProperty property,
            double to,
            int milliseconds,
            IEasingFunction easing,
            int delayMilliseconds = 0,
            EventHandler? completed = null)
        {
            var animation = new DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(milliseconds),
                BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds),
                EasingFunction = easing
            };

            if (completed != null)
                animation.Completed += completed;

            target.BeginAnimation(property, animation);
        }

        private static double CurrentBlur(UIElement element, double settled) =>
            (element.Effect as BlurEffect)?.Radius ?? settled;

        // ---------- Наведение на волну ----------

        private void MoreButtonHost_MouseEnter(object sender, MouseEventArgs e)
        {
            isMoreHovered = true;
            UpdateMoreIcon();
        }

        private void MoreButtonHost_MouseLeave(object sender, MouseEventArgs e)
        {
            isMoreHovered = false;
            UpdateMoreIcon();
        }

        private void MoreButtonHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Не пускаем клик дальше, иначе сработает Capsule_MouseLeftButtonDown.
            e.Handled = true;

            if (isMenuOpen)
                CloseMenuPanel();
            else
                OpenMenuPanel();
        }

        // Троеточие показывается при наведении и пока окно открыто.
        private void UpdateMoreIcon()
        {
            bool dots = isMoreHovered || isMenuOpen;

            if (dots == isMoreShownAsDots)
                return;

            bool wasDots = isMoreShownAsDots;
            isMoreShownAsDots = dots;
            int version = ++morphVersion;

            // Размытие включается только на время перехода, потом снимается.
            var waveBlur = new BlurEffect
            {
                Radius = CurrentBlur(WaveLayer, wasDots ? BlurRadius : 0)
            };

            var dotsBlur = new BlurEffect
            {
                Radius = CurrentBlur(DotsLayer, wasDots ? 0 : BlurRadius)
            };

            WaveLayer.Effect = waveBlur;
            DotsLayer.Effect = dotsBlur;

            void Cleanup(object? sender, EventArgs e)
            {
                if (version != morphVersion)
                    return;

                WaveLayer.Effect = null;
                DotsLayer.Effect = null;
            }

            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var pop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 1.3 };
            var softPop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };

            const int exit = 170;   // уход старого значка
            const int enter = 70;   // пауза перед появлением нового
            const int step = 45;    // задержка между точками

            ScaleTransform[] dotScales = { Dot1Scale, Dot2Scale, Dot3Scale };

            if (dots)
            {
                // Волна сплющивается к центру и растворяется.
                Animate(WaveLayer, OpacityProperty, 0, exit, easeIn);
                Animate(WaveLayerScale, ScaleTransform.ScaleXProperty, 0.5, exit, easeIn);
                Animate(WaveLayerScale, ScaleTransform.ScaleYProperty, 0.15, exit, easeIn);
                Animate(waveBlur, BlurEffect.RadiusProperty, BlurRadius, exit, easeIn);

                // Точки по очереди «выскакивают» из центра с лёгким перелётом.
                Animate(DotsLayer, OpacityProperty, 1, 160, easeOut, enter);
                Animate(dotsBlur, BlurEffect.RadiusProperty, 0, 280, easeOut, enter);
                Animate(DotsLayerScale, ScaleTransform.ScaleXProperty, 1, 360, pop, enter);
                Animate(DotsLayerScale, ScaleTransform.ScaleYProperty, 1, 360, pop, enter);

                for (int i = 0; i < dotScales.Length; i++)
                {
                    int delay = enter + i * step;
                    bool last = i == dotScales.Length - 1;

                    Animate(dotScales[i], ScaleTransform.ScaleXProperty, 1, 360, pop, delay);
                    Animate(dotScales[i], ScaleTransform.ScaleYProperty, 1, 360, pop, delay,
                        last ? Cleanup : null);
                }

                Animate(Dot1Shift, TranslateTransform.XProperty, 0, 400, pop, enter);
                Animate(Dot3Shift, TranslateTransform.XProperty, 0, 400, pop, enter + 2 * step);
            }
            else
            {
                // Точки сходятся к центру и гаснут.
                Animate(DotsLayer, OpacityProperty, 0, 150, easeIn);
                Animate(dotsBlur, BlurEffect.RadiusProperty, BlurRadius, exit, easeIn);
                Animate(DotsLayerScale, ScaleTransform.ScaleXProperty, 0.6, exit, easeIn);
                Animate(DotsLayerScale, ScaleTransform.ScaleYProperty, 0.6, exit, easeIn);

                foreach (var scale in dotScales)
                {
                    Animate(scale, ScaleTransform.ScaleXProperty, 0, exit, easeIn);
                    Animate(scale, ScaleTransform.ScaleYProperty, 0, exit, easeIn);
                }

                Animate(Dot1Shift, TranslateTransform.XProperty, DotSpread, exit, easeIn);
                Animate(Dot3Shift, TranslateTransform.XProperty, -DotSpread, exit, easeIn);

                // Волна распрямляется обратно с мягким отскоком.
                Animate(WaveLayer, OpacityProperty, 1, 200, easeOut, enter);
                Animate(waveBlur, BlurEffect.RadiusProperty, 0, 260, easeOut, enter);
                Animate(WaveLayerScale, ScaleTransform.ScaleXProperty, 1, 380, softPop, enter);
                Animate(WaveLayerScale, ScaleTransform.ScaleYProperty, 1, 380, softPop, enter, Cleanup);
            }
        }

        // ---------- Окно под плеером ----------

        private void OpenMenuPanel()
        {
            isMenuOpen = true;
            UpdateMoreIcon();

            MenuPanel.Visibility = Visibility.Visible;

            Animate(MenuPanel, HeightProperty, MenuPanelHeight, 380,
                new QuarticEase { EasingMode = EasingMode.EaseOut });

            Animate(MenuPanel, OpacityProperty, 1, 250,
                new CubicEase { EasingMode = EasingMode.EaseOut });
        }

        /// <summary>Закрывает окно под плеером.</summary>
        public void CloseMenuPanel(bool resetHover = false)
        {
            CancelHotkeyRecording();

            if (resetHover)
                isMoreHovered = false;

            if (!isMenuOpen)
            {
                UpdateMoreIcon();
                return;
            }

            isMenuOpen = false;
            UpdateMoreIcon();

            var height = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };

            height.Completed += (_, _) =>
            {
                // Если за это время окно открыли снова, прятать его не нужно.
                if (!isMenuOpen)
                    MenuPanel.Visibility = Visibility.Collapsed;
            };

            MenuPanel.BeginAnimation(HeightProperty, height);

            Animate(MenuPanel, OpacityProperty, 0, 200,
                new CubicEase { EasingMode = EasingMode.EaseIn });
        }

        // Подписка из кода, чтобы не зависеть от XAML и не пересекаться с вашими обработчиками.
        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);

            InitializeHotkeys();
            InitializeIdleSettings();
            InitializeStartup();
            InitializeIslandDrag();
            InitializeTray();

            Capsule.SizeChanged += MenuPanel_OnCapsuleSizeChanged;
            PlayerContent.IsVisibleChanged += MenuPanel_OnPlayerVisibleChanged;
        }

        // ---------- Закрытие панели вместе с плеером ----------

        // Как только капсула начинает сжиматься, панель уезжает вместе с ней.
        private void MenuPanel_OnCapsuleSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!isMenuOpen)
                return;

            const double tolerance = 2;

            bool shrinking =
                e.NewSize.Height < e.PreviousSize.Height - tolerance ||
                e.NewSize.Width < e.PreviousSize.Width - tolerance;

            if (shrinking)
                CloseMenuPanel(resetHover: true);
        }

        // Запасной вариант: содержимое плеера скрыто.
        private void MenuPanel_OnPlayerVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is bool visible && !visible)
                CloseMenuPanel(resetHover: true);
        }
    }
}
