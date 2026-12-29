using System.Collections.Generic;
using Stremio.Core.Addons;

namespace Xamlio.Views
{
    public class MetaArgs
    {
        public string Type { get; set; }
        public string Id { get; set; }
    }

    public class StreamsArgs
    {
        public string Type { get; set; }
        public string VideoId { get; set; }
        public string MetaId { get; set; }
        public string Title { get; set; }
        public string TitleLogoUrl { get; set; }
        public string ShowTitle { get; set; }
        public string EpisodeTitle { get; set; }
        public string EpisodeThumbnail { get; set; }
        public string EpisodeDescription { get; set; }
        public string Background { get; set; }
        public string WatchStatus { get; set; }
        public string PreferredAddonUrl { get; set; }
    }

    public class PlayerArgs
    {
        public string Url { get; set; }
        public string AudioUrl { get; set; }
        public bool IsTrailer { get; set; }
        public string VideoId { get; set; }
        public string Type { get; set; }
        public string MetaId { get; set; }
        public string Title { get; set; }
        public string Background { get; set; }
        public IDictionary<string, string> Headers { get; set; }
        public IList<Subtitle> Subtitles { get; set; }

        // Taken from the stream's name/title; libVLC 3 doesn't report the transfer function.
        public bool LooksHdr { get; set; }
        // Best-effort codec hint from stream metadata, used to avoid D3D11VA for HEVC.
        public string CodecHint { get; set; }
        public string AddonName { get; set; }
        public string AddonUrl { get; set; }
        public string StreamTitle { get; set; }
    }

    public class TrailerArgs
    {
        public string VideoId { get; set; }
        public IList<string> VideoIds { get; set; }
        public string Title { get; set; }
    }

    public class YouTubeLoginArgs
    {
        public bool SignOut { get; set; }
    }
}
