using System;

namespace DynamicIsland
{
    // Значок в трее и его меню. Действия те же, что в панели настроек.
    public partial class MainWindow
    {
        private TrayIconManager? tray;

        // Вызывается из OnInitialized (после InitializeIdleSettings: кнопки настроек уже созданы).
        private void InitializeTray()
        {
            tray = new TrayIconManager(
                reset: ResetAllSettings,
                clearCache: ClearAppCache,
                exit: ExitApplication,
                startupChanged: SyncStartupToggle);

            // Меню — тоже окно: пока оно не закрыто, приложение не завершится.
            Closed += (_, _) =>
            {
                tray?.Dispose();
                tray = null;
            };
        }

        // Автозапуск переключили в трее: обновляем флажок в настройках.
        private void SyncStartupToggle() =>
            StartupToggle.SetOn(StartupManager.IsEnabled(), animate: true);
    }
}
