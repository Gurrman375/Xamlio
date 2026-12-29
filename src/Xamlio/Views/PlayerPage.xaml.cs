using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Stremio.Core.Addons;
using Stremio.Core.Streaming;
using LibVLCSharp.Shared;
using Xamlio.Controls;
using Xamlio.Services;
using Windows.System.Display;
using Windows.System;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.Gaming.Input;


namespace Xamlio.Views
{
    public sealed partial class PlayerPage : Page
    {
        private DispatcherTimer _gamepadTimer;
        private GamepadButtons _previousButtons;
        private double _previousLeftTrigger;
        private double _previousRightTrigger;
        private static readonly TimeSpan OverlayTimeout = TimeSpan.FromSeconds(4);
        private double _previousThumbstickX;
        private bool _suppressGamepadA;

        private readonly DispatcherTimer _overlayTimer = new DispatcherTimer { Interval = OverlayTimeout };
        private readonly DispatcherTimer _transientMessageTimer =
            new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private readonly DispatcherTimer _volumeOverlayTimer =
            new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        private readonly DisplayRequest _displayRequest = new DisplayRequest();
        private PlayerArgs _args;
        private LibVLC _libVlc;
        private MediaPlayer _player;
        private bool _displayMatched;
        private long _lastSavedTime = -1;
        private DateTime _lastLocalSaveUtc = DateTime.MinValue;
        private long _lastServerSavedTime = -1;
        private bool _serverSaveInProgress;
        private bool _pendingServerSync;
        private long _pendingServerTime;
        private long _pendingServerDuration;
        private bool _pendingServerForce;
        private long _resumeTimeMs;
        private bool _resumeApplied;
        private bool _completionHandled;
        private string _lastLibVlcError;
        private DateTime _lastGraphicsDiagnosticsUtc = DateTime.MinValue;
        private DateTime _lastMemoryDiagnosticsUtc = DateTime.MinValue;
        private bool _graphicsRecoveryInProgress;
        private bool _forceSoftwareDecoding;
        private bool _disableHdrForMemory;
        private bool _audioSwitchPending;
        private int _audioSwitchRequest;
        private DateTime _audioSwitchStartedUtc;
        private bool _seekInProgress;
        private bool _pauseForSeek;
        private DateTime _lastSeekUtc = DateTime.MinValue;
        private long _lastSeekTargetMs;
        private long? _pendingSeekTarget;
        private string _pendingSeekSource;
        private Video _nextEpisode;
        private List<Video> _episodeVideos = new List<Video>();
        private Task _nextDiscoveryTask;
        private Task<PreparedEpisode> _nextPreparationTask;
        private CancellationTokenSource _lifecycleCancellation;
        private readonly HashSet<string> _loadedSubtitleUrls =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _defaultTracksApplied;
        private bool _additionalSubtitlesLoading;
        private bool _subpictureHeapFullHandled;
        private bool _subtitleRecoveryInProgress;
        private int _subtitleTrackToRestore = -1;
        private int _subtitleRecoverySecondsRemaining;
        private bool _isDisposing;
        private bool _transientMessageVisible;
        private bool _playbackStarted;
        private bool _updatingVolume;

        private readonly DispatcherTimer _subtitleRecoveryTimer =
            new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        private bool HasPlayback => _player != null;
        private bool PlaybackIsPlaying => _player != null && _player.IsPlaying;
        private long PlaybackTime => _player?.Time ?? 0;
        private long PlaybackLength => _player?.Length ?? 0;
        private bool PlaybackIsSeekable => _player != null && _player.IsSeekable;

        private const long PlaybackSaveIntervalMs = 5000;
        private const long ServerSyncIntervalMs = 60000;
        private const int YoutubeNetworkCachingMs = 3000;
        private const string PlaybackStatePrefix = "playbackState:";
        private const double HighGraphicsMemoryPercent = 80.0;

        public PlayerArgs CurrentArgs => _args;

        private readonly DispatcherTimer _clockTimer =
        new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };

        public PlayerPage()
        {
            InitializeComponent();
            _overlayTimer.Tick += (s, e) => HideOverlay();
            _transientMessageTimer.Tick += (s, e) =>
            {
                _transientMessageTimer.Stop();
                _transientMessageVisible = false;
                if (!_isDisposing)
                {
                    ErrorText.Visibility = Visibility.Collapsed;
                    StatusOverlay.Visibility = Visibility.Collapsed;
                    StatusOverlay.Opacity = 0;
                }
            };
            _volumeOverlayTimer.Tick += VolumeOverlayTimer_Tick;
            _subtitleRecoveryTimer.Tick += SubtitleRecoveryTimer_Tick;
            _gamepadTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };

