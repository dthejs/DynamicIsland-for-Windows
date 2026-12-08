using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DynamicIsland
{
    /// <summary>
    /// Автозапуск вместе с Windows: запись в HKCU\...\Run (права администратора не нужны).
    /// Источник правды — реестр, а не settings.json: так переключатель всегда показывает то,
    /// что действительно будет при входе в систему.
    /// </summary>
    internal static class StartupManager
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "DynamicIsland";

        // Команда запуска: путь к exe в кавычках. null — запуск не из собственного exe
        // (например, через dotnet.exe при отладке), автозапуск включать нельзя.
        private static string? Command()
        {
            string? path = Environment.ProcessPath;

            if (string.IsNullOrEmpty(path) ||
                string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet",
                    StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return "\"" + path + "\"";
        }

        public static bool IsEnabled()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, false);

                return key?.GetValue(ValueName) is string value && value.Length > 0;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] IsEnabled: {ex}");
                return false;
            }
        }

        /// <summary>Включает или выключает автозапуск. false — не получилось.</summary>
        public static bool SetEnabled(bool enabled)
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey, true);

                if (!enabled)
                {
                    key.DeleteValue(ValueName, false);
                    return true;
                }

                string? command = Command();

                if (command == null)
                    return false;

                key.SetValue(ValueName, command, RegistryValueKind.String);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] SetEnabled: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Если автозапуск включён, но путь в реестре устарел (программу перенесли), обновляет его.
        /// </summary>
        public static void RefreshPath()
        {
            try
            {
                string? command = Command();

                if (command == null)
                    return;

                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, true);

                if (key?.GetValue(ValueName) is string value &&
                    !string.Equals(value, command, StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue(ValueName, command, RegistryValueKind.String);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] RefreshPath: {ex}");
            }
        }
    }
}
