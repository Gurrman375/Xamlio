using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stremio.Core.Api;
using Stremio.Core.Settings;
using Xamlio.Services;
using Windows.Gaming.Input;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.Storage.Pickers;

namespace Xamlio.Views
{
    public sealed partial class SettingsPage : Page
    {
        private static readonly string[] Languages =
        {
            "eng",
            "spa",
            "por",
            "fre",
            "ger",
            "ita",
            "dut",
            "pol",
            "rus",
            "tur",
            "ara",
            "hin",
            "jpn",
            "kor",
            "chi"
        };

        private bool _initializing;
        private CancellationTokenSource _qrLoginCts;
        private readonly DispatcherTimer _gamepadTimer;
        private GamepadButtons _previousButtons;
        private DateTime _lastFocusMoveUtc = DateTime.MinValue;

        public SettingsPage()
        {
            InitializeComponent();
            _gamepadTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _gamepadTimer.Tick += GamepadTimer_Tick;
        }

        private void GamepadTimer_Tick(object sender, object e)
        {
            var gamepad = Gamepad.Gamepads.FirstOrDefault();
            if (gamepad == null)
                return;

            var buttons = gamepad.GetCurrentReading().Buttons;

            if (Pressed(buttons, GamepadButtons.DPadDown))
                MoveSettingsFocus(1);

            if (Pressed(buttons, GamepadButtons.DPadUp))
                MoveSettingsFocus(-1);

            _previousButtons = buttons;
        }

        // Windows may also translate the same Xbox D-pad press into a XAML
        // focus-navigation event. The Gamepad polling loop owns navigation on
        // this page, so suppress only the duplicate framework event. ComboBox
        // dropdowns retain their normal directional navigation.
        private void SuppressDefaultGamepadNavigation(
            CoreDispatcher sender,
            AcceleratorKeyEventArgs e)
        {
            if (e.EventType != CoreAcceleratorKeyEventType.KeyDown)
                return;

            if (Gamepad.Gamepads.Count == 0)
                return;

            var isVerticalNavigation =
                e.VirtualKey == VirtualKey.GamepadDPadDown ||
                e.VirtualKey == VirtualKey.GamepadDPadUp ||
                e.VirtualKey == VirtualKey.Down ||
                e.VirtualKey == VirtualKey.Up;

            if (!isVerticalNavigation)
            {
                return;
            }

            var focusedCombo = FocusManager.GetFocusedElement() as ComboBox;
            if (focusedCombo != null && focusedCombo.IsDropDownOpen)
                return;

            e.Handled = true;
        }

        private bool Pressed(
            GamepadButtons current,
            GamepadButtons button)
        {
            return current.HasFlag(button) &&
                !_previousButtons.HasFlag(button);
        }

        private void MoveSettingsFocus(int direction)
        {
            if ((DateTime.UtcNow - _lastFocusMoveUtc).TotalMilliseconds < 250)
                return;

            var focusedCombo = FocusManager.GetFocusedElement() as ComboBox;
            if (focusedCombo != null && focusedCombo.IsDropDownOpen)
            {
                return;
            }

            var controls = GetSettingsFocusableControls();
            if (controls.Count == 0)
                return;

            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            var index = controls.FindIndex(control =>
                ReferenceEquals(control, focused) ||
                IsDescendantOf(focused, control));
            if (index < 0)
            {
                var first = controls[direction > 0 ? 0 : controls.Count - 1];
                _lastFocusMoveUtc = DateTime.UtcNow;
                first.Focus(FocusState.Keyboard);
                return;
            }

            var nextIndex = index + direction;
            if (nextIndex < 0 || nextIndex >= controls.Count)
                return;

            _lastFocusMoveUtc = DateTime.UtcNow;
            controls[nextIndex].Focus(FocusState.Keyboard);
        }

        private static bool IsDescendantOf(
            DependencyObject element,
            DependencyObject ancestor)
        {
            var current = element;
            while (current != null)
            {
                if (ReferenceEquals(current, ancestor))
                    return true;
                current = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
            }

            return false;
        }

        private static bool IsEffectivelyFocusable(Control control)
        {
            if (control == null || !control.IsTabStop)
                return false;

            var current = (DependencyObject)control;
            while (current != null)
            {
                var frameworkElement = current as FrameworkElement;
                var ancestorControl = current as Control;
                if (frameworkElement != null &&
                    (frameworkElement.Visibility != Visibility.Visible ||
                     (ancestorControl != null && !ancestorControl.IsEnabled)))
                {
                    return false;
                }

                current = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
            }

            return true;
        }

