using System;
using System.Linq;
using System.Threading.Tasks;
using Xamlio.Services;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Xamlio.Views
{
    public sealed partial class ShellPage : Page
    {
        private Button _lastContentButton;
        private string _pendingToastType;
        private string _pendingToastId;
        private readonly DispatcherTimer _memoryBaselineTimer;

        public ShellPage()
        {
            InitializeComponent();
            RequiresPointer =
                Windows.UI.Xaml.Controls.RequiresPointer.Never;
            App.SetPointerInputEnabled(false);
            NavigationCacheMode =
                NavigationCacheMode.Required;

            _memoryBaselineTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _memoryBaselineTimer.Tick += (sender, args) =>
                UpdateMemoryBaseline("shell-periodic");

            Loaded += OnLoaded;

            if (Window.Current?.CoreWindow != null)
                Window.Current.CoreWindow.KeyDown +=
                    CoreWindow_KeyDown;
        }

        protected override void OnNavigatedTo(
            NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            RequiresPointer =
                Windows.UI.Xaml.Controls.RequiresPointer.Never;
            App.SetPointerInputEnabled(false);
            ApplyCalendarAvailability();
        }

        private void OnLoaded(
            object sender,
            RoutedEventArgs e)
        {
            ApplyDisplayMargins();
            ApplyCalendarAvailability();
            App.SetPointerInputEnabled(false);
            _memoryBaselineTimer.Start();
            UpdateMemoryBaseline("shell-loaded");

            if (ContentFrame.Content == null)
            {
                SetActiveNavigationButton("board");
                NavigateToPage("board");
            }
            else if (_lastContentButton == null)
                SetActiveNavigationButton("board");

            FocusContentAfterNavigation();

            if (!string.IsNullOrWhiteSpace(_pendingToastId))
            {
                var type = _pendingToastType;
                var id = _pendingToastId;
                _pendingToastType = null;
                _pendingToastId = null;
                _ = NavigatePendingToastAsync(type, id);
            }
        }

        public void ApplyCalendarAvailability()
        {
            var calendarEnabled = AppServices.Settings.CalendarEnabled;
            if (CalendarNavigationButton != null)
            {
                CalendarNavigationButton.Visibility = calendarEnabled
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (!calendarEnabled &&
                ContentFrame.CurrentSourcePageType == typeof(CalendarPage))
            {
                SetActiveNavigationButton("board");
                NavigateToPage("board");
            }
        }

        private async Task NavigatePendingToastAsync(string type, string id)
        {
            try
            {
                await Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () => NavigateToMetaNow(type, id));
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[Shell] Pending toast navigation failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void UpdateMemoryBaseline(string reason)
        {
            var memoryBaselineEnabled =
                AppServices.Settings.ShowMemoryUsageOutsidePlayer;
            MemoryBaselinePanel.Visibility = memoryBaselineEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (!memoryBaselineEnabled)
                return;

            try
            {
                var report = MemoryManager.GetAppMemoryReport();
                const double megabyte = 1024.0 * 1024.0;
                var usageMb = report.TotalCommitUsage / megabyte;
                var limitMb = report.TotalCommitLimit / megabyte;
                var expectedLimitMb = report.ExpectedTotalCommitLimit / megabyte;
                var displayLimitMb = limitMb > 0 ? limitMb : expectedLimitMb;

                MemoryBaselineText.Text = displayLimitMb > 0
                    ? "Memory: " + usageMb.ToString("F0") +
                        " / " + displayLimitMb.ToString("F0") + " MB"
                    : "Memory: " + usageMb.ToString("F0") + " MB";

                AppLog.WriteLine(
                    "[MemoryDiagnostics] reason=" + reason +
                    ", totalUsageMb=" + usageMb.ToString("F1") +
                    ", totalLimitMb=" + limitMb.ToString("F1") +
                    ", expectedLimitMb=" + expectedLimitMb.ToString("F1") +
                    ", usagePercent=" +
                    (displayLimitMb > 0
                        ? (usageMb / displayLimitMb * 100.0).ToString("F1")
                        : "0.0") +
                    ", appUsageMb=" +
                    (MemoryManager.AppMemoryUsage / megabyte).ToString("F1") +
                    ", appLimitMb=" +
                    (MemoryManager.AppMemoryUsageLimit / megabyte).ToString("F1") +
                    ", appUsageLevel=" + MemoryManager.AppMemoryUsageLevel);
            }
            catch (Exception ex)
            {
                MemoryBaselineText.Text = "Memory: unavailable";
                AppLog.WriteLine(
                    "[MemoryDiagnostics] unavailable, reason=" + reason +
                    ", exception=" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void CoreWindow_KeyDown(
            CoreWindow sender,
            KeyEventArgs args)
        {
            if (HandleControllerKey(args.VirtualKey))
                args.Handled = true;
        }

        private bool HandleControllerKey(VirtualKey key)
        {
            var trailer = ContentFrame.Content as TrailerPage;
            if (trailer != null)
                return trailer.HandleControllerKey(key);

            var youtubeLogin = ContentFrame.Content as YouTubeLoginPage;
            if (youtubeLogin != null)
                return youtubeLogin.HandleControllerKey(key);

            // Menu/Start is handled exclusively by the Windows.Gaming.Input polling
            // in the active page. Prevent shell controls from interpreting it as
            // a menu/overflow command and opening a blank popup.
            if (key == VirtualKey.GamepadMenu)
                return true;

            // View is an episode-action menu on the stream-selection page. On
            // all other pages it is intentionally consumed by the custom shell.
            if (key == VirtualKey.GamepadView)
            {
                var streams = ContentFrame.Content as StreamsPage;
                if (streams != null && streams.ShowEpisodeNavigationMenu())
                    return true;

                // The app uses a custom top navigation bar, so there is no system
                // navigation pane to open on other pages.
                AppLog.WriteLine(
                    "[Controller] suppressed default View navigation pane.");
                return true;
            }

            if (key == VirtualKey.GamepadLeftShoulder)
            {
                SelectAdjacentTab(-1);
                return true;
            }

            if (key == VirtualKey.GamepadRightShoulder)
            {
                SelectAdjacentTab(1);
                return true;
            }

            return false;
        }

        public void SetEpisodeActionsVisible(bool visible)
        {
            var visibility = visible
                ? Visibility.Visible
                : Visibility.Collapsed;
            StreamWatchStatusAction.Visibility = Visibility.Collapsed;
            MarkWatchedActionText.Text = "Mark watched";
            MarkWatchedAction.Visibility = visibility;
            MarkBelowAction.Visibility = visibility;
            BackgroundAction.Visibility = visibility;
        }

        public void SetTrailerMode(bool active)
        {
            TopNavigationBar.Visibility = active
                ? Visibility.Collapsed
                : Visibility.Visible;
            ShellTopRow.Height = active
                ? new GridLength(0)
                : new GridLength(40);

            if (active)
            {
                MemoryBaselinePanel.Visibility = Visibility.Collapsed;
                App.SetPointerInputEnabled(false);
            }
            else
            {
                UpdateMemoryBaseline("trailer-closed");
                App.SetPointerInputEnabled(false);
            }
        }

        public bool CloseTrailer(TrailerPage trailer)
        {
            if (!ReferenceEquals(ContentFrame.Content, trailer))
                return false;

            if (ContentFrame.CanGoBack)
            {
                ContentFrame.GoBack();
                return true;
            }

            return false;
        }

        public bool CloseYouTubeLogin(YouTubeLoginPage page)
        {
            if (!ReferenceEquals(ContentFrame.Content, page))
                return false;

            if (ContentFrame.CanGoBack)
            {
                ContentFrame.GoBack();
                return true;
            }

            return false;
        }

        public void SetStreamWatchHint(
            bool visible,
            bool canToggle,
            string status,
            string actionText)
        {
            StreamWatchStatusAction.Text = status ?? "";
            StreamWatchStatusAction.Visibility = visible &&
                !string.IsNullOrWhiteSpace(status)
                ? Visibility.Visible
                : Visibility.Collapsed;

            MarkWatchedActionText.Text = string.IsNullOrWhiteSpace(actionText)
                ? "Mark as watched"
                : actionText;
            MarkWatchedAction.Visibility = visible && canToggle
                ? Visibility.Visible
                : Visibility.Collapsed;

            // These are DetailPage-only hints and should not leak into the
            // stream-selection page.
            MarkBelowAction.Visibility = Visibility.Collapsed;
            BackgroundAction.Visibility = Visibility.Collapsed;
        }

        private void SelectAdjacentTab(int direction)
        {
            var items = NavigationBar.Children
                .OfType<Button>()
                .Where(item => item.Visibility == Visibility.Visible &&
                    item.IsEnabled &&
                    !IsEpisodeAction(item.Tag as string))
                .ToList();

            if (items.Count == 0)
                return;

            var currentIndex = items.FindIndex(
                item => ReferenceEquals(item, _lastContentButton));

            if (currentIndex < 0)
                currentIndex = 0;

            var nextIndex = currentIndex + direction;

            if (nextIndex < 0)
                nextIndex = items.Count - 1;
            else if (nextIndex >= items.Count)
                nextIndex = 0;

            var next = items[nextIndex];
            HandleNavigationTag(next.Tag as string, next);
        }

        public bool TryGoBack()
        {
            var trailer = ContentFrame.Content as TrailerPage;
            if (trailer != null)
                return trailer.HandleBackButton();

            var youtubeLogin = ContentFrame.Content as YouTubeLoginPage;
            if (youtubeLogin != null)
                return youtubeLogin.HandleBackButton();

            var streams = ContentFrame.Content as StreamsPage;
            if (streams != null && streams.TryCloseEpisodeNavigationMenu())
                return true;

            if (!ContentFrame.CanGoBack)
                return false;

            ContentFrame.GoBack();
            return true;
        }

        public void NavigateToMeta(string type, string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return;

            if (!IsLoaded)
            {
                _pendingToastType = type;
                _pendingToastId = id;
                AppLog.WriteLine("[Toast] Deferring title navigation until shell loaded.");
                return;
            }

            NavigateToMetaNow(type, id);
        }

        private void NavigateToMetaNow(string type, string id)
        {
            AppLog.WriteLine(
                "[Toast] Navigating to title: type=" + type + ", id=" + id + ".");

            ContentFrame.Navigate(typeof(DetailPage), new MetaArgs
            {
                Type = string.IsNullOrWhiteSpace(type) ? "series" : type,
                Id = id
            });
            ContentFrame.BackStack.Clear();
        }

        public void RestorePlaybackPath(PlayerArgs args)
        {
            SetActiveNavigationButton("library");

            ContentFrame.Navigate(typeof(LibraryPage));
            ContentFrame.BackStack.Clear();

            if (args == null || string.IsNullOrWhiteSpace(args.MetaId))
                return;

            ContentFrame.Navigate(typeof(DetailPage), new MetaArgs
            {
                Type = args.Type,
                Id = args.MetaId
            });

            ContentFrame.Navigate(typeof(StreamsPage), new StreamsArgs
            {
                Type = args.Type,
                VideoId = args.VideoId,
                MetaId = args.MetaId,
                Title = args.Title,
                Background = args.Background
            });
        }

        public void NavigateFromPlayerToStreams(StreamsArgs args)
        {
            if (args == null)
                return;

            ContentFrame.Navigate(typeof(StreamsPage), args);
        }

        private void NavigationButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var button = sender as Button;
            HandleNavigationTag(button?.Tag as string, button);
        }

        private void HandleNavigationTag(string tag, Button sourceButton)
        {
            if (IsEpisodeAction(tag))
            {
                var detail = ContentFrame.Content as DetailPage;
                if (detail != null)
                {
                    if (tag == "action-mark-watched")
                        detail.MarkFocusedEpisodeWatched();
                    else if (tag == "action-mark-below")
                        detail.MarkFocusedEpisodesBelow();
                    else
                        detail.CycleBackground();
                }

                RestoreContentSelection();
                return;
            }

            SetActiveNavigationButton(
                sourceButton?.Tag as string ?? tag);

            NavigateToPage(tag);
        }

        private void NavigateToPage(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
                tag = "board";

            if (tag == "calendar" && !AppServices.Settings.CalendarEnabled)
                tag = "board";

            Type page;

            switch (tag)
            {
                case "search":
                    page = typeof(SearchPage);
                    break;
                case "library":
                    page = typeof(LibraryPage);
                    break;
                case "calendar":
                    page = typeof(CalendarPage);
                    break;
                case "addons":
                    page = typeof(AddonsPage);
                    break;
                case "settings":
                    page = typeof(SettingsPage);
                    break;
                default:
                    page = typeof(BoardPage);
                    break;
            }

            if (ContentFrame.CurrentSourcePageType != page)
            {
                ContentFrame.Navigate(page);
                ContentFrame.BackStack.Clear();
            }

            FocusContentAfterNavigation();
        }

        private static bool IsEpisodeAction(string tag)
        {
            return tag == "action-mark-watched" ||
                tag == "action-mark-below" ||
                tag == "action-background";
        }

        private void SetActiveNavigationButton(string tag)
        {
            var buttons = NavigationBar.Children
                .OfType<Button>()
                .Where(item => !IsEpisodeAction(item.Tag as string))
                .ToList();

            foreach (var navigationButton in buttons)
            {
                var indicator = (navigationButton.Content as Grid)?.Children
                    .OfType<Border>()
                    .FirstOrDefault();
                if (indicator != null)
                    indicator.Visibility = Visibility.Collapsed;
            }

            var button = buttons.FirstOrDefault(item =>
                    string.Equals(item.Tag as string, tag,
                        StringComparison.OrdinalIgnoreCase));

            if (button != null)
            {
                _lastContentButton = button;
                var indicator = (button.Content as Grid)?.Children
                    .OfType<Border>()
                    .FirstOrDefault();
                if (indicator != null)
                    indicator.Visibility = Visibility.Visible;
            }
        }

        private void RestoreContentSelection()
        {
            if (_lastContentButton == null)
                SetActiveNavigationButton("library");
        }

        private async void FocusContentAfterNavigation()
        {
            await Dispatcher.RunAsync(
                CoreDispatcherPriority.Normal,
                () =>
                {
                    var focusable =
                        FindFirstFocusable(ContentFrame);

                    focusable?.Focus(
                        FocusState.Programmatic);
                });
        }

        private static Control FindFirstFocusable(
            DependencyObject root)
        {
            if (root == null)
                return null;

            if (root is Control control &&
                control.IsEnabled &&
                control.IsTabStop &&
                control.Visibility == Visibility.Visible)
            {
                return control;
            }

            for (var i = 0;
                 i < VisualTreeHelper.GetChildrenCount(root);
                 i++)
            {
                var result = FindFirstFocusable(
                    VisualTreeHelper.GetChild(root, i));

                if (result != null)
                    return result;
            }

            return null;
        }

        public static void ShowPlayer(PlayerArgs args)
        {
            App.RootFrame.Navigate(
                typeof(PlayerPage),
                args);
        }

        public void ApplyDisplayMargins()
        {
            ShellLayout.Margin = AppServices.Settings.UseTvSafeMargin
                ? new Thickness(48, 27, 48, 27)
                : new Thickness(0);
        }
    }
}
