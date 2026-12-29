using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Windows.Data.Json;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Xamlio.Services;

namespace Xamlio.Views
{
    public sealed partial class TrailerPage : Page
    {
        private const string SmartTvUserAgent =
            "Mozilla/5.0 (SMART-TV; LINUX; Tizen 7.0) " +
            "AppleWebKit/537.36 (KHTML, like Gecko) " +
            "94.0.4606.31/7.0 TV Safari/537.36";

        private TrailerArgs _args;
        private bool _closing;
        private bool _webViewClosed;
        private int _candidateIndex;

        public TrailerPage()
        {
            InitializeComponent();
            RequiresPointer = Windows.UI.Xaml.Controls.RequiresPointer.Never;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as TrailerArgs;
            (App.RootFrame?.Content as ShellPage)?.SetTrailerMode(true);
            await InitializeWebViewAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            CloseWebView();
            (App.RootFrame?.Content as ShellPage)?.SetTrailerMode(false);
            base.OnNavigatedFrom(e);
        }

        public bool HandleControllerKey(VirtualKey key)
        {
            if (key == VirtualKey.GamepadView)
            {
                CloseTrailer("view-button");
                return true;
            }

            if (key == VirtualKey.GamepadB)
                return HandleBackButton();

            if (key == VirtualKey.GamepadMenu ||
                key == VirtualKey.GamepadLeftShoulder ||
                key == VirtualKey.GamepadRightShoulder)
            {
                return true;
            }

            string webKey = null;
            switch (key)
            {
                case VirtualKey.GamepadA:
                case VirtualKey.Enter:
                    webKey = "Enter";
                    break;
                case VirtualKey.Up:
                    webKey = "ArrowUp";
                    break;
                case VirtualKey.Down:
                    webKey = "ArrowDown";
                    break;
                case VirtualKey.Left:
                    webKey = "ArrowLeft";
                    break;
                case VirtualKey.Right:
                    webKey = "ArrowRight";
                    break;
            }

            if (webKey == null)
                return false;

            _ = SendWebKeyAsync(webKey);
            return true;
        }

        public bool HandleBackButton()
        {
            if (_closing)
                return true;

            try
            {
                if (TrailerWebView.CoreWebView2 != null)
                    _ = TrailerWebView.CoreWebView2.ExecuteScriptAsync(
                        "window.__xamlioBack && window.__xamlioBack();");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] first Back forwarding failed: " +
                    ex.Message);
            }

