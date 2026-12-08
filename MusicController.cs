using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DynamicIsland
{
    /// <summary>Что известно о медиасессии: приложение, играет ли оно и текущий трек.</summary>
    public readonly record struct SessionSnapshot(string AppId, bool IsPlaying, string Title, string Artist);

    public sealed class MusicController : IDisposable
    {
        private readonly object sync = new();

        private GlobalSystemMediaTransportControlsSessionManager? manager;
        private Task? initializationTask;
        private bool disposed;

        private readonly HashSet<GlobalSystemMediaTransportControlsSession>
            subscribedSessions = new();

        /// <summary>Изменились метаданные трека или список сессий.</summary>
        public event EventHandler? MediaPropertiesChanged;

        /// <summary>Изменилось состояние воспроизведения (play/pause и т.п.).</summary>
        public event EventHandler? PlaybackStateChanged;

        // Повторный вызов безопасен: вторая подписка на SessionsChanged не создаётся.
        public async Task InitializeAsync()
        {
            Task task;

            lock (sync)
            {
                if (disposed)
                    throw new ObjectDisposedException(nameof(MusicController));

                initializationTask ??= InitializeCoreAsync();
                task = initializationTask;
            }

            try
            {
                await task;
            }
            catch
            {
                // Неудачную инициализацию можно повторить.
                lock (sync)
                {
                    if (ReferenceEquals(initializationTask, task))
                        initializationTask = null;
                }

                throw;
            }
        }

        private async Task InitializeCoreAsync()
        {
            var newManager =
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();

            lock (sync)
            {
                if (disposed)
                    return;

                manager = newManager;
                manager.SessionsChanged += Manager_SessionsChanged;
            }

            RefreshSubscriptions();
        }

        private void Manager_SessionsChanged(
            GlobalSystemMediaTransportControlsSessionManager sender,
            SessionsChangedEventArgs args)
        {
            RefreshSubscriptions();

            MediaPropertiesChanged?.Invoke(this, EventArgs.Empty);
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }

        // Подписывается на новые сессии и отписывается от исчезнувших.
        private void RefreshSubscriptions()
        {
            lock (sync)
            {
                if (manager == null || disposed)
                    return;

                List<GlobalSystemMediaTransportControlsSession> current;

                try
                {
                    current = manager.GetSessions().ToList();
                }
                catch (Exception ex)
                {
                    Log("GetSessions", ex);
                    return;
                }

                var removed = subscribedSessions
                    .Where(s => !current.Contains(s))
                    .ToList();

                foreach (var session in removed)
                {
                    Unsubscribe(session);
                    subscribedSessions.Remove(session);
                }

                foreach (var session in current)
                {
                    if (subscribedSessions.Add(session))
                    {
                        session.MediaPropertiesChanged +=
                            Session_MediaPropertiesChanged;

                        session.PlaybackInfoChanged +=
                            Session_PlaybackInfoChanged;
                    }
                }
            }
        }

        private void Unsubscribe(GlobalSystemMediaTransportControlsSession session)
        {
            try
            {
                session.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
                session.PlaybackInfoChanged -= Session_PlaybackInfoChanged;
            }
            catch (Exception ex)
            {
                Log("Unsubscribe", ex);
            }
        }

        private void Session_MediaPropertiesChanged(
            GlobalSystemMediaTransportControlsSession sender,
            MediaPropertiesChangedEventArgs args)
        {
            MediaPropertiesChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Session_PlaybackInfoChanged(
            GlobalSystemMediaTransportControlsSession sender,
            PlaybackInfoChangedEventArgs args)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }

        // Фильтр источников: получает идентификатор приложения (SourceAppUserModelId) сессии.
        // null — принимаются все источники. Сессии, не прошедшие фильтр, игнорируются полностью.
        private Func<string, bool>? sessionFilter;

        public void SetSessionFilter(Func<string, bool>? filter)
        {
            lock (sync)
            {
                sessionFilter = filter;
            }
        }

        private bool Accepts(GlobalSystemMediaTransportControlsSession session)
        {
            Func<string, bool>? filter;

            lock (sync)
            {
                filter = sessionFilter;
            }

            if (filter == null)
                return true;

            try
            {
                return filter(session.SourceAppUserModelId ?? "");
            }
            catch (Exception ex)
            {
                Log("Accepts", ex);
                return false;
            }
        }

        /// <summary>Все текущие сессии (без фильтра) с названием и исполнителем трека.</summary>
        public async Task<List<SessionSnapshot>> GetSessionSnapshotsAsync()
        {
            var result = new List<SessionSnapshot>();

            GlobalSystemMediaTransportControlsSessionManager? currentManager;

            lock (sync)
            {
                currentManager = manager;
            }

            if (currentManager == null)
                return result;

            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions;

            try
            {
                sessions = currentManager.GetSessions();
            }
            catch (Exception ex)
            {
                Log("GetSessionSnapshots", ex);
                return result;
            }

            foreach (var session in sessions)
            {
                try
                {
                    string appId = session.SourceAppUserModelId ?? "";

                    bool playing = session.GetPlaybackInfo()?.PlaybackStatus ==
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                    var properties = await session.TryGetMediaPropertiesAsync();

                    result.Add(new SessionSnapshot(
                        appId,
                        playing,
                        properties?.Title ?? "",
                        properties?.Artist ?? ""));
                }
                catch (Exception ex)
                {
                    Log("GetSessionSnapshots/session", ex);
                }
            }

            return result;
        }

        private GlobalSystemMediaTransportControlsSession? GetActiveSession()
        {
            GlobalSystemMediaTransportControlsSessionManager? currentManager;

            lock (sync)
            {
                currentManager = manager;
            }

            if (currentManager == null)
                return null;

            try
            {
                // Только сессии выбранного источника (если источник выбран).
                bool filtered;

                lock (sync)
                {
                    filtered = sessionFilter != null;
                }

                var sessions = currentManager.GetSessions().Where(Accepts).ToList();

                foreach (var session in sessions)
                {
                    try
                    {
                        // null у закрывающейся сессии: пропускаем её, а не ловим исключение.
                        var info = session.GetPlaybackInfo();

                        if (info?.PlaybackStatus ==
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            return session;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("GetPlaybackInfo", ex);
                    }
                }

                var current = currentManager.GetCurrentSession();

                if (!filtered)
                    return current;

                // Источник выбран: текущая сессия годится, только если это он.
                return current != null && Accepts(current)
                    ? current
                    : sessions.FirstOrDefault();
            }
            catch (Exception ex)
            {
                Log("GetActiveSession", ex);
                return null;
            }
        }

        public async Task<(
            string Title,
            string Artist,
            string SessionId,
            IRandomAccessStreamReference? Thumbnail
        )> GetCurrentTrackInfoAsync()
        {
            var session = GetActiveSession();

            if (session == null)
                return ("Ничего не играет", "", "", null);

            var properties = await session.TryGetMediaPropertiesAsync();

            // У только что закрытой сессии свойств может не быть.
            if (properties == null)
                return ("Ничего не играет", "", "", null);

            string title = string.IsNullOrWhiteSpace(properties.Title)
                ? "Неизвестный трек"
                : properties.Title;

            string artist = string.IsNullOrWhiteSpace(properties.Artist)
                ? "Неизвестный исполнитель"
                : properties.Artist;

            return (
                title,
                artist,
                session.SourceAppUserModelId,
                properties.Thumbnail
            );
        }

        public async Task<byte[]?> GetAlbumArtAsync(
            IRandomAccessStreamReference? thumbnail)
        {
            if (thumbnail == null)
                return null;

            try
            {
                using IRandomAccessStream stream =
                    await thumbnail.OpenReadAsync();

                using var memoryStream = new MemoryStream();

                await stream.AsStreamForRead().CopyToAsync(memoryStream);

                if (memoryStream.Length == 0)
                    return null;

                return memoryStream.ToArray();
            }
            catch (Exception ex)
            {
                Log("GetAlbumArt", ex);
                return null;
            }
        }

        // Возвращает позицию и длительность относительно начала Timeline.
        public (TimeSpan Position, TimeSpan Duration) GetProgress()
        {
            var session = GetActiveSession();

            if (session == null)
                return (TimeSpan.Zero, TimeSpan.Zero);

            try
            {
                var timeline = session.GetTimelineProperties();

                if (timeline == null)
                    return (TimeSpan.Zero, TimeSpan.Zero);

                TimeSpan duration = timeline.EndTime - timeline.StartTime;
                TimeSpan position = timeline.Position - timeline.StartTime;

                if (duration < TimeSpan.Zero)
                    duration = TimeSpan.Zero;

                if (position < TimeSpan.Zero)
                    position = TimeSpan.Zero;

                if (position > duration)
                    position = duration;

                return (position, duration);
            }
            catch (Exception ex)
            {
                Log("GetProgress", ex);
                return (TimeSpan.Zero, TimeSpan.Zero);
            }
        }

        // Выполняет команду и возвращает true, только если Windows её приняла.
        private async Task<bool> RunCommandAsync(
            Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command,
            string name)
        {
            var session = GetActiveSession();

            if (session == null)
                return false;

            try
            {
                bool accepted = await command(session);

                if (!accepted)
                    Debug.WriteLine($"[MusicController] Команда {name} отклонена.");

                return accepted;
            }
            catch (Exception ex)
            {
                Log(name, ex);
                return false;
            }
        }

        // position — позиция относительно начала трека. К ней добавляется
        // StartTime Timeline, чтобы перемотка не смещалась.
        public Task<bool> SeekAsync(TimeSpan position)
        {
            if (position < TimeSpan.Zero)
                position = TimeSpan.Zero;

            return RunCommandAsync(async session =>
            {
                var timeline = session.GetTimelineProperties();

                if (timeline == null)
                    return false;

                return await session.TryChangePlaybackPositionAsync(
                    (timeline.StartTime + position).Ticks);
            }, "Seek");
        }

        public Task<bool> TogglePlayPauseAsync() =>
            RunCommandAsync(
                async session => await session.TryTogglePlayPauseAsync(),
                "TogglePlayPause");

        public Task<bool> NextAsync() =>
            RunCommandAsync(
                async session => await session.TrySkipNextAsync(),
                "SkipNext");

        public Task<bool> PreviousAsync() =>
            RunCommandAsync(
                async session => await session.TrySkipPreviousAsync(),
                "SkipPrevious");

        public Task<bool> IsPlayingAsync()
        {
            var session = GetActiveSession();

            if (session == null)
                return Task.FromResult(false);

            try
            {
                // GetPlaybackInfo может вернуть null, если сессия закрывается.
                var info = session.GetPlaybackInfo();

                return Task.FromResult(
                    info?.PlaybackStatus ==
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                );
            }
            catch (Exception ex)
            {
                Log("IsPlaying", ex);
                return Task.FromResult(false);
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed)
                    return;

                disposed = true;

                if (manager != null)
                {
                    try
                    {
                        manager.SessionsChanged -= Manager_SessionsChanged;
                    }
                    catch (Exception ex)
                    {
                        Log("Dispose", ex);
                    }
                }

                foreach (var session in subscribedSessions)
                    Unsubscribe(session);

                subscribedSessions.Clear();
                manager = null;
            }
        }

        private static void Log(string context, Exception ex)
        {
            Debug.WriteLine($"[MusicController] {context}: {ex}");
        }
    }
}