        private List<Control> GetSettingsFocusableControls()
        {
            var controls = new List<Control>
            {
                Email,
                Password,
                LoginButton,
                QrLoginButton,
                CancelQrLoginButton,
                LogoutButton,
                ServerUrl,
                SmartKeyboard,
                TmdbApiKey,
                GetTmdbApiKeyButton,
                YouTubeLoginButton,
                YouTubeLogoutButton,
                YouTubeProfile,
                BlurUnwatchedEpisodeImages,
                SubtitleLang,
                AudioLang,
                SubtitlesEnabled,
                PreferSignsAndSongs,
                Passthrough,
                VolumeBoost,
                MatchDisplay,
                TvSafeMarginsToggle,
                LoggingEnabled,
                ShowMemoryUsage,
                ShowMemoryUsageOutsidePlayer,
                SaveLogButton,
                CalendarEnabled,
                ReleaseReminders,
                TestReleaseNotificationButton,
                AllowAddonModification,
                TmdbAttributionLink
            };

            return controls
                .Where(IsEffectivelyFocusable)
                .ToList();
        }

        protected override void OnNavigatedTo(
            NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _previousButtons = default(GamepadButtons);
            _lastFocusMoveUtc = DateTime.MinValue;
            _gamepadTimer.Start();

            if (Window.Current?.CoreWindow?.Dispatcher != null)
                Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated +=
                    SuppressDefaultGamepadNavigation;

            var settings = AppServices.Settings;

            _initializing = true;

            ServerUrl.Text =
                settings.StreamingServerUrl ?? "";

            SmartKeyboard.IsOn =
                settings.SmartKeyboardEnabled;

            TmdbApiKey.Password = settings.TmdbApiKey ?? "";
            UpdateTmdbStatus();
            _initializing = true;
            YouTubeProfile.ItemsSource = Enumerable.Range(1, 9)
                .Select(index => "Profile " + index)
                .ToList();
            YouTubeProfile.SelectedIndex = settings.YouTubeProfileIndex - 1;
            YouTubeProfile.IsEnabled = settings.YouTubeSignedIn;
            YouTubeLogoutButton.IsEnabled = settings.YouTubeSignedIn;
            YouTubeLoginStatus.Text = settings.YouTubeSignedIn
                ? "YouTube sign-in confirmed. Choose the profile used for trailers."
                : "Sign in here to reuse your YouTube account when playing trailers. " +
                    "The profile selector will unlock after sign-in is confirmed.";
            BlurUnwatchedEpisodeImages.IsOn =
                settings.BlurUnwatchedEpisodeImages;
            ShowMemoryUsage.IsOn =
                settings.ShowMemoryUsage;
            ShowMemoryUsageOutsidePlayer.IsOn =
                settings.ShowMemoryUsageOutsidePlayer;

            SubtitleLang.ItemsSource = Languages;
            AudioLang.ItemsSource = Languages;

            SubtitleLang.SelectedItem =
                Languages.Contains(
                    settings.PreferredSubtitleLanguage)
                    ? settings.PreferredSubtitleLanguage
                    : "eng";

            AudioLang.SelectedItem =
                Languages.Contains(settings.PreferredAudioLanguage)
                    ? settings.PreferredAudioLanguage
                    : "eng";

            SubtitlesEnabled.IsOn = settings.SubtitlesEnabled;
            PreferSignsAndSongs.IsOn = settings.PreferSignsAndSongs;

            Passthrough.IsOn =
                settings.AudioPassthrough;

            VolumeBoost.IsOn =
                settings.VolumeBoostEnabled;

            MatchDisplay.IsOn =
                settings.MatchDisplayMode;

            TvSafeMarginsToggle.IsOn =
                settings.UseTvSafeMargin;

            LoggingEnabled.IsOn = settings.LoggingEnabled;
            ApplyDiagnosticsState();

            ReleaseReminders.IsOn =
                settings.ReleaseRemindersEnabled;

            CalendarEnabled.IsOn =
                settings.CalendarEnabled;
            ApplyCalendarState();

            AllowAddonModification.IsOn =
                settings.AllowInstalledAddonModification;

            _initializing = false;

            UpdateAccount();

        }