            return true;
        }

        private async Task InitializeWebViewAsync()
        {
            if (_args == null || string.IsNullOrWhiteSpace(_args.VideoId))
            {
                CloseTrailer("missing-video-id");
                return;
            }

            try
            {
                await TrailerWebView.EnsureCoreWebView2Async();
                var core = TrailerWebView.CoreWebView2;
                core.Settings.UserAgent = SmartTvUserAgent;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.WebMessageReceived += WebMessageReceived;
                core.NavigationCompleted += NavigationCompleted;

                var scriptFile = await StorageFile.GetFileFromApplicationUriAsync(
                    new Uri("ms-appx:///Assets/TrailerWebView.js"));
                var script = await FileIO.ReadTextAsync(scriptFile);
                script = "window.__xamlioProfileIndex = " +
                    AppServices.Settings.YouTubeProfileIndex + ";\n" +
                    "window.__xamlioKnownSignedIn = " +
                    (AppServices.Settings.YouTubeSignedIn ? "true" : "false") +
                    ";\n" + script;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(script);

                NavigateToCandidate("opening");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] initialization failed, videoId=" +
                    (_args.VideoId ?? "") + ", exception=" +
                    ex.GetType().Name + ": " + ex.Message);
                StatusText.Text = "Trailer could not be opened.";
                await Task.Delay(900);
                CloseTrailer("initialization-failed");
            }
        }

        private void NavigationCompleted(
            CoreWebView2 sender,
            CoreWebView2NavigationCompletedEventArgs args)
        {
            if (!args.IsSuccess)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] navigation failed, videoId=" +
                    (_args?.VideoId ?? "") + ", status=" +
                    args.WebErrorStatus);
                if (TryNextCandidate("navigation-failed"))
                    return;
                StatusText.Text = "Trailer could not be loaded.";
                _ = CloseAfterDelayAsync("navigation-failed");
                return;
            }

            LoadingOverlay.Visibility = Visibility.Collapsed;
            TrailerWebView.Focus(FocusState.Programmatic);
        }

        private async void WebMessageReceived(
            CoreWebView2 sender,
            CoreWebView2WebMessageReceivedEventArgs args)
        {
            try
            {
                var message = JsonObject.Parse(args.WebMessageAsJson);
                var type = message.GetNamedString("type", "");
                if (string.Equals(type, "ended", StringComparison.OrdinalIgnoreCase))
                {
                    AppLog.WriteLine(
                        "[YouTubeWebView] trailer ended, videoId=" +
                        (_args?.VideoId ?? ""));
                    CloseTrailer("ended");
                }
                else if (string.Equals(type, "view", StringComparison.OrdinalIgnoreCase))
                {
                    AppLog.WriteLine(
                        "[YouTubeWebView] View button received from WebView, videoId=" +
                        (_args?.VideoId ?? ""));
                    CloseTrailer("view-button-webview");
                }
                else if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase))
                {
                    var detail = message.GetNamedString("detail", "unknown");
                    AppLog.WriteLine(
                        "[YouTubeWebView] trailer error, videoId=" +
                        (_args?.VideoId ?? "") + ", detail=" + detail);
                    if (TryNextCandidate(detail))
                        return;
                    StatusText.Text = "Trailer playback failed.";
                    await CloseAfterDelayAsync("web-error");
                }
                else if (string.Equals(type, "unavailable", StringComparison.OrdinalIgnoreCase))
                {
                    var detail = message.GetNamedString("detail", "unavailable");
                    AppLog.WriteLine(
                        "[YouTubeWebView] trailer unavailable, videoId=" +
                        (_args?.VideoId ?? "") + ", detail=" + detail);
                    if (TryNextCandidate(detail))
                        return;
                    StatusText.Text = "Trailer is unavailable in your region.";
                    await CloseAfterDelayAsync("web-error");
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] message handling failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private async Task CloseAfterDelayAsync(string reason)
        {
            await Task.Delay(900);
            CloseTrailer(reason);
        }

        private async Task SendWebKeyAsync(string key)
        {
            try
            {
                if (TrailerWebView.CoreWebView2 == null)
                    return;

                await TrailerWebView.CoreWebView2.ExecuteScriptAsync(
                    "window.__xamlioKey && window.__xamlioKey('" +
                    key + "');");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] controller key failed, key=" +
                    key + ", exception=" + ex.Message);
            }
        }

        private string CurrentVideoId
        {
            get
            {
                if (_args == null || _args.VideoIds == null ||
                    _candidateIndex < 0 || _candidateIndex >= _args.VideoIds.Count)
                    return _args?.VideoId;
                return _args.VideoIds[_candidateIndex];
            }
        }

        private void NavigateToCandidate(string reason)
        {
            var videoId = CurrentVideoId;
            if (TrailerWebView.CoreWebView2 == null ||
                string.IsNullOrWhiteSpace(videoId))
                return;

            AppLog.WriteLine(
                "[YouTubeWebView] " + reason + ", trailer candidate=" +
                (_candidateIndex + 1) + "/" +
                ((_args?.VideoIds != null && _args.VideoIds.Count > 0)
                    ? _args.VideoIds.Count
                    : 1) + ", videoId=" + videoId);
            TrailerWebView.CoreWebView2.Navigate(
                "https://www.youtube.com/tv#/watch?v=" +
                Uri.EscapeDataString(videoId));
        }

        private bool TryNextCandidate(string reason)
        {
            if (_args?.VideoIds == null ||
                _candidateIndex + 1 >= _args.VideoIds.Count)
                return false;

            _candidateIndex++;
            StatusText.Text = "Trying another trailer...";
            NavigateToCandidate("fallback after " + reason);
            return true;
        }

        private void CloseTrailer(string reason)
        {
            if (_closing)
                return;

            _closing = true;
            AppLog.WriteLine(
                "[YouTubeWebView] closing trailer, reason=" + reason +
                ", videoId=" + (_args?.VideoId ?? ""));
            var shell = App.RootFrame?.Content as ShellPage;
            if (shell == null || !shell.CloseTrailer(this))
                _closing = false;
        }

        private void CloseWebView()
        {
            if (_webViewClosed)
                return;

            _webViewClosed = true;
            try
            {
                var core = TrailerWebView.CoreWebView2;
                if (core != null)
                {
                    core.WebMessageReceived -= WebMessageReceived;
                    core.NavigationCompleted -= NavigationCompleted;
                    core.Stop();
                }

                TrailerWebView.Close();
                AppLog.WriteLine(
                    "[YouTubeWebView] trailer WebView closed, videoId=" +
                    (_args?.VideoId ?? ""));
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] trailer WebView cleanup failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
