using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Linq;
using System.Text.RegularExpressions;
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

        public static async Task<string> GetImdbTrailerUrlAsync(string imdbId)
        {
            if (string.IsNullOrWhiteSpace(imdbId) ||
                !imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // IMDb's video HTML no longer reliably contains playbackURLs.
            // Ask the caching GraphQL endpoint for the signed renditions
            // directly, as current Kodi integrations do.
            var directUrl = await GetImdbGraphQlTrailerUrlAsync(imdbId);
            if (!string.IsNullOrWhiteSpace(directUrl))
                return directUrl;

            const string endpoint = "https://graphql.prod.api.imdb.a2z.com/";
            const string query =
                "query TitleVideoGallerySubPage($const:ID!,$first:Int!," +
                "$filter:VideosQueryFilter,$sort:VideoSort){" +
                "title(id:$const){videoStrip(first:$first,filter:$filter,sort:$sort){" +
                "edges{node{id contentType{id} name{value} runtime{value}}}}}}";

            try
            {
                var request = new JObject
                {
                    ["operationName"] = "TitleVideoGallerySubPage",
                    ["query"] = query,
                    ["variables"] = new JObject
                    {
                        ["const"] = imdbId,
                        ["first"] = 50,
                        ["filter"] = new JObject
                        {
                            ["maturityLevel"] = "INCLUDE_MATURE",
                            ["nameConstraints"] = new JObject(),
                            ["titleConstraints"] = new JObject(),
                            ["types"] = new JArray("TRAILER")
                        },
                        ["sort"] = new JObject
                        {
                            ["by"] = "DATE",
                            ["order"] = "DESC"
                        }
                    }
                };

                using (var content = new StringContent(
                    request.ToString(),
                    System.Text.Encoding.UTF8,
                    "application/json"))
                using (var httpRequest = new HttpRequestMessage(
                    HttpMethod.Post,
                    endpoint))
                {
                    httpRequest.Content = content;
                    httpRequest.Headers.Accept.ParseAdd("application/json");
                    httpRequest.Headers.Referrer = new Uri("https://www.imdb.com/");
                    httpRequest.Headers.TryAddWithoutValidation(
                        "Origin",
                        "https://www.imdb.com");
                    httpRequest.Headers.TryAddWithoutValidation(
                        "x-imdb-client-name",
                        "imdb-web-next");
                    httpRequest.Headers.UserAgent.ParseAdd(
                        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
                        "AppleWebKit/537.36 (KHTML, like Gecko) " +
                        "Chrome/120.0.0.0 Safari/537.36");

                    using (var response = await Http.SendAsync(httpRequest))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            var rejection = await response.Content
                                .ReadAsStringAsync();
                            if (rejection.Length > 240)
                                rejection = rejection.Substring(0, 240);
                            AppLog.WriteLine(
                                "IMDb trailer lookup failed: HTTP " +
                                (int)response.StatusCode +
                                ", body=" + rejection.Replace("\r", " ")
                                    .Replace("\n", " "));
                            return null;
                        }

                        var json = JObject.Parse(await response.Content.ReadAsStringAsync());
                        var errors = json["errors"] as JArray;
                        if (errors != null && errors.Count > 0)
                        {
                            AppLog.WriteLine(
                                "IMDb trailer GraphQL error: " +
                                errors[0]["message"]?.Value<string>());
                        }

                        var node = (json["data"]?["title"]?["videoStrip"]?
                            ["edges"] as JArray)?.FirstOrDefault(item =>
                                string.Equals(
                                    item["node"]?["contentType"]?["id"]?.Value<string>(),
                                    "amzn1.imdb.video.contenttype.trailer",
                                    StringComparison.OrdinalIgnoreCase))?["node"];
                        var videoId = node?["id"]?.Value<string>();

                        if (string.IsNullOrWhiteSpace(videoId))
                        {
                            AppLog.WriteLine("IMDb trailer gallery returned no trailer");
                            return null;
                        }

                        AppLog.WriteLine(
                            "IMDb trailer gallery selected video=" + videoId);

                        return await GetImdbVideoMp4UrlAsync(videoId);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "IMDb trailer lookup exception: " + ex.Message);
                return null;
            }
        }

        public static async Task<string> GetTmdbTrailerYoutubeIdAsync(
            string imdbId)
        {
            var videoIds = await GetTmdbTrailerYoutubeIdsAsync(imdbId);
            return videoIds.FirstOrDefault();
        }

        public static async Task<IList<string>> GetTmdbTrailerYoutubeIdsAsync(
            string imdbId)
        {
            var empty = new List<string>();
            var apiKey = Settings.TmdbApiKey;
            if (string.IsNullOrWhiteSpace(apiKey) ||
                string.IsNullOrWhiteSpace(imdbId))
            {
                return empty;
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
                var title = mediaType == "movie"
                    ? result?["title"]?.Value<string>()
                    : result?["name"]?.Value<string>();
                var tmdbId = result?["id"]?.Value<int?>();
                if (!tmdbId.HasValue)
                {
                    AppLog.WriteLine(
                        "[TMDBTrailer] no TMDB title found, imdbId=" + imdbId);
                    return empty;
                }

                var videosUrl = "https://api.themoviedb.org/3/" +
                    mediaType + "/" + tmdbId.Value + "/videos?api_key=" +
                    Uri.EscapeDataString(apiKey) + "&language=en-US";
                var videosJson = JObject.Parse(
                    await Http.GetStringAsync(videosUrl));
                var videos = videosJson["results"] as JArray;
                if (videos == null)
                    return empty;

                var youtubeVideos = videos
                    .Where(item =>
                        string.Equals(
                            item["site"]?.Value<string>(),
                            "YouTube",
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(
                            item["key"]?.Value<string>()))
                    .ToList();

                var trailers = youtubeVideos
                    .Where(item => string.Equals(
                        item["type"]?.Value<string>(),
                        "Trailer",
                        StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(item =>
                        item["official"]?.Value<bool>() ?? false)
                    .ThenByDescending(item => IsOfficialTrailerName(item))
                    .ThenByDescending(item => VideoNameMatchesTitle(item, title))
                    .ToList();
                var teasers = youtubeVideos
                    .Where(item => string.Equals(
                        item["type"]?.Value<string>(),
                        "Teaser",
                        StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(item =>
                        item["official"]?.Value<bool>() ?? false)
                    .ThenByDescending(item => IsOfficialTrailerName(item))
                    .ThenByDescending(item => VideoNameMatchesTitle(item, title))
                    .ToList();
                var otherVideos = youtubeVideos
                    .Where(item => !string.Equals(
                            item["type"]?.Value<string>(),
                            "Trailer",
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(
                            item["type"]?.Value<string>(),
                            "Teaser",
                            StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var orderedVideos = trailers
                    .Concat(teasers)
                    .Concat(otherVideos)
                    .ToList();
                var youtubeIds = orderedVideos
                    .Select(item => item["key"]?.Value<string>())
                    .Where(key => !string.IsNullOrWhiteSpace(key))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var trailer = orderedVideos.FirstOrDefault();

                AppLog.WriteLine(
                    "[TMDBTrailer] lookup completed, imdbId=" + imdbId +
                    ", tmdbId=" + tmdbId.Value +
                    ", title=" + (title ?? "") +
                    ", selectedName=" +
                    (trailer?["name"]?.Value<string>() ?? "") +
                    ", selectedType=" +
                    (trailer?["type"]?.Value<string>() ?? "") +
                    ", official=" +
                    (trailer?["official"]?.Value<bool>() ?? false) +
                    ", candidates=" + youtubeIds.Count);
                return youtubeIds;
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[TMDBTrailer] lookup failed, imdbId=" + imdbId +
                    ", exception=" + ex.GetType().Name + ": " + ex.Message);
                return empty;
            }
        }

        private static bool IsOfficialTrailerName(JToken video)
        {
            var name = video?["name"]?.Value<string>();
            return !string.IsNullOrWhiteSpace(name) &&
                name.IndexOf("official", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool VideoNameMatchesTitle(JToken video, string title)
        {
            var name = video?["name"]?.Value<string>();
            return !string.IsNullOrWhiteSpace(name) &&
                !string.IsNullOrWhiteSpace(title) &&
                name.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static async Task<string> GetImdbGraphQlTrailerUrlAsync(
            string imdbId)
        {
            const string endpoint = "https://caching.graphql.imdb.com/";
            const string query =
                "query($id:ID!){title(id:$id){primaryVideos(first:1){" +
                "edges{node{id name{value}playbackURLs{" +
                "mimeType url videoDefinition}}}}}}";

            try
            {
                var request = new JObject
                {
                    ["query"] = query,
                    ["variables"] = new JObject { ["id"] = imdbId }
                };

                using (var content = new StringContent(
                    request.ToString(),
                    System.Text.Encoding.UTF8,
                    "application/json"))
                using (var httpRequest = new HttpRequestMessage(
                    HttpMethod.Post,
                    endpoint))
                {
                    httpRequest.Content = content;
                    httpRequest.Headers.Accept.ParseAdd("application/json");
                    httpRequest.Headers.TryAddWithoutValidation(
                        "x-imdb-client-name",
                        "imdb-web-next");
                    httpRequest.Headers.UserAgent.ParseAdd(
                        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
                        "AppleWebKit/537.36 (KHTML, like Gecko) " +
                        "Chrome/120.0.0.0 Safari/537.36");

                    using (var response = await Http.SendAsync(httpRequest))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            AppLog.WriteLine(
                                "IMDb direct playback query failed: HTTP " +
                                (int)response.StatusCode);
                            return null;
                        }

                        var json = JObject.Parse(
                            await response.Content.ReadAsStringAsync());
                        var node = json["data"]?["title"]?["primaryVideos"]?
                            ["edges"]?[0]?["node"];
                        var urls = node?["playbackURLs"] as JArray;
                        if (urls == null || urls.Count == 0)
                        {
                            AppLog.WriteLine(
                                "IMDb direct playback query returned no URLs, " +
                                "imdbId=" + imdbId);
                            return null;
                        }

                        var qualityOrder = new[]
                        {
                            "DEF_1080p",
                            "DEF_720p",
                            "DEF_480p",
                            "DEF_SD"
                        };

                        foreach (var quality in qualityOrder)
                        {
                            var match = urls.FirstOrDefault(item =>
                                string.Equals(
                                    item["mimeType"]?.Value<string>(),
                                    "video/mp4",
                                    StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(
                                    item["videoDefinition"]?.Value<string>(),
                                    quality,
                                    StringComparison.OrdinalIgnoreCase));
                            var url = match?["url"]?.Value<string>();
                            if (!string.IsNullOrWhiteSpace(url))
                            {
                                AppLog.WriteLine(
                                    "IMDb direct playback selected video=" +
                                    (node["id"]?.Value<string>() ?? "unknown") +
                                    ", quality=" + quality);
                                return url;
                            }
                        }

                        return urls
                            .Where(item => string.Equals(
                                item["mimeType"]?.Value<string>(),
                                "video/mp4",
                                StringComparison.OrdinalIgnoreCase))
                            .Select(item => item["url"]?.Value<string>())
                            .FirstOrDefault(url =>
                                !string.IsNullOrWhiteSpace(url));
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "IMDb direct playback query exception: " + ex.Message);
                return null;
            }
        }

        private static async Task<string> GetImdbVideoMp4UrlAsync(string videoId)
        {
            var pageUrl = "https://www.imdb.com/video/" +
                Uri.EscapeDataString(videoId) + "/";

            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, pageUrl))
                {
                    request.Headers.Referrer = new Uri("https://www.imdb.com/");
                    request.Headers.UserAgent.ParseAdd(
                        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
                        "AppleWebKit/537.36 (KHTML, like Gecko) " +
                        "Chrome/120.0.0.0 Safari/537.36");

                    using (var response = await Http.SendAsync(request))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            AppLog.WriteLine(
                                "IMDb video page failed: HTTP " +
                                (int)response.StatusCode);
                            return null;
                        }

                        var html = await response.Content.ReadAsStringAsync();
                        var marker = html.IndexOf(
                            "\"playbackURLs\":[",
                            StringComparison.Ordinal);
                        if (marker < 0)
                        {
                            AppLog.WriteLine(
                                "IMDb video page contained no playback URLs: " +
                                videoId);
                            return null;
                        }

                        var end = html.IndexOf(']', marker);
                        if (end < 0)
                            return null;

                        var playback = html.Substring(marker, end - marker + 1);
                        string fallback = null;
                        foreach (Match match in Regex.Matches(
                            playback,
                            "\\{[^{}]*\\}"))
                        {
                            var url = Regex.Match(
                                match.Value,
                                "\\\"url\\\"\\s*:\\s*\\\"(?<url>[^\\\"]+)\\\"");
                            if (!url.Success)
                                continue;

                            var value = url.Groups["url"].Value
                                .Replace("\\u0026", "&")
                                .Replace("\\/", "/");
                            if (fallback == null)
                                fallback = value;

                            var mime = Regex.Match(
                                match.Value,
                                "\\\"(?:videoMimeType|mimeType)\\\"\\s*:\\s*\\\"(?<mime>[^\\\"]+)\\\"");
                            if (mime.Success && string.Equals(
                                mime.Groups["mime"].Value,
                                "MP4",
                                StringComparison.OrdinalIgnoreCase))
                            {
                                return value;
                            }
                        }

                        return fallback;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "IMDb video URL lookup exception: " + ex.Message);
                return null;
            }
        }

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
