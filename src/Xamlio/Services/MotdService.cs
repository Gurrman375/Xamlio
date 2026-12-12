using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Storage;

namespace Xamlio.Services
{
    public sealed class MotdMessage
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }
        public string ImageUrl { get; set; }
        public string ImageAlt { get; set; }
        public string Tag { get; set; }

        public bool IsDevelopmentOnly
        {
            get
            {
                return string.Equals(
                    Tag,
                    "DEV",
                    StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool HasContent
        {
            get
            {
                return !string.IsNullOrWhiteSpace(Text) ||
                    !string.IsNullOrWhiteSpace(ImageUrl);
            }
        }
    }

    public sealed class MotdService
    {
        private const string RemoteUrl =
            "https://raw.githubusercontent.com/Gurrman375/Xamlio/main/src/Xamlio/Assets/motd.json";
        private const string CachedJsonKey = "motdCachedJson";

        private readonly System.Net.Http.HttpClient _http;

        public MotdService(System.Net.Http.HttpClient http)
        {
            _http = http;
        }

        public async Task<MotdMessage> LoadAsync()
        {
            try
            {
                using (var timeout = new CancellationTokenSource(
                    TimeSpan.FromSeconds(5)))
                using (var response = await _http.GetAsync(
                    RemoteUrl,
                    timeout.Token))
                {
                    response.EnsureSuccessStatusCode();
                    var json = await response.Content.ReadAsStringAsync();
                    var remote = Parse(json);

                    if (IsAllowed(remote))
                    {
                        ApplicationData.Current.LocalSettings.Values[
                            CachedJsonKey] = json;
                        AppLog.WriteLine(
                            "[MOTD] Loaded remote message.");
                        return remote;
                    }

                    if (remote != null && remote.IsDevelopmentOnly)
                    {
                        AppLog.WriteLine(
                            "[MOTD] Skipped DEV message in this build.");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[MOTD] Remote load failed: " + ex.Message);
            }

            var cached = Parse(
                ApplicationData.Current.LocalSettings.Values[
                    CachedJsonKey] as string);

            if (IsAllowed(cached))
            {
                AppLog.WriteLine(
                    "[MOTD] Loaded cached message.");
                return cached;
            }

            try
            {
                var file = await StorageFile.GetFileFromApplicationUriAsync(
                    new Uri("ms-appx:///Assets/motd.json"));
                var json = await FileIO.ReadTextAsync(file);
                var embedded = Parse(json);

                if (IsAllowed(embedded))
                {
                    AppLog.WriteLine(
                        "[MOTD] Loaded embedded message.");
                    return embedded;
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[MOTD] Embedded load failed: " + ex.Message);
            }

            return null;
        }

        private static bool IsAllowed(MotdMessage message)
        {
            if (message == null || !message.HasContent)
                return false;

#if DEBUG
            // DEV messages are available to local Debug builds so the MOTD
            // can be tested without publishing a package.
            return true;
#else
            // Never ship a development-only announcement in a Store build.
            return !message.IsDevelopmentOnly;
#endif
        }

        private static MotdMessage Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                var objectValue = JObject.Parse(json);
                var text = FirstString(
                    objectValue,
                    "text",
                    "message",
                    "body",
                    "description",
                    "test");
                var image = FirstString(
                    objectValue,
                    "imageUrl",
                    "image_url",
                    "image");

                return new MotdMessage
                {
                    Id = FirstString(objectValue, "id", "version") ??
                        "motd",
                    Title = FirstString(objectValue, "title", "heading") ??
                        "Message of the Day",
                    Text = text,
                    ImageUrl = image,
                    ImageAlt = FirstString(
                        objectValue,
                        "imageAlt",
                        "image_alt",
                        "alt"),
                    Tag = FirstString(
                        objectValue,
                        "tag",
                        "environment",
                        "channel")
                };
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[MOTD] JSON parse failed: " + ex.Message);
                return null;
            }
        }

        private static string FirstString(
            JObject value,
            params string[] names)
        {
            foreach (var name in names)
            {
                var token = value[name];
                var text = token?.Type == JTokenType.String
                    ? token.Value<string>()
                    : null;

                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }

            return null;
        }
    }
}
