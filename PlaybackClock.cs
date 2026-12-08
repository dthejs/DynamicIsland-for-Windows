using System;
using System.Diagnostics;

namespace DynamicIsland
{
    /// <summary>
    /// Единое место, где хранится локальная оценка позиции воспроизведения.
    /// Вся работа с секундомером идёт только через этот класс, поэтому
    /// повторный Start/Restart из разных обработчиков больше не сбрасывает
    /// прошедшее время и не вызывает скачков.
    /// Класс используется только из UI-потока.
    /// </summary>
    internal sealed class PlaybackClock
    {
        private readonly Stopwatch stopwatch = new();
        private TimeSpan basePosition = TimeSpan.Zero;

        public TimeSpan Duration { get; set; } = TimeSpan.Zero;

        public bool IsRunning => stopwatch.IsRunning;

        /// <summary>Текущая оценка позиции (с учётом ограничений 0..Duration).</summary>
        public TimeSpan Position
        {
            get
            {
                TimeSpan position = basePosition;

                if (stopwatch.IsRunning)
                    position += stopwatch.Elapsed;

                if (Duration > TimeSpan.Zero && position > Duration)
                    position = Duration;

                if (position < TimeSpan.Zero)
                    position = TimeSpan.Zero;

                return position;
            }
        }

        /// <summary>Устанавливает позицию и сразу задаёт, идут ли часы.</summary>
        public void SetPosition(TimeSpan position, bool running)
        {
            if (position < TimeSpan.Zero)
                position = TimeSpan.Zero;

            basePosition = position;
            stopwatch.Reset();

            if (running)
                stopwatch.Start();
        }

        /// <summary>
        /// Запускает или останавливает часы, не теряя накопленное время.
        /// Повторный вызов с тем же значением ничего не делает.
        /// </summary>
        public void SetRunning(bool running)
        {
            if (running == stopwatch.IsRunning)
                return;

            if (running)
            {
                stopwatch.Restart();
            }
            else
            {
                basePosition = Position;
                stopwatch.Reset();
            }
        }
    }
}
