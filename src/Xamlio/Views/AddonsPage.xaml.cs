using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Stremio.Core.Addons;
using Stremio.Core.Settings;
using Xamlio.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.UI.Xaml.Navigation;

namespace Xamlio.Views
{
    public sealed class AddonRow
    {
        public InstalledAddon Addon { get; }
        public bool IsCustom { get; }
        public bool IsDefault { get; }
        public bool SupportsConfiguration
        {
            get
            {
                var hints = Addon?.Manifest?.BehaviorHints;
                return hints != null &&
                    (hints.Configurable || hints.ConfigurationRequired);
            }
        }

        public string ConfigurationUrl => SupportsConfiguration
            ? Addon.BaseUrl.TrimEnd('/') + "/configure"
            : "";

        public string Name => Addon?.Manifest?.Name ?? "Unnamed addon";
        public string Description => Addon?.Manifest?.Description ?? "No description provided.";
        public string Logo => Addon?.Manifest?.Logo;
        public ImageSource LogoSource
        {
            get
            {
                var logo = Logo;
                if (!Uri.TryCreate(logo, UriKind.Absolute, out var uri))
                {
                    LogLogo("Invalid or missing logo URL: " + (logo ?? "<null>"));
                    return null;
                }

                try
                {
                    if (IsAbsoluteCinemaLogo(logo))
                    {
                        var compatibleSvg = new SvgImageSource(
                            new Uri("ms-appx:///Assets/AbsoluteCinemaLogo.svg"))
                        {
                            RasterizePixelWidth = 128,
                            RasterizePixelHeight = 128
                        };
                        LogLogo("Using local Absolute Cinema compatibility SVG for " +
                            logo + "; rasterize=128x128");
                        return compatibleSvg;
                    }

                    if (IsSvg(logo))
                    {
                        var svg = new SvgImageSource(uri)
                        {
                            RasterizePixelWidth = 128,
                            RasterizePixelHeight = 128
                        };
                        LogLogo("Creating SVG source: " + logo +
                            "; rasterize=128x128");
                        return svg;
                    }

                    LogLogo("Creating raster source: " + logo);
                    return new BitmapImage(uri);
                }
                catch (Exception ex)
                {
                    LogLogo("Could not create image source for " + logo + ": " +
                        ex.GetType().Name + ": " + ex.Message);
                    return null;
                }
            }
        }
        public string TransportUrl => Addon?.TransportUrl ?? "";
        public string TypesText
        {
            get
            {
                var types = Addon?.Manifest?.Types;
                return types == null || types.Count == 0
                    ? "Supported types: not specified"
                    : "Supported types: " + string.Join(", ", types);
            }
        }

        public string SourceText => IsDefault
            ? "Default"
            : "Supplied by user";

        public AddonRow(InstalledAddon addon, bool isCustom, bool isDefault)
        {
            Addon = addon;
            IsCustom = isCustom;
            IsDefault = isDefault;
        }

        private static bool IsSvg(string url)
        {
            var path = url;
            var queryIndex = path.IndexOf('?');
            if (queryIndex >= 0)
                path = path.Substring(0, queryIndex);

            var fragmentIndex = path.IndexOf('#');
            if (fragmentIndex >= 0)
                path = path.Substring(0, fragmentIndex);

            return path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAbsoluteCinemaLogo(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) &&
                string.Equals(uri.Host, "cinema.debrid.in",
                    StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath.EndsWith(
                    "/static/absolute-cinema-logo.svg",
                    StringComparison.OrdinalIgnoreCase);
        }

        private static void LogLogo(string message)
        {
            var line = "[Addons][Logo] " + message;
            Debug.WriteLine(line);
            AppLog.WriteLine(line);
        }
    }

    public sealed partial class AddonsPage : Page
    {
        private readonly List<AddonRow> _rows = new List<AddonRow>();
        private AddonRow _selectedRow;
        private bool _pageReady;

