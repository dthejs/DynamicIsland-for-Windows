using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland
{
    /// <summary>Источник звука, который приложение уже встречало. Хранится в settings.json.</summary>
    internal sealed class KnownAudioSource
    {
        // Идентификатор: app:{AUMID}, browser:{ключ браузера} или web:{ключ сервиса}.
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        // app, web (сервис в браузере) или browser (браузер, сервис не определён).
        public string Kind { get; set; } = "app";

        // Файл значка в %AppData%\DynamicIsland\icons (пусто, если значка нет).
        public string IconFile { get; set; } = "";

        // 2 — настоящий значок (приложения или сайта), меньше — заглушка, которую стоит заменить.
        public int IconVersion { get; set; }
    }

    /// <summary>
    /// Следит за медиасессиями Windows, запоминает источники звука и пропускает в
    /// MusicController только сессии выбранного источника.
    ///
    /// Приложения различаются по SourceAppUserModelId. Браузер отдаёт одну сессию на всё,
    /// поэтому сервис (Spotify Web, SoundCloud, YouTube Music и т. д.) определяется по
    /// заголовку окна браузера с этим треком. Если определить не удалось, источником
    /// считается сам браузер.
    /// Используется только из UI-потока (кроме Accepts: его вызывает MusicController).
    /// </summary>
    internal sealed class AudioSourceTracker
    {
        private sealed record BrowserInfo(string Key, string Name, string[] Processes);

        private sealed record ServiceInfo(
            string Key, string Name, string Domain, string Color, string Initial, bool DarkText, string[] Markers);

        private readonly record struct IconResult(BitmapSource? Bitmap, bool IsReal);

        // Resolved: имя и значок найдены по-настоящему, а не придуманы из идентификатора.
        private sealed record Identity(
            string Id, string Name, string Kind, bool Resolved, Func<Task<IconResult>> Icon);

        private readonly record struct WindowInfo(IntPtr Handle, string Process, string Title);

        private static readonly BrowserInfo[] Browsers =
        {
            new("msedge", "Microsoft Edge", new[] { "msedge" }),
            new("chrome", "Google Chrome", new[] { "chrome" }),
            new("firefox", "Firefox", new[] { "firefox" }),
            new("brave", "Brave", new[] { "brave" }),
            new("opera", "Opera", new[] { "opera", "opera_gx" }),
            new("vivaldi", "Vivaldi", new[] { "vivaldi" }),
            new("yandex", "Яндекс Браузер", new[] { "browser" }),
        };

        // Порядок задаёт приоритет: если открыто несколько вкладок, выигрывает более специфичный
        // сервис (YouTube Music раньше YouTube).
        private static readonly ServiceInfo[] Services =
        {
            new("spotify", "Spotify Web", "open.spotify.com", "#1DB954", "S", false,
                new[] { "spotify" }),
            new("soundcloud", "SoundCloud", "soundcloud.com", "#FF5500", "S", false,
                new[] { "soundcloud" }),
            new("youtubemusic", "YouTube Music", "music.youtube.com", "#FF0033", "M", false,
                new[] { "youtube music", "music.youtube" }),
            new("yandexmusic", "Яндекс Музыка", "music.yandex.ru", "#FFCC00", "Я", true,
                new[] { "яндекс музыка", "яндекс.музыка", "yandex music" }),
            new("deezer", "Deezer", "deezer.com", "#A238FF", "D", false, new[] { "deezer" }),
            new("applemusic", "Apple Music", "music.apple.com", "#FA243C", "A", false,
                new[] { "apple music" }),
            new("tidal", "TIDAL", "tidal.com", "#1A1A1A", "T", false, new[] { "tidal" }),
            new("vkmusic", "VK Музыка", "vk.com", "#0077FF", "V", false,
                new[] { "vk музык", "вк музык", "vk music" }),
            new("youtube", "YouTube", "youtube.com", "#E60000", "Y", false, new[] { "youtube" }),
        };

        // Служебные программы Windows, у которых бывает медиасессия, но музыкой они не являются.
        // Идентификатор приложения сверяется по вхождению (без учёта регистра).
        private static readonly string[] BlockedApps =
        {
            "screensketch",       // «Ножницы» (запись экрана)
            "snippingtool",
            "xboxgamingoverlay",  // Xbox Game Bar
            "gamebar",
            "clipchamp",
            "microsoft.windows.photos",
            "microsoft.photos",
        };

        private static readonly string IconDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DynamicIsland",
            "icons");

        private readonly MusicController music;
        private readonly AppSettings settings;

        // Идентификатор приложения сессии -> источник. Читается из потоков MusicController.
        private readonly ConcurrentDictionary<string, string> sessionSource =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, Identity> appIdentities =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, (string TrackKey, ServiceInfo Service)> lastService =
            new(StringComparer.OrdinalIgnoreCase);

        // Когда сервис сессии был подтверждён в последний раз. Если определение на миг срывается
        // (заголовок вкладки отстаёт от метаданных трека), прежний сервис сохраняется.
        private readonly Dictionary<string, DateTime> lastServiceAt =
            new(StringComparer.OrdinalIgnoreCase);

        // Когда сессия пропала из списка. Источник забывается не сразу, чтобы возобновление
        // игры после паузы не отсекалось фильтром, пока идёт очередное обновление.
        private readonly Dictionary<string, DateTime> missingSince =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly TimeSpan ServiceGrace = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan MissingGrace = TimeSpan.FromSeconds(20);

        private readonly Dictionary<string, ImageSource?> iconCache = new();
        private readonly Dictionary<int, string> processNames = new();

        // Источники, убранные из списка пользователем. Читается из потоков MusicController.
        private readonly ConcurrentDictionary<string, byte> ignored =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, DateTime> appIdentityTime =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> iconRetried = new(StringComparer.OrdinalIgnoreCase);

        private static readonly System.Net.Http.HttpClient Http = CreateHttp();

        private static System.Net.Http.HttpClient CreateHttp()
        {
            var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) };

            // Часть сайтов отдаёт значок только «браузерам».
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) DynamicIsland/1.0");

            return client;
        }

        // Вкладки браузеров, прочитанные через UI Automation: обновляются не чаще раза в 2,5 секунды.
        // Результат чтения окон браузера: названия вкладок и адрес активной вкладки каждого окна.
        private sealed record TabScan(List<string> Titles, Dictionary<IntPtr, string> Urls);

        private static readonly TabScan EmptyScan = new(new List<string>(), new Dictionary<IntPtr, string>());

        private readonly Dictionary<string, (DateTime At, TabScan Scan)> tabCache =
            new(StringComparer.OrdinalIgnoreCase);

        private bool startupRepairStarted;

        private volatile string? selectedId;
        private bool busy;
        private bool refreshQueued;

        public AudioSourceTracker(MusicController music, AppSettings settings)
        {
            this.music = music;
            this.settings = settings;

            selectedId = settings.SelectedAudioSourceId;

            foreach (string id in settings.IgnoredAudioSources)
                ignored[id] = 0;

            // Браузеры в списке не показываются (остались от прежней версии).
            int removed = settings.AudioSources.RemoveAll(
                s => s.Kind == "browser" || s.Id.StartsWith("browser:", StringComparison.OrdinalIgnoreCase));

            if (selectedId != null && selectedId.StartsWith("browser:", StringComparison.OrdinalIgnoreCase))
            {
                selectedId = null;
                settings.SelectedAudioSourceId = null;
                removed++;
            }

            if (removed > 0)
                settings.Save();

            music.SetSessionFilter(Accepts);
        }

        /// <summary>Список источников изменился (появился новый).</summary>
        public event EventHandler? SourcesChanged;

        public string? SelectedId => selectedId;

        public IReadOnlyList<KnownAudioSource> Sources => settings.AudioSources;

        private static bool IsBlockedApp(string appId)
        {
            foreach (string pattern in BlockedApps)
            {
                if (appId.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        // Подходит ли сессия этого приложения. Служебные программы и убранные из списка
        // источники не принимаются никогда. Если источник выбран, принимается только он.
        public bool Accepts(string appId)
        {
            if (IsBlockedApp(appId))
                return false;

            sessionSource.TryGetValue(appId, out string? id);

            if (id != null && ignored.ContainsKey(id))
                return false;

            string? selected = selectedId;

            if (selected == null)
                return true;

            return id != null && string.Equals(id, selected, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Убирает источник из списка и больше на него не реагирует.</summary>
        public void Remove(string id)
        {
            settings.AudioSources.RemoveAll(
                s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

            ignored[id] = 0;

            if (!settings.IgnoredAudioSources.Contains(id, StringComparer.OrdinalIgnoreCase))
                settings.IgnoredAudioSources.Add(id);

            if (string.Equals(selectedId, id, StringComparison.OrdinalIgnoreCase))
            {
                selectedId = null;
                settings.SelectedAudioSourceId = null;
            }

            settings.Save();

            SourcesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Select(string? id)
        {
            selectedId = id;

            settings.SelectedAudioSourceId = id;
            settings.Save();
        }

        /// <summary>
        /// Очищает историю: забывает все запомненные источники и убранные из списка, сбрасывает
        /// выбор на «Все источники» и удаляет сохранённые значки. То, что играет сейчас,
        /// появится в списке снова при следующем обновлении.
        /// </summary>
        public void ClearHistory()
        {
            settings.AudioSources.Clear();
            settings.IgnoredAudioSources.Clear();
            settings.SelectedAudioSourceId = null;

            ignored.Clear();
            selectedId = null;

            appIdentities.Clear();
            appIdentityTime.Clear();
            lastService.Clear();
            lastServiceAt.Clear();
            missingSince.Clear();
            iconCache.Clear();
            iconRetried.Clear();

            try
            {
                if (Directory.Exists(IconDirectory))
                    Directory.Delete(IconDirectory, recursive: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioSources] ClearHistory: {ex}");
            }

            settings.Save();

            SourcesChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Перечитывает выбор из настроек (после общего сброса).</summary>
        public void Reload()
        {
            selectedId = settings.SelectedAudioSourceId;

            ignored.Clear();

            foreach (string id in settings.IgnoredAudioSources)
                ignored[id] = 0;
        }

        // ---------- Обновление ----------

        public async Task RefreshAsync()
        {
            // Запрос во время работы не теряется: после текущего прохода сразу идёт ещё один.
            if (busy)
            {
                refreshQueued = true;
                return;
            }

            busy = true;

            try
            {
                // Один раз за запуск: заменить заглушки у запомненных сервисов настоящими значками,
                // даже если сервис сейчас не играет.
                if (!startupRepairStarted)
                {
                    startupRepairStarted = true;
                    _ = RepairWebIconsAsync();
                }

                var snapshots = await music.GetSessionSnapshotsAsync();

                List<WindowInfo>? windows = null;
                List<WindowInfo> GetWindows() => windows ??= EnumerateWindows();

                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool changed = false;

                foreach (var snapshot in snapshots)
                {
                    present.Add(snapshot.AppId);
                    missingSince.Remove(snapshot.AppId);

                    try
                    {

                    // Служебные программы (например, «Ножницы») в списке не появляются.
                    if (IsBlockedApp(snapshot.AppId))
                    {
                        sessionSource.TryRemove(snapshot.AppId, out _);
                        continue;
                    }

                    Identity? identity = await IdentifyAsync(snapshot, GetWindows);

                    // Браузер, в котором не удалось определить сервис: не источник.
                    if (identity == null)
                    {
                        sessionSource.TryRemove(snapshot.AppId, out _);
                        continue;
                    }

                    sessionSource[snapshot.AppId] = identity.Id;

                    if (ignored.ContainsKey(identity.Id))
                        continue;

                    KnownAudioSource? known = settings.AudioSources.FirstOrDefault(
                        s => string.Equals(s.Id, identity.Id, StringComparison.OrdinalIgnoreCase));

                    if (known == null)
                    {
                        (string file, bool real) = await SaveIconAsync(identity);

                        settings.AudioSources.Add(new KnownAudioSource
                        {
                            Id = identity.Id,
                            Name = identity.Name,
                            Kind = identity.Kind,
                            IconFile = file,
                            IconVersion = real ? 2 : 1
                        });

                        changed = true;
                        continue;
                    }

                    // Запись осталась от прежней версии (имя из идентификатора, нет значка
                    // или заглушка вместо настоящего значка): исправляем, когда источник виден.
                    bool needsRepair = identity.Kind == "app"
                        ? identity.Resolved && (known.IconFile.Length == 0 || known.Name != identity.Name)
                        : known.IconVersion < 2 && iconRetried.Add(identity.Id);

                    if (!needsRepair)
                        continue;

                    (string repairedFile, bool repairedReal) = await SaveIconAsync(identity);

                    if (identity.Kind == "app" || repairedReal)
                        known.Name = identity.Name;

                    if (repairedFile.Length > 0 && (repairedReal || known.IconFile.Length == 0))
                    {
                        known.IconFile = repairedFile;
                        iconCache.Remove(repairedFile);
                    }

                    known.IconVersion = repairedReal ? 2 : Math.Max(known.IconVersion, 1);

                    changed = true;
                    }
                    catch (Exception ex)
                    {
                        // Одна неудачная сессия не должна останавливать остальные.
                        Debug.WriteLine($"[AudioSources] Session {snapshot.AppId}: {ex}");
                    }
                }

                foreach (string appId in sessionSource.Keys.Where(k => !present.Contains(k)).ToList())
                {
                    if (!missingSince.TryGetValue(appId, out DateTime since))
                    {
                        missingSince[appId] = DateTime.UtcNow;
                        continue;
                    }

                    if (DateTime.UtcNow - since < MissingGrace)
                        continue;

                    missingSince.Remove(appId);
                    sessionSource.TryRemove(appId, out _);
                    lastService.Remove(appId);
                    lastServiceAt.Remove(appId);
                }

                if (changed)
                {
                    settings.Save();
                    SourcesChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioSources] Refresh: {ex}");
            }
            finally
            {
                busy = false;

                if (refreshQueued)
                {
                    refreshQueued = false;
                    _ = RefreshAsync();
                }
            }
        }

        // ---------- Определение источника ----------

        // null — браузер, в котором сервис определить не удалось (в список не попадает).
        private async Task<Identity?> IdentifyAsync(
            SessionSnapshot snapshot, Func<List<WindowInfo>> windows)
        {
            string appId = snapshot.AppId ?? "";
            string lower = appId.ToLowerInvariant();

            BrowserInfo? browser = BrowserFor(lower);

            if (browser != null)
            {
                ServiceInfo? service = await DetectServiceAsync(browser, snapshot, windows);

                if (service == null)
                    return null;

                return new Identity(
                    "web:" + service.Key,
                    service.Name,
                    "web",
                    true,
                    () => ServiceIconAsync(service));
            }

            // Имя и значок приложения не меняются, поэтому определяются один раз. Если найти
            // процесс не удалось, через 10 секунд попробуем ещё раз.
            if (appIdentities.TryGetValue(appId, out Identity? cached) &&
                (cached.Resolved ||
                 (DateTime.UtcNow - appIdentityTime[appId]).TotalSeconds < 10))
            {
                return cached;
            }

            var (name, exePath, resolved) = ResolveApp(appId);

            var identity = new Identity(
                "app:" + lower,
                name,
                "app",
                resolved,
                () => IconOfAppAsync(appId, exePath));

            appIdentities[appId] = identity;
            appIdentityTime[appId] = DateTime.UtcNow;

            return identity;
        }

        private static BrowserInfo? BrowserFor(string appIdLower)
        {
            if (appIdLower.Contains("msedge") || appIdLower == "edge" || appIdLower.Contains("microsoftedge"))
                return Browsers[0];

            if (appIdLower.Contains("chrome"))
                return Browsers[1];

            // У Firefox идентификатор приложения — хеш.
            if (appIdLower.Contains("firefox") || appIdLower.Contains("308046b0af4a39cb"))
                return Browsers[2];

            if (appIdLower.Contains("brave"))
                return Browsers[3];

            if (appIdLower.Contains("opera"))
                return Browsers[4];

            if (appIdLower.Contains("vivaldi"))
                return Browsers[5];

            if (appIdLower.Contains("yandex"))
                return Browsers[6];

            return null;
        }

        // Подписи, которыми браузеры помечают вкладку, в которой играет звук.
        private static readonly string[] AudioPlayingMarkers =
        {
            "audio playing", "playing audio", "воспроизводится звук", "воспроизведение звука",
            "звук воспроизводится", "играет звук"
        };

        // Сервис определяется по заголовкам окон и вкладок этого браузера, в которых есть название
        // трека. Подходящих заголовков может быть несколько (например, вкладка YouTube Music и вкладка
        // YouTube с тем же треком): выбирается сервис с наименьшим номером в Services, то есть более
        // специфичный. Заголовок окна виден только у активной вкладки, поэтому остальные вкладки
        // читаются через UI Automation в фоне (см. TabTitlesFor). Если названия трека ни в одном
        // заголовке нет, но играет звук ровно в одной вкладке, берётся она.
        private async Task<ServiceInfo?> DetectServiceAsync(
            BrowserInfo browser, SessionSnapshot snapshot, Func<List<WindowInfo>> windows)
        {
            if (string.IsNullOrWhiteSpace(snapshot.Title))
                return lastService.TryGetValue(snapshot.AppId, out var old) ? old.Service : null;

            lastService.TryGetValue(snapshot.AppId, out var previous);

            string trackKey = snapshot.Title + "\n" + snapshot.Artist;

            // Пока трек тот же, сервис не меняется, даже если вкладку убрали на задний план.
            if (lastService.TryGetValue(snapshot.AppId, out var cached) && cached.TrackKey == trackKey)
                return cached.Service;

            string track = NormalizeTitle(snapshot.Title);

            ServiceInfo? best = null;
            int bestIndex = int.MaxValue;

            void Consider(string title, bool requireTrack)
            {
                if (requireTrack &&
                    (track.Length < 2 || !NormalizeTitle(title).Contains(track, StringComparison.Ordinal)))
                {
                    return;
                }

                ServiceInfo? service = MatchService(title, snapshot);

                if (service == null)
                    return;

                int index = Array.IndexOf(Services, service);

                if (index < bestIndex)
                {
                    best = service;
                    bestIndex = index;
                }
            }

            var browserWindows = windows().Where(w => browser.Processes.Contains(w.Process)).ToList();

            // 1. Заголовки окон (активные вкладки).
            foreach (WindowInfo window in browserWindows)
                Consider(window.Title, requireTrack: true);

            // 2. Все вкладки (в том числе фоновые).
            TabScan tabScan = browserWindows.Count > 0
                ? await TabTitlesForAsync(browser, browserWindows)
                : EmptyScan;

            List<string> tabs = tabScan.Titles;

            // 1б. У активной вкладки заголовок бывает только названием трека, без имени сервиса
            //     (SoundCloud во время игры; после паузы заголовок возвращается обычный). Тогда сервис
            //     берётся из адреса этой вкладки.
            if (best == null && track.Length >= 2)
            {
                foreach (WindowInfo window in browserWindows)
                {
                    if (!tabScan.Urls.TryGetValue(window.Handle, out string? url))
                        continue;

                    if (!NormalizeTitle(window.Title).Contains(track, StringComparison.Ordinal))
                        continue;

                    ServiceInfo? byUrl = MatchUrl(url);

                    if (byUrl == null)
                        continue;

                    int urlIndex = Array.IndexOf(Services, byUrl);

                    if (urlIndex < bestIndex)
                    {
                        best = byUrl;
                        bestIndex = urlIndex;
                    }
                }
            }

            if (best == null)
            {
                foreach (string tab in tabs)
                    Consider(tab, requireTrack: true);
            }

            // 3. Названия трека нигде нет (оно в вкладке обрезано или записано иначе), но звук
            //    играет во вкладках только одного сервиса (даже если вкладок несколько): это он.
            if (best == null)
            {
                var audioServices = new HashSet<ServiceInfo>();

                foreach (string tab in tabs)
                {
                    if (!AudioPlayingMarkers.Any(m => tab.Contains(m, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    ServiceInfo? match = MatchService(tab, snapshot);

                    if (match != null)
                        audioServices.Add(match);
                }

                if (audioServices.Count == 1)
                    best = audioServices.First();
            }

            // 4. Звук во вкладках не помечен (подпись другая или её нет), названия трека в заголовках
            //    тоже нет (у SoundCloud заголовок вкладки часто не совпадает с названием трека),
            //    но среди всех заголовков есть ровно один сервис: это он.
            if (best == null)
            {
                var found = new HashSet<ServiceInfo>();

                foreach (string title in browserWindows.Select(w => w.Title).Concat(tabs))
                {
                    ServiceInfo? match = MatchService(title, snapshot);

                    if (match != null)
                        found.Add(match);
                }

                if (found.Count == 1)
                    best = found.First();
            }

            if (best != null)
            {
                lastService[snapshot.AppId] = (trackKey, best);
                lastServiceAt[snapshot.AppId] = DateTime.UtcNow;
                return best;
            }

            // Определить не удалось, но недавно сервис этой сессии уже был известен. Скорее всего,
            // заголовок вкладки просто не успел обновиться после смены трека или паузы: оставляем
            // прежний сервис (TrackKey не обновляем, поэтому на следующем тике поиск повторится).
            if (previous.Service != null &&
                lastServiceAt.TryGetValue(snapshot.AppId, out DateTime confirmed) &&
                DateTime.UtcNow - confirmed < ServiceGrace)
            {
                return previous.Service;
            }

            lastService.Remove(snapshot.AppId);
            lastServiceAt.Remove(snapshot.AppId);

            LogDetection(browser, snapshot, browserWindows, tabScan);

            return null;
        }

        // ---------- Журнал определения сервиса ----------

        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DynamicIsland",
            "sources.log");

        private readonly Dictionary<string, (DateTime At, string Text)> lastLog =
            new(StringComparer.OrdinalIgnoreCase);

        // Если сервис в браузере определить не удалось, пишем, что именно мы видели.
        // Файл: %AppData%\DynamicIsland\sources.log (можно прислать разработчику).
        private void LogDetection(
            BrowserInfo browser, SessionSnapshot snapshot, List<WindowInfo> windows, TabScan scan)
        {
            List<string> tabs = scan.Titles;

            try
            {
                var builder = new StringBuilder();

                builder.AppendLine($"Браузер: {browser.Name} ({snapshot.AppId})");
                builder.AppendLine($"Трек: «{snapshot.Title}» / «{snapshot.Artist}»");
                builder.AppendLine($"Окон браузера: {windows.Count}");

                foreach (WindowInfo window in windows.Take(6))
                    builder.AppendLine($"  окно: {window.Title}");

                builder.AppendLine($"Вкладок прочитано: {tabs.Count}");

                foreach (string tab in tabs.Take(20))
                    builder.AppendLine($"  вкладка: {tab}");

                foreach (string url in scan.Urls.Values.Take(6))
                    builder.AppendLine($"  адрес: {url}");

                string text = builder.ToString();

                if (lastLog.TryGetValue(snapshot.AppId, out var previous) &&
                    (previous.Text == text || (DateTime.UtcNow - previous.At).TotalSeconds < 10))
                {
                    return;
                }

                lastLog[snapshot.AppId] = (DateTime.UtcNow, text);

                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);

                // Файл не должен расти бесконечно.
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 100_000)
                    File.Delete(LogPath);

                File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] Сервис не определён\n{text}\n");
            }
            catch
            {
                // Журнал нужен только для диагностики.
            }
        }

        // Только буквы и цифры в нижнем регистре: заголовки отличаются дефисами, кавычками и пробелами.
        private static string NormalizeTitle(string text)
        {
            var builder = new StringBuilder(text.Length);

            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                    builder.Append(char.ToLowerInvariant(c));
            }

            return builder.ToString();
        }

        // Названия вкладок браузера из кэша. Если кэш старше 2,5 секунды, в фоне запускается
        // новое чтение: оно может занять заметное время, и основное обновление его не ждёт.
        private readonly object tabLock = new();
        private readonly HashSet<string> tabScansRunning = new(StringComparer.OrdinalIgnoreCase);

        private async Task<TabScan> TabTitlesForAsync(
            BrowserInfo browser, List<WindowInfo> browserWindows)
        {
            TabScan? titles = null;
            bool startScan = false;

            lock (tabLock)
            {
                bool hasEntry = tabCache.TryGetValue(browser.Key, out var entry);

                if (hasEntry)
                    titles = entry.Scan;

                bool stale = !hasEntry || (DateTime.UtcNow - entry.At).TotalSeconds >= 2.5;

                if (stale && tabScansRunning.Add(browser.Key))
                    startScan = true;
            }

            if (!startScan)
                return titles ?? EmptyScan;

            IntPtr[] handles = browserWindows.Select(w => w.Handle).ToArray();
            string key = browser.Key;

            Task<TabScan> scan = Task.Run(() =>
            {
                TabScan result = EmptyScan;

                try
                {
                    result = ScanTabs(handles);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[AudioSources] ScanTabs: {ex}");
                }
                finally
                {
                    lock (tabLock)
                    {
                        // Пустой результат (Chrome включает доступность не сразу): повторим скоро,
                        // а не через 2,5 секунды.
                        DateTime at = result.Titles.Count == 0
                            ? DateTime.UtcNow - TimeSpan.FromSeconds(2)
                            : DateTime.UtcNow;

                        tabCache[key] = (at, result);
                        tabScansRunning.Remove(key);
                    }
                }

                return result;
            });

            // Первое чтение ждём: иначе вкладок нет, и источник определяется лишь на следующем тике.
            // Дальше кэш обновляется в фоне, основное обновление его не ждёт.
            return titles == null ? await scan : titles;
        }

        // Названия вкладок через UI Automation. Обход ограничен по глубине, числу элементов и
        // времени, а содержимое страницы (Document) не обходится: оно огромно и вкладок в нём нет.
        private static TabScan ScanTabs(IntPtr[] handles)
        {
            var result = new List<string>();
            var urls = new Dictionary<IntPtr, string>();

            TreeWalker walker = TreeWalker.ControlViewWalker;

            foreach (IntPtr handle in handles)
            {
                // Своё время на каждое окно: тяжёлое окно не лишает остальные чтения.
                var stopwatch = Stopwatch.StartNew();

                try
                {
                    AutomationElement root = AutomationElement.FromHandle(handle);

                    var queue = new Queue<(AutomationElement Element, int Depth)>();
                    queue.Enqueue((root, 0));

                    int visited = 0;

                    while (queue.Count > 0 && visited < 1500 && stopwatch.ElapsedMilliseconds < 2500)
                    {
                        var (element, depth) = queue.Dequeue();

                        AutomationElement? child = walker.GetFirstChild(element);

                        while (child != null && visited < 1500 && stopwatch.ElapsedMilliseconds < 2500)
                        {
                            visited++;

                            ControlType type = child.Current.ControlType;

                            if (type == ControlType.TabItem)
                            {
                                string name = child.Current.Name;

                                if (!string.IsNullOrWhiteSpace(name))
                                    result.Add(name);
                            }
                            else if (type == ControlType.Edit)
                            {
                                // Адресная строка: адрес активной вкладки этого окна.
                                if (!urls.ContainsKey(handle))
                                {
                                    string? address = ReadAddress(child);

                                    if (address != null)
                                        urls[handle] = address;
                                }
                            }
                            else if (type != ControlType.Document && depth < 8)
                            {
                                queue.Enqueue((child, depth + 1));
                            }

                            child = walker.GetNextSibling(child);
                        }
                    }
                }
                catch
                {
                    // Окно закрылось или недоступно для Automation: пропускаем.
                }
            }

            return new TabScan(result, urls);
        }

        private static string? ReadAddress(AutomationElement edit)
        {
            try
            {
                if (edit.TryGetCurrentPattern(ValuePattern.Pattern, out object? pattern) &&
                    pattern is ValuePattern value)
                {
                    string text = value.Current.Value ?? "";

                    // Похоже на адрес: без пробелов и с точкой (схему https:// браузеры часто прячут).
                    if (text.Length > 3 && !text.Contains(' ') && text.Contains('.'))
                        return text;
                }
            }
            catch
            {
                // Элемент пропал или не поддерживает значение.
            }

            return null;
        }

        // Сервис по адресу вкладки (порядок Services: music.youtube.com раньше youtube.com).
        private static ServiceInfo? MatchUrl(string url)
        {
            foreach (ServiceInfo service in Services)
            {
                if (url.Contains(service.Domain, StringComparison.OrdinalIgnoreCase))
                    return service;
            }

            return null;
        }

        private static ServiceInfo? MatchService(string title, SessionSnapshot snapshot)
        {
            // Заголовок содержит сразу несколько названий: берём самое специфичное
            // (порядок Services), а не первое попавшееся в тексте.
            foreach (ServiceInfo service in Services)
            {
                foreach (string marker in service.Markers)
                {
                    if (title.Contains(marker, StringComparison.OrdinalIgnoreCase))
                        return service;
                }
            }

            // Заголовок веб-плеера Spotify во время игры: «Трек • Исполнитель», без слова Spotify.
            bool bullet = title.Contains('•') || title.Contains('·');

            if (bullet &&
                !string.IsNullOrWhiteSpace(snapshot.Artist) &&
                title.Contains(snapshot.Artist, StringComparison.OrdinalIgnoreCase))
            {
                return Services[0];
            }

            return null;
        }

        // ---------- Названия ----------

        // Название приложения, путь к его exe (если нашли процесс) и признак «нашли по-настоящему».
        private static (string Name, string? ExePath, bool Resolved) ResolveApp(string appId)
        {
            // 1. Приложение из магазина: название берётся из пакета.
            try
            {
                var info = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(appId);
                string display = info?.DisplayInfo?.DisplayName ?? "";

                if (!string.IsNullOrWhiteSpace(display))
                    return (display, null, true);
            }
            catch
            {
                // Не пакетное приложение: идём дальше.
            }

            // 2. Идентификатор — имя exe (Spotify.exe).
            string? path = PathOfProcess(ExeNameOf(appId));

            // 3. Любой другой идентификатор (com.soundcloud.desktop): ищем окно, которому
            //    приложение само назначило этот идентификатор, и берём его процесс.
            path ??= PathOfProcessByAppId(appId);

            // 3б. Окно название не назвало (приложение свернуто в трей и т. п.): ищем процесс,
            //     в имени которого есть слово из идентификатора (soundcloud).
            path ??= PathOfProcessByTokens(appId);

            if (path != null)
            {
                try
                {
                    var versionInfo = FileVersionInfo.GetVersionInfo(path);

                    string name = !string.IsNullOrWhiteSpace(versionInfo.ProductName)
                        ? versionInfo.ProductName!
                        : versionInfo.FileDescription ?? "";

                    if (string.IsNullOrWhiteSpace(name))
                        name = Path.GetFileNameWithoutExtension(path);

                    return (name.Trim(), path, true);
                }
                catch
                {
                    return (Path.GetFileNameWithoutExtension(path), path, true);
                }
            }

            // 4. Процесс не найден: название делается из идентификатора.
            return (PrettifyAppId(appId), null, false);
        }

        // Слова из идентификатора без служебных (com.soundcloud.desktop -> soundcloud).
        private static List<string> AppIdTokens(string appId)
        {
            string[] skip = { "com", "org", "net", "io", "app", "desktop", "client", "exe", "the", "windows" };

            return ExeNameOf(appId)
                .Split(new[] { '.', '_', '-', ' ', '!' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length >= 4 && !skip.Contains(t, StringComparer.OrdinalIgnoreCase))
                .Select(t => t.ToLowerInvariant())
                .ToList();
        }

        // Путь к exe запущенной программы, в имени процесса которой есть слово из идентификатора.
        private static string? PathOfProcessByTokens(string appId)
        {
            List<string> tokens = AppIdTokens(appId);

            if (tokens.Count == 0)
                return null;

            // Вспомогательные процессы не годятся: у них свой значок и своё название.
            string[] helpers = { "webview", "crashpad", "helper", "update", "setup", "install" };

            try
            {
                foreach (Process process in Process.GetProcesses())
                {
                    try
                    {
                        string name = process.ProcessName.ToLowerInvariant();

                        if (helpers.Any(name.Contains) || !tokens.Any(name.Contains))
                            continue;

                        string? path = process.MainModule?.FileName;

                        if (!string.IsNullOrEmpty(path))
                            return path;
                    }
                    catch
                    {
                        // Нет доступа к процессу: пробуем следующий.
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch
            {
                // Список процессов недоступен.
            }

            return null;
        }

        // com.soundcloud.desktop -> Soundcloud; SpotifyAB.SpotifyMusic_xxx!Spotify -> Spotify.
        private static string PrettifyAppId(string appId)
        {
            string name = ExeNameOf(appId);

            string[] skip = { "com", "org", "net", "io", "app", "desktop", "client", "exe", "the" };

            var parts = name
                .Split(new[] { '.', '_', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !skip.Contains(p, StringComparer.OrdinalIgnoreCase))
                .ToList();

            string pick = parts.Count > 0 ? parts[0] : name;

            if (pick.Length == 0)
                return appId;

            return char.ToUpperInvariant(pick[0]) + pick[1..];
        }

        // Spotify.exe -> Spotify; SpotifyAB.SpotifyMusic_xxx!Spotify -> Spotify.
        private static string ExeNameOf(string appId)
        {
            string name = appId;

            int bang = name.LastIndexOf('!');

            if (bang >= 0 && bang < name.Length - 1)
                name = name[(bang + 1)..];

            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];

            return name;
        }

        private static string? PathOfProcess(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName))
                return null;

            try
            {
                foreach (Process process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        string? path = process.MainModule?.FileName;

                        if (!string.IsNullOrEmpty(path))
                            return path;
                    }
                    catch
                    {
                        // Нет доступа к процессу: пробуем следующий.
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch
            {
                // Список процессов недоступен.
            }

            return null;
        }

        // ---------- Значки ----------

        /// <summary>Значок источника для списка (null — значка нет).</summary>
        public ImageSource? GetIcon(KnownAudioSource source)
        {
            if (string.IsNullOrEmpty(source.IconFile))
                return null;

            if (iconCache.TryGetValue(source.IconFile, out ImageSource? cached))
                return cached;

            ImageSource? icon = null;

            try
            {
                string path = Path.Combine(IconDirectory, source.IconFile);

                if (File.Exists(path))
                {
                    var bitmap = new BitmapImage();

                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(path);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();

                    icon = bitmap;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioSources] Icon: {ex}");
            }

            iconCache[source.IconFile] = icon;
            return icon;
        }

        private static async Task<(string File, bool IsReal)> SaveIconAsync(Identity identity)
        {
            try
            {
                IconResult icon = await identity.Icon();

                if (icon.Bitmap == null)
                    return ("", false);

                Directory.CreateDirectory(IconDirectory);

                string hash = Convert.ToHexString(
                    SHA1.HashData(Encoding.UTF8.GetBytes(identity.Id)))[..16];

                string file = hash + ".png";

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(icon.Bitmap));

                using var stream = File.Create(Path.Combine(IconDirectory, file));
                encoder.Save(stream);

                return (file, icon.IsReal);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioSources] SaveIcon: {ex}");
                return ("", false);
            }
        }

        private static async Task<IconResult> IconOfAppAsync(string appId, string? exePath)
        {
            // Приложение из магазина: логотип пакета.
            try
            {
                var info = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(appId);

                if (info != null)
                {
                    var reference = info.DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64));

                    using var random = await reference.OpenReadAsync();
                    using var source = random.AsStreamForRead();
                    using var memory = new MemoryStream();

                    await source.CopyToAsync(memory);

                    memory.Position = 0;

                    var bitmap = new BitmapImage();

                    bitmap.BeginInit();
                    bitmap.StreamSource = memory;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();

                    return new IconResult(bitmap, true);
                }
            }
            catch
            {
                // Не пакетное приложение: значок берём из exe.
            }

            string? path = exePath ?? PathOfProcess(ExeNameOf(appId)) ?? PathOfProcessByAppId(appId)
                           ?? PathOfProcessByTokens(appId);

            BitmapSource? fromFile = path == null ? null : IconOfFile(path);

            return new IconResult(fromFile, fromFile != null);
        }

        // Настоящий значок сайта: берётся один раз из нескольких источников по очереди и
        // сохраняется. Подходит значок не мельче 48 px. Если не вышло, рисуется логотип-заготовка,
        // а значок обновится при следующей встрече.
        private static async Task<IconResult> ServiceIconAsync(ServiceInfo service)
        {
            string domain = service.Domain;

            string[] candidates =
            {
                $"https://www.google.com/s2/favicons?sz=128&domain_url=https%3A%2F%2F{domain}",
                $"https://{domain}/apple-touch-icon.png",
                $"https://icons.duckduckgo.com/ip3/{domain}.ico",
                $"https://{domain}/favicon.ico",
            };

            foreach (string url in candidates)
            {
                try
                {
                    byte[] data = await Http.GetByteArrayAsync(url);

                    BitmapSource? bitmap = DecodeLargestFrame(data);

                    if (bitmap != null && bitmap.PixelWidth >= 48)
                        return new IconResult(bitmap, true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[AudioSources] Значок {url}: {ex.Message}");
                }
            }

            return new IconResult(RenderServiceIcon(service), false);
        }

        // PNG, ICO и другие форматы: берётся самый крупный кадр.
        private static BitmapSource? DecodeLargestFrame(byte[] data)
        {
            try
            {
                using var memory = new MemoryStream(data);

                BitmapDecoder decoder = BitmapDecoder.Create(
                    memory, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

                BitmapFrame? best = null;

                foreach (BitmapFrame frame in decoder.Frames)
                {
                    if (best == null || frame.PixelWidth > best.PixelWidth)
                        best = frame;
                }

                if (best == null)
                    return null;

                best.Freeze();

                return best;
            }
            catch
            {
                return null;
            }
        }

        // Запомненные сервисы с заглушкой вместо значка: пробуем получить настоящий.
        private async Task RepairWebIconsAsync()
        {
            try
            {
                bool changed = false;

                foreach (KnownAudioSource known in settings.AudioSources.ToList())
                {
                    if (known.Kind != "web" || known.IconVersion >= 2)
                        continue;

                    string key = known.Id.StartsWith("web:", StringComparison.OrdinalIgnoreCase)
                        ? known.Id[4..]
                        : known.Id;

                    ServiceInfo? service = Services.FirstOrDefault(
                        sv => string.Equals(sv.Key, key, StringComparison.OrdinalIgnoreCase));

                    if (service == null)
                        continue;

                    var identity = new Identity(
                        known.Id, service.Name, "web", true, () => ServiceIconAsync(service));

                    (string file, bool real) = await SaveIconAsync(identity);

                    known.Name = service.Name;

                    if (file.Length > 0)
                    {
                        known.IconFile = file;
                        iconCache.Remove(file);
                    }

                    known.IconVersion = real ? 2 : Math.Max(known.IconVersion, 1);
                    iconRetried.Add(known.Id);

                    changed = true;
                }

                if (changed)
                {
                    settings.Save();
                    SourcesChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioSources] RepairWebIcons: {ex}");
            }
        }

        private static BitmapSource? IconOfProcess(string[] processNames)
        {
            foreach (string name in processNames)
            {
                string? path = PathOfProcess(name);

                if (path != null)
                    return IconOfFile(path);
            }

            return null;
        }

        // Логотип-заготовка, пока нет настоящего значка: упрощённая отрисовка знака сервиса.
        private static BitmapSource RenderServiceIcon(ServiceInfo service)
        {
            const int size = 128;

            var visual = new DrawingVisual();

            using (DrawingContext context = visual.RenderOpen())
            {
                // Рисуем в клетке 64 x 64, дальше масштабируется.
                context.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));

                DrawBrandMark(context, service);

                context.Pop();
            }

            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);

            bitmap.Render(visual);
            bitmap.Freeze();

            return bitmap;
        }

        private static SolidColorBrush Hex(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        private static StreamGeometry Polygon(params Point[] points)
        {
            var geometry = new StreamGeometry();

            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(points[0], true, true);
                context.PolyLineTo(points.Skip(1).ToList(), true, false);
            }

            geometry.Freeze();
            return geometry;
        }

        private static StreamGeometry Curve(Point from, Point control, Point to)
        {
            var geometry = new StreamGeometry();

            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(from, false, false);
                context.QuadraticBezierTo(control, to, true, false);
            }

            geometry.Freeze();
            return geometry;
        }

        private static void DrawBrandMark(DrawingContext dc, ServiceInfo service)
        {
            var white = Brushes.White;

            switch (service.Key)
            {
                case "spotify":
                {
                    dc.DrawEllipse(Hex("#1DB954"), null, new Point(32, 32), 30, 30);

                    var pen = new Pen(Hex("#0B0B0B"), 4.4)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round
                    };

                    dc.DrawGeometry(null, pen, Curve(new Point(16, 24), new Point(33, 17), new Point(50, 26)));

                    pen = new Pen(Hex("#0B0B0B"), 3.8)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round
                    };

                    dc.DrawGeometry(null, pen, Curve(new Point(18, 34), new Point(33, 28), new Point(47, 35)));

                    pen = new Pen(Hex("#0B0B0B"), 3.2)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round
                    };

                    dc.DrawGeometry(null, pen, Curve(new Point(20, 43), new Point(32, 38.5), new Point(43, 44)));
                    break;
                }

                case "youtube":
                    dc.DrawRoundedRectangle(Hex("#FF0000"), null, new Rect(3, 12, 58, 40), 12, 12);
                    dc.DrawGeometry(white, null,
                        Polygon(new Point(26, 23), new Point(26, 41), new Point(42, 32)));
                    break;

                case "youtubemusic":
                    dc.DrawEllipse(Hex("#FF0000"), null, new Point(32, 32), 30, 30);
                    dc.DrawEllipse(null, new Pen(white, 2.6), new Point(32, 32), 19, 19);
                    dc.DrawGeometry(white, null,
                        Polygon(new Point(28, 24), new Point(28, 40), new Point(41.5, 32)));
                    break;

                case "soundcloud":
                    dc.DrawRoundedRectangle(Hex("#FF5500"), null, new Rect(0, 0, 64, 64), 14, 14);

                    // Облако и три столбика слева.
                    dc.DrawRoundedRectangle(white, null, new Rect(26, 33, 30, 13), 6.5, 6.5);
                    dc.DrawEllipse(white, null, new Point(38, 31), 9, 9);
                    dc.DrawEllipse(white, null, new Point(47, 34), 7, 7);

                    dc.DrawRoundedRectangle(white, null, new Rect(10, 34, 3, 12), 1.5, 1.5);
                    dc.DrawRoundedRectangle(white, null, new Rect(15, 29, 3, 17), 1.5, 1.5);
                    dc.DrawRoundedRectangle(white, null, new Rect(20, 32, 3, 14), 1.5, 1.5);
                    break;

                case "deezer":
                {
                    dc.DrawRoundedRectangle(Hex("#121216"), null, new Rect(0, 0, 64, 64), 14, 14);

                    string[] colors = { "#40AB5D", "#A8C93A", "#FFD000", "#F77E1D", "#E5266B" };
                    double[] heights = { 8, 14, 20, 26, 32 };

                    for (int i = 0; i < colors.Length; i++)
                    {
                        dc.DrawRoundedRectangle(Hex(colors[i]), null,
                            new Rect(9 + i * 9.5, 50 - heights[i], 7.5, heights[i]), 1.5, 1.5);
                    }

                    break;
                }

                case "applemusic":
                {
                    var gradient = new LinearGradientBrush(
                        Color.FromRgb(0xFB, 0x5C, 0x74), Color.FromRgb(0xFA, 0x23, 0x3B), 90);

                    dc.DrawRoundedRectangle(gradient, null, new Rect(0, 0, 64, 64), 14, 14);

                    dc.DrawEllipse(white, null, new Point(24, 44), 6.5, 5);
                    dc.DrawEllipse(white, null, new Point(41, 41), 6.5, 5);
                    dc.DrawRectangle(white, null, new Rect(28.5, 19, 3, 25));
                    dc.DrawRectangle(white, null, new Rect(45.5, 16, 3, 25));
                    dc.DrawGeometry(white, null,
                        Polygon(new Point(28.5, 19), new Point(48.5, 14.5), new Point(48.5, 21), new Point(31.5, 25)));
                    break;
                }

                case "tidal":
                {
                    dc.DrawRoundedRectangle(Hex("#0A0A0A"), null, new Rect(0, 0, 64, 64), 14, 14);

                    void Diamond(double x, double y) => dc.DrawGeometry(white, null,
                        Polygon(new Point(x, y - 8), new Point(x + 8, y), new Point(x, y + 8), new Point(x - 8, y)));

                    Diamond(32, 18);
                    Diamond(16, 34);
                    Diamond(32, 34);
                    Diamond(48, 34);
                    Diamond(32, 50);
                    break;
                }

                case "yandexmusic":
                    dc.DrawEllipse(Hex("#FFCC00"), null, new Point(32, 32), 30, 30);
                    dc.DrawGeometry(Brushes.Black, null,
                        Polygon(new Point(26, 21), new Point(26, 43), new Point(45, 32)));
                    break;

                case "vkmusic":
                {
                    dc.DrawRoundedRectangle(Hex("#0077FF"), null, new Rect(0, 0, 64, 64), 14, 14);

                    var text = new FormattedText(
                        "VK", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                        26, white, 1.0);

                    dc.DrawText(text, new Point((64 - text.Width) / 2, (64 - text.Height) / 2));
                    break;
                }

                default:
                {
                    var color = (Color)ColorConverter.ConvertFromString(service.Color);

                    dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 64, 64), 16, 16);

                    var text = new FormattedText(
                        service.Initial, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                        34, service.DarkText ? Brushes.Black : Brushes.White, 1.0);

                    dc.DrawText(text, new Point((64 - text.Width) / 2, (64 - text.Height) / 2));
                    break;
                }
            }
        }

        // ---------- WinAPI ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_LARGEICON = 0x0;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(
            string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        private static BitmapSource? IconOfFile(string path)
        {
            var info = new SHFILEINFO();

            try
            {
                SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
                    SHGFI_ICON | SHGFI_LARGEICON);

                if (info.hIcon == IntPtr.Zero)
                    return null;

                var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

                bitmap.Freeze();

                return bitmap;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioSources] IconOfFile: {ex}");
                return null;
            }
            finally
            {
                if (info.hIcon != IntPtr.Zero)
                    DestroyIcon(info.hIcon);
            }
        }

        // ----- Процесс по идентификатору приложения, который окно назначило себе само -----

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey
        {
            public Guid FormatId;
            public uint PropertyId;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
            [PreserveSig] int Commit();
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(
            IntPtr window,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);

        private const ushort VT_LPWSTR = 31;

        // System.AppUserModel.ID
        private static PropertyKey AppUserModelIdKey => new()
        {
            FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            PropertyId = 5
        };

        private static string? AppIdOfWindow(IntPtr window)
        {
            Guid iid = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
            IPropertyStore? store = null;

            try
            {
                if (SHGetPropertyStoreForWindow(window, ref iid, out store) != 0 || store == null)
                    return null;

                PropertyKey key = AppUserModelIdKey;

                if (store.GetValue(ref key, out PropVariant value) != 0)
                    return null;

                try
                {
                    return value.Type == VT_LPWSTR && value.Pointer != IntPtr.Zero
                        ? Marshal.PtrToStringUni(value.Pointer)
                        : null;
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                if (store != null)
                    Marshal.ReleaseComObject(store);
            }
        }

        // Путь к exe приложения, чьё окно назначило себе этот идентификатор.
        private static string? PathOfProcessByAppId(string appId)
        {
            string? result = null;

            EnumWindows((handle, _) =>
            {
                try
                {
                    string? windowAppId = AppIdOfWindow(handle);

                    if (windowAppId == null ||
                        !string.Equals(windowAppId, appId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    GetWindowThreadProcessId(handle, out uint processId);

                    using var process = Process.GetProcessById((int)processId);

                    string? path = process.MainModule?.FileName;

                    if (!string.IsNullOrEmpty(path))
                    {
                        result = path;
                        return false;
                    }
                }
                catch
                {
                    // Окно или процесс недоступны: идём дальше.
                }

                return true;
            }, IntPtr.Zero);

            return result;
        }

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        // Видимые окна верхнего уровня: имя процесса и заголовок.
        private List<WindowInfo> EnumerateWindows()
        {
            var windows = new List<WindowInfo>();

            EnumWindows((handle, _) =>
            {
                try
                {
                    if (!IsWindowVisible(handle))
                        return true;

                    int length = GetWindowTextLength(handle);

                    if (length <= 0)
                        return true;

                    var text = new StringBuilder(length + 1);
                    GetWindowText(handle, text, text.Capacity);

                    GetWindowThreadProcessId(handle, out uint processId);

                    if (!processNames.TryGetValue((int)processId, out string? name))
                    {
                        try
                        {
                            using var process = Process.GetProcessById((int)processId);
                            name = process.ProcessName;
                        }
                        catch
                        {
                            name = "";
                        }

                        processNames[(int)processId] = name;
                    }

                    windows.Add(new WindowInfo(handle, name.ToLowerInvariant(), text.ToString()));
                }
                catch
                {
                    // Пропускаем окно, которое не удалось прочитать.
                }

                return true;
            }, IntPtr.Zero);

            // Идентификаторы процессов переиспользуются: кэш не должен жить вечно.
            if (processNames.Count > 512)
                processNames.Clear();

            return windows;
        }
    }
}
