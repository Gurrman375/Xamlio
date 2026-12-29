using Stremio.Core.Addons;
using Stremio.Core.Api;
using Stremio.Core.Streaming;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Gaming.Input;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Xamlio.Services;

namespace Xamlio.Views
{
    public sealed partial class StreamsPage : Page
    {
        private StreamsArgs _args;

        private readonly List<Stream> _allStreams =
            new List<Stream>();

        private readonly ObservableCollection<StreamListItem> _visibleStreams =
            new ObservableCollection<StreamListItem>();

        private readonly ObservableCollection<string> _sources =
            new ObservableCollection<string>();

        private CancellationTokenSource _loadCts;
        private readonly DispatcherTimer _gamepadTimer;
        private bool _xButtonHeld;
        private bool _yButtonHeld;
        private bool _backButtonHeld;
        private LibraryItem _libraryItem;
        private List<Video> _episodeVideos = new List<Video>();
        private List<Video> _episodeNavigationVideos = new List<Video>();
        private HashSet<string> _watchedVideoIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _episodePreviewThumbnail;
        private List<string> _backgrounds = new List<string>();
        private int _backgroundIndex;

        public StreamsPage()
        {
            InitializeComponent();

            StreamList.ItemsSource = _visibleStreams;
            SourceFilter.ItemsSource = _sources;

            _sources.Add("All");
            SourceFilter.SelectedIndex = 0;
            SourceFilter.IsTabStop = false;
            StreamList.IsTabStop = false;

            _gamepadTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _gamepadTimer.Tick += GamepadTimer_Tick;

            UpdateStreamWarningVisibility();
        }

