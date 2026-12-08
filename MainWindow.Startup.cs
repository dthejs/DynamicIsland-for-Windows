using System;

namespace DynamicIsland
{
    // Переключатель «Запускать вместе с Windows» в настройках. Состояние хранится в реестре
    // (см. StartupManager), поэтому в settings.json его нет.
    public partial class MainWindow
    {
        // Вызывается из OnInitialized.
        private void InitializeStartup()
        {
            StartupManager.RefreshPath();

            StartupToggle.SetOn(StartupManager.IsEnabled(), animate: false);

            // Нажатие в любом месте строки переключает флажок.
            StartupRow.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                StartupToggle.Toggle();
            };

            StartupToggle.Toggled += (_, _) =>
            {
                bool wanted = StartupToggle.IsOn;

                // Не удалось записать в реестр: переключатель возвращается назад.
                if (!StartupManager.SetEnabled(wanted))
                    StartupToggle.SetOn(!wanted, animate: true);
            };
        }

        // После общего сброса настроек: автозапуск по умолчанию выключен.
        private void ResetStartupSetting()
        {
            StartupManager.SetEnabled(false);
            StartupToggle.SetOn(false, animate: true);
        }
    }
}