            _gamepadTimer.Tick += GamepadTimer_Tick;
            _clockTimer.Tick += (s, e) => UpdateClocks();
        }

        private static bool StickPressed(double current, double previous, double threshold = 0.5)
        {
            return Math.Abs(current) >= threshold &&
                   Math.Abs(previous) < threshold;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            _lifecycleCancellation?.Dispose();
            _lifecycleCancellation = new CancellationTokenSource();
            _isDisposing = false;
            _args = (PlayerArgs)e.Parameter;
            LogAppMemory("navigated-to");
            Video.LogGraphicsDiagnostics("navigated-to");
            _resumeTimeMs = _args?.IsTrailer == true
                ? 0
                : LoadSavedPlaybackTime(_args?.VideoId);
            _resumeApplied = false;
            _completionHandled = false;
            _lastGraphicsDiagnosticsUtc = DateTime.MinValue;
            _lastMemoryDiagnosticsUtc = DateTime.MinValue;
            _graphicsRecoveryInProgress = false;
            _disableHdrForMemory = false;
            // HEVC previously defaulted to software decoding to stay below the
            // old Xbox memory limit. hevcPlayback now provides the expanded
            // app budget, so hardware/D3D11VA is the normal path. Software
            // decoding remains available for graphics recovery below.
            _forceSoftwareDecoding = false;
            Video.PreferWarp = _forceSoftwareDecoding;
            AppLog.WriteLine("[PlaybackPolicy] codecHint=" + (_args?.CodecHint ?? "unknown") +
                ", softwareDecoding=" + _forceSoftwareDecoding +
                ", preferWarp=" + Video.PreferWarp);
            _playbackStarted = false;
            _subpictureHeapFullHandled = false;
            _subtitleRecoveryInProgress = false;
            _subtitleTrackToRestore = -1;
            _subtitleRecoverySecondsRemaining = 0;
            _subtitleRecoveryTimer.Stop();
            StatusOverlay.Visibility = Visibility.Collapsed;
            StatusOverlay.Opacity = 0;
            _nextEpisode = null;
            _episodeVideos.Clear();
            _nextPreparationTask = null;
            NextEpisodeButton.Visibility = Visibility.Collapsed;
            var diagnosticsEnabled = AppLog.IsEnabled &&
                AppServices.Settings.LoggingEnabled;
            MemoryButton.Visibility = diagnosticsEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;
            MemoryPanel.Visibility = diagnosticsEnabled &&
                AppServices.Settings.ShowMemoryUsage
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateMemoryText();
            _nextDiscoveryTask = LoadNextEpisodeAsync(_lifecycleCancellation.Token);
            TitleText.Text = _args.Title ?? "";
            ShowArtwork(_args.Background);
            _displayRequest.RequestActive();
            ShowOverlay();
            _gamepadTimer.Start();
            _clockTimer.Start();
            _suppressGamepadA = false;
            UpdateVolumeControls();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _isDisposing = true;
            AppLog.WriteLine("[PlayerLifecycle] navigated-from, disposing playback resources");
            LogAppMemory("before-dispose");
            Video.LogGraphicsDiagnostics("before-player-dispose");
            SavePlaybackPosition("navigated-from", true);
            _lifecycleCancellation?.Cancel();
            _lifecycleCancellation?.Dispose();
            _lifecycleCancellation = null;
            _nextDiscoveryTask = null;
            _nextPreparationTask = null;
            _nextEpisode = null;
            _episodeVideos.Clear();
            _loadedSubtitleUrls.Clear();
            _additionalSubtitlesLoading = false;
            _overlayTimer.Stop();
            _transientMessageTimer.Stop();
            _volumeOverlayTimer.Stop();
            _subtitleRecoveryTimer.Stop();
            _subtitleRecoveryInProgress = false;
            _subtitleTrackToRestore = -1;
            _subtitleRecoverySecondsRemaining = 0;
            _transientMessageVisible = false;
            VolumeOverlay.Visibility = Visibility.Collapsed;
            VolumeOverlay.Opacity = 0;
            PlayerControlHints.Visibility = Visibility.Collapsed;
            StatusOverlay.Visibility = Visibility.Collapsed;
            StatusOverlay.Opacity = 0;
            try { _displayRequest.RequestRelease(); } catch (Exception) { }

            var player = _player;
            var libVlc = _libVlc;
            _player = null;
            _libVlc = null;
            if (player != null)
            {
                AppLog.WriteLine("[PlayerLifecycle] detaching VideoView from MediaPlayer");
                Video.MediaPlayer = null;
                try
                {
                    AppLog.WriteLine("[PlayerLifecycle] stopping MediaPlayer");
                    player.Stop();
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine("[PlayerLifecycle] MediaPlayer.Stop failed: " + ex.Message);
                }

                try
                {
                    AppLog.WriteLine("[PlayerLifecycle] disposing MediaPlayer");
                    player.Dispose();
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine("[PlayerLifecycle] MediaPlayer.Dispose failed: " + ex.Message);
                }
            }

            try
            {
                if (libVlc != null)
                {
                    AppLog.WriteLine("[PlayerLifecycle] disposing LibVLC");
                    libVlc.Dispose();
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[PlayerLifecycle] LibVLC.Dispose failed: " + ex.Message);
            }
            LogAppMemory("after-player-dispose");
            Video.LogGraphicsDiagnostics("after-player-dispose");
            Video.ReleaseSurfaceForNavigation();
            _gamepadTimer.Stop();
            _clockTimer.Stop();
            _args = null;
            Artwork.Visibility = Visibility.Collapsed;
            Artwork.Source = null;
            CollectManagedMemory("after-surface-dispose");
            LogAppMemory("after-gc");
            Video.LogGraphicsDiagnostics("after-surface-dispose");
            DisplayModeService.RestoreDefault();
        }

        private void RecoverFromGraphicsFailure()
        {
            if (_graphicsRecoveryInProgress || _isDisposing || _args == null || _player == null)
                return;

            _graphicsRecoveryInProgress = true;
            AppLog.WriteLine("[GraphicsRecovery] stopping hardware playback and retrying with WARP/software decoding");

            try
            {
                var recoveryTime = PlaybackTime;
                if (recoveryTime <= 0 && _lastSavedTime > 0)
                    recoveryTime = _lastSavedTime;

                _resumeTimeMs = Math.Max(0, recoveryTime);
                _resumeApplied = false;

                var player = _player;
                var libVlc = _libVlc;
                _player = null;
                _libVlc = null;
                Video.MediaPlayer = null;

                try
                {
                    player.Stop();
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine("[GraphicsRecovery] MediaPlayer.Stop failed: " + ex.Message);
                }

                try
                {
                    player.Dispose();
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine("[GraphicsRecovery] MediaPlayer.Dispose failed: " + ex.Message);
                }

                try
                {
                    if (libVlc != null)
                        libVlc.Dispose();
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine("[GraphicsRecovery] LibVLC.Dispose failed: " + ex.Message);
                }

                Video.ReleaseSurfaceForNavigation();
                CollectManagedMemory("graphics-recovery");
                _forceSoftwareDecoding = true;
                Video.PreferWarp = true;
                Video.ReinitializeSurface();
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[GraphicsRecovery] recovery failed: " +
                    ex.GetType().Name + ": " + ex.Message);
                ShowError("Video hardware failed. Please try the stream again.");
            }
            finally
            {
                _graphicsRecoveryInProgress = false;
            }
        }

        public void HandleBackNavigation()
        {
            SavePlaybackPosition("back-requested", true);

            if (App.RootFrame != null && App.RootFrame.CanGoBack)
                App.RootFrame.GoBack();
        }

        // VideoView creates its swap chain first; LibVLC must be created with those options.
        private void Video_Initialized(object sender, XamlioVideoViewInitializedEventArgs e)
        {
            if (_isDisposing || _args == null)
            {
                AppLog.WriteLine("[PlayerLifecycle] ignoring VideoView initialization during disposal");
                return;
            }

            AppLog.WriteLine("[PlayerLifecycle] VideoView initialized; creating LibVLC");
            var options = new List<string>(e.SwapChainOptions)
            {
                "--network-caching=3000",
                "--sub-track-id=-1",
                "--verbose=2",
                // Temporary crash-isolation mode: remove WASAPI/audio-clock resets while seeking.
                "--aout=dummy",
                "--audio-track=-1",
            };
            if (_forceSoftwareDecoding)
            {
                options.Add("--avcodec-hw=none");
                AppLog.WriteLine("[PlayerLifecycle] software video decoding enabled for graphics recovery");
            }
            else
            {
                options.Add("--avcodec-hw=d3d11va");
            }
            if (AppServices.Settings.AudioPassthrough)
                options.Add("--spdif"); // bitstream AC3/E-AC3/DTS to the TV or receiver

            _disableHdrForMemory = Video.IsGraphicsMemoryHigh(HighGraphicsMemoryPercent);
            if (_disableHdrForMemory)
            {
                AppLog.WriteLine("[PlaybackPolicy] high graphics memory detected; HDR display mode disabled");
            }

            _libVlc = new LibVLC(false, options.ToArray());

            if (_isDisposing || _args == null)
            {
                AppLog.WriteLine("[PlayerLifecycle] disposing LibVLC created during navigation teardown");
                _libVlc.Dispose();
                _libVlc = null;
                return;
            }

            _libVlc.Log += (s, a) => LogLibVlc(a.Level, a.Module, a.Message);
            _player = new MediaPlayer(_libVlc)
            {
                EnableHardwareDecoding = !_forceSoftwareDecoding
            };
            UpdateVolumeControls();
            AppLog.WriteLine("[Diagnostics] LibVLC dummy audio output enabled for seek-crash isolation");
            AppLog.WriteLine("[PlayerLifecycle] LibVLC and MediaPlayer created; hardware decoder enabled=" +
                (!_forceSoftwareDecoding));
            LogAppMemory("libvlc-created");
            Video.LogGraphicsDiagnostics("libvlc-created");
            _player.Playing += (s, a) => OnUi(() =>
            {
                ApplyDefaultTracks();
                OnPlaying();
            });
            _player.Buffering += (s, a) => OnUi(() => OnBuffering(a.Cache));
            _player.TimeChanged += (s, a) => OnUi(() => UpdatePosition(a.Time));
            _player.EncounteredError += (s, a) => OnUi(() =>
            {
                ReleaseSeek("playback-error");
                LogAudio("event=error, pending=" + _audioSwitchPending +
                    ", message=Playback error");
                var detail = string.IsNullOrWhiteSpace(_lastLibVlcError)
                    ? "The stream may be offline or unsupported."
                    : _lastLibVlcError;
                if (_args?.IsTrailer == true)
                {
                    AppLog.WriteLine(
                        "[Trailer] LibVLC playback failed, videoId=" +
                        (_args?.VideoId ?? "") + ", urlHost=" +
                        GetUrlHost(_args?.Url) + ", detail=" + detail);
                }
                ShowError("Playback failed: " + detail);
            });
            _player.EndReached += (s, a) =>
            {
                // Log before dispatching to XAML. If the UI dispatcher is
                // stalled at EOF, this is the only reliable evidence that
                // LibVLC actually raised the completion event.
                AppLog.WriteLine("[PlayerLifecycle] EndReached callback, playbackStarted=" +
                    _playbackStarted + ", timeMs=" + (_player?.Time ?? 0) +
                    ", lengthMs=" + (_player?.Length ?? 0) +
                    ", completionHandled=" + _completionHandled);

                OnUi(() =>
                {
                    AppLog.WriteLine("[PlayerLifecycle] EndReached event processed on UI thread, " +
                        "timeMs=" + (_player?.Time ?? 0) +
                        ", lengthMs=" + (_player?.Length ?? 0));

                    if (IsRecentFailedSeek())
                    {
                        AppLog.WriteLine("[SeekDiagnostics] ignoring EndReached after failed seek, " +
                            "targetMs=" + _lastSeekTargetMs + ", currentMs=" + (_player?.Time ?? 0) +
                            ", lengthMs=" + (_player?.Length ?? 0));
                        ShowSeekError("Seek failed: LibVLC could not read the requested video position.");
                        ReleaseSeek("false-end-reached");
                        return;
                    }

                    ReleaseSeek("end-reached");
                    OnPlaybackEnded();
                });
            };
            _player.Vout += (s, a) => OnUi(MatchDisplay);
            Video.MediaPlayer = _player;

            AppLog.WriteLine("[PlayerLifecycle] assigning MediaPlayer to VideoView and starting media");
            PlayMedia(_args.Url, _args.AudioUrl, _args.Headers, _args.Subtitles);
            _player.Paused += (s, a) => OnUi(() =>
            {
                if (!_pauseForSeek)
                    ReleaseSeek("paused");
                SavePlaybackPosition("paused", true);
                PlayPauseIcon.Symbol = Symbol.Play;
                Window.Current.CoreWindow.PointerCursor =
                    new CoreCursor(CoreCursorType.Arrow, 0);
                ShowOverlay();
            });
        }

        private void PlayMedia(
            string url,
            string audioUrl,
            IDictionary<string, string> headers,
            IList<Subtitle> subtitles)
        {
            if (_isDisposing || _player == null || _libVlc == null ||
                string.IsNullOrWhiteSpace(url))
                return;

            _lastLibVlcError = null;
            SeekStatusText.Visibility = Visibility.Collapsed;
            _defaultTracksApplied = false;
            _loadedSubtitleUrls.Clear();
            AppLog.WriteLine("[PlaybackDiagnostics] media-start, videoId=" +
                (_args?.VideoId ?? "") + ", urlHost=" + GetUrlHost(url) +
                ", subtitlesProvided=" + (subtitles?.Count ?? 0));
            _player.Stop();
            var media = new Media(_libVlc, new Uri(url));
            AppLog.WriteLine("[PlaybackDiagnostics] media-created, videoId=" +
                (_args?.VideoId ?? "") + ", subtitleTrackOption=" +
                (!AppServices.Settings.SubtitlesEnabled ? "disabled" : "default"));
            if (headers != null && headers.TryGetValue("User-Agent", out var userAgent))
                media.AddOption(":http-user-agent=" + userAgent);
            if (!string.IsNullOrWhiteSpace(audioUrl))
            {
                media.AddOption(":http-referrer=https://www.youtube.com/");
                media.AddOption(":network-caching=" + YoutubeNetworkCachingMs);
                media.AddOption(":input-slave=" + audioUrl);
                AppLog.WriteLine(
                    "[YouTube] LibVLC input-slave audio track attached, " +
                    "videoId=" + (_args?.VideoId ?? "") +
                    ", networkCachingMs=" + YoutubeNetworkCachingMs);
            }
            if (!AppServices.Settings.SubtitlesEnabled)
                media.AddOption(":sub-track-id=-1");
            if (_forceSoftwareDecoding)
                media.AddOption(":avcodec-hw=none");
            _player.Play(media);
            AppLog.WriteLine("[PlaybackDiagnostics] media-play-called, videoId=" +
                (_args?.VideoId ?? "") + ", playerTimeMs=" + _player.Time);
            LogAppMemory("media-play-called");
            media.Dispose();

            var validSubtitles = (subtitles ?? new List<Subtitle>())
                .Where(s => !string.IsNullOrEmpty(s.Url))
                .GroupBy(s => s.Url, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            AppLog.WriteLine("[SubtitleDiagnostics] external subtitles held for manual loading, candidates=" +
                validSubtitles.Count);
        }

        private void ApplyDefaultTracks()
        {
            if (_defaultTracksApplied || _player == null)
                return;

            _defaultTracksApplied = true;

            var preferredAudio = AppServices.Settings.PreferredAudioLanguage;
            var audioTracks = _player.AudioTrackDescription;
            var audioTrackId = -1;
            if (audioTracks != null)
            {
                foreach (var track in audioTracks)
                {
                    if (TrackMatchesLanguage(track.Name, preferredAudio))
                    {
                        audioTrackId = track.Id;
                        break;
                    }
                }
            }

            if (audioTrackId >= 0 && audioTrackId != _player.AudioTrack)
                _player.SetAudioTrack(audioTrackId);

            if (AppServices.Settings.SubtitlesEnabled)
                ApplyDefaultSubtitleTrack();

            AppLog.WriteLine("[TrackDiagnostics] defaults applied, audio=" +
                preferredAudio + ", audioTrack=" + (_player.AudioTrack) +
                ", subtitles=" + (AppServices.Settings.SubtitlesEnabled ? "enabled" : "disabled"));
            LogAppMemory("default-tracks-applied");
        }

        private void ApplyDefaultSubtitleTrack()
        {
            var tracks = _player?.SpuDescription;
            if (tracks == null || tracks.Length == 0)
                return;

            var language = AppServices.Settings.PreferredSubtitleLanguage;
            var preferSignsAndSongs = AppServices.Settings.PreferSignsAndSongs;
            var selectedId = -1;
            var selectedName = "";
            foreach (var track in tracks)
            {
                if (TrackMatchesLanguage(track.Name, language) &&
                    (!preferSignsAndSongs || IsSignsAndSongsTrack(track.Name)))
                {
                    selectedId = track.Id;
                    selectedName = track.Name;
                    break;
                }
            }

            if (selectedId < 0)
            {
                foreach (var track in tracks)
                {
                    if (TrackMatchesLanguage(track.Name, language))
                    {
                        selectedId = track.Id;
                        selectedName = track.Name;
                        break;
                    }
                }
            }

            if (selectedId >= 0)
            {
                if (IsEnglishTrack(selectedName) && IsMemoryTooLowForSubtitles())
                {
                    _player.SetSpu(-1);
                    ShowTransientMessage(
                        "Xbox memory is low, so English subtitles were not loaded. " +
                        "Use the subtitle menu to load them manually.");
                    AppLog.WriteLine(
                        "[SubtitleDiagnostics] skipped default English subtitle because memory is low");
                    return;
                }

                _player.SetSpu(selectedId);
                AppLog.WriteLine("[SubtitleDiagnostics] default embedded subtitle selected, id=" +
                    selectedId + ", signsAndSongs=" + preferSignsAndSongs +
                    ", name=" + (selectedName ?? ""));
                LogAppMemory("default-embedded-subtitle-selected");
            }
        }

        private static bool IsSignsAndSongsTrack(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            var normalized = name.ToLowerInvariant();
            return normalized.Contains("signs") ||
                normalized.Contains("songs") ||
                normalized.Contains("signs & songs") ||
                normalized.Contains("sdh") ||
                normalized.Contains("hearing impaired");
        }

        private static bool IsEnglishTrack(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            var normalized = name.ToLowerInvariant();
            return normalized.Contains("english") ||
                normalized.Contains("[eng]") ||
                normalized.Contains(" eng ");
        }

        private bool IsMemoryTooLowForSubtitles()
        {
            try
            {
                var report = MemoryManager.GetAppMemoryReport();
                const double megabyte = 1024.0 * 1024.0;
                var totalUsageMb = report.TotalCommitUsage / megabyte;

                // Keep a conservative reserve for Xbox's native video and
                // subtitle allocations. This is intentionally below the
                // device's practical working budget rather than the report's
                // larger theoretical limit.
                const double subtitleSafeLimitMb = 2048.0;
                return totalUsageMb >= subtitleSafeLimitMb;
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] memory check failed: " + ex.Message);
                return true;
            }
        }

        private static bool TrackMatchesLanguage(string name, string language)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(language))
                return false;

            var normalized = name.ToLowerInvariant();
            switch (language.ToLowerInvariant())
            {
                case "eng": return normalized.Contains("english") || normalized.Contains("[eng]");
                case "jpn": return normalized.Contains("japanese") || normalized.Contains("[jpn]");
                case "spa": return normalized.Contains("spanish") || normalized.Contains("[spa]");
                case "por": return normalized.Contains("portuguese") || normalized.Contains("[por]");
                case "fre": return normalized.Contains("french") || normalized.Contains("[fre]") || normalized.Contains("[fra]");
                case "ger": return normalized.Contains("german") || normalized.Contains("[ger]") || normalized.Contains("[deu]");
                case "ita": return normalized.Contains("italian") || normalized.Contains("[ita]");
                case "kor": return normalized.Contains("korean") || normalized.Contains("[kor]");
                case "chi": return normalized.Contains("chinese") || normalized.Contains("[chi]") || normalized.Contains("[zho]");
                default: return normalized.Contains(language.ToLowerInvariant());
            }
        }

        private async void OnPlaybackEnded()
        {
            if (_completionHandled)
            {
                AppLog.WriteLine("[PlayerLifecycle] duplicate playback completion ignored");
                return;
            }

            if (!_playbackStarted)
            {
                AppLog.WriteLine("[PlayerLifecycle] playback ended before playback started; not marking watched");
                return;
            }

            _completionHandled = true;
            AppLog.WriteLine("[PlayerLifecycle] playback completion started, videoId=" +
                (_args?.VideoId ?? "") + ", timeMs=" + PlaybackTime +
                ", lengthMs=" + PlaybackLength);

            if (_args?.IsTrailer == true)
            {
                AppLog.WriteLine(
                    "[PlayerLifecycle] trailer ended; skipping resume and " +
                    "Stremio watch-state updates");
                ReturnFromCompletedPlayback("trailer-ended");
                return;
            }

            ShowTransientMessage("Playback finished. Returning…");
            SavePlaybackPosition("ended", true);

            // Completion must not depend on account/network requests. If the
            // service is slow, the player can otherwise remain on a blank EOF
            // surface while gamepad actions appear to stop working.
            var watchedCompleted = await AwaitWithTimeout(
                MarkCurrentVideoWatchedAsync(),
                5000,
                "completion-watch-update");
            if (!watchedCompleted)
                AppLog.WriteLine("[PlayerLifecycle] continuing completion navigation without waiting for watch update");

            var nextEpisodeStarted = await AwaitWithTimeout(
                StartPreparedNextEpisodeAsync(),
                8000,
                "completion-next-episode");
            if (nextEpisodeStarted)
            {
                AppLog.WriteLine("[PlayerLifecycle] completion continued with next episode");
                return;
            }

            ReturnFromCompletedPlayback("no-next-episode");
        }

        private async void NextEpisode_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (_completionHandled || _args?.IsTrailer == true)
                return;

            _completionHandled = true;
            SavePlaybackPosition("next-episode-requested", true);
            await AwaitWithTimeout(
                MarkCurrentVideoWatchedAsync(),
                5000,
                "next-episode-watch-update");

            if (await AwaitWithTimeout(
                StartPreparedNextEpisodeAsync(),
                8000,
                "next-episode-request"))
                return;

            ReturnFromCompletedPlayback("next-episode-unavailable");
        }

        private async Task<bool> AwaitWithTimeout(
            Task operation,
            int timeoutMs,
            string operationName)
        {
            if (operation == null)
                return false;

            try
            {
                var timeout = Task.Delay(timeoutMs);
                var completed = await Task.WhenAny(operation, timeout);
                if (completed != operation)
                {
                    AppLog.WriteLine("[PlayerLifecycle] timed out: operation=" +
                        operationName + ", timeoutMs=" + timeoutMs);
                    return false;
                }

                await operation;
                AppLog.WriteLine("[PlayerLifecycle] completed: operation=" + operationName);
                return true;
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[PlayerLifecycle] failed: operation=" + operationName +
                    ", exception=" + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private void ReturnFromCompletedPlayback(string reason)
        {
            AppLog.WriteLine("[PlayerLifecycle] returning after playback completion, reason=" +
                reason + ", canGoBack=" + Frame.CanGoBack);

            try { _lifecycleCancellation?.Cancel(); } catch (Exception) { }

            if (Frame.CanGoBack)
                Frame.GoBack();
            else
                ShowTransientMessage("Playback finished.");
        }

        private async Task LoadNextEpisodeAsync(CancellationToken cancellationToken)
        {
            NextEpisodeButton.Visibility = Visibility.Collapsed;

            if (_args?.IsTrailer == true ||
                !string.Equals(_args?.Type, "series", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(_args?.MetaId) ||
                string.IsNullOrWhiteSpace(_args?.VideoId))
                return;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await AppServices.EnsureAddonsLoadedAsync();
                cancellationToken.ThrowIfCancellationRequested();
                var meta = await AppServices.Addons.GetMetaAsync(_args.Type, _args.MetaId);
                cancellationToken.ThrowIfCancellationRequested();
                _episodeVideos = WatchStateHelper.OrderEpisodes(meta?.Videos);
                var index = _episodeVideos.FindIndex(v =>
                    string.Equals(v.Id, _args.VideoId, StringComparison.OrdinalIgnoreCase));

                if (index < 0 || index + 1 >= _episodeVideos.Count)
                {
            AppLog.WriteLine("Next episode not found: videoId=" + (_args.VideoId ?? ""));
                    return;
                }

                _nextEpisode = _episodeVideos[index + 1];
                NextEpisodeButton.Visibility = Visibility.Visible;
                AppLog.WriteLine("Next episode found: videoId=" + _nextEpisode.Id +
                    ", title=" + (_nextEpisode.DisplayTitle ?? ""));
                _nextPreparationTask = PrepareNextEpisodeAsync(
                    _nextEpisode, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                AppLog.WriteLine("[PreloadDiagnostics] discovery-cancelled");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("Next episode discovery failed: " + ex.Message);
            }
        }

        private async Task<PreparedEpisode> PrepareNextEpisodeAsync(
            Video episode,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppLog.WriteLine("[PreloadDiagnostics] started, videoId=" +
                    (episode?.Id ?? "") + ", stage=stream-lookup");
                var streams = await AppServices.Addons.GetStreamsFromAddonAsync(
                    _args.AddonUrl, _args.Type, episode.Id);
                cancellationToken.ThrowIfCancellationRequested();

                AppLog.WriteLine("[PreloadDiagnostics] stream-lookup-complete, videoId=" +
                    (episode?.Id ?? "") + ", source=preferred-addon, count=" +
                    (streams?.Count ?? 0));

                if (streams == null || streams.Count == 0)
                {
                    AppLog.WriteLine("[PreloadDiagnostics] stream-fallback-start, videoId=" +
                        (episode?.Id ?? "") + ", source=all-addons");
                    streams = await AppServices.Addons.GetStreamsAsync(_args.Type, episode.Id);
                    cancellationToken.ThrowIfCancellationRequested();
                    AppLog.WriteLine("[PreloadDiagnostics] stream-fallback-complete, videoId=" +
                        (episode?.Id ?? "") + ", count=" + (streams?.Count ?? 0));
                }

                var stream = streams.FirstOrDefault(s =>
                    StreamResolver.IsPlayable(s, AppServices.Settings.StreamingServerUrl));
                if (stream == null)
                {
                    AppLog.WriteLine("[PreloadDiagnostics] finished, videoId=" +
                        (episode?.Id ?? "") + ", result=no-playable-stream");
                    return null;
                }

                AppLog.WriteLine("[PreloadDiagnostics] playable-stream-selected, videoId=" +
                    (episode?.Id ?? "") + ", addon=" + (stream.AddonName ?? "") +
                    ", label=" + (stream.Label ?? ""));

                var resolved = StreamResolver.Resolve(
                    stream, AppServices.Settings.StreamingServerUrl);
                cancellationToken.ThrowIfCancellationRequested();
                if (resolved == null)
                {
                    AppLog.WriteLine("[PreloadDiagnostics] finished, videoId=" +
                        (episode?.Id ?? "") + ", result=resolve-failed");
                    return null;
                }

                var subtitles = new List<Subtitle>(resolved.Subtitles ?? new List<Subtitle>());

                AppLog.WriteLine("[PreloadDiagnostics] resolved, videoId=" +
                    (episode?.Id ?? "") + ", urlHost=" + GetUrlHost(resolved.Url) +
                    ", headers=" + (resolved.Headers?.Count ?? 0) +
                    ", subtitles=" + subtitles.Count +
                    ", mediaCreated=false, mediaPlayerCreated=false, playCalled=false, subtitleAttached=false");
                LogAppMemory("preload-resolved");

            AppLog.WriteLine("Next episode stream prepared: videoId=" + episode.Id +
                    ", addon=" + (stream.AddonName ?? "") +
                    ", title=" + (stream.Label ?? ""));

                return new PreparedEpisode
                {
                    Episode = episode,
                    Url = resolved.Url,
                    Headers = resolved.Headers,
                    Subtitles = subtitles,
                    LooksHdr = ((stream.Name ?? "") + " " + (stream.Title ?? "") + " " +
                        (stream.Description ?? "")).ToUpperInvariant().Contains("HDR"),
                    CodecHint = GetVideoCodecHint(stream)
                };
            }
            catch (OperationCanceledException)
            {
                AppLog.WriteLine("[PreloadDiagnostics] cancelled, videoId=" +
                    (episode?.Id ?? ""));
                return null;
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[PreloadDiagnostics] failed, videoId=" +
                    (episode?.Id ?? "") + ", exception=" + ex.GetType().Name +
                    ", message=" + ex.Message);
                AppLog.WriteLine("Next episode stream preparation failed: " + ex.Message);
                return null;
            }
        }

        private async Task<bool> StartPreparedNextEpisodeAsync()
        {
            if (_nextPreparationTask == null)
            {
                if (_nextDiscoveryTask != null)
                    await _nextDiscoveryTask;
                else
                    await LoadNextEpisodeAsync(
                        _lifecycleCancellation?.Token ?? CancellationToken.None);
            }

            if (_nextPreparationTask == null)
                return false;

            var prepared = await _nextPreparationTask;
            if (prepared == null || _player == null)
                return false;

            if (_isDisposing)
            {
                AppLog.WriteLine("[PlayerLifecycle] ignoring prepared episode after disposal began");
                return false;
            }

            _args = new PlayerArgs
            {
                Url = prepared.Url,
                VideoId = prepared.Episode.Id,
                Type = _args.Type,
                MetaId = _args.MetaId,
                Title = prepared.Episode.DisplayTitle,
                Background = _args.Background,
                Headers = prepared.Headers,
                Subtitles = prepared.Subtitles,
                LooksHdr = prepared.LooksHdr,
                CodecHint = prepared.CodecHint,
                AddonUrl = _args.AddonUrl
            };

            _resumeTimeMs = 0;
            _resumeApplied = true;
            _lastSavedTime = -1;
            _lastLocalSaveUtc = DateTime.MinValue;
            _lastServerSavedTime = -1;
            _completionHandled = false;
            _displayMatched = false;
            _nextEpisode = null;
            _nextPreparationTask = null;
            NextEpisodeButton.Visibility = Visibility.Collapsed;
            TitleText.Text = _args.Title ?? "";

            _nextDiscoveryTask = LoadNextEpisodeAsync(
                _lifecycleCancellation?.Token ?? CancellationToken.None);

            AppLog.WriteLine("[PreloadDiagnostics] activating-prepared-stream, videoId=" +
                _args.VideoId + ", mediaCreated=true, mediaPlayerReused=true, playCalled=true");
            LogAppMemory("activate-prepared-stream");
            AppLog.WriteLine("Starting next episode in existing player: videoId=" + _args.VideoId);
            ShowArtwork(_args.Background);
            PlayMedia(_args.Url, _args.AudioUrl, _args.Headers, _args.Subtitles);
            return true;
        }

        private void ShowArtwork(string url)
        {
            Artwork.Source = null;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                Artwork.Visibility = Visibility.Collapsed;
                return;
            }

            var image = new BitmapImage
            {
                CreateOptions = BitmapCreateOptions.IgnoreImageCache
            };
            image.UriSource = uri;
            Artwork.Source = image;
            Artwork.Visibility = Visibility.Visible;
        }

        private static string GetUrlHost(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return uri.Host;
            return "<invalid>";
        }

        private static bool IsHevcCodec(string codecHint)
        {
            return string.Equals(codecHint, "hevc", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(codecHint, "h265", StringComparison.OrdinalIgnoreCase);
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

        private void LogAppMemory(string reason)
        {
            try
            {
                var report = MemoryManager.GetAppMemoryReport();
                const double megabyte = 1024.0 * 1024.0;
                var totalUsageMb = report.TotalCommitUsage / megabyte;
                var privateUsageMb = report.PrivateCommitUsage / megabyte;
                var peakPrivateMb = report.PeakPrivateCommitUsage / megabyte;
                var totalLimitMb = report.TotalCommitLimit / megabyte;
                var expectedLimitMb = report.ExpectedTotalCommitLimit / megabyte;
                var effectiveLimitMb = totalLimitMb > 0 ? totalLimitMb : expectedLimitMb;
                var totalLimitUsagePercent = totalLimitMb > 0
                    ? totalUsageMb / totalLimitMb * 100.0
                    : 0.0;
                var expectedLimitUsagePercent = expectedLimitMb > 0
                    ? totalUsageMb / expectedLimitMb * 100.0
                    : 0.0;
                var usagePercent = expectedLimitMb > 0
                    ? expectedLimitUsagePercent
                    : effectiveLimitMb > 0
                    ? totalUsageMb / effectiveLimitMb * 100.0
                    : 0.0;
                var remainingMb = effectiveLimitMb > 0
                    ? Math.Max(0, effectiveLimitMb - totalUsageMb)
                    : 0.0;

                var appUsageMb = MemoryManager.AppMemoryUsage / megabyte;
                var appLimitMb = MemoryManager.AppMemoryUsageLimit / megabyte;
                var expectedAppLimitMb =
                    MemoryManager.ExpectedAppMemoryUsageLimit / megabyte;
                var appUsagePercent = appLimitMb > 0
                    ? appUsageMb / appLimitMb * 100.0
                    : 0.0;
                var expectedAppUsagePercent = expectedAppLimitMb > 0
                    ? appUsageMb / expectedAppLimitMb * 100.0
                    : 0.0;

                AppLog.WriteLine("[MemoryDiagnostics] reason=" + reason +
                    ", videoId=" + (_args?.VideoId ?? "") +
                    ", totalUsageMb=" + totalUsageMb.ToString("F1") +
                    ", privateUsageMb=" + privateUsageMb.ToString("F1") +
                    ", peakPrivateMb=" + peakPrivateMb.ToString("F1") +
                    ", totalLimitMb=" + totalLimitMb.ToString("F1") +
                    ", expectedLimitMb=" + expectedLimitMb.ToString("F1") +
                    ", remainingMb=" + remainingMb.ToString("F1") +
                    ", usagePercent=" + usagePercent.ToString("F1") +
                    ", totalLimitUsagePercent=" + totalLimitUsagePercent.ToString("F1") +
                    ", expectedLimitUsagePercent=" + expectedLimitUsagePercent.ToString("F1") +
                    ", appUsageMb=" + appUsageMb.ToString("F1") +
                    ", appLimitMb=" + appLimitMb.ToString("F1") +
                    ", expectedAppLimitMb=" + expectedAppLimitMb.ToString("F1") +
                    ", appUsagePercent=" + appUsagePercent.ToString("F1") +
                    ", expectedAppUsagePercent=" + expectedAppUsagePercent.ToString("F1") +
                    ", appUsageLevel=" + MemoryManager.AppMemoryUsageLevel);

                if (usagePercent >= 90.0)
                {
                    AppLog.WriteLine("[MemoryDiagnostics] CRITICAL, reason=" + reason +
                        ", usagePercent=" + usagePercent.ToString("F1") +
                        ", remainingMb=" + remainingMb.ToString("F1"));
                }
                else if (usagePercent >= 80.0)
                {
                    AppLog.WriteLine("[MemoryDiagnostics] WARNING, reason=" + reason +
                        ", usagePercent=" + usagePercent.ToString("F1") +
                        ", remainingMb=" + remainingMb.ToString("F1"));
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[MemoryDiagnostics] unavailable, reason=" + reason +
                    ", exception=" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void CollectManagedMemory(string reason)
        {
            try
            {
                var beforeBytes = GC.GetTotalMemory(false);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var afterBytes = GC.GetTotalMemory(false);

                AppLog.WriteLine("[MemoryDiagnostics] managed-gc, reason=" + reason +
                    ", beforeMb=" + (beforeBytes / (1024.0 * 1024.0)).ToString("F1") +
                    ", afterMb=" + (afterBytes / (1024.0 * 1024.0)).ToString("F1"));
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[MemoryDiagnostics] managed-gc unavailable, reason=" + reason +
                    ", exception=" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private sealed class PreparedEpisode
        {
            public Video Episode { get; set; }
            public string Url { get; set; }
            public IDictionary<string, string> Headers { get; set; }
            public IList<Subtitle> Subtitles { get; set; }
            public bool LooksHdr { get; set; }
            public string CodecHint { get; set; }
        }

        private async Task MarkCurrentVideoWatchedAsync()
        {
            if (_args?.IsTrailer == true ||
                !AppServices.Settings.IsLoggedIn ||
                string.IsNullOrWhiteSpace(_args?.MetaId) ||
                string.IsNullOrWhiteSpace(_args?.VideoId))
            {
                return;
            }

            try
            {
                await AppServices.EnsureAddonsLoadedAsync();

                var libraryItems = await AppServices.Api.GetLibraryAsync(
                    AppServices.Settings.AuthKey);
                var libraryItem = libraryItems.FirstOrDefault(item =>
                    string.Equals(
                        item.Id,
                        _args.MetaId,
                        StringComparison.OrdinalIgnoreCase));

                if (libraryItem == null)
                    return;

                var meta = await AppServices.Addons.GetMetaAsync(
                    _args.Type,
                    _args.MetaId);
                var episodes = WatchStateHelper.OrderEpisodes(meta?.Videos);
                var video = episodes.FirstOrDefault(item =>
                    string.Equals(
                        item.Id,
                        _args.VideoId,
                        StringComparison.OrdinalIgnoreCase));

                // Movies do not have an episode bitfield. This completion path
                // currently applies to series episodes only.
                if (video == null)
                    return;

                var watched = WatchStateHelper.SetVideo(
                    libraryItem.State?.Watched,
                    episodes,
                    video,
                    true);

                await AppServices.Api.UpdateLibraryWatchedAsync(
                    AppServices.Settings.AuthKey,
                    libraryItem.Id,
                    watched,
                    true);

                AppLog.WriteLine(
                    "Episode marked watched on completion: videoId=" +
                    _args.VideoId +
                    ", libraryId=" + libraryItem.Id);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "Completion watch update failed: " + ex.Message);
            }
        }

        private void OnPlaying()
        {
            _playbackStarted = true;
            Artwork.Visibility = Visibility.Collapsed;
            ReleaseSeek("playing");

            if (_audioSwitchPending)
            {
                var elapsed = DateTime.UtcNow - _audioSwitchStartedUtc;
                LogAudio("event=playing-after-switch, request=" + _audioSwitchRequest +
                    ", elapsedMs=" + (long)elapsed.TotalMilliseconds +
                    ", track=" + (_player?.AudioTrack ?? -1) +
                    ", timeMs=" + (_player?.Time ?? 0));
                _audioSwitchPending = false;
            }

            ApplySavedPlaybackPosition();
            Window.Current.CoreWindow.PointerCursor = null;

            SetBufferingIndicator(false);
            if (string.Equals(SeekStatusText.Text, "Seeking…", StringComparison.Ordinal))
                SeekStatusText.Visibility = Visibility.Collapsed;
            if (!_transientMessageVisible)
                ErrorText.Visibility = Visibility.Collapsed;
            PlayPauseIcon.Symbol = Symbol.Pause;
            DurationText.Text = Format(PlaybackLength);

            RefreshChapters();

            ShowOverlay();
        }

        private void OnBuffering(float cache)
        {
            SetBufferingIndicator(cache < 100);

            if (_seekInProgress && !_pauseForSeek && cache >= 100)
                ReleaseSeek("buffering-complete");

            if (_audioSwitchPending)
            {
                LogAudio("event=buffering, request=" + _audioSwitchRequest +
                    ", cache=" + cache.ToString("F1") +
                    ", track=" + (_player?.AudioTrack ?? -1) +
                    ", timeMs=" + (_player?.Time ?? 0));
            }
        }

        private void SetBufferingIndicator(bool isBuffering)
        {
            if (Buffering == null)
                return;

            Buffering.IsActive = isBuffering;
            Buffering.Visibility = isBuffering
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static void LogAudio(string message)
        {
            AppLog.WriteLine("[AudioDiagnostics] " + DateTime.UtcNow.ToString("O") +
                ", " + message);
        }

        private static string RedactNativeLog(string message)
        {
            if (string.IsNullOrEmpty(message))
                return message ?? "";

            message = Regex.Replace(
                message,
                @"https?://[^\s]+",
                match =>
                {
                    if (!Uri.TryCreate(match.Value.TrimEnd('.', ',', ';', ')', ']'),
                        UriKind.Absolute, out var uri))
                        return "<redacted-url>";

                    return uri.Scheme + "://" + uri.Host + "/<redacted>";
                },
                RegexOptions.IgnoreCase);

            message = Regex.Replace(
                message,
                @"(?i)([?&](?:token|auth|authKey|apiKey|apikey|access_token|refresh_token)=)[^\s&]+",
                "$1<redacted>");

            message = Regex.Replace(
                message,
                @"(?i)(torbox[\\/])[^\\/\s]+",
                "$1<redacted>");

            // LibVLC can print resolved stream credentials as a UNC-style
            // path, for example: \\host\enc~token\resolve\....
            message = Regex.Replace(
                message,
                @"(?i)(\\\\[^\\\s]+\\enc~)[^\\\s]+",
                "$1<redacted>");

            // Some LibVLC modules print the same credential without the UNC
            // prefix, for example: host/enc~token/resolve/....
            return Regex.Replace(
                message,
                @"(?i)(\b[^/\s]+/enc~)[^/\s]+",
                "$1<redacted>");
        }

        private void LogLibVlc(object level, object module, string message)
        {
            if (_isDisposing)
                return;

            if (string.Equals(module?.ToString(), "http", StringComparison.OrdinalIgnoreCase) &&
                (message ?? "").IndexOf("request:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }

            if (string.Equals(module?.ToString(), "http", StringComparison.OrdinalIgnoreCase) &&
                (message ?? "").IndexOf("response:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }

            var safeMessage = RedactNativeLog(message)
                .Replace("\r", " ")
                .Replace("\n", " ");

            if (string.Equals(level?.ToString(), "Error", StringComparison.OrdinalIgnoreCase))
                _lastLibVlcError = (module?.ToString() ?? "LibVLC") + ": " + safeMessage;

            if (string.Equals(module?.ToString(), "direct3d11", StringComparison.OrdinalIgnoreCase) &&
                safeMessage.IndexOf("SwapChain Present failed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var now = DateTime.UtcNow;
                if (now - _lastGraphicsDiagnosticsUtc >= TimeSpan.FromSeconds(5))
                {
                    _lastGraphicsDiagnosticsUtc = now;
                    OnUi(() =>
                    {
                        Video.LogGraphicsDiagnostics("libvlc-present-failed");
                        RecoverFromGraphicsFailure();
                    });
                }
            }

            if (safeMessage.IndexOf("subpicture heap full", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // LibVLC can emit this message repeatedly while its subtitle
                // renderer is wedged. Handle the first one and suppress the
                // flood while the short subtitle recovery is in progress.
                if (_subpictureHeapFullHandled || _subtitleRecoveryInProgress)
                    return;

                _subpictureHeapFullHandled = true;
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] subpicture heap full; temporarily disabling subtitles");

                var _ = Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () =>
                    {
                        BeginSubtitleRecovery();
                    });
            }

            if (string.Equals(module?.ToString(), "mkv", StringComparison.OrdinalIgnoreCase) &&
                safeMessage.IndexOf("unable to read KaxCluster", StringComparison.OrdinalIgnoreCase) >= 0 &&
                _seekInProgress)
            {
                OnUi(() =>
                {
                    ShowSeekError("Seek failed: LibVLC could not read the requested video position.");
                    ReleaseSeek("kaxcluster-read-failed");
                });
            }

            AppLog.WriteLine("[LibVLC] level=" + level +
                ", module=" + module +
                ", message=" + safeMessage);
        }

        private async Task NavigateToNextEpisodeStreamsAsync()
        {
            if (_completionHandled || _args == null || _player == null)
                return;

            try
            {
                if (_nextEpisode == null && _nextDiscoveryTask != null)
                    await _nextDiscoveryTask;

                var episode = _nextEpisode;
                if (episode == null)
                {
                    AppLog.WriteLine(
                        "[SubtitleDiagnostics] subpicture heap full; next episode unavailable, returning to streams page");
                    _completionHandled = true;
                    SavePlaybackPosition("subpicture-heap-full", true);
                    _lifecycleCancellation?.Cancel();
                    if (Frame.CanGoBack)
                        Frame.GoBack();
                    return;
                }

                _completionHandled = true;
                SavePlaybackPosition("subpicture-heap-full", true);

                var showTitle = _args.Title ?? "";
                var seasonMarker = showTitle.IndexOf(" S", StringComparison.OrdinalIgnoreCase);
                if (seasonMarker > 0)
                    showTitle = showTitle.Substring(0, seasonMarker);

                var title = showTitle;
                if (episode.Season.HasValue && episode.Episode.HasValue)
                {
                    title += " S" + episode.Season.Value.ToString("00") +
                        "E" + episode.Episode.Value.ToString("00");
                }

                AppLog.WriteLine(
                    "[SubtitleDiagnostics] navigating-next-episode-streams, videoId=" +
                    episode.Id);

                _lifecycleCancellation?.Cancel();
                Frame.Navigate(
                    typeof(StreamsPage),
                    new StreamsArgs
                    {
                        Type = _args.Type,
                        VideoId = episode.Id,
                        MetaId = _args.MetaId,
                        Title = string.IsNullOrWhiteSpace(title)
                            ? (episode.DisplayTitle ?? "")
                            : title,
                        ShowTitle = showTitle,
                        EpisodeTitle = episode.DisplayTitle,
                        EpisodeThumbnail = episode.Thumbnail,
                        EpisodeDescription = episode.Overview,
                        Background = _args.Background,
                        PreferredAddonUrl = _args.AddonUrl
                    });
            }
            catch (OperationCanceledException)
            {
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] next episode streams navigation cancelled");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] next episode streams navigation failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private async void MatchDisplay()
        {
            if (_displayMatched || _player == null || !AppServices.Settings.MatchDisplayMode)
                return;
            uint width = 0, height = 0;
            if (!_player.Size(0, ref width, ref height) || width == 0)
                return;
            _displayMatched = true;
            if (!_disableHdrForMemory)
                _disableHdrForMemory = Video.IsGraphicsMemoryHigh(HighGraphicsMemoryPercent);

            var hdrEnabled = _args.LooksHdr && !_disableHdrForMemory;
            AppLog.WriteLine("[PlaybackPolicy] display match, hdrRequested=" + _args.LooksHdr +
                ", hdrEnabled=" + hdrEnabled +
                ", highMemory=" + _disableHdrForMemory);
            await DisplayModeService.MatchAsync(width, height, _player.Fps, hdrEnabled);
        }

        private void UpdatePosition(long time)
        {
            var length = PlaybackLength;

            if (!_resumeApplied && length > 0)
                ApplySavedPlaybackPosition();

            PositionText.Text = Format(time);
            if (length > 0)
            {
                DurationText.Text = Format(length);
                Progress.Value = (double)time / length;
            }

            if (_resumeApplied &&
                (_lastSavedTime < 0 ||
                Math.Abs(time - _lastSavedTime) >= PlaybackSaveIntervalMs)
            )
            {
                SavePlaybackPosition("time-changed");
            }
        }

        private void ApplySavedPlaybackPosition()
        {
            if (_resumeApplied || !HasPlayback || PlaybackLength <= 0)
                return;

            _resumeApplied = true;

            if (_resumeTimeMs <= 0 ||
                _resumeTimeMs >= PlaybackLength * 0.95)
            {
                return;
            }

            var target = Math.Max(
                0,
                Math.Min(PlaybackLength - 1000, _resumeTimeMs));

            if (_player != null)
                _player.Time = target;
            UpdatePosition(target);

            AppLog.WriteLine(
                "Playback resumed: videoId=" +
                (_args?.VideoId ?? "") +
                ", timeMs=" + target +
                ", durationMs=" + PlaybackLength);
        }

        private static long LoadSavedPlaybackTime(string videoId)
        {
            if (string.IsNullOrWhiteSpace(videoId))
                return 0;

            var key = PlaybackStatePrefix + videoId;
            var value = ApplicationData.Current.LocalSettings.Values[key] as string;
            if (string.IsNullOrWhiteSpace(value))
                return 0;

            var parts = value.Split('|');
            return parts.Length > 2 && long.TryParse(parts[2], out var timeMs)
                ? timeMs
                : 0;
        }

        private void ShowError(string message)
        {
            _transientMessageTimer.Stop();
            _transientMessageVisible = false;
            SetBufferingIndicator(false);
            ErrorText.Visibility = Visibility.Collapsed;
            ShowStatusOverlay(message, false);
        }

        private void ShowTransientMessage(string message)
        {
            if (_isDisposing)
                return;

            _transientMessageVisible = true;
            ErrorText.Visibility = Visibility.Collapsed;
            ShowStatusOverlay(message, true);
            _transientMessageTimer.Stop();
            _transientMessageTimer.Start();
        }

        private void ShowStatusOverlay(string message, bool autoHide)
        {
            if (_isDisposing || StatusOverlay == null)
                return;

            StatusOverlayText.Text = message ?? "";
            StatusOverlay.Opacity = 1;
            StatusOverlay.Visibility = Visibility.Visible;

            if (autoHide)
            {
                _transientMessageTimer.Stop();
                _transientMessageTimer.Start();
            }
            else
            {
                _transientMessageTimer.Stop();
            }

            ShowOverlay();
        }

        private void BeginSubtitleRecovery()
        {
            if (_isDisposing || _player == null || _subtitleRecoveryInProgress)
                return;

            _subtitleTrackToRestore = _player.Spu;
            if (_subtitleTrackToRestore < 0)
            {
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] subpicture heap full but no active subtitle track was selected");
                ShowTransientMessage(
                    "Subtitle rendering encountered an error. Subtitles remain disabled.");
                return;
            }

            bool disabled;
            try
            {
                disabled = _player.SetSpu(-1);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] subtitle disable failed: " +
                    ex.GetType().Name + ": " + ex.Message);
                ShowError("Subtitle rendering failed: " + ex.Message);
                return;
            }

            AppLog.WriteLine(
                "[SubtitleDiagnostics] subtitles disabled for renderer recovery, track=" +
                _subtitleTrackToRestore + ", accepted=" + disabled);

            if (!disabled)
            {
                ShowError("Subtitle rendering failed. Subtitles remain disabled.");
                return;
            }

            _subtitleRecoveryInProgress = true;
            _subtitleRecoverySecondsRemaining = 3;
            ShowStatusOverlay(
                "Subtitle renderer overloaded. Subtitles will be re-enabled in 3 seconds.",
                false);
            _subtitleRecoveryTimer.Stop();
            _subtitleRecoveryTimer.Start();
        }

        private void SubtitleRecoveryTimer_Tick(object sender, object e)
        {
            if (_isDisposing)
            {
                _subtitleRecoveryTimer.Stop();
                return;
            }

            if (_subtitleRecoverySecondsRemaining > 1)
            {
                _subtitleRecoverySecondsRemaining--;
                var seconds = _subtitleRecoverySecondsRemaining == 1
                    ? "second"
                    : "seconds";
                ShowStatusOverlay(
                    "Subtitle renderer overloaded. Subtitles will be re-enabled in " +
                    _subtitleRecoverySecondsRemaining + " " + seconds + ".",
                    false);
                return;
            }

            _subtitleRecoveryTimer.Stop();
            var player = _player;
            var track = _subtitleTrackToRestore;
            _subtitleRecoveryInProgress = false;
            _subtitleRecoverySecondsRemaining = 0;
            _subtitleTrackToRestore = -1;

            if (player == null || track < 0)
            {
                ShowTransientMessage("Subtitles remain disabled.");
                return;
            }

            try
            {
                var restored = player.SetSpu(track);
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] subtitle recovery completed, track=" +
                    track + ", accepted=" + restored);
                ShowTransientMessage(
                    restored
                        ? "Subtitles re-enabled."
                        : "Subtitles could not be re-enabled.");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] subtitle restore failed: " +
                    ex.GetType().Name + ": " + ex.Message);
                ShowError("Subtitle restore failed: " + ex.Message);
            }
        }

        private void ShowOverlay(bool focusPlayPause = false)
        {
            var wasHidden = Overlay.Visibility != Visibility.Visible;
            Overlay.Visibility = Visibility.Visible;
            PlayerControlHints.Visibility = Visibility.Visible;

            if (focusPlayPause ||
                wasHidden ||
                FocusManager.GetFocusedElement() == null)
            {
                PlayPauseButton.Focus(FocusState.Keyboard);
            }

            _overlayTimer.Stop();
            _overlayTimer.Start();
        }

        private void HideOverlay()
        {
            _overlayTimer.Stop();
            if (PlaybackIsPlaying &&
                !AudioMenu.IsOpen &&
                !SubtitleMenu.IsOpen &&
                !ChapterMenu.IsOpen &&
                !VolumeFlyout.IsOpen)
            {
                Overlay.Visibility = Visibility.Collapsed;
                PlayerControlHints.Visibility = Visibility.Collapsed;
            }
        }

        private void RefreshChapters()
        {
            if (_player == null)
            {
                ChapterButton.Visibility = Visibility.Collapsed;
                return;
            }

            try
            {
                var chapters = _player.FullChapterDescriptions(_player.Title);
                AppLog.WriteLine("[ChapterDiagnostics] refresh, title=" + _player.Title +
                    ", count=" + (chapters?.Length ?? 0));
                ChapterButton.Visibility = chapters != null && chapters.Length > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                FillChapterMenu(chapters);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("Chapter discovery failed: " + ex.Message);
                ChapterButton.Visibility = Visibility.Collapsed;
            }
        }

        private void FillChapterMenu(
            LibVLCSharp.Shared.Structures.ChapterDescription[] chapters)
        {
            ChapterMenu.Items.Clear();
            AppLog.WriteLine("[ChapterDiagnostics] menu-build, count=" + (chapters?.Length ?? 0));

            if (chapters == null || chapters.Length == 0)
            {
                ChapterMenu.Items.Add(new MenuFlyoutItem
                {
                    Text = "No chapters",
                    IsEnabled = false
                });
                return;
            }

            for (var i = 0; i < chapters.Length; i++)
            {
                var chapter = chapters[i];
                var chapterNumber = i + 1;
                var chapterTimeOffset = chapter.TimeOffset;
                var chapterName = string.IsNullOrWhiteSpace(chapter.Name)
                    ? "Chapter " + chapterNumber
                    : chapter.Name;

                var item = new MenuFlyoutItem
                {
                    Text = chapterNumber + ". " + chapterName,
                    Tag = chapterTimeOffset
                };
                item.Click += (s, e) =>
                {
                    AppLog.WriteLine("[ChapterDiagnostics] menu-click, number=" +
                        chapterNumber + ", offsetMs=" + chapterTimeOffset +
                        ", name=" + chapterName);
                    SelectChapter(chapterTimeOffset);
                };
                ChapterMenu.Items.Add(item);
            }
        }

        private void SelectChapter(long chapterTimeOffset)
        {
            TrySeekTo(chapterTimeOffset, "chapter");
        }

        private void ChapterMenu_Opening(object sender, object e)
        {
            KeepOverlayVisibleForPopup();
            AppLog.WriteLine("[ChapterDiagnostics] menu-opening");
            RefreshChapters();
            _ = FocusFirstMenuItemAsync(ChapterMenu);
        }

        private void SelectAdjacentChapter(int direction)
        {
            if (_player == null)
                return;

            try
            {
                var chapters = _player.FullChapterDescriptions(_player.Title);
                if (chapters == null || chapters.Length == 0)
                    return;

                var current = _player.Time;
                var currentIndex = -1;
                for (var i = 0; i < chapters.Length; i++)
                {
                    if (chapters[i].TimeOffset <= current)
                        currentIndex = i;
                    else
                        break;
                }

                int targetIndex;
                if (direction < 0)
                {
                    // Back always means the previous chapter, even when the
                    // current position is already inside a chapter.
                    targetIndex = currentIndex - 1;
                }
                else
                {
                    // Forward advances to the next chapter. If playback is
                    // before the first chapter, select that first chapter.
                    targetIndex = currentIndex < 0 ? 0 : currentIndex + 1;
                }

                if (targetIndex < 0)
                {
                    AppLog.WriteLine("[ChapterDiagnostics] bumper ignored, direction=" +
                        direction + ", currentMs=" + current + ", reason=no-target");
                    return;
                }

                var target = chapters[targetIndex];
                // Seek just before the recorded boundary so LibVLC's MKV
                // preroll cannot leave playback at the end of the prior
                // chapter. The visible chapter still begins at its metadata
                // offset after decoding catches up.
                var targetMs = Math.Max(0, target.TimeOffset - 1000);
                AppLog.WriteLine("[ChapterDiagnostics] bumper, direction=" +
                    direction + ", currentIndex=" + currentIndex +
                    ", targetIndex=" + targetIndex +
                    ", currentName=" + (currentIndex >= 0 ? chapters[currentIndex].Name : "") +
                    ", targetName=" + (target.Name ?? "") +
                    ", targetChapterMs=" + target.TimeOffset +
                    ", targetSeekMs=" + targetMs);
                TrySeekTo(targetMs, "chapter-bumper");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[ChapterDiagnostics] bumper failed: " + ex.Message);
            }
        }

        private void GamepadTimer_Tick(object sender, object e)
        {
            if (Gamepad.Gamepads.Count == 0)
                return;

            var reading = Gamepad.Gamepads[0].GetCurrentReading();
            var buttons = reading.Buttons;

            var directionalInput =
                buttons.HasFlag(GamepadButtons.DPadLeft) ||
                buttons.HasFlag(GamepadButtons.DPadRight) ||
                buttons.HasFlag(GamepadButtons.DPadUp) ||
                buttons.HasFlag(GamepadButtons.DPadDown) ||
                Math.Abs(reading.LeftThumbstickX) >= 0.65 ||
                Math.Abs(reading.LeftThumbstickY) >= 0.65;

            var overlayWasVisible = Overlay.Visibility == Visibility.Visible;
            if (directionalInput)
            {
                if (!overlayWasVisible)
                    ShowOverlay(true);
                _suppressGamepadA = true;
            }
            else if (!buttons.HasFlag(GamepadButtons.A))
            {
                _suppressGamepadA = false;
            }

            // A = play/pause
            if (Pressed(buttons, GamepadButtons.A) && !_suppressGamepadA)
                if (!overlayWasVisible)
                {
                    TogglePause();
                }

            // X/Y = volume down/up in 5% steps.
            if (Pressed(buttons, GamepadButtons.X))
                AdjustVolume(-5);

            if (Pressed(buttons, GamepadButtons.Y))
                AdjustVolume(5);


            // Bumpers = previous/next chapter.
            if (Pressed(buttons, GamepadButtons.LeftShoulder))
                SelectAdjacentChapter(-1);

            if (Pressed(buttons, GamepadButtons.RightShoulder))
                SelectAdjacentChapter(1);

            // Triggers = large seek
            if (reading.LeftTrigger > 0.5 &&
                _previousLeftTrigger <= 0.5)
            {
                Seek(-300000);
            }

            if (reading.RightTrigger > 0.5 &&
                _previousRightTrigger <= 0.5)
            {
                Seek(300000);
            }

            _previousButtons = buttons;
            _previousLeftTrigger = reading.LeftTrigger;
            _previousRightTrigger = reading.RightTrigger;
            _previousThumbstickX = reading.LeftThumbstickX;
        }

        private bool Pressed(GamepadButtons current, GamepadButtons button)
        {
            return current.HasFlag(button) &&
                   !_previousButtons.HasFlag(button);
        }

        private void Seek(long deltaMs)
        {
            if (!PlaybackIsSeekable || PlaybackLength <= 1000)
                return;
            var target = Math.Max(0, Math.Min(PlaybackLength - 1000, PlaybackTime + deltaMs));
            TrySeekTo(target, "button");
        }

        private void TrySeekTo(long targetMs, string source)
        {
            if (!PlaybackIsSeekable)
                return;

            if (_seekInProgress)
            {
                _pendingSeekTarget = targetMs;
                _pendingSeekSource = source;
                SetBufferingIndicator(true);
                AppLog.WriteLine("Seek queued: source=" + source +
                    ", targetMs=" + targetMs + ", reason=seek-in-progress");
                return;
            }

            var now = DateTime.UtcNow;
            if (_lastSeekUtc != DateTime.MinValue &&
                (now - _lastSeekUtc).TotalMilliseconds < 350)
            {
                AppLog.WriteLine("Seek rejected: source=" + source + ", reason=debounced");
                return;
            }

            var length = PlaybackLength;
            if (length <= 1000)
                return;

            var target = Math.Max(0, Math.Min(length - 1000, targetMs));
            _seekInProgress = true;
            _pauseForSeek = PlaybackIsPlaying;
            _lastSeekUtc = now;
            _lastSeekTargetMs = target;
            SeekStatusText.Text = "Seeking…";
            SeekStatusText.Visibility = Visibility.Visible;
            SetBufferingIndicator(true);

            try
            {
                AppLog.WriteLine("Seek: source=" + source +
                    ", targetMs=" + target +
                    ", currentMs=" + PlaybackTime +
                    ", lengthMs=" + length);
                LogAppMemory("seek-before");

                if (_pauseForSeek && _player != null)
                {
                    _player.SetPause(true);
                }

                if (_player != null)
                    _player.Time = target;
                UpdatePosition(target);
                SavePlaybackPosition("seek");
                ShowOverlay();

                if (_pauseForSeek && _player != null)
                {
                    _player.Play();
                }
                LogAppMemory("seek-after");
            }
            catch (Exception ex)
            {
                _seekInProgress = false;
                _pauseForSeek = false;
                SetBufferingIndicator(false);
                ShowSeekError("Seek failed: " + ex.Message);
                AppLog.WriteLine("Seek failed: source=" + source +
                    ", type=" + ex.GetType().Name +
                    ", message=" + ex.Message);
            }
        }

        private void ReleaseSeek(string reason)
        {
            if (!_seekInProgress)
                return;

            _seekInProgress = false;
            _pauseForSeek = false;
            SetBufferingIndicator(false);
            if (string.Equals(SeekStatusText.Text, "Seeking…", StringComparison.Ordinal))
                SeekStatusText.Visibility = Visibility.Collapsed;
            AppLog.WriteLine("Seek released: reason=" + reason);

            if (_pendingSeekTarget.HasValue)
            {
                var target = _pendingSeekTarget.Value;
                var source = _pendingSeekSource ?? "queued";
                _pendingSeekTarget = null;
                _pendingSeekSource = null;
                AppLog.WriteLine("Seek dequeued: source=" + source +
                    ", targetMs=" + target);

                var _ = Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () => TrySeekTo(target, source));
            }
        }

        private bool IsRecentFailedSeek()
        {
            if (_lastSeekUtc == DateTime.MinValue || _player == null)
                return false;

            var elapsed = DateTime.UtcNow - _lastSeekUtc;
            var length = _player.Length;
            var current = Math.Max(0, _player.Time);
            return elapsed.TotalSeconds <= 3 &&
                length > 10000 &&
                _lastSeekTargetMs < length - 5000 &&
                current < length - 5000;
        }

        private void ShowSeekError(string message)
        {
            SetBufferingIndicator(false);
            SeekStatusText.Visibility = Visibility.Collapsed;
            ShowStatusOverlay(message, false);
            AppLog.WriteLine("[SeekDiagnostics] error-visible, message=" + message);
        }

        private void SavePlaybackPosition(
            string reason,
            bool forceServerSync = false)
        {
            if (_args?.IsTrailer == true ||
                !HasPlayback ||
                _args == null ||
                string.IsNullOrWhiteSpace(_args.VideoId))
            {
                return;
            }

            if (string.Equals(reason, "time-changed", StringComparison.OrdinalIgnoreCase) &&
                _lastLocalSaveUtc != DateTime.MinValue &&
                (DateTime.UtcNow - _lastLocalSaveUtc).TotalMilliseconds < PlaybackSaveIntervalMs)
            {
                return;
            }

            var time = Math.Max(0, PlaybackTime);
            var duration = Math.Max(0, PlaybackLength);
            if (!_resumeApplied && time <= 0)
                return;

            if (duration <= 0)
                return;

            var key = PlaybackStatePrefix + _args.VideoId;
            var value = string.Join("|", new[]
            {
                _args.VideoId,
                _args.Title ?? "",
                time.ToString(),
                duration.ToString(),
                DateTime.UtcNow.ToString("O"),
                Uri.EscapeDataString(_args.Url ?? "")
            });

            ApplicationData.Current.LocalSettings.Values[key] = value;
            _lastSavedTime = time;
            _lastLocalSaveUtc = DateTime.UtcNow;

            AppLog.WriteLine(
                "Playback saved: reason=" + reason +
                ", videoId=" + _args.VideoId +
                ", title=" + (_args.Title ?? "") +
                ", timeMs=" + time +
                ", durationMs=" + duration);

            _ = SyncPlaybackPositionAsync(time, duration, forceServerSync);
        }

        private async Task SyncPlaybackPositionAsync(
            long time,
            long duration,
            bool force)
        {
            var args = _args;
            var metaId = args?.MetaId;
            var videoId = args?.VideoId;
            if (args?.IsTrailer == true ||
                string.IsNullOrWhiteSpace(metaId) ||
                string.IsNullOrWhiteSpace(videoId) ||
                !AppServices.Settings.IsLoggedIn ||
                (!force &&
                 _lastServerSavedTime >= 0 &&
                 Math.Abs(time - _lastServerSavedTime) < ServerSyncIntervalMs))
            {
                return;
            }

            if (_serverSaveInProgress)
            {
                if (force)
                {
                    _pendingServerSync = true;
                    _pendingServerTime = time;
                    _pendingServerDuration = duration;
                    _pendingServerForce = true;
                }

                return;
            }

            _serverSaveInProgress = true;

            try
            {
                await AppServices.Api.UpdateLibraryPlaybackAsync(
                    AppServices.Settings.AuthKey,
                    metaId,
                    videoId,
                    time,
                    duration);

                _lastServerSavedTime = time;

                AppLog.WriteLine(
                    "Playback synced: videoId=" +
                    videoId +
                    ", libraryId=" + metaId +
                    ", timeMs=" + time +
                    ", durationMs=" + duration);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "Playback sync failed: " + ex.Message);
            }
            finally
            {
                _serverSaveInProgress = false;

                if (_pendingServerSync)
                {
                    var pendingTime = _pendingServerTime;
                    var pendingDuration = _pendingServerDuration;
                    var pendingForce = _pendingServerForce;

                    _pendingServerSync = false;
                    _pendingServerForce = false;

                    _ = SyncPlaybackPositionAsync(
                        pendingTime,
                        pendingDuration,
                        pendingForce);
                }
            }
        }

        private void TogglePause()
        {
            if (!HasPlayback)
                return;
            if (_player != null)
            {
                if (_player.IsPlaying)
                    _player.SetPause(true);
                else
                    _player.Play();
            }
        }

        private void Rewind_Click(object sender, RoutedEventArgs e) { Seek(-10000); }
        private void Forward_Click(object sender, RoutedEventArgs e) { Seek(30000); }
        private void PlayPause_Click(object sender, RoutedEventArgs e) { TogglePause(); }

        private void Memory_Click(object sender, RoutedEventArgs e)
        {
            var show = MemoryPanel.Visibility != Visibility.Visible;
            MemoryPanel.Visibility = show
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (show)
                UpdateMemoryText();
        }

        private static void FillTrackMenu(MenuFlyout menu, LibVLCSharp.Shared.Structures.TrackDescription[] tracks, int current, Action<int> select)
        {
            menu.Items.Clear();
            if (tracks == null || tracks.Length == 0)
            {
                menu.Items.Add(new MenuFlyoutItem { Text = "No tracks", IsEnabled = false });
                return;
            }
            foreach (var track in tracks)
            {
                var id = track.Id;
                var item = new ToggleMenuFlyoutItem
                {
                    Text = track.Name ?? ("Track " + id),
                    IsChecked = id == current,
                    Tag = id
                };
                item.Click += (s, a) => select(id);
                menu.Items.Add(item);
            }

        }

        private void OnUi(Action action)
        {
            var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (!_isDisposing && HasPlayback)
                    action();
            });
        }

        private static string Format(long ms)
        {
            var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        private void VolumeFlyout_Opening(object sender, object e)
        {
            KeepOverlayVisibleForPopup();
            UpdateVolumeControls();
            _ = FocusVolumeSliderAsync();
        }

        private void PopupFlyout_Closed(object sender, object e)
        {
            if (!_isDisposing)
                ShowOverlay();
        }

        private void KeepOverlayVisibleForPopup()
        {
            _overlayTimer.Stop();
            if (!_isDisposing)
            {
                Overlay.Visibility = Visibility.Visible;
                PlayerControlHints.Visibility = Visibility.Visible;
            }
        }

        private async Task FocusFirstMenuItemAsync(MenuFlyout menu)
        {
            try
            {
                await Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () =>
                    {
                        foreach (var item in menu.Items.OfType<Control>())
                        {
                            if (item.IsEnabled && item.Focus(FocusState.Programmatic))
                                break;
                        }
                    });
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[PlayerControls] popup focus failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private async Task FocusVolumeSliderAsync()
        {
            try
            {
                await Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () => VolumeSlider.Focus(FocusState.Programmatic));
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[AudioDiagnostics] volume slider focus failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void VolumeSlider_ValueChanged(
            object sender,
            Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!_updatingVolume)
                SetPlayerVolume((int)Math.Round(e.NewValue));
        }

        private void AdjustVolume(int delta)
        {
            if (_player == null || AppServices.Settings.AudioPassthrough)
                return;

            SetPlayerVolume(_player.Volume + delta);
        }

        private void SetPlayerVolume(int volume)
        {
            if (_player == null || AppServices.Settings.AudioPassthrough)
            {
                UpdateVolumeControls();
                return;
            }

            var maximum = AppServices.Settings.VolumeBoostEnabled ? 200 : 100;
            var clamped = Math.Max(0, Math.Min(maximum, volume));
            try
            {
                _player.Volume = clamped;
                _updatingVolume = true;
                VolumeSlider.Value = clamped;
                VolumeText.Text = clamped + "%";
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[AudioDiagnostics] volume change failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                _updatingVolume = false;
            }

            LogAudio("event=volume-changed, volume=" + clamped +
                ", maximum=" + maximum);
            ShowVolumeOverlay(clamped);
        }

        private void ShowVolumeOverlay(int volume)
        {
            if (VolumeOverlay == null)
                return;

            _volumeOverlayTimer.Stop();
            VolumeOverlay.Opacity = 1;
            VolumeOverlayText.Text = "Volume " + volume + "%";
            VolumeOverlay.Visibility = Visibility.Visible;
            _volumeOverlayTimer.Start();
        }

        private void VolumeOverlayTimer_Tick(object sender, object e)
        {
            _volumeOverlayTimer.Stop();
            var fade = new DoubleAnimation
            {
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(350))
            };
            fade.Completed += (s, args) =>
            {
                VolumeOverlay.Visibility = Visibility.Collapsed;
            };

            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            Storyboard.SetTarget(fade, VolumeOverlay);
            Storyboard.SetTargetProperty(fade, "Opacity");
            storyboard.Begin();
        }

        private void UpdateVolumeControls()
        {
            if (VolumeSlider == null || VolumeButton == null)
                return;

            var maximum = AppServices.Settings.VolumeBoostEnabled ? 200 : 100;
            var passthrough = AppServices.Settings.AudioPassthrough;
            var volume = _player == null ? 100 : _player.Volume;
            volume = Math.Max(0, Math.Min(maximum, volume));

            _updatingVolume = true;
            try
            {
                VolumeSlider.Maximum = maximum;
                VolumeSlider.IsEnabled = _player != null && !passthrough;
                VolumeButton.IsEnabled = _player != null && !passthrough;
                VolumeSlider.Value = volume;
                VolumeText.Text = passthrough ? "Passthrough" : volume + "%";
            }
            finally
            {
                _updatingVolume = false;
            }
        }

        private void AudioMenu_Opening(object sender, object e)
        {
            KeepOverlayVisibleForPopup();
            var tracks = _player?.AudioTrackDescription;
            LogAudio("event=menu-open, currentTrack=" + (_player?.AudioTrack ?? -1) +
                ", trackCount=" + (tracks?.Length ?? 0) +
                ", passthrough=" + AppServices.Settings.AudioPassthrough);
            if (tracks != null)
            {
                foreach (var track in tracks)
                {
                    LogAudio("event=track, id=" + track.Id +
                        ", name=" + (track.Name ?? "<unnamed>"));
                }
            }

            FillTrackMenu(
                AudioMenu,
                tracks,
                _player?.AudioTrack ?? -1,
                SelectAudioTrack);
            _ = FocusFirstMenuItemAsync(AudioMenu);
        }

        private void SelectAudioTrack(int id)
        {
            if (_player == null)
                return;

            var current = _player.AudioTrack;
            if (current == id)
            {
                LogAudio("event=selection-ignored, reason=already-selected, track=" + id);
                return;
            }

            _audioSwitchRequest++;
            _audioSwitchPending = true;
            _audioSwitchStartedUtc = DateTime.UtcNow;
            LogAudio("event=switch-start, request=" + _audioSwitchRequest +
                ", fromTrack=" + current +
                ", toTrack=" + id +
                ", timeMs=" + _player.Time +
                ", lengthMs=" + _player.Length +
                ", isPlaying=" + _player.IsPlaying);

            try
            {
                var accepted = _player.SetAudioTrack(id);
                LogAudio("event=switch-call-returned, request=" + _audioSwitchRequest +
                    ", accepted=" + accepted +
                    ", currentTrack=" + _player.AudioTrack);
            }
            catch (Exception ex)
            {
                _audioSwitchPending = false;
                LogAudio("event=switch-exception, request=" + _audioSwitchRequest +
                    ", type=" + ex.GetType().Name +
                    ", message=" + ex.Message);
            }
        }

        private void SubtitleMenu_Opening(object sender, object e)
        {
            KeepOverlayVisibleForPopup();
            FillTrackMenu(
                SubtitleMenu,
                _player?.SpuDescription,
                _player?.Spu ?? -1,
                SelectSubtitleTrack);

            SubtitleMenu.Items.Add(new MenuFlyoutSeparator());
            var load = new MenuFlyoutItem { Text = "Load additional subtitles" };
            load.Click += async (s, args) => await LoadAdditionalSubtitlesAsync();
            SubtitleMenu.Items.Add(load);
            _ = FocusFirstMenuItemAsync(SubtitleMenu);
        }

        private void SelectSubtitleTrack(int id)
        {
            if (_player == null)
                return;

            var wasPlaying = _player.IsPlaying;
            var currentTime = Math.Max(0, _player.Time);
            var accepted = _player.SetSpu(id);

            AppLog.WriteLine("[SubtitleDiagnostics] track selected, id=" + id +
                ", accepted=" + accepted + ", timeMs=" + currentTime +
                ", wasPlaying=" + wasPlaying);
            LogAppMemory("subtitle-track-selected");

            if (!accepted || currentTime <= 0)
                return;

            // LibVLC does not always redraw a subtitle cue that began before
            // the track was selected. Reposition one second locally so the
            // current cue is evaluated without restarting the stream.
            var refreshTime = Math.Max(0, currentTime - 1000);
            _player.Time = refreshTime;
            if (wasPlaying)
                _player.Play();
            else
                _player.SetPause(true);

            AppLog.WriteLine("[SubtitleDiagnostics] track refresh, fromMs=" +
                currentTime + ", toMs=" + refreshTime);
        }

        private async Task LoadAdditionalSubtitlesAsync()
        {
            if (_additionalSubtitlesLoading || _player == null || _args == null)
                return;

            if (IsMemoryTooLowForSubtitles())
            {
                ShowTransientMessage(
                    "Xbox memory is low, so subtitles could not be loaded.");
                AppLog.WriteLine(
                    "[SubtitleDiagnostics] manual subtitle load skipped because memory is low");
                return;
            }

            _additionalSubtitlesLoading = true;
            try
            {
                AppLog.WriteLine("[SubtitleDiagnostics] loading additional subtitles, videoId=" +
                    (_args.VideoId ?? ""));

                var subtitles = await AppServices.Addons.GetSubtitlesAsync(
                    _args.Type, _args.VideoId);

                var candidates = (subtitles ?? new List<Subtitle>())
                    .Where(s => !string.IsNullOrWhiteSpace(s.Url))
                    .GroupBy(s => s.Url, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .Where(s => !_loadedSubtitleUrls.Contains(s.Url))
                    .ToList();

                var preferred = AppServices.Settings.PreferredSubtitleLanguage;
                var selected = candidates.FirstOrDefault(s =>
                    string.Equals(s.Lang, preferred, StringComparison.OrdinalIgnoreCase));
                if (selected == null)
                    selected = candidates.FirstOrDefault();

                candidates = selected == null
                    ? new List<Subtitle>()
                    : new List<Subtitle> { selected };

                foreach (var subtitle in candidates)
                {
                    _player.AddSlave(MediaSlaveType.Subtitle, subtitle.Url, false);
                    _loadedSubtitleUrls.Add(subtitle.Url);
                }

                AppLog.WriteLine("[SubtitleDiagnostics] additional subtitles loaded, returned=" +
                    (subtitles?.Count ?? 0) + ", attached=" + candidates.Count);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[SubtitleDiagnostics] additional subtitle load failed: " +
                    ex.Message);
                ShowError("Could not load additional subtitles: " + ex.Message);
            }
            finally
            {
                _additionalSubtitlesLoading = false;
            }
        }

        private void UpdateClocks()
        {
            CurrentClockText.Text =
                DateTime.Now.ToString("h:mm tt");

            UpdateMemoryText();

            var remaining = Math.Max(
                0,
                (_player?.Length ?? 0) -
                (_player?.Time ?? 0));

            var finishTime = DateTime.Now.AddMilliseconds(remaining);

            RemainingClockText.Text =
                "Ends: " + finishTime.ToString("h:mm tt");
        }

        private void UpdateMemoryText()
        {
            try
            {
                var report = MemoryManager.GetAppMemoryReport();
                const double megabyte = 1024.0 * 1024.0;
                var totalUsageMb = report.TotalCommitUsage / megabyte;
                var appLimitMb = MemoryManager.AppMemoryUsageLimit / megabyte;
                var expectedAppLimitMb =
                    MemoryManager.ExpectedAppMemoryUsageLimit / megabyte;
                var displayLimitMb = appLimitMb > 0
                    ? appLimitMb
                    : expectedAppLimitMb;
                MemoryText.Text = displayLimitMb > 0
                    ? "Memory: " + totalUsageMb.ToString("F0") +
                        " / " + displayLimitMb.ToString("F0") + " MB"
                    : "Memory: " + totalUsageMb.ToString("F0") + " MB";

                if (DateTime.UtcNow - _lastMemoryDiagnosticsUtc >=
                    TimeSpan.FromSeconds(5))
                {
                    _lastMemoryDiagnosticsUtc = DateTime.UtcNow;
                    LogAppMemory("periodic");
                }
            }
            catch (Exception)
            {
                MemoryText.Text = "Memory: unavailable";
            }
        }
    }
}