        protected override async void OnNavigatedTo(
            NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            _xButtonHeld = false;
            _yButtonHeld = false;
            _backButtonHeld = false;
            _backgroundIndex = 0;
            _gamepadTimer.Start();

            _args = (StreamsArgs)e.Parameter;
            Header.Text = _args.Title ?? "";
            LoadTitleLogo();
            EpisodeWatchStatus.Visibility = Visibility.Collapsed;
            SetStreamWatchHint(false);
            if (string.Equals(_args.Type, "series", StringComparison.OrdinalIgnoreCase))
            {
                SetEpisodePreview(
                    _args.ShowTitle,
                    _args.EpisodeTitle,
                    _args.EpisodeThumbnail,
                    _args.EpisodeDescription);
            }
            else
            {
                EpisodePreviewPanel.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(_args.WatchStatus))
            {
                EpisodeWatchStatus.Text = _args.WatchStatus;
            }
            else
            {
                EpisodeWatchStatus.Text = "Not watched";
            }
            UpdateStreamWatchHint();

            _backgrounds = await AppServices.GetTmdbBackgroundsAsync(
                _args.MetaId, _args.Background);
            _backgroundIndex = GetSavedBackgroundIndex(_args.MetaId);
            SetImage(Backdrop, _backgrounds.Count > 0
                ? _backgrounds[_backgroundIndex]
                : null);

            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();

            _allStreams.Clear();
            _visibleStreams.Clear();
            _episodeNavigationVideos = new List<Video>();

            _sources.Clear();
            _sources.Add("All");
            SourceFilter.SelectedIndex = 0;
            SourceFilter.IsTabStop = false;
            StreamList.IsTabStop = false;
            StreamList.Visibility = Visibility.Collapsed;

            AddonLoadingPanel.Visibility = Visibility.Visible;
            AddonLoadingText.Text = "Preparing addons (0/0)";
            AddonProgressBar.Maximum = 1;
            AddonProgressBar.Value = 0;

            try
            {
                await AppServices.EnsureAddonsLoadedAsync();

                await LoadEpisodePreviewAsync();

                await LoadEpisodeWatchStateAsync();

                IProgress<AddonStreamProgress> progress =
                    new Progress<AddonStreamProgress>(status =>
                    {
                        var total = Math.Max(1, status.Total);
                        AddonProgressBar.Maximum = total;
                        AddonProgressBar.Value = Math.Min(status.Current, total);
                        AddonLoadingText.Text =
                            (status.AddonName ?? "Loading addon") +
                            " (" + status.Current + "/" + status.Total + ")";
                    });

                var loadedStreams = await AppServices.Addons.GetStreamsWithProgressAsync(
                    _args.Type,
                    _args.VideoId,
                    progress,
                    _loadCts.Token);

                _allStreams.AddRange(loadedStreams);
                foreach (var stream in _allStreams)
                {
                    var source =
                        string.IsNullOrWhiteSpace(stream.AddonName)
                            ? "Unknown"
                            : stream.AddonName;

                    if (!_sources.Contains(source))
                        _sources.Add(source);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Status.Text =
                    "Couldn't load streams: " + ex.Message;
            }
            finally
            {
                AddonLoadingPanel.Visibility = Visibility.Collapsed;
                StreamList.Visibility = Visibility.Visible;
            }

            ApplyStreamFilter();
            UpdateStreamStatus();
            UpdateStreamWarningVisibility();

            if (_visibleStreams.Count > 0)
            {
                SourceFilter.IsTabStop = true;
                StreamList.IsTabStop = true;
                FocusFirstStream();
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _gamepadTimer.Stop();
            _loadCts?.Cancel();
            EpisodeNavigationSideMenu.IsPaneOpen = false;
            SetStreamWatchHint(false);
            base.OnNavigatedFrom(e);
        }

        private async void StreamList_ItemClick(
            object sender,
            ItemClickEventArgs e)
        {
            var item = e.ClickedItem as StreamListItem;

            if (item == null)
                return;

            if (item.RequiresServer)
            {
                await FlashServerWarningAsync();
                return;
            }

            var stream = item.Stream;

            var isYouTube = StreamResolver.IsYouTube(stream);

            if (isYouTube)
            {
                AppLog.WriteLine("[YouTube] trailer playback is disabled");
                return;
            }

            var server =
                AppServices.Settings.StreamingServerUrl;

            var resolved =
                StreamResolver.Resolve(stream, server);

            if (resolved == null)
            {
                if (Uri.TryCreate(
                    stream.ExternalUrl,
                    UriKind.Absolute,
                    out var externalUri))
                {
                    await Launcher.LaunchUriAsync(externalUri);
                }

                return;
            }

            // Addon subtitles are loaded from the player only when requested.
            // This avoids unnecessary subtitle requests and prevents LibVLC from
            // attaching a large number of subtitle tracks at startup.
            var subtitles =
                new List<Subtitle>(resolved?.Subtitles ?? new List<Subtitle>());

            var text =
                (stream.Name ?? "") + " " +
                (stream.Title ?? "") + " " +
                (stream.Description ?? "");

            text = text.ToUpperInvariant();

            var playerArgs = new PlayerArgs
            {
                Url = resolved.Url,
                VideoId = _args.VideoId,
                Type = _args.Type,
                MetaId = _args.MetaId,
                Headers = resolved?.Headers,
                Title = _args.Title,
                Background = GetCurrentBackground(),
                AddonName = stream.AddonName,
                AddonUrl = stream.AddonUrl,
                StreamTitle = stream.Label,
                Subtitles = isYouTube
                    ? new List<Subtitle>()
                    : subtitles,
                LooksHdr =
                    text.Contains("HDR") ||
                    text.Contains("DOLBY VISION") ||
                    text.Contains(" DV"),
                CodecHint = GetVideoCodecHint(stream)
            };

            ShellPage.ShowPlayer(playerArgs);
        }

        private static string GetVideoCodecHint(Stream stream)
        {
            if (stream == null)
                return null;

            var text = ((stream.Name ?? "") + " " +
                (stream.Title ?? "") + " " +
                (stream.Description ?? "") + " " +
                (stream.BehaviorHints?.Filename ?? "")).ToUpperInvariant();

            if (text.Contains("HEVC") || text.Contains("H.265") ||
                text.Contains("H265") || text.Contains("X265") ||
                text.Contains("X.265"))
            {
                return "hevc";
            }

            if (text.Contains("H.264") || text.Contains("H264") ||
                text.Contains("AVC") || text.Contains("X264") ||
                text.Contains("X.264"))
            {
                return "h264";
            }

            return null;
        }

        private string GetCurrentBackground()
        {
            return _backgrounds.Count > 0 &&
                   _backgroundIndex >= 0 &&
                   _backgroundIndex < _backgrounds.Count
                ? _backgrounds[_backgroundIndex]
                : _args.Background;
        }

        private async Task FlashServerWarningAsync()
        {
            if (!string.IsNullOrWhiteSpace(
                AppServices.Settings.StreamingServerUrl))
            {
                return;
            }

            for (int i = 0; i < 3; i++)
            {
                StreamWarning.Visibility =
                    Visibility.Collapsed;

                await Task.Delay(120);

                StreamWarning.Visibility =
                    Visibility.Visible;

                await Task.Delay(180);
            }

            StreamWarning.Visibility =
                Visibility.Visible;
        }

        private async void JustWatchButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var title = _args?.Title;
            if (string.IsNullOrWhiteSpace(title))
                return;

            var url =
                "https://www.justwatch.com/us/search?q=" +
                Uri.EscapeDataString(title);

            await Launcher.LaunchUriAsync(
                new Uri(url, UriKind.Absolute));
        }

        private async void MarkWatchedButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            await ToggleCurrentWatchStateAsync();
        }