        protected override void OnNavigatedFrom(
            NavigationEventArgs e)
        {
            _qrLoginCts?.Cancel();
            _gamepadTimer.Stop();
            _previousButtons = default(GamepadButtons);
            _lastFocusMoveUtc = DateTime.MinValue;

            if (Window.Current?.CoreWindow?.Dispatcher != null)
                Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -=
                    SuppressDefaultGamepadNavigation;

            base.OnNavigatedFrom(e);
        }

        private void UpdateAccount()
        {
            var loggedIn =
                AppServices.Settings.IsLoggedIn;

            LoginPanel.Visibility =
                loggedIn
                    ? Visibility.Collapsed
                    : Visibility.Visible;

            QrLoginButton.Visibility =
                loggedIn
                    ? Visibility.Collapsed
                    : Visibility.Visible;

            QrLoginPanel.Visibility =
                loggedIn
                    ? Visibility.Collapsed
                    : QrLoginPanel.Visibility;

            AccountPanel.Visibility =
                loggedIn
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            AccountText.Text =
                loggedIn
                    ? "Logged in to Stremio"
                    : "";
        }

        private async void Login_Click(
            object sender,
            RoutedEventArgs e)
        {
            LoginButton.IsEnabled = false;
            AccountStatus.Text = "Logging in...";

            try
            {
                var result =
                    await AppServices.Api.LoginAsync(
                        Email.Text.Trim(),
                        Password.Password);

                AppServices.Settings.AuthKey =
                    result.AuthKey;

                AppServices.Settings.Email =
                    result.User?.Email ??
                    Email.Text.Trim();

                Password.Password = "";

                AccountStatus.Text =
                    "Loading your addons...";

                await AppServices.ReloadAddonsAsync();

                AccountStatus.Text =
                    AppServices.Addons.Addons.Count +
                    " addon(s) loaded from your account.";

            }
            catch (StremioApiException ex)
            {
                AccountStatus.Text =
                    "Login failed: " + ex.Message;
            }
            catch (Exception ex)
            {
                AccountStatus.Text =
                    "Couldn't reach Stremio: " +
                    ex.Message;
            }
            finally
            {
                LoginButton.IsEnabled = true;
                UpdateAccount();
            }
        }

        private async void Logout_Click(
            object sender,
            RoutedEventArgs e)
        {
            var key =
                AppServices.Settings.AuthKey;

            AppServices.Settings.AuthKey = null;
            AppServices.Settings.Email = null;

            UpdateAccount();

            AccountStatus.Text = "";

            try
            {
                await AppServices.Api.LogoutAsync(key);
            }
            catch
            {
                // Continue logging out locally.
            }

            await AppServices.ReloadAddonsAsync();

        }

        private void ServerUrl_LostFocus(
            object sender,
            RoutedEventArgs e)
        {
            AppServices.Settings.StreamingServerUrl =
                ServerUrl.Text.Trim();
        }

        private void TmdbApiKey_LostFocus(
            object sender,
            RoutedEventArgs e)
        {
            AppServices.Settings.TmdbApiKey = TmdbApiKey.Password.Trim();
            UpdateTmdbStatus();
        }

        private async void GetTmdbApiKey_Click(
            object sender,
            RoutedEventArgs e)
        {
            const string tmdbApiSettingsUrl =
                "https://www.themoviedb.org/settings/api";

            try
            {
                var launched = await Launcher.LaunchUriAsync(
                    new Uri(tmdbApiSettingsUrl));
                if (!launched)
                {
                    AppLog.WriteLine(
                        "[TMDB] Could not launch API settings page.");
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[TMDB] Failed to launch API settings page: " +
                    ex.Message);
            }
        }

        private void YouTubeLogin_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (Frame == null)
                return;

            YouTubeLoginStatus.Text = "Checking YouTube sign-in...";
            Frame.Navigate(typeof(YouTubeLoginPage));
        }

        private void YouTubeLogout_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (Frame == null)
                return;

