using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Stremio.Core.Addons;
using Stremio.Core.Api;
using Stremio.Core.Settings;

namespace Xamlio.Services
{
    // App-wide singletons. Small enough that a DI container isn't worth it.
    public static class AppServices
    {
        private static Task _loadTask;
        private static readonly ConcurrentDictionary<int, Task<List<string>>>
            TmdbEpisodeCatalogs =
                new ConcurrentDictionary<int, Task<List<string>>>();
        private static readonly ConcurrentDictionary<string, string>
            TmdbEpisodeThumbnailCache =
                new ConcurrentDictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);

        static AppServices()
        {
            StremioApi.LogWriter = AppLog.WriteLine;
            Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Xamlio/1.0");
            Settings = new AppSettings(new LocalSettingsStore());
            Api = new StremioApi(Http);
            Addons = new AddonManager(new AddonClient(Http), Api, Settings);
            Motd = new MotdService(Http);
        }

        public static HttpClient Http { get; }
        public static AppSettings Settings { get; }
        public static StremioApi Api { get; }
        public static AddonManager Addons { get; }
        public static MotdService Motd { get; }

        public static async Task<List<string>> GetTmdbBackgroundsAsync(
            string imdbId, string fallback)
        {
            var backgrounds = new List<string>();
            var apiKey = Settings.TmdbApiKey;
            if (string.IsNullOrWhiteSpace(apiKey) ||
                string.IsNullOrWhiteSpace(imdbId))
            {
                if (!string.IsNullOrWhiteSpace(fallback))
                    backgrounds.Add(fallback);
                return backgrounds;
            }

            try
            {
                var findUrl = "https://api.themoviedb.org/3/find/" +
                    Uri.EscapeDataString(imdbId) +
                    "?api_key=" + Uri.EscapeDataString(apiKey) +
                    "&external_source=imdb_id&language=en-US";
                var findJson = JObject.Parse(await Http.GetStringAsync(findUrl));
                var movie = (findJson["movie_results"] as JArray)?.FirstOrDefault();
                var tv = (findJson["tv_results"] as JArray)?.FirstOrDefault();
                var result = movie ?? tv;
                var mediaType = movie != null ? "movie" : "tv";
                var tmdbId = result?["id"]?.Value<int?>();

                if (tmdbId.HasValue)
                {
                    var imagesUrl = "https://api.themoviedb.org/3/" +
                        mediaType + "/" + tmdbId.Value + "/images?api_key=" +
                        Uri.EscapeDataString(apiKey);
                    var imagesJson = JObject.Parse(await Http.GetStringAsync(imagesUrl));
                    var backdrops = imagesJson["backdrops"] as JArray;
                    if (backdrops != null)
                    {
                        backgrounds.AddRange(backdrops
                            .OrderByDescending(item =>
                                (item["width"]?.Value<long>() ?? 0) *
                                (item["height"]?.Value<long>() ?? 0))
                            .Select(item => item["file_path"]?.Value<string>())
                            .Where(path => !string.IsNullOrWhiteSpace(path))
                            .Select(path => "https://image.tmdb.org/t/p/original" + path)
                            .Take(12));
                    }
                }

                if (backgrounds.Count == 0 && !string.IsNullOrWhiteSpace(fallback))
                    backgrounds.Add(fallback);
                return backgrounds;
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("TMDB background lookup failed: " + ex.Message);
                if (!string.IsNullOrWhiteSpace(fallback))
                    backgrounds.Add(fallback);
                return backgrounds;
            }
        }