        private void GamepadTimer_Tick(object sender, object e)
        {
            var gamepad = Gamepad.Gamepads.FirstOrDefault();
            if (gamepad == null)
                return;

            var buttons = gamepad.GetCurrentReading().Buttons;
            var backPressed = (buttons & GamepadButtons.B) != 0;
            var xPressed = (buttons & GamepadButtons.X) != 0;
            var yPressed = (buttons & GamepadButtons.Y) != 0;

            if (backPressed && !_backButtonHeld &&
                EpisodeNavigationSideMenu.IsPaneOpen)
            {
                TryCloseEpisodeNavigationMenu();
            }

            if (yPressed && !_yButtonHeld && _backgrounds.Count > 1)
            {
                _backgroundIndex = (_backgroundIndex + 1) % _backgrounds.Count;
                SetImage(Backdrop, _backgrounds[_backgroundIndex]);
                AppServices.Settings.SetSelectedBackground(
                    _args?.MetaId, _backgrounds[_backgroundIndex]);
            }

            if (xPressed && !_xButtonHeld)
                _ = ToggleCurrentWatchStateAsync();

            _xButtonHeld = xPressed;
            _yButtonHeld = yPressed;
            _backButtonHeld = backPressed;
        }

        public bool ShowEpisodeNavigationMenu()
        {
            if (!string.Equals(
                    _args?.Type,
                    "series",
                    StringComparison.OrdinalIgnoreCase) ||
                _episodeNavigationVideos.Count == 0)
            {
                return false;
            }

            UpdateEpisodeNavigationMenu();
            AppLog.WriteLine(
                "[EpisodeNavigation] stream side menu opened, episodeCount=" +
                _episodeNavigationVideos.Count);
            EpisodeNavigationSideMenu.IsPaneOpen = true;
            if (PreviousEpisodeButton.IsEnabled)
                PreviousEpisodeButton.Focus(FocusState.Programmatic);
            else
                NextEpisodeButton.Focus(FocusState.Programmatic);
            return true;
        }

        public bool TryCloseEpisodeNavigationMenu()
        {
            if (!EpisodeNavigationSideMenu.IsPaneOpen)
                return false;

            EpisodeNavigationSideMenu.IsPaneOpen = false;
            AppLog.WriteLine("[EpisodeNavigation] stream side menu closed");
            return true;
        }

        private void UpdateEpisodeNavigationMenu()
        {
            var currentIndex = GetCurrentEpisodeNavigationIndex();
            if (currentIndex < 0)
                currentIndex = 0;

            PreviousEpisodeButton.IsEnabled = currentIndex > 0;
            NextEpisodeButton.IsEnabled =
                currentIndex + 1 < _episodeNavigationVideos.Count;
            PreviousEpisodeButton.Content = currentIndex > 0
                ? "Previous: " + GetEpisodeMenuTitle(currentIndex - 1)
                : "Previous episode";
            NextEpisodeButton.Content = currentIndex + 1 <
                    _episodeNavigationVideos.Count
                ? "Next: " + GetEpisodeMenuTitle(currentIndex + 1)
                : "Next episode";
        }