            YouTubeLoginStatus.Text = "Signing out of YouTube...";
            Frame.Navigate(
                typeof(YouTubeLoginPage),
                new YouTubeLoginArgs { SignOut = true });
        }

        private void YouTubeProfile_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (_initializing || YouTubeProfile.SelectedIndex < 0)
                return;

            AppServices.Settings.YouTubeProfileIndex =
                YouTubeProfile.SelectedIndex + 1;
        }

        private void UpdateTmdbStatus()
        {
            TmdbStatus.Text = string.IsNullOrWhiteSpace(
                AppServices.Settings.TmdbApiKey)
                ? "TMDB is not configured; artwork uses addon data and movie or series trailers are unavailable."
                : "TMDB API key saved. Backgrounds, episode artwork, and movie or series trailer lookup are enabled.";
        }

        private void BlurUnwatchedEpisodeImages_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
                AppServices.Settings.BlurUnwatchedEpisodeImages =
                    BlurUnwatchedEpisodeImages.IsOn;
        }

        private void SmartKeyboard_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
                AppServices.Settings.SmartKeyboardEnabled =
                    SmartKeyboard.IsOn;
        }

        private void ShowMemoryUsage_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing && LoggingEnabled.IsOn)
                AppServices.Settings.ShowMemoryUsage =
                    ShowMemoryUsage.IsOn;
        }

        private void ShowMemoryUsageOutsidePlayer_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
                AppServices.Settings.ShowMemoryUsageOutsidePlayer =
                    ShowMemoryUsageOutsidePlayer.IsOn;
        }

        private void LoggingEnabled_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (_initializing)
                return;

            var enabled = LoggingEnabled.IsOn;
            AppServices.Settings.LoggingEnabled = enabled;
            if (!enabled)
                AppServices.Settings.ShowMemoryUsage = false;

            AppLog.SetEnabled(enabled);
            AppLog.Initialize();
            ApplyDiagnosticsState();
            LoggingStatus.Text = enabled
                ? "Diagnostic logging enabled."
                : "Diagnostic logging disabled.";
        }

        private void ApplyDiagnosticsState()
        {
            var enabled = LoggingEnabled.IsOn;
            SaveLogButton.IsEnabled = enabled;
            TestReleaseNotificationButton.IsEnabled = enabled;
            ShowMemoryUsage.IsEnabled = enabled;
            // The shell memory baseline is independently useful for checking
            // app usage, so logging should not hide or reset it.
            ShowMemoryUsageOutsidePlayer.IsEnabled = true;
            if (!enabled)
            {
                ShowMemoryUsage.IsOn = false;
                AppServices.Settings.ShowMemoryUsage = false;
            }

            ShowMemoryUsage.IsOn =
                AppServices.Settings.ShowMemoryUsage;
            ShowMemoryUsageOutsidePlayer.IsOn =
                AppServices.Settings.ShowMemoryUsageOutsidePlayer;
            ApplyCalendarState();
        }

        private async void SaveLog_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!LoggingEnabled.IsOn)
                return;

            var picker = new FileSavePicker
            {
                SuggestedFileName =
                    "Xamlio-log-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm"),
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeChoices.Add(
                "Text file",
                new List<string> { ".txt" });

            var file = await picker.PickSaveFileAsync();
            if (file == null)
                return;

            var saved = await AppLog.SaveCopyAsync(file);
            LoggingStatus.Text = saved
                ? "Log saved to " + file.Name + "."
                : "Couldn't save the log.";
        }

        private void SubtitleLang_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_initializing &&
                SubtitleLang.SelectedItem is string language)
            {
                AppServices.Settings
                    .PreferredSubtitleLanguage = language;
            }
        }

        private void AudioLang_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_initializing &&
                AudioLang.SelectedItem is string language)
            {
                AppServices.Settings.PreferredAudioLanguage = language;
            }
        }

        private void SubtitlesEnabled_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
                AppServices.Settings.SubtitlesEnabled = SubtitlesEnabled.IsOn;
        }

        private void PreferSignsAndSongs_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
                AppServices.Settings.PreferSignsAndSongs = PreferSignsAndSongs.IsOn;
        }

        private void Passthrough_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
            {
                AppServices.Settings.AudioPassthrough =
                    Passthrough.IsOn;
            }
        }

        private void VolumeBoost_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
            {
                AppServices.Settings.VolumeBoostEnabled =
                    VolumeBoost.IsOn;
            }
        }

        private void MatchDisplay_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (!_initializing)
            {
                AppServices.Settings.MatchDisplayMode =
                    MatchDisplay.IsOn;
            }
        }

        private void TvSafeMarginsToggle_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (_initializing)
                return;

            AppServices.Settings.UseTvSafeMargin =
                TvSafeMarginsToggle.IsOn;

            var shell =
                App.RootFrame?.Content as ShellPage;

            shell?.ApplyDisplayMargins();
        }

        private void ReleaseReminders_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (_initializing)
                return;

            AppServices.Settings.ReleaseRemindersEnabled =
                ReleaseReminders.IsOn;
            ReleaseReminderService.RefreshScheduledNotifications();
        }

        private void CalendarEnabled_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (_initializing)
                return;

            AppServices.Settings.CalendarEnabled =
                CalendarEnabled.IsOn;
            ApplyCalendarState();
            ReleaseReminderService.RefreshScheduledNotifications();

            var shell = App.RootFrame?.Content as ShellPage;
            shell?.ApplyCalendarAvailability();

            ReleaseReminderStatus.Text = CalendarEnabled.IsOn
                ? "Calendar and release reminders enabled."
                : "Calendar and release reminders disabled.";
        }

        private void ApplyCalendarState()
        {
            var enabled = CalendarEnabled.IsOn;
            ReleaseReminders.IsEnabled = enabled;
            TestReleaseNotificationButton.IsEnabled =
                enabled && LoggingEnabled.IsOn;
        }

        private void AllowAddonModification_Toggled(
            object sender,
            RoutedEventArgs e)
        {
            if (_initializing)
                return;

            AppServices.Settings.AllowInstalledAddonModification =
                AllowAddonModification.IsOn;
        }

        private void TestReleaseNotification_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!AppServices.Settings.CalendarEnabled)
            {
                ReleaseReminderStatus.Text =
                    "Calendar and release reminders are disabled in Settings.";
                return;
            }

            ReleaseReminderStatus.Text =
                ReleaseReminderService.SendTestNotification();
        }

        private async void QrLogin_Click(
            object sender,
            RoutedEventArgs e)
        {
            _qrLoginCts?.Cancel();
            _qrLoginCts =
                new CancellationTokenSource();

            var token =
                _qrLoginCts.Token;

            QrLoginButton.IsEnabled = false;
            QrLoginPanel.Visibility =
                Visibility.Visible;

            QrLoginStatus.Text =
                "Creating login code...";

            QrCodeImage.Source = null;
            QrCodeText.Text = "";

            try
            {
                var result =
                    await AppServices.Api
                        .CreateLinkCodeAsync(token);

                if (result == null ||
                    string.IsNullOrWhiteSpace(
                        result.Code))
                {
                    QrLoginStatus.Text =
                        "Stremio did not return a login code.";

                    return;
                }

                var qrUrl = result.QrCode;

                if (string.IsNullOrWhiteSpace(qrUrl))
                {
                    qrUrl =
                        "https://link.stremio.com/qr?data=" +
                        Uri.EscapeDataString(result.Code);
                }

                QrCodeImage.Source =
                    new BitmapImage(
                        new Uri(
                            qrUrl,
                            UriKind.Absolute));

                QrCodeText.Text =
                    "Code: " + result.Code;

                QrLoginStatus.Text =
                    "Scan the QR code or open the link on another device.";

                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(
                        TimeSpan.FromSeconds(5),
                        token);

                    var authResult =
                        await AppServices.Api
                            .ReadLinkCodeAsync(
                                result.Code,
                                token);

                    if (authResult == null ||
                        string.IsNullOrWhiteSpace(
                            authResult.AuthKey))
                    {
                        continue;
                    }

                    AppServices.Settings.AuthKey =
                        authResult.AuthKey;

                    await AppServices.ReloadAddonsAsync();

                    QrLoginStatus.Text =
                        "Login successful.";

                    QrLoginPanel.Visibility =
                        Visibility.Collapsed;

                    UpdateAccount();
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                QrLoginStatus.Text =
                    "QR login canceled.";
            }
            catch (Exception ex)
            {
                QrLoginStatus.Text =
                    "QR login failed: " +
                    ex.Message;
            }
            finally
            {
                QrLoginButton.IsEnabled = true;
            }
        }

        private void CancelQrLogin_Click(
            object sender,
            RoutedEventArgs e)
        {
            _qrLoginCts?.Cancel();

            QrLoginPanel.Visibility =
                Visibility.Collapsed;

            QrLoginStatus.Text = "";
        }

    }
}