        public AddonsPage()
        {
            InitializeComponent();
            _pageReady = true;
            RequiresPointer = Windows.UI.Xaml.Controls.RequiresPointer.Never;
            App.SetPointerInputEnabled(false);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            RequiresPointer = Windows.UI.Xaml.Controls.RequiresPointer.Never;
            App.SetPointerInputEnabled(false);
            await LoadAddonsAsync(false);
            AddonList.Focus(FocusState.Programmatic);
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadAddonsAsync(true);
        }

        private async Task LoadAddonsAsync(bool forceReload)
        {
            var canModifyPulled = AppServices.Settings.AllowInstalledAddonModification;
            Loading.IsActive = true;
            Loading.Visibility = Visibility.Visible;
            EmptyText.Visibility = Visibility.Collapsed;
            StatusText.Text = "Loading addons...";
            RefreshButton.IsEnabled = false;
            AddonUrl.IsEnabled = true;
            SaveButton.IsEnabled = true;
            ModificationHint.Text = canModifyPulled
                ? "Default addons are read-only. Account-provided addon changes are enabled."
                : "Default addons are read-only. Custom addons can be added or removed. Enable installed addon changes in Settings to modify account-provided addons.";

            try
            {
                if (forceReload)
                    await AppServices.ReloadAddonsAsync();
                else
                    await AppServices.EnsureAddonsLoadedAsync();

                var customUrls = new HashSet<string>(
                    AppServices.Settings.ExtraAddonUrls ??
                        new List<string>(),
                    StringComparer.OrdinalIgnoreCase);
                var defaultUrls = new HashSet<string>(
                    AppSettings.DefaultAddonUrls,
                    StringComparer.OrdinalIgnoreCase);
                _rows.Clear();
                foreach (var addon in AppServices.Addons.Addons)
                {
                    if (addon == null || addon.Manifest == null)
                        continue;

                    _rows.Add(new AddonRow(
                        addon,
                        customUrls.Contains(addon.TransportUrl),
                        defaultUrls.Contains(addon.TransportUrl)));
                }

                _selectedRow = null;
                ApplyCategoryFilter();
                ClearAddonSelection();
                StatusText.Text = _rows.Count + " addon(s) loaded.";
            }
            catch (Exception ex)
            {
                AddonList.ItemsSource = null;
                EmptyText.Visibility = Visibility.Visible;
                StatusText.Text = "Couldn't load addons: " + ex.Message;
                AppLog.WriteLine("[Addons] Load failed: " + ex.Message);
            }
            finally
            {
                Loading.IsActive = false;
                Loading.Visibility = Visibility.Collapsed;
                RefreshButton.IsEnabled = true;
                AddonUrl.IsEnabled = true;
                SaveButton.IsEnabled = true;
                UpdateSelectionButtons();
            }
        }

        private async void SaveAddon_Click(object sender, RoutedEventArgs e)
        {
            var url = AddonUrl.Text.Trim();
            if (!IsValidAddonUrl(url))
            {
                StatusText.Text =
                    "Enter an http(s):// or stremio:// addon manifest URL.";
                return;
            }

            SaveButton.IsEnabled = false;
            StatusText.Text = "Checking addon manifest...";
            try
            {
                var manifest = await AppServices.Addons.Client
                    .GetManifestAsync(url);
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Name))
                {
                    StatusText.Text =
                        "That URL did not return a valid addon manifest.";
                    return;
                }

                var existingExact = _rows.FirstOrDefault(row =>
                    string.Equals(row.TransportUrl, url,
                        StringComparison.OrdinalIgnoreCase));
                if (existingExact != null)
                {
                    StatusText.Text = "That addon is already installed.";
                    return;
                }

                var urls = AppServices.Settings.ExtraAddonUrls ??
                    new List<string>();
                var duplicate = urls.Any(existing =>
                    string.Equals(existing, url,
                        StringComparison.OrdinalIgnoreCase));
                if (duplicate)
                {
                    StatusText.Text = "That custom addon is already configured.";
                    return;
                }

