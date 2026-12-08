using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicIsland
{
    internal enum HotkeyAction
    {
        PlayPause,
        Next,
        Previous
    }

    /// <summary>Что показывать в свёрнутом островке вместо мини-обложки и волны.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    internal enum IdleDisplayMode
    {
        Time,
        DateWeather,
        Both
    }

    /// <summary>
    /// К какому краю экрана прижат островок. У левого и правого края он вертикальный (30x130),
    /// иначе горизонтальный (130x30).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    internal enum IslandDockSide
    {
        None,
        Left,
        Right
    }

    /// <summary>Сочетание: модификаторы в формате RegisterHotKey + виртуальный код клавиши.</summary>
    internal sealed class HotkeyBinding
    {
        public const uint ModAlt = 0x0001;
        public const uint ModControl = 0x0002;
        public const uint ModShift = 0x0004;

        public uint Modifiers { get; set; }
        public int VirtualKey { get; set; }

        public HotkeyBinding() { }

        public HotkeyBinding(uint modifiers, int virtualKey)
        {
            Modifiers = modifiers;
            VirtualKey = virtualKey;
        }
    }

    /// <summary>Настройки приложения. Хранятся в %AppData%\DynamicIsland\settings.json.</summary>
    internal sealed class AppSettings
    {
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DynamicIsland",
            "settings.json");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public bool HotkeysEnabled { get; set; }

        // ----- Свёрнутый островок -----
        public bool IslandInfoEnabled { get; set; }
        public string City { get; set; } = "";

        // Режим, когда трек поставлен на паузу, и через сколько секунд он включается (1, 5, 10, 15 или 20).
        public IdleDisplayMode PausedMode { get; set; } = IdleDisplayMode.Time;
        public int PausedDelaySeconds { get; set; } = 10;

        // Режим, когда ничего не играет.
        public IdleDisplayMode NothingPlayingMode { get; set; } = IdleDisplayMode.Time;

        // Смещение свёрнутого островка от стандартной точки (по центру сверху), в пикселях WPF.
        public double IslandOffsetX { get; set; }
        public double IslandOffsetY { get; set; }
        public IslandDockSide IslandDock { get; set; }

        // Источники звука: что приложение уже встречало (запоминается) и какой выбран.
        // null — реагировать на любой источник.
        public List<KnownAudioSource> AudioSources { get; set; } = new();
        public string? SelectedAudioSourceId { get; set; }

        // Источники, которые пользователь убрал из списка (на них приложение не реагирует).
        public List<string> IgnoredAudioSources { get; set; } = new();

        // Панель настроек. MenuPanelMoved = true, если пользователь поставил её сам:
        // тогда она открывается там же (смещение от места под плеером по умолчанию).
        // Иначе она каждый раз встаёт рядом с плеером.
        public bool MenuPanelMoved { get; set; }
        public double MenuPanelOffsetX { get; set; }
        public double MenuPanelOffsetY { get; set; }

        // Системные клавиши: что нужно удерживать, чтобы управлять островком мышью.
        // Хранятся виртуальные коды: 0x10 Shift, 0x11 Ctrl, 0x12 Alt, 0x5B Win и обычные клавиши.
        // По умолчанию жесты и пауза с Alt, а перетаскивание с Ctrl+Alt.
        public int[] GestureKeys { get; set; } = DefaultGestureKeys();
        public int[] DragKeys { get; set; } = DefaultDragKeys();

        public static int[] DefaultGestureKeys() => new[] { 0x12 };
        public static int[] DefaultDragKeys() => new[] { 0x11, 0x12 };

        // null в значении = сочетание намеренно убрано пользователем.
        public Dictionary<HotkeyAction, HotkeyBinding?> Hotkeys { get; set; } = new();

        /// <summary>Возвращает все настройки к значениям по умолчанию.</summary>
        public void ResetToDefaults()
        {
            HotkeysEnabled = false;
            ResetHotkeyBindings();

            IslandInfoEnabled = false;
            ResetIdleSettings();

            ResetSystemKeys();

            // Запомненные источники остаются, сбрасываются выбор и убранные из списка.
            SelectedAudioSourceId = null;
            IgnoredAudioSources = new List<string>();

            IslandOffsetX = 0;
            IslandOffsetY = 0;
            IslandDock = IslandDockSide.None;

            MenuPanelMoved = false;
            MenuPanelOffsetX = 0;
            MenuPanelOffsetY = 0;
        }

        // Сбросы отдельных секций настроек. Переключатели секций (включено или нет) не трогают.

        /// <summary>Сочетания глобальных горячих клавиш по умолчанию.</summary>
        public void ResetHotkeyBindings()
        {
            Hotkeys = new Dictionary<HotkeyAction, HotkeyBinding?>();

            foreach (HotkeyAction action in Enum.GetValues<HotkeyAction>())
                Hotkeys[action] = GetDefault(action);
        }

        /// <summary>Город и режимы свёрнутого островка по умолчанию.</summary>
        public void ResetIdleSettings()
        {
            City = "";
            PausedMode = IdleDisplayMode.Time;
            PausedDelaySeconds = 10;
            NothingPlayingMode = IdleDisplayMode.Time;
        }

        /// <summary>Системные клавиши по умолчанию: Alt и Ctrl+Alt.</summary>
        public void ResetSystemKeys()
        {
            GestureKeys = DefaultGestureKeys();
            DragKeys = DefaultDragKeys();
        }

        public static HotkeyBinding GetDefault(HotkeyAction action)
        {
            const uint ctrlAlt = HotkeyBinding.ModControl | HotkeyBinding.ModAlt;

            return action switch
            {
                HotkeyAction.PlayPause => new HotkeyBinding(ctrlAlt, 0x20),  // Space
                HotkeyAction.Next => new HotkeyBinding(ctrlAlt, 0x44),       // D
                HotkeyAction.Previous => new HotkeyBinding(ctrlAlt, 0x41),   // A
                _ => new HotkeyBinding(ctrlAlt, 0x20)
            };
        }

        public static AppSettings Load()
        {
            AppSettings settings;

            try
            {
                settings = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions)
                      ?? new AppSettings()
                    : new AppSettings();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AppSettings] Load: {ex}");
                settings = new AppSettings();
            }

            settings.Hotkeys ??= new Dictionary<HotkeyAction, HotkeyBinding?>();

            settings.City ??= "";

            settings.AudioSources ??= new List<KnownAudioSource>();
            settings.IgnoredAudioSources ??= new List<string>();

            if (settings.GestureKeys == null || settings.GestureKeys.Length == 0)
                settings.GestureKeys = DefaultGestureKeys();

            if (settings.DragKeys == null || settings.DragKeys.Length == 0)
                settings.DragKeys = DefaultDragKeys();

            if (!double.IsFinite(settings.IslandOffsetX))
                settings.IslandOffsetX = 0;

            if (!double.IsFinite(settings.IslandOffsetY))
                settings.IslandOffsetY = 0;

            if (!double.IsFinite(settings.MenuPanelOffsetX))
                settings.MenuPanelOffsetX = 0;

            if (!double.IsFinite(settings.MenuPanelOffsetY))
                settings.MenuPanelOffsetY = 0;

            // Допустимые значения: 1, 5, 10, 15, 20. Старые сохранённые подтягиваем к ближайшему.
            int[] allowedDelays = { 1, 5, 10, 15, 20 };
            int bestDelay = allowedDelays[0];

            foreach (int candidate in allowedDelays)
            {
                if (Math.Abs(candidate - settings.PausedDelaySeconds) <
                    Math.Abs(bestDelay - settings.PausedDelaySeconds))
                    bestDelay = candidate;
            }

            settings.PausedDelaySeconds = bestDelay;

            // Недостающие действия получают сочетание по умолчанию.
            foreach (HotkeyAction action in Enum.GetValues<HotkeyAction>())
            {
                if (!settings.Hotkeys.ContainsKey(action))
                    settings.Hotkeys[action] = GetDefault(action);
            }

            return settings;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AppSettings] Save: {ex}");
            }
        }
    }
}
