using System;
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
    public sealed partial class YouTubeLoginPage : Page
    {
        private const string SmartTvUserAgent =
            "Mozilla/5.0 (SMART-TV; LINUX; Tizen 7.0) " +
            "AppleWebKit/537.36 (KHTML, like Gecko) " +
            "94.0.4606.31/7.0 TV Safari/537.36";

        private bool _closing;
        private bool _webViewClosed;
        private bool _sawGoogleSignIn;
        private bool _signOutRequested;

        public YouTubeLoginPage()
        {
            InitializeComponent();
            RequiresPointer = Windows.UI.Xaml.Controls.RequiresPointer.Never;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _signOutRequested = (e.Parameter as YouTubeLoginArgs)?.SignOut == true;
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
                CloseLogin("view-button");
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
                if (YouTubeWebView.CoreWebView2 != null)
                    _ = YouTubeWebView.CoreWebView2.ExecuteScriptAsync(
                        "window.__xamlioBack && window.__xamlioBack();");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in Back forwarding failed: " +
                    ex.Message);
            }

            return true;
        }

        private async Task InitializeWebViewAsync()
        {
            try
            {
                await YouTubeWebView.EnsureCoreWebView2Async();
                var core = YouTubeWebView.CoreWebView2;
                core.Settings.UserAgent = SmartTvUserAgent;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.NavigationStarting += NavigationStarting;
                core.NavigationCompleted += NavigationCompleted;
                core.WebMessageReceived += WebMessageReceived;

                if (_signOutRequested)
                {
                    await core.Profile.ClearBrowsingDataAsync(
                        CoreWebView2BrowsingDataKinds.AllSite);
                    AppServices.Settings.YouTubeSignedIn = false;
                    AppLog.WriteLine(
                        "[YouTubeWebView] YouTube site data cleared; signed out.");
                    CloseLogin("sign-out-complete");
                    return;
                }

                var scriptFile = await StorageFile.GetFileFromApplicationUriAsync(
                    new Uri("ms-appx:///Assets/TrailerWebView.js"));
                var script = await FileIO.ReadTextAsync(scriptFile);
                script =
                    "window.__xamlioEnableGuestAutoSelect = false;\n" +
                    "window.__xamlioReportAuthState = true;\n" +
                    "window.__xamlioKnownSignedIn = " +
                    (AppServices.Settings.YouTubeSignedIn ? "true" : "false") +
                    ";\n" + script;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(script);

                AppLog.WriteLine("[YouTubeWebView] opening sign-in page.");
                core.Navigate("https://www.youtube.com/tv");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in initialization failed: " +
                    ex.GetType().Name + ": " + ex.Message);
                StatusText.Text = "YouTube sign-in could not be opened.";
                await Task.Delay(900);
                CloseLogin("initialization-failed");
            }
        }

        private void NavigationStarting(
            CoreWebView2 sender,
            CoreWebView2NavigationStartingEventArgs args)
        {
            var uri = args.Uri ?? "";
            if (uri.IndexOf("accounts.google.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                uri.IndexOf("accounts.youtube.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                uri.IndexOf("servicelogin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                uri.IndexOf("signin", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _sawGoogleSignIn = true;
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in navigation detected, uri=" + uri);
            }
        }

        private void NavigationCompleted(
            CoreWebView2 sender,
            CoreWebView2NavigationCompletedEventArgs args)
        {
            if (!args.IsSuccess)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in navigation failed, status=" +
                    args.WebErrorStatus);
                return;
            }

            var source = YouTubeWebView.CoreWebView2?.Source ?? "";
            if (_sawGoogleSignIn &&
                source.IndexOf("youtube.com", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                AppServices.Settings.YouTubeSignedIn = true;
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in completed; closing sign-in page.");
                CloseLogin("sign-in-complete");
                return;
            }

            LoadingOverlay.Visibility = Visibility.Collapsed;
            YouTubeWebView.Focus(FocusState.Programmatic);
        }

        private void WebMessageReceived(
            CoreWebView2 sender,
            CoreWebView2WebMessageReceivedEventArgs args)
        {
            try
            {
                var message = JsonObject.Parse(args.WebMessageAsJson);
                var type = message.GetNamedString("type", "");
                if (string.Equals(
                    type,
                    "view",
                    StringComparison.OrdinalIgnoreCase))
                {
                    CloseLogin("view-button-webview");
                }
                else if (string.Equals(
                    type,
                    "auth-state",
                    StringComparison.OrdinalIgnoreCase))
                {
                    var state = message.GetNamedString("state", "");
                    if (string.Equals(
                        state,
                        "signed-in",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        AppServices.Settings.YouTubeSignedIn = true;
                        AppLog.WriteLine(
                            "[YouTubeWebView] sign-in confirmed.");
                        CloseLogin("sign-in-confirmed");
                    }
                    else if (string.Equals(
                        state,
                        "signed-out",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        AppServices.Settings.YouTubeSignedIn = false;
                        AppLog.WriteLine(
                            "[YouTubeWebView] sign-out detected; closing sign-in page.");
                        CloseLogin("sign-out-detected");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in message handling failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private async Task SendWebKeyAsync(string key)
        {
            try
            {
                if (YouTubeWebView.CoreWebView2 == null)
                    return;

                await YouTubeWebView.CoreWebView2.ExecuteScriptAsync(
                    "window.__xamlioKey && window.__xamlioKey('" +
                    key + "');");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in controller key failed, key=" +
                    key + ", exception=" + ex.Message);
            }
        }

        private void CloseLogin(string reason)
        {
            if (_closing)
                return;

            _closing = true;
            AppLog.WriteLine(
                "[YouTubeWebView] closing sign-in page, reason=" + reason);
            var shell = App.RootFrame?.Content as ShellPage;
            if (shell == null || !shell.CloseYouTubeLogin(this))
                _closing = false;
        }

        private void CloseWebView()
        {
            if (_webViewClosed)
                return;

            _webViewClosed = true;
            try
            {
                var core = YouTubeWebView.CoreWebView2;
                if (core != null)
                {
                    core.NavigationStarting -= NavigationStarting;
                    core.NavigationCompleted -= NavigationCompleted;
                    core.WebMessageReceived -= WebMessageReceived;
                    core.Stop();
                }

                YouTubeWebView.Close();
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in WebView closed.");
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[YouTubeWebView] sign-in WebView cleanup failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
