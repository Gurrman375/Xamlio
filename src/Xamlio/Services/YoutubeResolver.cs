using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace Xamlio.Services
{
    public sealed class YoutubePlayback
    {
        public string VideoUrl { get; set; }
        public string AudioUrl { get; set; }
        public string Error { get; set; }

        public bool IsMuxed => string.IsNullOrWhiteSpace(AudioUrl);
        public bool IsPlayable => !string.IsNullOrWhiteSpace(VideoUrl);
    }

    public static class YoutubeResolver
    {
        // YoutubeExplode keeps YouTube's anonymous visitor for the lifetime of a client. If that
        // visitor is rejected, every stream request can return 403 until the client is replaced.
        // Keep the client shared during normal use, but rotate it when YouTube rejects it.
        private const int MaxVisitorAttempts = 3;
        private static readonly object ClientLock = new object();
        private static YoutubeClient Client = CreateClient();

        public static async Task<YoutubePlayback> ResolveAsync(string youtubeId)
        {
            if (string.IsNullOrWhiteSpace(youtubeId))
            {
                return new YoutubePlayback
                {
                    Error = "No YouTube video ID was provided."
                };
            }

            try
            {
                var manifest = await GetManifestWithVisitorRetryAsync(youtubeId.Trim());

                var muxedStreams = manifest.GetMuxedStreams().ToList();
                var videoStreams = manifest.GetVideoOnlyStreams().ToList();
                var audioStreams = manifest.GetAudioOnlyStreams().ToList();

                AppLog.WriteLine(
                    "[YouTube] stream manifest loaded, videoId=" + youtubeId +
                    ", muxed=" + muxedStreams.Count +
                    ", videoOnly=" + videoStreams.Count +
                    ", audioOnly=" + audioStreams.Count);

                var mp4MuxedStreams = muxedStreams
                    .Where(stream => stream.Container == Container.Mp4)
                    .ToList();
                var muxed = mp4MuxedStreams.Count > 0
                    ? mp4MuxedStreams.GetWithHighestVideoQuality()
                    : null;
                if (muxed == null && muxedStreams.Count > 0)
                {
                    muxed = muxedStreams.GetWithHighestVideoQuality();
                }

                if (muxed != null)
                {
                    AppLog.WriteLine(
                        "[YouTube] YoutubeExplode resolved muxed stream, " +
                        "videoId=" + youtubeId + ", quality=" +
                        muxed.VideoQuality.Label);
                    return new YoutubePlayback
                    {
                        VideoUrl = muxed.Url
                    };
                }

                // Modern YouTube videos normally use adaptive video/audio
                // streams. Do not call the YoutubeExplode selection helpers
                // on empty collections because they throw instead of returning
                // null, which would prevent the compatible-container fallback.
                var pair = FindPair(
                    videoStreams,
                    audioStreams,
                    Container.Mp4,
                    null,
                    null)
                    ?? FindPair(
                        videoStreams,
                        audioStreams,
                        Container.WebM,
                        null,
                        null)
                    ?? FindPair(
                        videoStreams,
                        audioStreams,
                        Container.Mp4,
                        "avc1",
                        "mp4a")
                    ?? FindPair(
                        videoStreams,
                        audioStreams,
                        Container.WebM,
                        "vp9",
                        "opus");

                if (pair == null)
                {
                    AppLog.WriteLine(
                        "[YouTube] YoutubeExplode returned no compatible " +
                        "video/audio pair, videoId=" + youtubeId +
                        ", muxed=" + muxedStreams.Count +
                        ", videoOnly=" + videoStreams.Count +
                        ", audioOnly=" + audioStreams.Count);
                    return new YoutubePlayback
                    {
                        Error = "YouTube returned no compatible video or audio streams."
                    };
                }

                AppLog.WriteLine(
                    "[YouTube] YoutubeExplode resolved separate streams, " +
                    "videoId=" + youtubeId + ", video=" +
                    pair.Video.VideoQuality.Label + ", videoCodec=" +
                    pair.Video.VideoCodec + ", videoContainer=" +
                    pair.Video.Container + ", audioCodec=" +
                    pair.Audio.AudioCodec + ", audioBitrate=" +
                    pair.Audio.Bitrate.BitsPerSecond + ", audioContainer=" +
                    pair.Audio.Container);
                return new YoutubePlayback
                {
                    VideoUrl = pair.Video.Url,
                    AudioUrl = pair.Audio.Url
                };
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTube] YoutubeExplode resolution failed, videoId=" +
                    youtubeId + ", exception=" + ex.GetType().Name +
                    ": " + ex.Message);
                return new YoutubePlayback
                {
                    Error = ex.GetType().Name + ": " + ex.Message
                };
            }
        }

        private static YoutubeClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                // A fresh client must not inherit a cookie jar from the rejected visitor.
                UseCookies = false
            };
            return new YoutubeClient(new HttpClient(handler));
        }

        private static YoutubeClient GetCurrentClient()
        {
            lock (ClientLock)
            {
                return Client;
            }
        }

        private static void ReplaceClient(YoutubeClient rejectedClient)
        {
            lock (ClientLock)
            {
                // Another concurrent resolution may already have replaced it.
                if (object.ReferenceEquals(Client, rejectedClient))
                {
                    Client = CreateClient();
                    AppLog.WriteLine("[YouTube] replaced rejected visitor client");
                }
            }
        }

        private static async Task<StreamManifest> GetManifestWithVisitorRetryAsync(string youtubeId)
        {
            Exception lastException = null;

            for (var attempt = 1; attempt <= MaxVisitorAttempts; attempt++)
            {
                var client = GetCurrentClient();
                try
                {
                    var manifest = await client.Videos.Streams.GetManifestAsync(youtubeId);

                    // A rejected visitor can also produce an empty manifest instead of a useful
                    // HTTP exception. Treat it like a rejection while there are attempts left.
                    if (manifest == null || manifest.Streams == null || manifest.Streams.Count == 0)
                    {
                        if (attempt < MaxVisitorAttempts)
                        {
                            AppLog.WriteLine(
                                "[YouTube] empty stream manifest; rotating visitor, videoId=" +
                                youtubeId + ", attempt=" + attempt);
                            ReplaceClient(client);
                            continue;
                        }
                    }

                    if (attempt > 1)
                    {
                        AppLog.WriteLine(
                            "[YouTube] manifest resolved after visitor rotation, videoId=" +
                            youtubeId + ", attempt=" + attempt);
                    }
                    return manifest;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    if (attempt >= MaxVisitorAttempts || !IsVisitorRejection(ex))
                    {
                        throw;
                    }

                    AppLog.WriteLine(
                        "[YouTube] visitor rejected; rotating client, videoId=" + youtubeId +
                        ", attempt=" + attempt + ", exception=" + ex.GetType().Name +
                        ": " + ex.Message);
                    ReplaceClient(client);
                }
            }

            throw lastException ?? new InvalidOperationException("YouTube manifest resolution failed.");
        }

        private static bool IsVisitorRejection(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                var message = current.Message ?? string.Empty;
                if (message.IndexOf("403", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("forbidden", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("sign in to confirm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("not a bot", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static YoutubeStreamPair FindPair(
            IEnumerable<VideoOnlyStreamInfo> videos,
            IEnumerable<AudioOnlyStreamInfo> audios,
            Container container,
            string videoCodecPrefix,
            string audioCodecPrefix)
        {
            var matchingVideos = videos
                .Where(stream =>
                    stream.Container == container &&
                    CodecMatches(stream.VideoCodec, videoCodecPrefix))
                .ToList();
            var matchingAudios = audios
                .Where(stream =>
                    stream.Container == container &&
                    CodecMatches(stream.AudioCodec, audioCodecPrefix))
                .ToList();

            if (matchingVideos.Count == 0 || matchingAudios.Count == 0)
                return null;

            var video = matchingVideos.GetWithHighestVideoQuality();
            var audio = matchingAudios.GetWithHighestBitrate() as IAudioStreamInfo;
            if (video == null || audio == null)
                return null;

            return new YoutubeStreamPair
            {
                Video = video,
                Audio = audio
            };
        }

        private static bool CodecMatches(string codec, string prefix)
        {
            return string.IsNullOrWhiteSpace(prefix) ||
                (!string.IsNullOrWhiteSpace(codec) &&
                 codec.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        private sealed class YoutubeStreamPair
        {
            public IVideoStreamInfo Video { get; set; }
            public IAudioStreamInfo Audio { get; set; }
        }
    }
}
