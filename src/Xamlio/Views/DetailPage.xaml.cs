using Stremio.Core.Addons;
using Stremio.Core.Api;
using Xamlio.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Gaming.Input;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace Xamlio.Views
{
    public sealed class EpisodeRow
    {
        public Video Video { get; }
        public string DisplayTitle => Video.DisplayTitle;
        public string Released => Video.Released;
        public string Thumbnail => Video.Thumbnail;
        public ImageSource ThumbnailImage { get; }
        public string CurrentThumbnailUrl { get; private set; }
        public string Description => Video.Overview;
        public string StatusText { get; set; }
        public string MarkWatchedText =>
            IsWatched ? "Mark as unwatched" : "Mark as watched";
        public bool IsWatched { get; set; }
        public bool TmdbAttempted { get; set; }
        public int? OverallEpisodeNumber { get; }
        public bool CanMarkWatched => true;
        public Visibility StatusVisibility =>
            string.IsNullOrWhiteSpace(StatusText)
                ? Visibility.Collapsed
                : Visibility.Visible;
        public Brush StatusBrush =>
            IsWatched
                ? new SolidColorBrush(Color.FromArgb(255, 192, 32, 255))
                : new SolidColorBrush(Colors.White);

        private readonly bool _blurThumbnail;
        private readonly List<string> _thumbnailUrls;
        private readonly string _posterUrl;
        private int _thumbnailIndex;
        private bool _posterAttempted;

        public EpisodeRow(
            Video video,
            bool blurThumbnail,
            IEnumerable<string> thumbnailUrls,
            string posterUrl,
            int? overallEpisodeNumber)
        {
            Video = video;
            OverallEpisodeNumber = overallEpisodeNumber;
            _blurThumbnail = blurThumbnail;
            _thumbnailUrls = (thumbnailUrls ?? Enumerable.Empty<string>())
                .Where(IsAbsoluteImageUrl)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            _posterUrl = posterUrl;
            ThumbnailImage = NextThumbnailImage();
        }

        public ImageSource NextThumbnailImage()
        {
            while (_thumbnailIndex < _thumbnailUrls.Count)
            {
                var url = _thumbnailUrls[_thumbnailIndex++];
                var image = CreateThumbnailImage(
                    url,
                    _blurThumbnail);
                if (image != null)
                {
                    CurrentThumbnailUrl = url;
                    return image;
                }
            }

            return null;
        }

        public void AddThumbnailUrl(string url)
        {
            if (!IsAbsoluteImageUrl(url) ||
                _thumbnailUrls.Contains(url, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            _thumbnailUrls.Add(url);
        }

        private static ImageSource CreateThumbnailImage(string url, bool blur)
        {
            if (!IsAbsoluteImageUrl(url) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return null;

            var image = new BitmapImage();
            if (blur)
            {
                // A very small decode produces a soft, privacy-preserving
                // preview when enlarged into the episode thumbnail slot.
                image.DecodePixelWidth = 32;
                image.DecodePixelHeight = 18;
            }

            image.UriSource = uri;
            return image;
        }

        public ImageSource PosterFallbackImage()
        {
            if (_posterAttempted)
                return null;

            _posterAttempted = true;
            var image = CreateThumbnailImage(_posterUrl, _blurThumbnail);
            if (image != null)
                CurrentThumbnailUrl = _posterUrl;
            return image;
        }

        private static bool IsAbsoluteImageUrl(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp ||
                 uri.Scheme == Uri.UriSchemeHttps);
        }
    }

    public sealed partial class DetailPage : Page
    {
        private MetaArgs _args;
        private MetaDetail _meta;
        private Dictionary<int, List<Video>> _seasons = new Dictionary<int, List<Video>>();
        private LibraryItem _libraryItem;
        private string _detailBackground;
        private List<string> _backgrounds = new List<string>();
        private IList<string> _trailerVideoIds = new List<string>();
        private int _backgroundIndex;
        private readonly HashSet<string> _watchedVideoIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _gamepadTimer;
        private bool _xButtonHeld;
        private bool _yButtonHeld;
        private bool _menuButtonHeld;
        private bool _bulkWatchUpdateInProgress;
        private string _rating;
        private bool _libraryActionInProgress;

        public DetailPage()
        {
            InitializeComponent();
            _gamepadTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _gamepadTimer.Tick += GamepadTimer_Tick;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _xButtonHeld = false;
            _yButtonHeld = false;
            _menuButtonHeld = false;
            _gamepadTimer.Start();
            _args = (MetaArgs)e.Parameter;
            ResetRatingButtons();
            ResetLibraryButton();
            try
            {
                await AppServices.EnsureAddonsLoadedAsync();
                _meta = await AppServices.Addons.GetMetaAsync(_args.Type, _args.Id);
            }
            catch (Exception)
            {
                _meta = null;
            }

            LoadingIndicator.IsActive = false;
            LoadingIndicator.Visibility = Visibility.Collapsed;

            if (_meta == null)
            {
                (App.RootFrame?.Content as ShellPage)?.SetEpisodeActionsVisible(false);
                ImdbTrailerButton.Visibility = Visibility.Collapsed;
                ReminderButton.Visibility = Visibility.Collapsed;
                Title.Text = "Couldn't load details";
                ResetTitleLogo();
                return;
            }

            Title.Text = _meta.Name ?? "";
            LoadTitleLogo();
            Info.Text = string.Join("   ·   ", new[] { _meta.ReleaseInfo, _meta.Runtime,
                _meta.ImdbRating != null ? "IMDb " + _meta.ImdbRating : null, string.Join(", ", _meta.Genres ?? new List<string>()) }
                .Where(s => !string.IsNullOrEmpty(s)));
            Description.Text = _meta.Description ?? "";
            SetImage(Poster, _meta.Poster);
            ConfigureRatingButtons();
            _ = LoadRatingAsync();
            ImdbTrailerButton.Visibility = Visibility.Collapsed;
            ImdbTrailerButton.Tag = null;
            _trailerVideoIds = new List<string>();
            TrailerStatus.Text = "";
            TrailerStatus.Visibility = Visibility.Collapsed;
            ReminderButton.Visibility = AppServices.Settings.CalendarEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;
            ReminderStatus.Text = "";
            UpdateReminderButton();
            _backgrounds = await AppServices.GetTmdbBackgroundsAsync(
                _meta.Id, _meta.Background);
            _backgroundIndex = GetSavedBackgroundIndex(_meta.Id);
            _detailBackground = _backgrounds.Count > 0
                ? _backgrounds[_backgroundIndex]
                : null;
            SetImage(Backdrop, _detailBackground);

            await LoadWatchStateAsync();
            ConfigureLibraryButton();

            var videos = _meta.Videos ?? new List<Video>();
            ImdbTrailerButton.Visibility =
                string.IsNullOrWhiteSpace(_meta.Id)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            ImdbTrailerButton.IsEnabled = false;
            ImdbTrailerButton.Content = "View trailer";
            _ = LoadTrailerButtonAsync();

            if (_args.Type == "movie" || videos.Count == 0)
            {
                (App.RootFrame?.Content as ShellPage)?.SetEpisodeActionsVisible(false);
                PlayButton.Visibility = Visibility.Visible;
                PlayButton.Focus(FocusState.Programmatic);
                return;
            }

            // Season 0 is specials; list it last.
            _seasons = videos.GroupBy(v => v.Season ?? 0).ToDictionary(g => g.Key, g => g.OrderBy(v => v.Episode ?? 0).ToList());
            var seasonKeys = _seasons.Keys
                .OrderBy(s => s == 0 ? int.MaxValue : s)
                .ToList();
            SeasonPicker.ItemsSource = seasonKeys
                .Select(s => s == 0 ? "Specials" : "Season " + s).ToList();
            EpisodesPanel.Visibility = Visibility.Visible;
            (App.RootFrame?.Content as ShellPage)?.SetEpisodeActionsVisible(true);
            SeasonPicker.SelectedIndex = FindInitialSeasonIndex(seasonKeys);
            SeasonPicker.Focus(FocusState.Programmatic);
        }

        private async Task LoadTrailerButtonAsync()
        {
            if (_meta == null || string.IsNullOrWhiteSpace(_meta.Id))
                return;

            if (string.IsNullOrWhiteSpace(AppServices.Settings.TmdbApiKey))
            {
                ImdbTrailerButton.IsEnabled = false;
                ImdbTrailerButton.Content = "🔒 View trailer";
                TrailerStatus.Text = "Add a TMDB API key in Settings to enable trailers.";
                TrailerStatus.Visibility = Visibility.Visible;
                return;
            }

            try
            {
                var videoIds = await AppServices.GetTmdbTrailerYoutubeIdsAsync(_meta.Id);
                if (videoIds != null && videoIds.Count > 0)
                {
                    _trailerVideoIds = videoIds;
                    ImdbTrailerButton.Tag = videoIds[0];
                    ImdbTrailerButton.IsEnabled = true;
                    ImdbTrailerButton.Content = "View trailer";
                    TrailerStatus.Text = "";
                    TrailerStatus.Visibility = Visibility.Collapsed;
                }
                else
                {
                    ImdbTrailerButton.IsEnabled = false;
                    ImdbTrailerButton.Content = "View trailer unavailable";
                    TrailerStatus.Text = "No YouTube trailer was found.";
                    TrailerStatus.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                ImdbTrailerButton.IsEnabled = false;
                ImdbTrailerButton.Content = "View trailer unavailable";
                TrailerStatus.Text = "Trailer lookup failed: " + ex.Message;
                TrailerStatus.Visibility = Visibility.Visible;
                AppLog.WriteLine(
                    "[TMDBTrailer] button lookup failed, imdbId=" +
                    (_meta?.Id ?? "") + ", exception=" +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void ImdbTrailerButton_Click(object sender, RoutedEventArgs e)
        {
            var videoId = ImdbTrailerButton.Tag as string;
            if (string.IsNullOrWhiteSpace(videoId))
                return;

            Frame.Navigate(typeof(TrailerPage), new TrailerArgs
            {
                VideoId = videoId,
                VideoIds = _trailerVideoIds,
                Title = _meta?.Name
            });
        }

        private int FindInitialSeasonIndex(List<int> seasonKeys)
        {
            if (seasonKeys == null || seasonKeys.Count == 0)
                return -1;

            // Start at the first season that is not completely watched. This
            // naturally prefers seasons with no watched episodes, while still
            // returning to a partially watched season when needed.
            var nextSeason = seasonKeys
                .Select((season, index) => new { season, index })
                .FirstOrDefault(item => !_seasons[item.season].All(video =>
                    _watchedVideoIds.Contains(video.Id)));

            return nextSeason?.index ?? seasonKeys.Count - 1;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _gamepadTimer.Stop();
            (App.RootFrame?.Content as ShellPage)?.SetEpisodeActionsVisible(false);
            base.OnNavigatedFrom(e);
        }

        private void SeasonPicker_DropDownClosed(object sender, object e)
        {
            FocusFirstEpisode();
        }

        private void SeasonPicker_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if ((e.Key == VirtualKey.GamepadB || e.Key == VirtualKey.Escape) &&
                SeasonPicker.IsDropDownOpen)
            {
                SeasonPicker.IsDropDownOpen = false;
                FocusFirstEpisode();
                e.Handled = true;
            }
        }

        private void FocusFirstEpisode()
        {
            if (Episodes.Items.Count == 0)
                return;

            Episodes.UpdateLayout();
            var item = Episodes.ContainerFromIndex(0) as Control;

            if (item == null)
            {
                Episodes.ScrollIntoView(Episodes.Items[0]);
                Episodes.UpdateLayout();
                item = Episodes.ContainerFromIndex(0) as Control;
            }

            item?.Focus(FocusState.Programmatic);
        }

        private static void SetImage(Image image, string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                image.Source = new BitmapImage(uri);
        }

        private void ResetTitleLogo()
        {
            TitleLogo.Source = null;
            TitleLogo.Visibility = Visibility.Collapsed;
            Title.Visibility = Visibility.Visible;
        }

        private void LoadTitleLogo()
        {
            ResetTitleLogo();

            var logoUrl = GetTitleLogoUrl(_meta?.Id);
            if (logoUrl == null)
            {
                AppLog.WriteLine(
                    "[Detail][Logo] no supported IMDb id, using title text, id=" +
                    (_meta?.Id ?? ""));
                return;
            }

            try
            {
                AppLog.WriteLine("[Detail][Logo] loading " + logoUrl);
                TitleLogo.Source = new BitmapImage(new Uri(logoUrl));
                TitleLogo.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[Detail][Logo] unable to create source: " + ex.Message);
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
            Title.Visibility = Visibility.Collapsed;
            TitleLogo.Visibility = Visibility.Visible;
            AppLog.WriteLine("[Detail][Logo] loaded, id=" + (_meta?.Id ?? ""));
        }

        private void TitleLogo_ImageFailed(
            object sender,
            ExceptionRoutedEventArgs e)
        {
            ResetTitleLogo();
            AppLog.WriteLine(
                "[Detail][Logo] failed, using title text, id=" +
                (_meta?.Id ?? "") + ", error=" +
                (e.ErrorMessage ?? "unknown"));
        }

        private void SeasonPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var label = SeasonPicker.SelectedItem as string;
            if (label == null)
                return;
            var season = label == "Specials" ? 0 : int.Parse(label.Substring("Season ".Length));
            Episodes.ItemsSource = _seasons[season]
                .Select(BuildEpisodeRow)
                .ToList();
        }

        private async void EpisodeThumbnail_ImageFailed(
            object sender,
            ExceptionRoutedEventArgs e)
        {
            var image = sender as Image;
            var row = image?.DataContext as EpisodeRow;
            if (image == null || row == null)
                return;

            AppLog.WriteLine(
                "[EpisodeThumbnail] image failed, videoId=" +
                (row.Video?.Id ?? "") +
                ", season=" + (row.Video?.Season?.ToString() ?? "") +
                ", episode=" + (row.Video?.Episode?.ToString() ?? ""));

            var next = row.NextThumbnailImage();
            if (next != null)
            {
                image.Source = next;
                return;
            }

            if (!row.TmdbAttempted)
            {
                row.TmdbAttempted = true;
                var tmdbUrl = await AppServices.GetTmdbEpisodeThumbnailAsync(
                    _meta?.Id ?? _args?.Id,
                    row.Video?.Season,
                    row.Video?.Episode,
                    row.OverallEpisodeNumber);
                if (!string.IsNullOrWhiteSpace(tmdbUrl))
                {
                    AppLog.WriteLine(
                        "[EpisodeThumbnail] using TMDB fallback, videoId=" +
                        (row.Video?.Id ?? ""));
                    row.AddThumbnailUrl(tmdbUrl);
                    next = row.NextThumbnailImage();
                    if (next != null)
                    {
                        image.Source = next;
                        return;
                    }
                }
            }

            var poster = row.PosterFallbackImage();
            image.Source = poster;
            AppLog.WriteLine(
                "[EpisodeThumbnail] using series poster fallback, videoId=" +
                (row.Video?.Id ?? "") +
                ", available=" + (poster != null));
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(
                typeof(StreamsPage),
                new StreamsArgs
                {
                    Type = _args.Type,
                    VideoId = _meta.Id,
                    MetaId = _meta.Id,
                    Title = _meta.Name,
                    TitleLogoUrl = GetTitleLogoUrl(_meta.Id),
                    Background = _meta.Background,
                    WatchStatus = ""
                });
        }

        private void ResetRatingButtons()
        {
            _rating = null;
            RatingButtonsPanel.Visibility = Visibility.Collapsed;
            RatingStatus.Text = "";
            RatingStatus.Visibility = Visibility.Collapsed;
            LikeButton.IsEnabled = false;
            LoveButton.IsEnabled = false;
            UpdateRatingButtonText();
        }

        private void ResetLibraryButton()
        {
            _libraryActionInProgress = false;
            LibraryButton.Visibility = Visibility.Collapsed;
            LibraryButton.IsEnabled = false;
            LibraryStatus.Text = "";
            LibraryStatus.Visibility = Visibility.Collapsed;
            UpdateLibraryButtonVisual();
        }

        private bool IsLibrarySupported()
        {
            return _meta != null &&
                !string.IsNullOrWhiteSpace(_meta.Id) &&
                (string.Equals(_args?.Type, "movie", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(_args?.Type, "series", StringComparison.OrdinalIgnoreCase));
        }

        private void ConfigureLibraryButton()
        {
            if (!IsLibrarySupported())
            {
                ResetLibraryButton();
                return;
            }

            var signedIn = AppServices.Settings.IsLoggedIn;
            LibraryButton.Visibility = Visibility.Visible;
            LibraryButton.IsEnabled = signedIn && !_libraryActionInProgress;
            if (!signedIn)
            {
                LibraryStatus.Text = "Sign in to manage your library.";
                LibraryStatus.Visibility = Visibility.Visible;
            }
            else if (!_libraryActionInProgress &&
                     string.Equals(
                         LibraryStatus.Text,
                         "Sign in to manage your library.",
                         StringComparison.Ordinal))
            {
                LibraryStatus.Text = "";
                LibraryStatus.Visibility = Visibility.Collapsed;
            }

            UpdateLibraryButtonVisual();
        }

        private void UpdateLibraryButtonVisual()
        {
            var inLibrary = _libraryItem != null && !_libraryItem.Removed;
            LibraryIcon.Source = new BitmapImage(new Uri(
                inLibrary
                    ? "ms-appx:///Assets/library_filled.png"
                    : "ms-appx:///Assets/library_unfilled.png"));
            LibraryButtonText.Text = inLibrary
                ? "Remove from library"
                : "Add to library";
        }

        private async void LibraryButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!IsLibrarySupported() ||
                !AppServices.Settings.IsLoggedIn ||
                _libraryActionInProgress)
            {
                return;
            }

            var addToLibrary = _libraryItem == null || _libraryItem.Removed;
            _libraryActionInProgress = true;
            LibraryButton.IsEnabled = false;
            LibraryStatus.Text = addToLibrary
                ? "Adding to library..."
                : "Removing from library...";
            LibraryStatus.Visibility = Visibility.Visible;

            try
            {
                await AppServices.Api.UpdateLibraryMembershipAsync(
                    AppServices.Settings.AuthKey,
                    _meta.Id,
                    _args.Type,
                    _meta.Name,
                    _meta.Poster,
                    !addToLibrary);

                if (_libraryItem == null)
                {
                    _libraryItem = new LibraryItem
                    {
                        Id = _meta.Id,
                        Name = _meta.Name,
                        Type = _args.Type,
                        Poster = _meta.Poster,
                        Removed = false,
                    };
                }

                _libraryItem.Removed = !addToLibrary;
                LibraryStatus.Text = addToLibrary
                    ? "Added to library."
                    : "Removed from library.";
                AppLog.WriteLine(
                    "[Library] membership updated, id=" +
                    _meta.Id + ", inLibrary=" + addToLibrary);
            }
            catch (Exception ex)
            {
                LibraryStatus.Text = "Library update failed: " + ex.Message;
                AppLog.WriteLine(
                    "[Library] membership update failed, id=" +
                    (_meta?.Id ?? "") + ": " + ex.Message);
            }
            finally
            {
                _libraryActionInProgress = false;
                ConfigureLibraryButton();
            }
        }

        private bool IsRatingSupported()
        {
            var typeSupported = string.Equals(
                    _args?.Type,
                    "movie",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    _args?.Type,
                    "series",
                    StringComparison.OrdinalIgnoreCase);
            var id = _meta?.Id ?? "";
            var idSupported = id.StartsWith("tt", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("tmdb", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("kitsu", StringComparison.OrdinalIgnoreCase);
            return typeSupported && idSupported;
        }

        private void ConfigureRatingButtons()
        {
            if (!IsRatingSupported())
            {
                ResetRatingButtons();
                return;
            }

            var signedIn = AppServices.Settings.IsLoggedIn;
            RatingButtonsPanel.Visibility = Visibility.Visible;
            LikeButton.IsEnabled = signedIn;
            LoveButton.IsEnabled = signedIn;
            if (!signedIn)
            {
                RatingStatus.Text = "Sign in to rate this title.";
                RatingStatus.Visibility = Visibility.Visible;
            }
            else if (string.Equals(
                    RatingStatus.Text,
                    "Sign in to rate this title.",
                    StringComparison.Ordinal))
            {
                RatingStatus.Text = "";
                RatingStatus.Visibility = Visibility.Collapsed;
            }
            UpdateRatingButtonText();
        }

        private void UpdateRatingButtonText()
        {
            var liked = string.Equals(
                    _rating,
                    "liked",
                    StringComparison.OrdinalIgnoreCase);
            var loved = string.Equals(
                    _rating,
                    "loved",
                    StringComparison.OrdinalIgnoreCase);

            LikeIcon.Source = new BitmapImage(new Uri(
                liked
                    ? "ms-appx:///Assets/like_filled.png"
                    : "ms-appx:///Assets/like_unfilled.png"));
            LoveIcon.Source = new BitmapImage(new Uri(
                loved
                    ? "ms-appx:///Assets/heart_filled.png"
                    : "ms-appx:///Assets/heart_unfilled.png"));
            LikeButtonText.Text = liked ? "Liked" : "Like";
            LoveButtonText.Text = loved ? "Loved" : "Love";
        }

        private async Task LoadRatingAsync()
        {
            if (!IsRatingSupported() || !AppServices.Settings.IsLoggedIn)
                return;

            try
            {
                var status = await AppServices.Api.GetRatingAsync(
                    AppServices.Settings.AuthKey,
                    _meta.Id,
                    _args.Type);
                _rating = NormalizeRating(status);
                UpdateRatingButtonText();
            }
            catch (Exception ex)
            {
                RatingStatus.Text = "Rating unavailable: " + ex.Message;
                RatingStatus.Visibility = Visibility.Visible;
                AppLog.WriteLine(
                    "[StremioRating] load failed, mediaId=" +
                    (_meta?.Id ?? "") + ": " + ex.Message);
            }
        }

        private async void LikeButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            await SetRatingAsync("liked");
        }

        private async void LoveButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            await SetRatingAsync("loved");
        }

        private async Task SetRatingAsync(string requestedRating)
        {
            if (!IsRatingSupported() || !AppServices.Settings.IsLoggedIn)
                return;

            var targetRating = string.Equals(
                    _rating,
                    requestedRating,
                    StringComparison.OrdinalIgnoreCase)
                ? null
                : requestedRating;
            LikeButton.IsEnabled = false;
            LoveButton.IsEnabled = false;
            RatingStatus.Text = "Saving rating...";
            RatingStatus.Visibility = Visibility.Visible;

            try
            {
                var responseRating = await AppServices.Api.SetRatingAsync(
                    AppServices.Settings.AuthKey,
                    _meta.Id,
                    _args.Type,
                    targetRating);
                _rating = string.IsNullOrWhiteSpace(targetRating)
                    ? null
                    : NormalizeRating(responseRating) ?? targetRating;
                RatingStatus.Text = "";
                RatingStatus.Visibility = Visibility.Collapsed;
                UpdateRatingButtonText();
                AppLog.WriteLine(
                    "[StremioRating] updated, mediaId=" +
                    (_meta?.Id ?? "") + ", rating=" +
                    (_rating ?? "none"));
            }
            catch (Exception ex)
            {
                RatingStatus.Text = "Rating failed: " + ex.Message;
                RatingStatus.Visibility = Visibility.Visible;
                AppLog.WriteLine(
                    "[StremioRating] update failed, mediaId=" +
                    (_meta?.Id ?? "") + ": " + ex.Message);
            }
            finally
            {
                ConfigureRatingButtons();
            }
        }

        private static string NormalizeRating(string status)
        {
            if (string.Equals(status, "liked", StringComparison.OrdinalIgnoreCase))
                return "liked";
            if (string.Equals(status, "loved", StringComparison.OrdinalIgnoreCase))
                return "loved";
            return null;
        }

        private void Episodes_ItemClick(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as EpisodeRow;
            var video = row?.Video;
            if (video == null)
                return;

            var title =
                _meta.Name +
                " S" +
                (video.Season ?? 0).ToString("00") +
                "E" +
                (video.Episode ?? 0).ToString("00");

            Frame.Navigate(
                typeof(StreamsPage),
                new StreamsArgs
                {
                    Type = _args.Type,
                    VideoId = video.Id,
                    MetaId = _meta.Id,
                    Title = title,
                    TitleLogoUrl = GetTitleLogoUrl(_meta.Id),
                    ShowTitle = _meta.Name,
                    EpisodeTitle = video.DisplayTitle,
                    EpisodeThumbnail = row?.CurrentThumbnailUrl ??
                        video.Thumbnail,
                    EpisodeDescription = video.Overview,
                    Background = _meta.Background,
                    WatchStatus = row?.StatusText ?? ""
                });
        }

        private async void MarkWatched_Click(object sender, RoutedEventArgs e)
        {
            var row = (sender as Button)?.Tag as EpisodeRow;
            await MarkEpisodeWatchedAsync(row);
        }

        private async void MarkBelowWatched_Click(object sender, RoutedEventArgs e)
        {
            var row = (sender as Button)?.Tag as EpisodeRow;
            await MarkEpisodesBelowAsync(row);
        }

        public void MarkFocusedEpisodeWatched()
        {
            var row = GetFocusedEpisodeRow();
            if (row != null)
                _ = MarkEpisodeWatchedAsync(row);
        }

        public void MarkFocusedEpisodesBelow()
        {
            var row = GetFocusedEpisodeRow();
            if (row != null)
                _ = MarkEpisodesBelowAsync(row);
        }

        public void CycleBackground()
        {
            if (_backgrounds.Count <= 1)
                return;

            _backgroundIndex = (_backgroundIndex + 1) % _backgrounds.Count;
            SetImage(Backdrop, _backgrounds[_backgroundIndex]);
            AppServices.Settings.SetSelectedBackground(
                _args?.Id, _backgrounds[_backgroundIndex]);
        }

        private EpisodeRow GetFocusedEpisodeRow()
        {
            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            var item = FindParent<ListViewItem>(focused);
            return item?.DataContext as EpisodeRow ??
                item?.Content as EpisodeRow;
        }

        private async Task MarkEpisodeWatchedAsync(EpisodeRow row)
        {
            if (row?.Video == null)
                return;

            if (_libraryItem == null)
                await LoadWatchStateAsync();

            if (_libraryItem == null)
                return;

            try
            {
                var shouldBeWatched = !row.IsWatched;
                var watched = WatchStateHelper.SetVideo(
                    _libraryItem.State?.Watched,
                    WatchStateHelper.OrderEpisodes(_meta.Videos),
                    row.Video,
                    shouldBeWatched);
                await AppServices.Api.UpdateLibraryWatchedAsync(
                    AppServices.Settings.AuthKey,
                    _libraryItem.Id,
                    watched,
                    shouldBeWatched);

                if (shouldBeWatched)
                    _watchedVideoIds.Add(row.Video.Id);
                else
                    _watchedVideoIds.Remove(row.Video.Id);
                if (_libraryItem.State == null)
                    _libraryItem.State = new LibraryItemState();
                _libraryItem.State.Watched = watched;
                RefreshCurrentSeason();
            }
            catch (Exception ex)
            {
                // Keep the episode unchanged when the server update fails.
                AppLog.WriteLine("Mark watched failed: " + ex.Message);
            }
        }

        private void ReminderButton_Click(object sender, RoutedEventArgs e)
        {
            if (!AppServices.Settings.CalendarEnabled ||
                _meta == null || string.IsNullOrWhiteSpace(_meta.Id))
                return;

            if (ReleaseReminderService.IsReminderSet(_meta.Id))
            {
                ReleaseReminderService.RemoveReminder(_meta.Id);
                ReminderStatus.Text = "Release reminder removed.";
            }
            else
            {
                var result = ReleaseReminderService.SetReminder(
                    _meta, _args?.Type);
                ReminderStatus.Text = result.Message;
            }

            UpdateReminderButton();
        }

        private void UpdateReminderButton()
        {
            var reminderSet = _meta != null &&
                ReleaseReminderService.IsReminderSet(_meta.Id);
            ReminderButton.Content = reminderSet
                ? "Remove reminder"
                : "Remind me";
        }

        private async Task MarkEpisodesBelowAsync(EpisodeRow row)
        {
            if (_bulkWatchUpdateInProgress || row?.Video == null)
                return;

            if (_libraryItem == null)
                await LoadWatchStateAsync();

            if (_libraryItem == null || _meta == null)
                return;

            var label = SeasonPicker.SelectedItem as string;
            if (label == null)
                return;

            var season = label == "Specials"
                ? 0
                : int.Parse(label.Substring("Season ".Length));
            var seasonVideos = _seasons[season];
            var selectedIndex = seasonVideos.FindIndex(video =>
                string.Equals(video.Id, row.Video.Id,
                    StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0)
                return;

            var shouldBeWatched = !row.IsWatched;
            var orderedVideos = WatchStateHelper.OrderEpisodes(_meta.Videos);
            var watchedValue = _libraryItem.State?.Watched;

            _bulkWatchUpdateInProgress = true;
            try
            {
                foreach (var video in seasonVideos.Skip(selectedIndex))
                {
                    watchedValue = WatchStateHelper.SetVideo(
                        watchedValue,
                        orderedVideos,
                        video,
                        shouldBeWatched);

                    if (shouldBeWatched)
                        _watchedVideoIds.Add(video.Id);
                    else
                        _watchedVideoIds.Remove(video.Id);
                }

                await AppServices.Api.UpdateLibraryWatchedAsync(
                    AppServices.Settings.AuthKey,
                    _libraryItem.Id,
                    watchedValue,
                    shouldBeWatched);

                if (_libraryItem.State == null)
                    _libraryItem.State = new LibraryItemState();
                _libraryItem.State.Watched = watchedValue;
                RefreshCurrentSeason();
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("Mark episodes below failed: " + ex.Message);
                await LoadWatchStateAsync();
                RefreshCurrentSeason();
            }
            finally
            {
                _bulkWatchUpdateInProgress = false;
            }
        }

        private void GamepadTimer_Tick(object sender, object e)
        {
            var gamepad = Gamepad.Gamepads.FirstOrDefault();
            if (gamepad == null)
                return;

            var buttons = gamepad.GetCurrentReading().Buttons;
            var xPressed = (buttons & GamepadButtons.X) != 0;
            var yPressed = (buttons & GamepadButtons.Y) != 0;
            var menuPressed = (buttons & GamepadButtons.Menu) != 0;

            if (xPressed && !_xButtonHeld)
            {
                var focused = FocusManager.GetFocusedElement() as DependencyObject;
                var item = FindParent<ListViewItem>(focused);
                var row = item?.DataContext as EpisodeRow ??
                          item?.Content as EpisodeRow;
                if (row != null)
                    _ = MarkEpisodeWatchedAsync(row);
            }

            if (yPressed && !_yButtonHeld)
            {
                var focused = FocusManager.GetFocusedElement() as DependencyObject;
                var item = FindParent<ListViewItem>(focused);
                var row = item?.DataContext as EpisodeRow ??
                          item?.Content as EpisodeRow;
                if (row != null)
                    _ = MarkEpisodesBelowAsync(row);
            }

            if (menuPressed && !_menuButtonHeld && _backgrounds.Count > 1)
            {
                _backgroundIndex = (_backgroundIndex + 1) % _backgrounds.Count;
                SetImage(Backdrop, _backgrounds[_backgroundIndex]);
                AppServices.Settings.SetSelectedBackground(
                    _args?.Id, _backgrounds[_backgroundIndex]);
            }

            _xButtonHeld = xPressed;
            _yButtonHeld = yPressed;
            _menuButtonHeld = menuPressed;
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

        private async Task LoadWatchStateAsync()
        {
            _libraryItem = null;
            _watchedVideoIds.Clear();

            if (!AppServices.Settings.IsLoggedIn ||
                string.IsNullOrWhiteSpace(_args?.Id))
                return;

            try
            {
                var items = await AppServices.Api.GetLibraryAsync(
                    AppServices.Settings.AuthKey);
                _libraryItem = items.FirstOrDefault(item =>
                    string.Equals(item.Id, _args.Id,
                        StringComparison.OrdinalIgnoreCase));

                if (_libraryItem?.State != null)
                    DecodeWatchedValue(_libraryItem.State.Watched);
            }
            catch (Exception)
            {
                _libraryItem = null;
            }
        }

        private EpisodeRow BuildEpisodeRow(Video video)
        {
            var thumbnailUrls = new List<string>();
            var overallEpisodeNumber = GetOverallEpisodeNumber(video);
            if (Uri.TryCreate(video?.Thumbnail, UriKind.Absolute, out var thumbnailUri) &&
                (thumbnailUri.Scheme == Uri.UriSchemeHttp ||
                 thumbnailUri.Scheme == Uri.UriSchemeHttps))
            {
                thumbnailUrls.Add(video.Thumbnail);
            }

            var cachedTmdbThumbnail =
                AppServices.GetCachedTmdbEpisodeThumbnail(
                    _args?.Id,
                    overallEpisodeNumber);
            if (!string.IsNullOrWhiteSpace(cachedTmdbThumbnail))
            {
                thumbnailUrls.Add(cachedTmdbThumbnail);
                AppLog.WriteLine(
                    "[EpisodeThumbnail] using cached TMDB image, videoId=" +
                    (video?.Id ?? "") +
                    ", overallEpisode=" +
                    overallEpisodeNumber.Value);
            }

            // MetaHub uses the IMDb series id and does not require a separate
            // IMDb API key. It is the first fallback for missing addon artwork.
            if (!string.IsNullOrWhiteSpace(_args?.Id) &&
                video?.Season.HasValue == true &&
                video?.Episode.HasValue == true)
            {
                thumbnailUrls.Add(
                    "https://episodes.metahub.space/" +
                    Uri.EscapeDataString(_args.Id) + "/" +
                    video.Season.Value + "/" +
                    video.Episode.Value + "/w780.jpg");
            }

            var row = new EpisodeRow(
                video,
                AppServices.Settings.BlurUnwatchedEpisodeImages &&
                !_watchedVideoIds.Contains(video?.Id),
                thumbnailUrls,
                _meta?.Poster,
                overallEpisodeNumber)
            {
                IsWatched = _watchedVideoIds.Contains(video.Id)
            };

            var state = _libraryItem?.State;
            if (!row.IsWatched &&
                state != null &&
                string.Equals(state.VideoId, video.Id,
                    StringComparison.OrdinalIgnoreCase) &&
                state.TimeOffset > 0 &&
                state.Duration > 0 &&
                state.TimeOffset < state.Duration * 0.95)
            {
                row.StatusText = "In progress";
            }
            else if (row.IsWatched)
            {
                row.StatusText = "Watched";
            }

            return row;
        }

        private int? GetOverallEpisodeNumber(Video video)
        {
            if (video?.Season == null || video.Episode == null)
                return null;

            var orderedEpisodes = (_meta?.Videos ?? new List<Video>())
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

        private void RefreshCurrentSeason()
        {
            var label = SeasonPicker.SelectedItem as string;
            if (label == null)
                return;

            var season = label == "Specials"
                ? 0
                : int.Parse(label.Substring("Season ".Length));

            Episodes.ItemsSource = _seasons[season]
                .Select(BuildEpisodeRow)
                .ToList();
        }

        private List<Video> OrderedVideos()
        {
            return (_meta?.Videos ?? new List<Video>())
                .Where(video => video.Season.HasValue && video.Episode.HasValue)
                .OrderBy(video => video.Season.Value)
                .ThenBy(video => video.Episode.Value)
                .ToList();
        }

        private void DecodeWatchedValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            try
            {
                var parts = value.Split(new[] { ':' }, 5);
                if (parts.Length != 5 || !int.TryParse(parts[3], out var bitCount))
                    return;

                var compressed = Convert.FromBase64String(parts[4]);
                var deflateBytes = RemoveZlibWrapper(compressed);
                using (var input = new MemoryStream(deflateBytes))
                using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    deflate.CopyTo(output);
                    var bytes = output.ToArray();
                    var videos = OrderedVideos();

                    for (var i = 0; i < bitCount && i < videos.Count; i++)
                    {
                        if (i / 8 < bytes.Length &&
                            (bytes[i / 8] & (1 << (i % 8))) != 0)
                            _watchedVideoIds.Add(videos[i].Id);
                    }
                }
            }
            catch (Exception)
            {
                // Invalid or legacy watched data is treated as unwatched.
            }
        }

        private string BuildWatchedValue(
            Video selectedVideo,
            bool shouldBeWatched)
        {
            var videos = OrderedVideos();
            if (!videos.Any())
                return selectedVideo.Id + ":1:" +
                    CompressBits(new byte[] { 1 });

            var watched = new HashSet<string>(
                _watchedVideoIds,
                StringComparer.OrdinalIgnoreCase);
            if (shouldBeWatched)
                watched.Add(selectedVideo.Id);
            else
                watched.Remove(selectedVideo.Id);

            var bitCount = videos.Count;
            var bytes = new byte[(bitCount + 7) / 8];
            for (var i = 0; i < videos.Count; i++)
            {
                if (watched.Contains(videos[i].Id))
                    bytes[i / 8] |= (byte)(1 << (i % 8));
            }

            return selectedVideo.Id + ":" + bitCount + ":" +
                CompressBits(bytes);
        }

        private static string CompressBits(byte[] bytes)
        {
            using (var output = new MemoryStream())
            {
                using (var deflate = new DeflateStream(
                    output,
                    CompressionMode.Compress,
                    true))
                {
                    deflate.Write(bytes, 0, bytes.Length);
                }

                var deflateBytes = output.ToArray();
                var zlib = new byte[deflateBytes.Length + 6];
                zlib[0] = 0x78;
                zlib[1] = 0x9C;
                Buffer.BlockCopy(deflateBytes, 0, zlib, 2,
                    deflateBytes.Length);

                var checksum = Adler32(bytes);
                zlib[zlib.Length - 4] = (byte)(checksum >> 24);
                zlib[zlib.Length - 3] = (byte)(checksum >> 16);
                zlib[zlib.Length - 2] = (byte)(checksum >> 8);
                zlib[zlib.Length - 1] = (byte)checksum;

                return Convert.ToBase64String(zlib);
            }
        }

        private static byte[] RemoveZlibWrapper(byte[] bytes)
        {
            if (bytes.Length >= 6 && bytes[0] == 0x78)
            {
                var raw = new byte[bytes.Length - 6];
                Buffer.BlockCopy(bytes, 2, raw, 0, raw.Length);
                return raw;
            }

            return bytes;
        }

        private static uint Adler32(byte[] bytes)
        {
            const uint mod = 65521;
            uint a = 1;
            uint b = 0;

            foreach (var value in bytes)
            {
                a = (a + value) % mod;
                b = (b + a) % mod;
            }

            return (b << 16) | a;
        }

        private static T FindParent<T>(DependencyObject child)
            where T : DependencyObject
        {
            var current = child;
            while (current != null)
            {
                if (current is T match)
                    return match;

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }
    }
}