                var newDomain = GetAddonDomain(url);
                var sameDomainRows = _rows.Where(row =>
                    !string.Equals(row.TransportUrl, url,
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(GetAddonDomain(row.TransportUrl), newDomain,
                        StringComparison.OrdinalIgnoreCase)).ToList();
                var protectedMatches = sameDomainRows.Where(row =>
                    row.IsDefault ||
                    (!row.IsCustom &&
                        !AppServices.Settings.AllowInstalledAddonModification)).ToList();
                if (protectedMatches.Any(row => row.IsDefault))
                {
                    StatusText.Text = "Default addons are read-only and cannot be replaced.";
                    return;
                }

                if (protectedMatches.Count > 0)
                {
                    StatusText.Text = "An installed addon already uses this domain. " +
                        "Enable installed addon changes in Settings to replace it.";
                    return;
                }

                var disabledUrls = AppServices.Settings.DisabledAddonUrls ??
                    new List<string>();
                disabledUrls.RemoveAll(existing =>
                    string.Equals(GetAddonDomain(existing), newDomain,
                        StringComparison.OrdinalIgnoreCase));
                foreach (var row in sameDomainRows)
                {
                    urls.RemoveAll(existing => string.Equals(existing,
                        row.TransportUrl, StringComparison.OrdinalIgnoreCase));
                    if (!row.IsCustom && !disabledUrls.Any(existing =>
                        string.Equals(existing, row.TransportUrl,
                            StringComparison.OrdinalIgnoreCase)))
                    {
                        disabledUrls.Add(row.TransportUrl);
                    }
                }

                disabledUrls.RemoveAll(existing => string.Equals(existing, url,
                    StringComparison.OrdinalIgnoreCase));
                urls.Add(url);
                AppServices.Settings.ExtraAddonUrls = urls;
                AppServices.Settings.DisabledAddonUrls = disabledUrls;
                await AppServices.ReloadAddonsAsync();
                AddonUrl.Text = "";
                StatusText.Text = sameDomainRows.Count == 0
                    ? "Added " + manifest.Name + "."
                    : "Replaced " + sameDomainRows[0].Name + " with " + manifest.Name + ".";
                await LoadAddonsAsync(false);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Couldn't validate addon: " + ex.Message;
                AppLog.WriteLine("[Addons] Validation failed: " + ex.Message);
            }
            finally
            {
                SaveButton.IsEnabled = true;
            }
        }

        private void EditSelected_Click(object sender, RoutedEventArgs e)
        {
            var row = GetSelectedRow();
            if (row == null)
            {
                StatusText.Text = "Select an addon first.";
                return;
            }

            if (row.IsDefault)
            {
                StatusText.Text = row.Name + " is a default addon and is read-only.";
                return;
            }

            if (!CanModify(row))
            {
                StatusText.Text = "Enable installed addon changes in Settings first.";
                return;
            }

            if (!row.SupportsConfiguration)
            {
                StatusText.Text = row.Name +
                    " does not expose a configure page.";
                return;
            }

            ConfigureAddonAsync(row);
        }

        private async void ConfigureAddonAsync(AddonRow row)
        {
            try
            {
                var launched = await Launcher.LaunchUriAsync(
                    new Uri(row.ConfigurationUrl));
                StatusText.Text = launched
                    ? "Opened configuration for " + row.Name + "."
                    : "Couldn't open configuration for " + row.Name + ".";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Couldn't open addon configuration: " + ex.Message;
                AppLog.WriteLine("[Addons] Configure failed: " + ex.Message);
            }
        }