        public static async Task<string> GetTmdbEpisodeThumbnailAsync(
            string imdbId,
            int? season,
            int? episode,
            int? overallEpisodeNumber = null)
        {
            var apiKey = Settings.TmdbApiKey;
            if (string.IsNullOrWhiteSpace(apiKey) ||
                string.IsNullOrWhiteSpace(imdbId) ||
                !season.HasValue ||
                !episode.HasValue)
            {
                return null;
            }

            try
            {
                var findUrl = "https://api.themoviedb.org/3/find/" +
                    Uri.EscapeDataString(imdbId) +
                    "?api_key=" + Uri.EscapeDataString(apiKey) +
                    "&external_source=imdb_id&language=en-US";
                var findJson = JObject.Parse(await Http.GetStringAsync(findUrl));
                var tv = (findJson["tv_results"] as JArray)?.FirstOrDefault();
                var tmdbId = tv?["id"]?.Value<int?>();
                if (!tmdbId.HasValue)
                    return null;

                var episodeUrl = "https://api.themoviedb.org/3/tv/" +
                    tmdbId.Value + "/season/" + season.Value + "/episode/" +
                    episode.Value + "?api_key=" + Uri.EscapeDataString(apiKey) +
                    "&language=en-US";
                try
                {
                    var episodeJson = JObject.Parse(
                        await Http.GetStringAsync(episodeUrl));
                    var stillPath = episodeJson["still_path"]?.Value<string>();
                    if (!string.IsNullOrWhiteSpace(stillPath))
                    {
                        var thumbnailUrl =
                            "https://image.tmdb.org/t/p/w780" + stillPath;
                        CacheTmdbEpisodeThumbnail(
                            imdbId,
                            overallEpisodeNumber,
                            thumbnailUrl);
                        return thumbnailUrl;
                    }

                    AppLog.WriteLine(
                        "TMDB episode has no image; trying overall episode " +
                        "catalog, imdbId=" + imdbId +
                        ", season=" + season.Value +
                        ", episode=" + episode.Value +
                        ", overallEpisode=" +
                        (overallEpisodeNumber?.ToString() ?? ""));
                }
                catch (Exception)
                {
                    AppLog.WriteLine(
                        "TMDB episode request failed; trying overall episode " +
                        "catalog, imdbId=" + imdbId +
                        ", season=" + season.Value +
                        ", episode=" + episode.Value +
                        ", overallEpisode=" +
                        (overallEpisodeNumber?.ToString() ?? ""));
                }

                if (!overallEpisodeNumber.HasValue ||
                    overallEpisodeNumber.Value < 1)
                {
                    return null;
                }

                var catalog = await GetTmdbEpisodeCatalogAsync(
                    tmdbId.Value,
                    apiKey);
                if (overallEpisodeNumber.Value > catalog.Count)
                    return null;

                var fallbackStillPath = catalog[
                    overallEpisodeNumber.Value - 1];
                if (string.IsNullOrWhiteSpace(fallbackStillPath))
                    return null;

                AppLog.WriteLine(
                    "TMDB overall episode fallback selected, imdbId=" +
                    imdbId + ", requestedSeason=" + season.Value +
                    ", requestedEpisode=" + episode.Value +
                    ", overallEpisode=" + overallEpisodeNumber.Value);
                var fallbackUrl =
                    "https://image.tmdb.org/t/p/w780" + fallbackStillPath;
                CacheTmdbEpisodeThumbnail(
                    imdbId,
                    overallEpisodeNumber,
                    fallbackUrl);
                return fallbackUrl;
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "TMDB episode thumbnail lookup failed: " + ex.Message);
                return null;
            }
        }

        public static string GetCachedTmdbEpisodeThumbnail(
            string imdbId,
            int? overallEpisodeNumber)
        {
            if (string.IsNullOrWhiteSpace(imdbId) ||
                !overallEpisodeNumber.HasValue ||
                overallEpisodeNumber.Value < 1)
            {
                return null;
            }

            TmdbEpisodeThumbnailCache.TryGetValue(
                BuildTmdbEpisodeCacheKey(imdbId, overallEpisodeNumber.Value),
                out var thumbnailUrl);
            return thumbnailUrl;
        }

        private static void CacheTmdbEpisodeThumbnail(
            string imdbId,
            int? overallEpisodeNumber,
            string thumbnailUrl)
        {
            if (string.IsNullOrWhiteSpace(thumbnailUrl) ||
                !overallEpisodeNumber.HasValue ||
                overallEpisodeNumber.Value < 1)
            {
                return;
            }

            TmdbEpisodeThumbnailCache[
                BuildTmdbEpisodeCacheKey(
                    imdbId,
                    overallEpisodeNumber.Value)] = thumbnailUrl;
        }

        private static string BuildTmdbEpisodeCacheKey(
            string imdbId,
            int overallEpisodeNumber)
        {
            return imdbId + ":" + overallEpisodeNumber;
        }

        private static Task<List<string>> GetTmdbEpisodeCatalogAsync(
            int tmdbId,
            string apiKey)
        {
            return TmdbEpisodeCatalogs.GetOrAdd(
                tmdbId,
                _ => LoadTmdbEpisodeCatalogAsync(tmdbId, apiKey));
        }

        private static async Task<List<string>> LoadTmdbEpisodeCatalogAsync(
            int tmdbId,
            string apiKey)
        {
            var stillPaths = new List<string>();
            var detailsUrl = "https://api.themoviedb.org/3/tv/" +
                tmdbId + "?api_key=" + Uri.EscapeDataString(apiKey) +
                "&language=en-US";
            var detailsJson = JObject.Parse(await Http.GetStringAsync(detailsUrl));
            var seasons = detailsJson["seasons"] as JArray;
            if (seasons == null)
                return stillPaths;

            var seasonNumbers = seasons
                .Select(item => item["season_number"]?.Value<int?>())
                .Where(number => number.HasValue)
                .Select(number => number.Value)
                .OrderBy(number => number == 0 ? int.MaxValue : number)
                .ToList();

            foreach (var seasonNumber in seasonNumbers)
            {
                var seasonUrl = "https://api.themoviedb.org/3/tv/" +
                    tmdbId + "/season/" + seasonNumber +
                    "?api_key=" + Uri.EscapeDataString(apiKey) +
                    "&language=en-US";
                JObject seasonJson;
                try
                {
                    seasonJson = JObject.Parse(
                        await Http.GetStringAsync(seasonUrl));
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine(
                        "TMDB season catalog request failed, tmdbId=" +
                        tmdbId + ", season=" + seasonNumber +
                        ": " + ex.Message);
                    continue;
                }
                var episodes = seasonJson["episodes"] as JArray;
                if (episodes == null)
                    continue;

                stillPaths.AddRange(episodes
                    .OrderBy(item => item["episode_number"]?.Value<int>() ?? 0)
                    .Select(item => item["still_path"]?.Value<string>()));
            }

            AppLog.WriteLine(
                "TMDB episode catalog loaded, tmdbId=" + tmdbId +
                ", episodeCount=" + stillPaths.Count);
            return stillPaths;
        }

        // Loads addons once; pages await this before querying.
        public static Task EnsureAddonsLoadedAsync()
        {
            if (_loadTask == null || _loadTask.IsFaulted)
                _loadTask = Addons.LoadAsync();
            return _loadTask;
        }

        // Call after login/logout or adding an addon.
        public static Task ReloadAddonsAsync()
        {
            _loadTask = Addons.LoadAsync();
            return _loadTask;
        }
    }
}
