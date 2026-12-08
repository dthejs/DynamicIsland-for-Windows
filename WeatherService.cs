using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicIsland
{
    internal enum WeatherStatus
    {
        Ok,
        EmptyCity,
        NotFound,
        NetworkError
    }

    internal readonly record struct WeatherNow(double Temperature, int Code, bool IsDay);

    internal sealed class WeatherHour
    {
        // Время в UTC, как отдаёт MET Norway (например, 2026-12-03T12:00:00Z).
        public string Time { get; set; } = "";
        public double Temperature { get; set; }

        // Код в нумерации WMO. Символы MET Norway переводятся в него при загрузке,
        // чтобы выбор значка в MainWindow.Idle.cs не пришлось менять.
        public int Code { get; set; }
        public bool IsDay { get; set; }
    }

    internal sealed class WeatherCache
    {
        // Откуда взяты данные. Файл от другого источника (старый Open-Meteo) отбрасывается.
        public string Provider { get; set; } = "";

        public string Query { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }

        // Локальная дата компьютера, когда прогноз был скачан (yyyy-MM-dd).
        public string FetchedOn { get; set; } = "";

        public List<WeatherHour> Hours { get; set; } = new();
    }

    /// <summary>
    /// Прогноз MET Norway (Locationforecast 2.0) на 3 дня (включая сегодняшний).
    /// Координаты города определяются через Nominatim (OpenStreetMap), потому что
    /// у MET Norway своего геокодера нет. Прогноз хранится на диске ровно 3 дня,
    /// после чего файл удаляется и прогноз скачивается заново.
    /// Используется только из UI-потока.
    /// </summary>
    internal sealed class WeatherService
    {
        private const int KeepDays = 3;
        private const string ProviderId = "met.no";

        // MET Norway и Nominatim требуют User-Agent, по которому можно найти автора.
        private const string UserAgent =
            "DynamicIsland/1.0 (+https://github.com/dthejs/DynamicIsland-for-Windows)";

        private static readonly HttpClient Http = CreateClient();

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DynamicIsland",
            "weather.json");

        private readonly record struct GeoPlace(double Latitude, double Longitude, string DisplayName);

        private WeatherCache? cache;

        private static HttpClient CreateClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(10)
            };

            client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

            return client;
        }

        public WeatherService()
        {
            try
            {
                if (File.Exists(FilePath))
                    cache = JsonSerializer.Deserialize<WeatherCache>(File.ReadAllText(FilePath));

                // Файл, сохранённый другим источником, использовать нельзя: другой формат времени.
                if (cache != null && cache.Provider != ProviderId)
                    Delete();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Weather] Load: {ex}");
                cache = null;
            }
        }

        public string? CityDisplayName => cache?.DisplayName;

        /// <summary>Полностью стирает сохранённый прогноз (память и файл).</summary>
        public void Clear() => Delete();

        /// <summary>Стирает прогноз, если он сохранён для другого города.</summary>
        public void ClearIfOtherCity(string city)
        {
            if (cache != null && !SameCity(cache.Query, city))
                Delete();
        }

        private static bool SameCity(string a, string b) =>
            string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>Есть ли неустаревший прогноз для этого города. Просроченный стирается.</summary>
        public bool HasValidForecast(string city)
        {
            PurgeIfExpired();

            return cache != null && SameCity(cache.Query, city);
        }

        private void PurgeIfExpired()
        {
            if (cache == null)
                return;

            bool valid =
                DateTime.TryParseExact(
                    cache.FetchedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime fetched) &&
                DateTime.Today >= fetched &&
                DateTime.Today < fetched.AddDays(KeepDays);

            if (!valid)
                Delete();
        }

        private void Delete()
        {
            cache = null;

            try
            {
                if (File.Exists(FilePath))
                    File.Delete(FilePath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Weather] Delete: {ex}");
            }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(cache));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Weather] Save: {ex}");
            }
        }

        // ---------- Геокодирование (Nominatim) ----------

        // Сначала ищем именно населённый пункт, чтобы «Москва» не оказалась улицей.
        // Если не нашли, повторяем поиск без ограничения. Nominatim разрешает
        // не больше одного запроса в секунду, поэтому между попытками пауза.
        private static async Task<GeoPlace?> GeocodeAsync(string city)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(1100);

                string url =
                    "https://nominatim.openstreetmap.org/search?q=" + Uri.EscapeDataString(city) +
                    "&format=jsonv2&limit=1&addressdetails=1&accept-language=ru" +
                    (attempt == 0 ? "&featuretype=settlement" : "");

                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                var root = doc.RootElement;

                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                    continue;

                var place = root[0];

                double latitude = double.Parse(
                    place.GetProperty("lat").GetString()!, CultureInfo.InvariantCulture);

                double longitude = double.Parse(
                    place.GetProperty("lon").GetString()!, CultureInfo.InvariantCulture);

                string name = place.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(name))
                    name = city;

                string? country = null;

                if (place.TryGetProperty("address", out var address) &&
                    address.TryGetProperty("country", out var c))
                {
                    country = c.GetString();
                }

                return new GeoPlace(
                    latitude,
                    longitude,
                    string.IsNullOrWhiteSpace(country) ? name : $"{name}, {country}");
            }

            return null;
        }

        // ---------- Прогноз (MET Norway) ----------

        /// <summary>Находит город и скачивает прогноз на 3 дня.</summary>
        public async Task<WeatherStatus> RefreshAsync(string city)
        {
            city = city.Trim();

            if (city.Length == 0)
            {
                Delete();
                return WeatherStatus.EmptyCity;
            }

            // Прогноз другого города больше не нужен.
            if (cache != null && !SameCity(cache.Query, city))
                Delete();

            try
            {
                GeoPlace? found = await GeocodeAsync(city);

                if (found == null)
                    return WeatherStatus.NotFound;

                GeoPlace place = found.Value;

                // MET Norway просит не больше 4 знаков после запятой.
                string forecastUrl = string.Create(
                    CultureInfo.InvariantCulture,
                    $"https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={place.Latitude:F4}&lon={place.Longitude:F4}");

                using var forecast = JsonDocument.Parse(await Http.GetStringAsync(forecastUrl));

                var series = forecast.RootElement
                    .GetProperty("properties")
                    .GetProperty("timeseries");

                DateTime limit = DateTime.UtcNow.AddDays(KeepDays);
                var hours = new List<WeatherHour>();

                foreach (var item in series.EnumerateArray())
                {
                    string time = item.GetProperty("time").GetString() ?? "";

                    if (!TryParseUtc(time, out DateTime utc))
                        continue;

                    if (utc > limit)
                        break;

                    var data = item.GetProperty("data");

                    if (!data.GetProperty("instant").GetProperty("details")
                            .TryGetProperty("air_temperature", out var temp) ||
                        temp.ValueKind != JsonValueKind.Number)
                        continue;

                    // Ближайшие часы идут с шагом в час, дальше — по 6 часов.
                    string symbol =
                        ReadSymbol(data, "next_1_hours") ??
                        ReadSymbol(data, "next_6_hours") ??
                        ReadSymbol(data, "next_12_hours") ??
                        "";

                    var (code, isDay) = ParseSymbol(symbol);

                    hours.Add(new WeatherHour
                    {
                        Time = time,
                        Temperature = temp.GetDouble(),
                        Code = code,
                        IsDay = isDay
                    });
                }

                if (hours.Count == 0)
                    return WeatherStatus.NetworkError;

                cache = new WeatherCache
                {
                    Provider = ProviderId,
                    Query = city,
                    DisplayName = place.DisplayName,
                    Latitude = place.Latitude,
                    Longitude = place.Longitude,
                    FetchedOn = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Hours = hours
                };

                Save();

                return WeatherStatus.Ok;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Weather] Refresh: {ex}");
                return WeatherStatus.NetworkError;
            }
        }

        private static string? ReadSymbol(JsonElement data, string period)
        {
            if (data.TryGetProperty(period, out var block) &&
                block.TryGetProperty("summary", out var summary) &&
                summary.TryGetProperty("symbol_code", out var code))
            {
                return code.GetString();
            }

            return null;
        }

        private static bool TryParseUtc(string text, out DateTime utc) =>
            DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out utc);

        /// <summary>
        /// Переводит symbol_code MET Norway (clearsky_day, lightrainshowers_night, ...)
        /// в код WMO и признак дня. Для всего, кроме ясного и переменной облачности,
        /// суффикса day/night нет, и это не важно: значок у них один.
        /// </summary>
        private static (int Code, bool IsDay) ParseSymbol(string symbol)
        {
            bool isDay = !symbol.EndsWith("_night", StringComparison.Ordinal);

            int underscore = symbol.IndexOf('_');
            string name = underscore >= 0 ? symbol[..underscore] : symbol;

            int code = name switch
            {
                "clearsky" => 0,
                "fair" => 1,
                "partlycloudy" => 2,
                "cloudy" => 3,
                "fog" => 45,
                _ when name.Contains("thunder") => 95,
                _ when name.Contains("snow") => 73,
                _ when name.Contains("sleet") => 67,
                _ when name.Contains("lightrain") => 51,
                _ when name.Contains("rain") => 63,
                _ => 3
            };

            return (code, isDay);
        }

        /// <summary>Погода на текущий час в выбранном городе (по сохранённому прогнозу).</summary>
        public bool TryGetNow(string city, out WeatherNow now)
        {
            now = default;

            if (cache == null || cache.Hours.Count == 0 || !SameCity(cache.Query, city))
                return false;

            DateTime utcNow = DateTime.UtcNow;
            var target = new DateTime(
                utcNow.Year, utcNow.Month, utcNow.Day, utcNow.Hour, 0, 0, DateTimeKind.Utc);

            WeatherHour? best = null;
            double bestDiff = double.MaxValue;

            foreach (var hour in cache.Hours)
            {
                if (!TryParseUtc(hour.Time, out DateTime time))
                    continue;

                double diff = Math.Abs((time - target).TotalMinutes);

                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = hour;
                }
            }

            if (best == null)
                return false;

            now = new WeatherNow(best.Temperature, best.Code, best.IsDay);
            return true;
        }
    }
}