        private async void RemoveSelected_Click(object sender, RoutedEventArgs e)
        {
            var row = GetSelectedRow();
            if (row == null)
            {
                StatusText.Text = "Select an addon first.";
                return;
            }

            if (row.IsDefault)
            {
                StatusText.Text = row.Name + " is a default addon and is read-only.";
                return;
            }

            if (!CanModify(row))
            {
                StatusText.Text = "Enable installed addon changes in Settings first.";
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "Remove addon?",
                Content = "Remove " + row.Name + " from this Xbox?",
                PrimaryButtonText = "Remove",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
                return;

            var urls = AppServices.Settings.ExtraAddonUrls ??
                new List<string>();
            var disabledUrls = AppServices.Settings.DisabledAddonUrls ??
                new List<string>();
            urls.RemoveAll(existing => string.Equals(existing, row.TransportUrl,
                StringComparison.OrdinalIgnoreCase));
            disabledUrls.RemoveAll(existing => string.Equals(existing,
                row.TransportUrl, StringComparison.OrdinalIgnoreCase));
            if (!row.IsCustom)
                disabledUrls.Add(row.TransportUrl);
            AppServices.Settings.ExtraAddonUrls = urls;
            AppServices.Settings.DisabledAddonUrls = disabledUrls;
            await LoadAddonsAsync(true);
            StatusText.Text = "Removed " + row.Name + ".";
        }

        private void AddonList_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            _selectedRow = AddonList.SelectedItem as AddonRow;
            UpdateSelectionButtons();
        }

        private void CategoryFilter_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_pageReady || AddonList == null)
                return;