        private int GetCurrentEpisodeNavigationIndex()
        {
            if (string.IsNullOrWhiteSpace(_args?.VideoId))
                return -1;

            return _episodeNavigationVideos.FindIndex(video =>
                string.Equals(
                    video?.Id,
                    _args.VideoId,
                    StringComparison.OrdinalIgnoreCase));
        }

        private string GetEpisodeMenuTitle(int index)
        {
            var video = _episodeNavigationVideos[index];
            var episodeNumber = "S" + (video.Season ?? 0).ToString("00") +
                "E" + (video.Episode ?? 0).ToString("00");
            return string.IsNullOrWhiteSpace(video.DisplayTitle)
                ? episodeNumber
                : episodeNumber + " - " + video.DisplayTitle;
        }

        private void PreviousEpisode_Click(object sender, RoutedEventArgs e)
        {
            var currentIndex = GetCurrentEpisodeNavigationIndex();
            if (currentIndex < 0)
                currentIndex = 0;
            NavigateToEpisode(currentIndex - 1);
        }

        private void NextEpisode_Click(object sender, RoutedEventArgs e)
        {
            var currentIndex = GetCurrentEpisodeNavigationIndex();
            if (currentIndex < 0)
                currentIndex = 0;
            NavigateToEpisode(currentIndex + 1);
        }

        private void NavigateToEpisode(int index)
        {
            if (index < 0 || index >= _episodeNavigationVideos.Count)
                return;

            var video = _episodeNavigationVideos[index];
            var showTitle = string.IsNullOrWhiteSpace(_args.ShowTitle)
                ? _args.Title
                : _args.ShowTitle;
            var title = showTitle + " S" +
                (video.Season ?? 0).ToString("00") + "E" +
                (video.Episode ?? 0).ToString("00");
            var overallEpisodeNumber = GetOverallEpisodeNumber(
                _episodeNavigationVideos,
                video);
            var thumbnail = AppServices.GetCachedTmdbEpisodeThumbnail(
                _args.MetaId,
                overallEpisodeNumber);
            if (string.IsNullOrWhiteSpace(thumbnail))
                thumbnail = video.Thumbnail;

            var watchStatus = _watchedVideoIds.Contains(video.Id)
                ? "Watched"
                : "Not watched";

            AppLog.WriteLine(
                "[EpisodeNavigation] opening episode, index=" + index +
                ", videoId=" + (video.Id ?? ""));
            Frame.Navigate(
                typeof(StreamsPage),
                new StreamsArgs
                {
                    Type = _args.Type,
                    VideoId = video.Id,
                    MetaId = _args.MetaId,
                    Title = title,
                    TitleLogoUrl = _args.TitleLogoUrl,
                    ShowTitle = showTitle,
                    EpisodeTitle = video.DisplayTitle,
                    EpisodeThumbnail = thumbnail,
                    EpisodeDescription = video.Overview,
                    Background = _args.Background,
                    WatchStatus = watchStatus,
                    PreferredAddonUrl = _args.PreferredAddonUrl
                });

            if (Frame.BackStack.Count > 0 &&
                Frame.BackStack[Frame.BackStack.Count - 1].SourcePageType ==
                    typeof(StreamsPage))
            {
                Frame.BackStack.RemoveAt(Frame.BackStack.Count - 1);
            }
        }

