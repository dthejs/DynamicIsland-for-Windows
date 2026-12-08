using System;
using System.Windows;
using System.Windows.Controls;

namespace DynamicIsland
{
    // Кнопки внизу настроек: сбросить настройки, очистить кэш, выйти.
    public partial class MainWindow
    {
        private ActionButton resetSettingsButton = null!;
        private ActionButton clearCacheButton = null!;

        // Вызывается из InitializeIdleSettings.
        private void BuildSettingsActions()
        {
            resetSettingsButton = new ActionButton("\uE72C", "Сбросить настройки", IconMotion.Spin)
            {
                ConfirmText = "Нажмите ещё раз"
            };

            clearCacheButton = new ActionButton("\uE74D", "Очистить кэш", IconMotion.Wiggle);

            var exitButton = new ActionButton("\uE7E8", "Выйти", IconMotion.Nudge, danger: true);

            resetSettingsButton.Activated += (_, _) => ResetAllSettings();
            clearCacheButton.Activated += (_, _) => ClearAppCache();
            exitButton.Activated += (_, _) => ExitApplication();

            var host = SettingsActions;

            for (int i = 0; i < 3; i++)
                host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            resetSettingsButton.Margin = new Thickness(0, 0, 5, 0);
            clearCacheButton.Margin = new Thickness(5, 0, 5, 0);
            exitButton.Margin = new Thickness(5, 0, 0, 0);

            Grid.SetColumn(resetSettingsButton, 0);
            Grid.SetColumn(clearCacheButton, 1);
            Grid.SetColumn(exitButton, 2);

            host.Children.Add(resetSettingsButton);
            host.Children.Add(clearCacheButton);
            host.Children.Add(exitButton);
        }

        // Данные о погоде, значки и обложки в памяти. Настройки не затрагиваются.
        private void ClearAppCache()
        {
            weather.Clear();

            WeatherIconCache.Clear();

            albumArtCache.Clear();
            albumArtContentCache.Clear();

            // Обложка, которая сейчас на экране, остаётся, но заново в кэш не попадает.
            currentArtImage = null;
            currentArtCached = true;

            nextWeatherAttemptUtc = DateTime.MinValue;

            UpdateCityStatus(null);

            // Если погода нужна, сразу скачиваем свежий прогноз.
            _ = EnsureWeatherAsync(force: false);

            clearCacheButton.Flash("Кэш очищен");
        }

        private void ResetAllSettings()
        {
            CancelHotkeyRecording();

            settings.ResetToDefaults();
            settings.Save();

            // Город сброшен, прогноз прежнего города больше не нужен.
            weather.Clear();
            nextWeatherAttemptUtc = DateTime.MinValue;

            // Горячие клавиши: выключаем и возвращаем сочетания по умолчанию.
            SetHotkeysEnabled(false, animate: true);

            foreach (var row in hotkeyRows.Values)
                RefreshHotkeyRow(row);

            // Островок в режиме ожидания.
            ApplySettingsToIdleUi(animate: true);

            // Положение островка и системные клавиши.
            ResetIslandPosition();
            RefreshSystemKeysUi();
            ApplyAudioSourceSelection();
            ResetStartupSetting();

            resetSettingsButton.Flash("Настройки сброшены");
        }
    }
}