            ApplyCategoryFilter();
        }

        private void AddonLogo_ImageOpened(object sender, RoutedEventArgs e)
        {
            var image = sender as Image;
            var row = image?.DataContext as AddonRow;
            var line = "[Addons][Logo] Image opened: " +
                (row?.Logo ?? "<null>") +
                "; control=" + FormatSize(image?.ActualWidth, image?.ActualHeight) +
                "; source=" + DescribeImageSource(image?.Source);
            Debug.WriteLine(line);
            AppLog.WriteLine(line);
        }

        private void AddonLogo_ImageFailed(
            object sender,
            ExceptionRoutedEventArgs e)
        {
            var image = sender as Image;
            var row = image?.DataContext as AddonRow;
            var line = "[Addons][Logo] Image failed: " +
                (row?.Logo ?? "<null>") + "; error=" +
                (e.ErrorMessage ?? "<unknown>") +
                "; control=" + FormatSize(image?.ActualWidth, image?.ActualHeight) +
                "; source=" + DescribeImageSource(image?.Source);
            Debug.WriteLine(line);
            AppLog.WriteLine(line);
        }

        private static string FormatSize(double? width, double? height)
        {
            return (width.HasValue ? width.Value.ToString("0.##") : "?") +
                "x" + (height.HasValue ? height.Value.ToString("0.##") : "?");
        }

        private static string DescribeImageSource(ImageSource source)
        {
            var svg = source as SvgImageSource;
            if (svg != null)
            {
                return "svg[" + svg.RasterizePixelWidth + "x" +
                    svg.RasterizePixelHeight + "]";
            }

            var bitmap = source as BitmapImage;
            if (bitmap != null)
            {
                return "bitmap[" + bitmap.PixelWidth + "x" + bitmap.PixelHeight + "]";
            }

            return source == null ? "none" : source.GetType().Name;
        }

        private void AddonList_GotFocus(object sender, RoutedEventArgs e)
        {
            var item = FindAddonItem(e.OriginalSource as DependencyObject);
            var row = item?.Content as AddonRow;
            if (row == null)
                return;

            _selectedRow = row;
            if (!ReferenceEquals(AddonList.SelectedItem, row))
                AddonList.SelectedItem = row;
            UpdateSelectionButtons();
        }

        private void Addon_ItemClick(object sender, ItemClickEventArgs e)
        {
            var row = e.ClickedItem as AddonRow;
            if (row == null)
                return;

            _selectedRow = row;
            AddonList.SelectedItem = row;
            UpdateSelectionButtons();
            if (row.IsDefault)
            {
                StatusText.Text = row.Name + " is a default addon and is read-only.";
                return;
            }

            if (row.IsCustom)
            {
                StatusText.Text = row.SupportsConfiguration
                    ? row.Name + " supports configuration."
                    : row.Name + " can be removed, but it does not expose a configure page.";
                FocusAddonAction(row);
                return;
            }

            var canModifyPulled = AppServices.Settings.AllowInstalledAddonModification;
            StatusText.Text = !canModifyPulled
                ? row.Name + " is protected. Enable installed addon changes in Settings to modify it."
                : row.SupportsConfiguration
                    ? row.Name + " supports configuration and removal."
                    : row.Name + " can be removed, but it does not expose a configure page.";
            FocusAddonAction(row);
        }

        private void FocusAddonAction(AddonRow row)
        {
            if (row == null)
                return;

            var canModify = CanModify(row);
            if (!canModify)
                return;

            if (row.SupportsConfiguration)
            {
                EditButton.Focus(FocusState.Programmatic);
                return;
            }

            RemoveButton.Focus(FocusState.Programmatic);
        }

        private void UpdateSelectionButtons()
        {
            var row = GetSelectedRow();
            var canModify = CanModify(row);
            EditButton.IsEnabled = canModify && row.SupportsConfiguration;
            RemoveButton.IsEnabled = canModify;
        }

        private static bool CanModify(AddonRow row)
        {
            return row != null && !row.IsDefault &&
                (row.IsCustom || AppServices.Settings.AllowInstalledAddonModification);
        }

        private AddonRow GetSelectedRow()
        {
            return _selectedRow ?? AddonList.SelectedItem as AddonRow;
        }

        private void ClearAddonSelection()
        {
            _selectedRow = null;
            AddonList.SelectedIndex = -1;
            AddonList.SelectedItem = null;
            UpdateSelectionButtons();
        }

        private static ListViewItem FindAddonItem(DependencyObject element)
        {
            while (element != null)
            {
                var item = element as ListViewItem;
                if (item != null)
                    return item;

                element = VisualTreeHelper.GetParent(element);
            }

            return null;
        }

        private void ApplyCategoryFilter()
        {
            if (!_pageReady || AddonList == null || CategoryFilter == null)
                return;

            var category = (CategoryFilter.SelectedItem as ComboBoxItem)?.Tag as string;
            var visibleRows = string.IsNullOrWhiteSpace(category)
                ? _rows.ToList()
                : _rows.Where(row => GetCategories(row.Addon)
                    .Contains(category, StringComparer.OrdinalIgnoreCase)).ToList();

            AddonList.ItemsSource = visibleRows;
            EmptyText.Visibility = visibleRows.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateSelectionButtons();
        }

        private static IEnumerable<string> GetCategories(InstalledAddon addon)
        {
            var categories = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            var resources = addon?.Manifest?.Resources;
            if (resources != null)
            {
                foreach (var resource in resources)
                {
                    var resourceName = resource == null
                        ? null
                        : resource.Type == JTokenType.String
                            ? (string)resource
                            : resource is JObject
                                ? (string)resource["name"]
                                : null;
                    var category = CategoryName(resourceName);
                    if (category != null)
                        categories.Add(category);
                }
            }

            if (addon?.Manifest?.Catalogs != null &&
                addon.Manifest.Catalogs.Count > 0)
            {
                categories.Add("Catalogs");
            }

            if (categories.Count == 0)
                categories.Add("Other");

            return new[] { "Catalogs", "Metadata", "Streams", "Subtitles", "Other" }
                .Where(categories.Contains);
        }

        private static string CategoryName(string resourceName)
        {
            if (string.IsNullOrWhiteSpace(resourceName))
                return null;

            switch (resourceName.Trim().ToLowerInvariant())
            {
                case "catalog":
                case "catalogs":
                    return "Catalogs";
                case "meta":
                case "metadata":
                    return "Metadata";
                case "stream":
                case "streams":
                    return "Streams";
                case "subtitle":
                case "subtitles":
                    return "Subtitles";
                default:
                    return "Other";
            }
        }

        private static bool IsValidAddonUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return false;

            return string.Equals(uri.Scheme, Uri.UriSchemeHttp,
                       StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, Uri.UriSchemeHttps,
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, "stremio",
                    StringComparison.OrdinalIgnoreCase);
        }

        private static string GetAddonDomain(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri)
                ? uri.Host
                : null;
        }
    }
}
