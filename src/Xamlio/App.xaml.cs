using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xamlio.Services;
using Xamlio.Views;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Notifications;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Xamlio
{
    sealed partial class App : Application
    {
        private static bool _pointerHandlersConfigured;
        private static bool _pointerInputEnabled = false;

        internal static bool IsModalDialogOpen { get; set; }

        public App()
        {
            InitializeComponent();
            var settings = AppServices.Settings;
            if (!settings.LoggingEnabled)
            {
                settings.ShowMemoryUsage = false;
            }
            AppLog.SetEnabled(settings.LoggingEnabled);
            AppLog.Initialize();
            RequiresPointerMode =
                ApplicationRequiresPointerMode.WhenRequested;
            ApplicationViewScaling.TrySetDisableLayoutScaling(true);
            Suspending += OnSuspending;
        }

        public static Frame RootFrame
        {
            get { return Window.Current.Content as Frame; }
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            MotdMessage motd = null;
            if (!e.PrelaunchActivated)
            {
                try
                {
                    // Load this before creating the interactive shell so the
                    // user cannot navigate away before seeing a new MOTD.
                    motd = await AppServices.Motd.LoadAsync();
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine(
                        "[MOTD] Startup load failed: " + ex.Message);
                }
            }

            var rootFrame = EnsureRootFrame();
            AppLog.WriteLine(
                "[Toast] Launch arguments: " + (e.Arguments ?? "<null>") + ".");
            ReleaseReminderService.RefreshScheduledNotifications();

            if (!e.PrelaunchActivated)
            {
                if (rootFrame.Content == null)
                    rootFrame.Navigate(typeof(ShellPage), e.Arguments);

                Window.Current.Activate();

                await rootFrame.Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () => { });

                await ShowMotdAsync(motd);

                // Some Xbox builds deliver toast activation through the
                // launch callback instead of OnActivated. Handle both paths.
                HandleToastActivation(e.Arguments);
            }
        }

        private async Task ShowMotdAsync(MotdMessage motd)
        {
            if (motd == null || !motd.HasContent)
                return;

            const string dismissedMotdKey = "motdDismissedId";
            var dismissedId =
                ApplicationData.Current.LocalSettings.Values[
                    dismissedMotdKey] as string;

            if (!motd.IsDevelopmentOnly &&
                string.Equals(
                    dismissedId,
                    motd.Id,
                    StringComparison.Ordinal))
            {
                return;
            }

            var content = new StackPanel
            {
                MaxWidth = 1100
            };

            if (!string.IsNullOrWhiteSpace(motd.ImageUrl))
            {
                try
                {
                    content.Children.Add(
                        new Image
                        {
                            Height = 340,
                            Stretch = Stretch.UniformToFill,
                            Source = new BitmapImage(
                                new Uri(motd.ImageUrl))
                        });
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine(
                        "[MOTD] Image load failed: " + ex.Message);
                }
            }

            if (!string.IsNullOrWhiteSpace(motd.Text))
            {
                content.Children.Add(
                    new TextBlock
                    {
                        Margin = new Thickness(0, 12, 0, 0),
                        Text = motd.Text,
                        TextWrapping = TextWrapping.Wrap
                    });
            }

            try
            {
                IsModalDialogOpen = true;

                var dialog = new ContentDialog
                {
                    Title = string.IsNullOrWhiteSpace(motd.Title)
                        ? "Message of the Day"
                        : motd.Title,
                    Content = content,
                    MaxWidth = 1200,
                    PrimaryButtonText = "Dismiss",
                    DefaultButton = ContentDialogButton.Primary
                };

                dialog.Loaded += (sender, args) =>
                {
                    var dismissButton = FindDescendants<Button>(dialog)
                        .FirstOrDefault(button =>
                            string.Equals(
                                button.Content as string,
                                "Dismiss",
                                StringComparison.Ordinal));

                    dismissButton?.Focus(FocusState.Programmatic);
                };

                dialog.KeyDown += (sender, args) =>
                {
                    if (args.Key == VirtualKey.Escape ||
                        args.Key == VirtualKey.GamepadB)
                    {
                        args.Handled = true;
                    }
                };

                dialog.Closing += (sender, args) =>
                {
                    if (args.Result != ContentDialogResult.Primary)
                        args.Cancel = true;
                };

                var result = await dialog.ShowAsync();
                if (result == ContentDialogResult.Primary &&
                    !motd.IsDevelopmentOnly)
                {
                    ApplicationData.Current.LocalSettings.Values[
                        dismissedMotdKey] = motd.Id ?? "motd";
                    AppLog.WriteLine(
                        "[MOTD] Dismissed: " +
                        (motd.Id ?? "motd") + ".");
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[MOTD] Dialog display failed: " + ex.Message);
            }
            finally
            {
                IsModalDialogOpen = false;
            }
        }

        private static IEnumerable<T> FindDescendants<T>(
            DependencyObject root)
            where T : DependencyObject
        {
            if (root == null)
                yield break;

            for (var i = 0;
                i < VisualTreeHelper.GetChildrenCount(root);
                i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                    yield return match;

                foreach (var descendant in FindDescendants<T>(child))
                    yield return descendant;
            }
        }

        protected override void OnActivated(IActivatedEventArgs e)
        {
            base.OnActivated(e);

            AppLog.WriteLine("[Toast] Activation received: " + e.Kind + ".");

            if (e.Kind != ActivationKind.ToastNotification)
                return;

            var toastArgs = e as ToastNotificationActivatedEventArgs;
            HandleToastActivation(toastArgs?.Argument);
        }

        public static void HandleToastActivation(string argument)
        {
            var app = Current as App;
            if (app == null)
                return;

            if (!AppServices.Settings.CalendarEnabled)
            {
                AppLog.WriteLine(
                    "[Toast] Ignored release reminder activation because " +
                    "calendar and release reminders are disabled.");
                return;
            }

            AppLog.WriteLine(
                "[Toast] Argument: " + (argument ?? "<null>") + ".");
            var navigation = ParseToastNavigation(argument);
            if (navigation == null)
            {
                AppLog.WriteLine("[Toast] No valid title navigation was found.");
                return;
            }

            var rootFrame = app.EnsureRootFrame();
            app.NavigateFromToast(navigation, rootFrame);
        }

        private void NavigateFromToast(
            ToastNavigation navigation,
            Frame rootFrame)
        {
            if (rootFrame.Content == null)
                rootFrame.Navigate(typeof(ShellPage));

            Window.Current.Activate();

            var shell = rootFrame.Content as ShellPage;
            if (shell == null)
            {
                AppLog.WriteLine("[Toast] Shell was not created.");
                return;
            }

            shell.NavigateToMeta(navigation.Type, navigation.Id);
        }

        private Frame EnsureRootFrame()
        {
            ApplicationView.GetForCurrentView().SetDesiredBoundsMode(
                ApplicationViewBoundsMode.UseCoreWindow);

            var rootFrame = RootFrame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                Window.Current.Content = rootFrame;
                SystemNavigationManager.GetForCurrentView().BackRequested +=
                    OnBackRequested;
            }

            ConfigurePointerHandlers();
            return rootFrame;
        }

        private static ToastNavigation ParseToastNavigation(string argument)
        {
            if (string.IsNullOrWhiteSpace(argument))
                return null;

            var values = argument.Split('&')
                .Select(part => part.Split(new[] { '=' }, 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(
                    parts => parts[0],
                    parts => Uri.UnescapeDataString(parts[1]),
                    StringComparer.OrdinalIgnoreCase);
            string type;
            string id;
            if (!values.TryGetValue("type", out type) ||
                !values.TryGetValue("id", out id) ||
                string.IsNullOrWhiteSpace(id))
                return null;

            AppLog.WriteLine(
                "[Toast] Parsed title navigation: type=" + type +
                ", id=" + id + ".");

            return new ToastNavigation
            {
                Type = type,
                Id = id
            };
        }

        private sealed class ToastNavigation
        {
            public string Type { get; set; }
            public string Id { get; set; }
        }

        public static void SetPointerInputEnabled(bool enabled)
        {
            _pointerInputEnabled = enabled;

            var coreWindow = Window.Current?.CoreWindow;
            if (coreWindow == null)
                return;

            coreWindow.PointerCursor = enabled
                ? new CoreCursor(CoreCursorType.Arrow, 0)
                : null;
        }

        private static void ConfigurePointerHandlers()
        {
            if (_pointerHandlersConfigured)
                return;

            var coreWindow = Window.Current?.CoreWindow;
            if (coreWindow == null)
                return;

            _pointerHandlersConfigured = true;

            coreWindow.PointerPressed += BlockPointer;
            coreWindow.PointerReleased += BlockPointer;
            coreWindow.PointerMoved += BlockPointer;
            coreWindow.PointerWheelChanged += BlockPointer;
            coreWindow.PointerCursor = null;
        }

        private static void BlockPointer(
            CoreWindow sender,
            PointerEventArgs e)
        {
            if (!_pointerInputEnabled)
                e.Handled = true;
        }

        private void OnBackRequested(
            object sender,
            BackRequestedEventArgs e)
        {
            if (IsModalDialogOpen)
            {
                e.Handled = true;
                return;
            }

            var root = RootFrame;
            if (root == null)
                return;

            if (root.Content is PlayerPage player)
            {
                var playerArgs = player.CurrentArgs;
                player.HandleBackNavigation();

                if (root.Content is ShellPage shell)
                    shell.RestorePlaybackPath(playerArgs);

                e.Handled = true;
            }
            else if (root.Content is ShellPage shell && shell.TryGoBack())
            {
                e.Handled = true;
            }
            else if (root.CanGoBack)
            {
                root.GoBack();
                e.Handled = true;
            }
        }

        private void OnSuspending(
            object sender,
            SuspendingEventArgs e)
        {
            var deferral =
                e.SuspendingOperation.GetDeferral();

            DisplayModeService.RestoreDefault();
            deferral.Complete();
        }
    }
}