        private int GetSavedBackgroundIndex(string mediaId)
        {
            if (_backgrounds.Count == 0)
                return 0;

            var saved = AppServices.Settings.GetSelectedBackground(mediaId);
            var index = _backgrounds.FindIndex(image =>
                string.Equals(image, saved, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : 0;
        }

        private async Task LoadEpisodeWatchStateAsync()
        {
            MarkWatchedButton.Visibility = Visibility.Collapsed;
            EpisodeWatchStatus.Visibility = Visibility.Collapsed;
            _libraryItem = null;
            _episodeVideos = new List<Video>();
            _watchedVideoIds.Clear();

            if (!string.Equals(
                    _args?.Type,
                    "series",
                    StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(_args?.MetaId) ||
                !AppServices.Settings.IsLoggedIn)
            {
                UpdateStreamWatchHint();
                return;
            }

            try
            {
                var items = await AppServices.Api.GetLibraryAsync(
                    AppServices.Settings.AuthKey);
                _libraryItem = items.FirstOrDefault(item =>
                    string.Equals(
                        item.Id,
                        _args.MetaId,
                        StringComparison.OrdinalIgnoreCase));

                var meta = await AppServices.Addons.GetMetaAsync(
                    _args.Type,
                    _args.MetaId);
                _episodeVideos = WatchStateHelper.OrderEpisodes(
                    meta?.Videos);

                _watchedVideoIds = WatchStateHelper.Decode(
                    _libraryItem?.State?.Watched,
                    _episodeVideos);

                MarkWatchedButton.Visibility = Visibility.Visible;
                UpdateEpisodeWatchStatus();
                ApplyEpisodePreviewImage();
            }
            catch (Exception)
            {
                // Stream loading can continue even if watch state cannot be loaded.
                UpdateStreamWatchHint();
            }
        }

        private async Task ToggleCurrentWatchStateAsync()
        {
            if (_libraryItem == null ||
                _episodeVideos.Count == 0 ||
                string.IsNullOrWhiteSpace(_args?.VideoId))
            {
                return;
            }

            var video = _episodeVideos.FirstOrDefault(item =>
                string.Equals(
                    item.Id,
                    _args.VideoId,
                    StringComparison.OrdinalIgnoreCase));
            if (video == null)
                return;

            var isWatched = _watchedVideoIds.Contains(video.Id);
            var watched = WatchStateHelper.SetVideo(
                _libraryItem.State?.Watched,
                _episodeVideos,
                video,
                !isWatched);

            try
            {
                await AppServices.Api.UpdateLibraryWatchedAsync(
                    AppServices.Settings.AuthKey,
                    _libraryItem.Id,
                    watched,
                    !isWatched);

                if (isWatched)
                    _watchedVideoIds.Remove(video.Id);
                else
                    _watchedVideoIds.Add(video.Id);

                if (_libraryItem.State == null)
                    _libraryItem.State = new LibraryItemState();
                _libraryItem.State.Watched = watched;
                _args.WatchStatus = isWatched ? "Not watched" : "Watched";
                UpdateEpisodeWatchStatus();
                ApplyEpisodePreviewImage();
            }
            catch (Exception ex)
            {
                // Keep the current state if the server update fails.
                AppLog.WriteLine("Stream watch toggle failed: " + ex.Message);
            }
        }

        private void UpdateEpisodeWatchStatus()
        {
            var isWatched = _watchedVideoIds.Contains(_args.VideoId);
            var state = _libraryItem?.State;
            var inProgress = !isWatched &&
                string.Equals(
                    state?.VideoId,
                    _args.VideoId,
                    StringComparison.OrdinalIgnoreCase) &&
                state.TimeOffset > 0 &&
                state.Duration > 0 &&
                state.TimeOffset < state.Duration * 0.95;

            EpisodeWatchStatus.Text = isWatched
                ? "Watched"
                : inProgress
                    ? "In progress"
                    : "Not watched";
            MarkWatchedButtonText.Text = isWatched
                ? "Mark as unwatched"
                : "Mark as watched";
            UpdateStreamWatchHint();
        }

        private void UpdateStreamWatchHint()
        {
            var isSeries = string.Equals(
                _args?.Type,
                "series",
                StringComparison.OrdinalIgnoreCase);
            var canToggle = isSeries &&
                AppServices.Settings.IsLoggedIn &&
                _libraryItem != null;

            SetStreamWatchHint(isSeries, canToggle);
        }

        private void SetStreamWatchHint(bool visible)
        {
            SetStreamWatchHint(visible, false);
        }

        private void SetStreamWatchHint(bool visible, bool canToggle)
        {
            var status = EpisodeWatchStatus.Text;
            var action = MarkWatchedButtonText.Text;
            (App.RootFrame?.Content as ShellPage)?.SetStreamWatchHint(
                visible,
                canToggle,
                status,
                action);
        }

        private async Task LoadEpisodePreviewAsync()
        {
            if (!string.Equals(_args?.Type, "series", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(_args?.MetaId) ||
                string.IsNullOrWhiteSpace(_args?.VideoId))
                return;

            try
            {
                var meta = await AppServices.Addons.GetMetaAsync(
                    _args.Type, _args.MetaId);
                _episodeNavigationVideos = WatchStateHelper.OrderEpisodes(
                    meta?.Videos);
                var video = (meta?.Videos ?? new List<Video>()).FirstOrDefault(item =>
                    string.Equals(item.Id, _args.VideoId, StringComparison.OrdinalIgnoreCase));
                if (video == null)
                    return;

                var overallEpisodeNumber = GetOverallEpisodeNumber(
                    meta.Videos,
                    video);
                var cachedTmdbThumbnail =
                    AppServices.GetCachedTmdbEpisodeThumbnail(
                        _args.MetaId,
                        overallEpisodeNumber);
                var thumbnail = !string.IsNullOrWhiteSpace(
                    cachedTmdbThumbnail)
                    ? cachedTmdbThumbnail
                    : !string.IsNullOrWhiteSpace(_args.EpisodeThumbnail)
                        ? _args.EpisodeThumbnail
                        : video.Thumbnail;

                if (!string.IsNullOrWhiteSpace(cachedTmdbThumbnail))
                {
                    AppLog.WriteLine(
                        "[StreamPreview] using cached TMDB image, videoId=" +
                        (_args.VideoId ?? "") +
                        ", overallEpisode=" +
                        overallEpisodeNumber.Value);
                }

                SetEpisodePreview(
                    meta.Name,
                    video.DisplayTitle,
                    thumbnail,
                    video.Overview);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("Stream episode preview failed: " + ex.Message);
            }
        }

        private static int? GetOverallEpisodeNumber(
            IEnumerable<Video> videos,
            Video video)
        {
            if (video?.Season == null || video.Episode == null)
                return null;

            var orderedEpisodes = (videos ?? Enumerable.Empty<Video>())
                .Where(item => item?.Season.HasValue == true &&
                    item.Episode.HasValue &&
                    item.Episode.Value > 0)
                .OrderBy(item => item.Season.Value == 0
                    ? int.MaxValue
                    : item.Season.Value)
                .ThenBy(item => item.Episode.Value)
                .ToList();

            var index = orderedEpisodes.FindIndex(item =>
                string.Equals(item?.Id, video.Id,
                    StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index + 1 : (int?)null;
        }

        private void SetEpisodePreview(
            string showTitle,
            string episodeTitle,
            string thumbnail,
            string description)
        {
            EpisodePreviewPanel.Visibility = string.IsNullOrWhiteSpace(episodeTitle)
                ? Visibility.Collapsed
                : Visibility.Visible;
            EpisodePreviewShowTitle.Text = showTitle ?? "";
            EpisodePreviewTitle.Text = episodeTitle ?? "";
            EpisodePreviewDescription.Text = description ??
                "No episode description available.";
            _episodePreviewThumbnail = thumbnail;
            ApplyEpisodePreviewImage();
        }

        private void ResetTitleLogo()
        {
            TitleLogo.Source = null;
            TitleLogo.Visibility = Visibility.Collapsed;
            Header.Visibility = Visibility.Visible;
        }

        private void LoadTitleLogo()
        {
            ResetTitleLogo();

            var logoUrl = !string.IsNullOrWhiteSpace(_args?.TitleLogoUrl)
                ? _args.TitleLogoUrl
                : GetTitleLogoUrl(_args?.MetaId);
            if (string.IsNullOrWhiteSpace(logoUrl))
                return;

            try
            {
                TitleLogo.Source = new BitmapImage(new Uri(logoUrl));
                TitleLogo.Visibility = Visibility.Visible;
                AppLog.WriteLine(
                    "[Streams][Logo] loading title logo, id=" +
                    (_args?.MetaId ?? ""));
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[Streams][Logo] unable to create source: " +
                    ex.Message);
                ResetTitleLogo();
            }
        }

        private static string GetTitleLogoUrl(string mediaId)
        {
            if (string.IsNullOrWhiteSpace(mediaId))
                return null;

            var imdbId = mediaId.Trim();
            if (imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase) &&
                imdbId.All(char.IsLetterOrDigit))
            {
                return "https://images.metahub.space/logo/medium/" +
                    Uri.EscapeDataString(imdbId) + "/img";
            }

            return null;
        }

        private void TitleLogo_ImageOpened(
            object sender,
            RoutedEventArgs e)
        {
            Header.Visibility = Visibility.Collapsed;
            TitleLogo.Visibility = Visibility.Visible;
            AppLog.WriteLine(
                "[Streams][Logo] loaded title logo, id=" +
                (_args?.MetaId ?? ""));
        }

        private void TitleLogo_ImageFailed(
            object sender,
            ExceptionRoutedEventArgs e)
        {
            ResetTitleLogo();
            AppLog.WriteLine(
                "[Streams][Logo] failed, using title text, id=" +
                (_args?.MetaId ?? "") + ", error=" +
                (e.ErrorMessage ?? "unknown"));
        }

        private void ApplyEpisodePreviewImage()
        {
            EpisodePreviewImage.Source = null;
            if (!Uri.TryCreate(
                    _episodePreviewThumbnail,
                    UriKind.Absolute,
                    out var uri))
                return;

            var isWatched = _watchedVideoIds.Contains(_args?.VideoId ?? "") ||
                string.Equals(
                    _args?.WatchStatus,
                    "Watched",
                    StringComparison.OrdinalIgnoreCase);
            var image = new BitmapImage();
            if (AppServices.Settings.BlurUnwatchedEpisodeImages && !isWatched)
            {
                image.DecodePixelWidth = 64;
                image.DecodePixelHeight = 36;
            }

            image.UriSource = uri;
            EpisodePreviewImage.Source = image;
        }

        private void UpdateStreamWarningVisibility()
        {
            StreamWarning.Visibility =
                string.IsNullOrWhiteSpace(
                    AppServices.Settings.StreamingServerUrl)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        private static bool RequiresServer(
            Stream stream,
            string server)
        {
            return string.IsNullOrWhiteSpace(server) &&
                   !StreamResolver.IsPlayable(stream, server) &&
                   string.IsNullOrWhiteSpace(
                       stream.ExternalUrl);
        }

        private static int GetQualityRank(Stream stream)
        {
            var text = string.Join(
                " ",
                stream.Name ?? "",
                stream.Title ?? "",
                stream.Description ?? "",
                stream.BehaviorHints?.Filename ?? "")
                .ToUpperInvariant();

            if (text.Contains("2160") ||
                text.Contains("4K") ||
                text.Contains("UHD"))
            {
                return 4;
            }

            if (text.Contains("1080"))
                return 3;

            if (text.Contains("720"))
                return 2;

            if (text.Contains("480"))
                return 1;

            return 0;
        }

        private void SourceFilter_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            ApplyStreamFilter();
        }

        private void SourceFilter_DropDownClosed(object sender, object e)
        {
            FocusFirstStream();
        }

        private void SourceFilter_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if ((e.Key == VirtualKey.GamepadB || e.Key == VirtualKey.Escape) &&
                SourceFilter.IsDropDownOpen)
            {
                SourceFilter.IsDropDownOpen = false;
                FocusFirstStream();
                e.Handled = true;
            }
        }

        private void FocusFirstStream()
        {
            if (_visibleStreams.Count == 0)
                return;

            StreamList.UpdateLayout();
            var item = StreamList.ContainerFromIndex(0) as Control;

            if (item == null)
            {
                StreamList.ScrollIntoView(_visibleStreams[0]);
                StreamList.UpdateLayout();
                item = StreamList.ContainerFromIndex(0) as Control;
            }

            item?.Focus(FocusState.Programmatic);
        }

        private void ApplyStreamFilter()
        {
            var selectedSource =
                SourceFilter.SelectedItem as string;

            var server =
                AppServices.Settings.StreamingServerUrl;

            IEnumerable<Stream> streams =
                _allStreams.AsEnumerable();

            if (!string.IsNullOrEmpty(selectedSource) &&
                selectedSource != "All")
            {
                streams = streams.Where(stream =>
                    string.Equals(
                        stream.AddonName,
                        selectedSource,
                        StringComparison.OrdinalIgnoreCase));
            }

            var sorted = streams
                .OrderByDescending(stream =>
                    StreamResolver.IsPlayable(
                        stream,
                        server))
                .ThenBy(
                    stream => stream.AddonName ?? "Unknown",
                    StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(GetQualityRank)
                .ThenBy(
                    stream => stream.Label ?? "",
                    StringComparer.OrdinalIgnoreCase)
                .ToList();

            _visibleStreams.Clear();

            foreach (var stream in sorted)
            {
                _visibleStreams.Add(
                    new StreamListItem(
                        stream,
                        RequiresServer(stream, server),
                        !StreamResolver.IsPlayable(stream, server) &&
                        !string.IsNullOrWhiteSpace(stream.InfoHash)));
            }
        }

        private void UpdateStreamStatus()
        {
            var server =
                AppServices.Settings.StreamingServerUrl;

            var playable = _allStreams.Count(stream =>
                StreamResolver.IsPlayable(stream, server));

            var requiresServer = _allStreams.Count(stream =>
                RequiresServer(stream, server));

            var informational =
                _allStreams.Count -
                playable -
                requiresServer;

            if (_allStreams.Count == 0)
            {
                Status.Text = "No streams found.";
                return;
            }

            Status.Text =
                playable + " playable stream(s)";

            if (requiresServer > 0)
            {
                Status.Text +=
                    " • " +
                    requiresServer +
                    " server-required stream(s)";
            }

            if (informational > 0)
            {
                Status.Text +=
                    " • " +
                    informational +
                    " addon information/link item(s)";
            }
        }

        private static void SetImage(
            Image image,
            string url)
        {
            image.Source = null;

            if (Uri.TryCreate(
                url,
                UriKind.Absolute,
                out var uri))
            {
                image.Source = new BitmapImage(uri);
            }
        }
    }

    public sealed class StreamListItem
    {
        public Stream Stream { get; }

        public bool RequiresServer { get; }

        public bool NotPlayableTorrent { get; }

        public bool IsEnabled => !StreamResolver.IsYouTube(Stream);

        public bool IsExternalLink =>
            !StreamResolver.IsDirect(Stream) &&
            Uri.TryCreate(Stream.ExternalUrl, UriKind.Absolute, out var externalUri) &&
            (string.Equals(externalUri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(externalUri.Scheme, "https", StringComparison.OrdinalIgnoreCase));

        public string Name =>
            Stream.Name ?? "";

        public string Label =>
            Stream.Label ?? "";

        public string AddonName =>
            Stream.AddonName ?? "Unknown";

        public string PlaybackStatus
        {
            get
            {
                if (NotPlayableTorrent)
                    return "Not playable torrent";

                if (StreamResolver.IsYouTube(Stream))
                    return "Trailer playback disabled";

                if (StreamResolver.IsDirect(Stream))
                    return "Works great with player";

                if (IsExternalLink)
                    return "Opens external website";

                return "May have issues with player";
            }
        }

        public Brush PlaybackStatusBrush
        {
            get
            {
                if (NotPlayableTorrent)
                    return new SolidColorBrush(Colors.Red);

                if (StreamResolver.IsYouTube(Stream))
                    return new SolidColorBrush(Colors.Gray);

                if (StreamResolver.IsDirect(Stream))
                    return new SolidColorBrush(Colors.Green);

                if (IsExternalLink)
                    return new SolidColorBrush(Colors.DeepSkyBlue);

                return new SolidColorBrush(Colors.Yellow);
            }
        }

        public string LockIcon =>
            RequiresServer ? "🔒" : "";

        public Visibility LockVisibility =>
            RequiresServer
                ? Visibility.Visible
                : Visibility.Collapsed;

        public Brush NameBrush =>
            RequiresServer
                ? new SolidColorBrush(Colors.Red)
                : GetBrush("AccentPurpleBrush");

        public Brush TextBrush =>
            RequiresServer
                ? new SolidColorBrush(Colors.Red)
                : GetBrush("ApplicationForegroundThemeBrush");

        public Brush MutedBrush =>
            RequiresServer
                ? new SolidColorBrush(Colors.Red)
                : GetBrush("MutedTextBrush");

        public StreamListItem(
            Stream stream,
            bool requiresServer,
            bool notPlayableTorrent)
        {
            Stream = stream;
            RequiresServer = requiresServer;
            NotPlayableTorrent = notPlayableTorrent;
        }

        private static Brush GetBrush(
            string resourceName)
        {
            var resources =
                Application.Current.Resources;

            if (resources.ContainsKey(resourceName) &&
                resources[resourceName] is Brush brush)
            {
                return brush;
            }

            return new SolidColorBrush(Colors.White);
        }
    }
}
