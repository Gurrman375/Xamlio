using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stremio.Core.Addons;
using Xamlio.Services;
using Windows.Gaming.Input;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using Windows.UI.ViewManagement;

namespace Xamlio.Views
{
    public sealed class SearchRow
    {
        public string Key { get; set; }
        public string Title { get; set; }
        public ObservableCollection<MetaPreview> Items { get; } =
            new ObservableCollection<MetaPreview>();

        public Visibility RowVisibility =>
            Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public sealed partial class SearchPage : Page
    {
        private readonly ObservableCollection<SearchRow> _rows =
            new ObservableCollection<SearchRow>();
        private readonly ObservableCollection<MetaPreview> _suggestions =
            new ObservableCollection<MetaPreview>();
        private readonly Dictionary<string, int> _selectedIndexes =
            new Dictionary<string, int>();
        private readonly List<List<Button>> _keyboardRows =
            new List<List<Button>>();
        private readonly Dictionary<Button, int> _keyboardColumns =
            new Dictionary<Button, int>();
        private readonly DispatcherTimer _gamepadTimer;

        private int _searchId;
        private int _suggestionSearchId;
        private CancellationTokenSource _suggestionCts;
        private bool _loaded;
        private bool _horizontalHeld;
        private bool _verticalHeld;
        private bool _aHeld;
        private bool _bHeld;
        private bool _xHeld;
        private bool _yHeld;
        private bool _menuHeld;
        private bool _leftStickHeld;
        private bool _keyboardShift;
        private bool _analogHorizontalHeld;
        private bool _analogVerticalHeld;
        private bool _capsLock;
        private int _keyboardFocusRow = -1;
        private Button _keyboardFocusButton;
        private Button _spaceReturnButton;
        private DateTime _lastShiftPress = DateTime.MinValue;
        private DateTime _lastLeftStickPress = DateTime.MinValue;
        private DateTime _lastHorizontalMove = DateTime.MinValue;
        private DateTime _lastVerticalMove = DateTime.MinValue;

        private static readonly SolidColorBrush SelectedPosterBrush =
            new SolidColorBrush(Color.FromArgb(255, 192, 32, 255));
        private static readonly SolidColorBrush TransparentBrush =
            new SolidColorBrush(Colors.Transparent);

        public SearchPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required;
            RequiresPointer = Windows.UI.Xaml.Controls.RequiresPointer.Never;
            App.SetPointerInputEnabled(false);
            Rows.ItemsSource = _rows;
            Suggestions.ItemsSource = _suggestions;
            KeyboardSuggestions.ItemsSource = _suggestions;
            var topKeyboardRow = new List<Button>
            {
                KeyboardSymbolsButton
            };
            topKeyboardRow.AddRange(FindDescendants<Button>(KeyboardRow0));
            topKeyboardRow.Add(KeyboardDeleteButton);
            RegisterKeyboardRow(topKeyboardRow, 0);
            var keyboardRow1 = new List<Button>
            {
                KeyboardSymbolsButton
            };
            keyboardRow1.AddRange(FindDescendants<Button>(KeyboardRow1));
            keyboardRow1.Add(KeyboardDeleteButton);
            RegisterKeyboardRow(keyboardRow1, 0);
            var keyboardRow2 = new List<Button>
            {
                KeyboardShiftButton
            };
            keyboardRow2.AddRange(FindDescendants<Button>(KeyboardRow2));
            keyboardRow2.Add(KeyboardClearButton);
            RegisterKeyboardRow(keyboardRow2, 0);

            var keyboardRow3 = new List<Button>
            {
                KeyboardShiftButton
            };
            keyboardRow3.AddRange(FindDescendants<Button>(KeyboardRow3));
            keyboardRow3.Add(KeyboardClearButton);
            RegisterKeyboardRow(keyboardRow3, 0);
            var keyboardRow4 = FindDescendants<Button>(KeyboardRow4).ToList();
            RegisterKeyboardRow(keyboardRow4, 1);
            if (keyboardRow4.Count > 1)
                _keyboardColumns[keyboardRow4[1]] = 10;

            _gamepadTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _gamepadTimer.Tick += GamepadTimer_Tick;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            RequiresPointer = Windows.UI.Xaml.Controls.RequiresPointer.Never;
            App.SetPointerInputEnabled(false);
            _horizontalHeld = false;
            _verticalHeld = false;
            _aHeld = false;
            _bHeld = false;
            _xHeld = false;
            _yHeld = false;
            _menuHeld = false;
            _leftStickHeld = false;
            _keyboardShift = false;
            _capsLock = false;
            _keyboardFocusRow = -1;
            _keyboardFocusButton = null;
            _spaceReturnButton = null;
            _lastShiftPress = DateTime.MinValue;
            _lastLeftStickPress = DateTime.MinValue;
            _spaceReturnButton = null;
            _analogHorizontalHeld = false;
            _analogVerticalHeld = false;
            _lastHorizontalMove = DateTime.MinValue;
            _lastVerticalMove = DateTime.MinValue;

            if (!AppServices.Settings.SmartKeyboardEnabled)
            {
                KeyboardOverlay.Visibility = Visibility.Collapsed;
                Query.IsReadOnly = false;
                Query.PreventKeyboardDisplayOnProgrammaticFocus = false;
            }

            _gamepadTimer.Start();

            if (Window.Current?.CoreWindow?.Dispatcher != null)
                Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated +=
                    SuppressDefaultGamepadInput;

            if (_loaded)
                RestoreCurrentSelection();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _gamepadTimer.Stop();
            if (Window.Current?.CoreWindow?.Dispatcher != null)
                Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated -=
                    SuppressDefaultGamepadInput;
            _suggestionCts?.Cancel();
            _suggestionCts?.Dispose();
            _suggestionCts = null;
        }

        private void SearchPage_Loaded(object sender, RoutedEventArgs e)
        {
            _ = RestoreCurrentSelectionOnDispatcherAsync();
        }

        private void SearchList_Loaded(object sender, RoutedEventArgs e)
        {
            _ = RestoreCurrentSelectionOnDispatcherAsync();
        }

        private async Task RestoreCurrentSelectionOnDispatcherAsync()
        {
            try
            {
                await Dispatcher.RunAsync(
                    CoreDispatcherPriority.Low,
                    RestoreCurrentSelection);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[Search] Focus restoration failed: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void SearchPage_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.GamepadB &&
                KeyboardOverlay.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                CloseCustomKeyboard();
            }
        }

        private void SuppressDefaultGamepadInput(
            CoreDispatcher sender,
            AcceleratorKeyEventArgs e)
        {
            if (e.EventType != CoreAcceleratorKeyEventType.KeyDown ||
                Gamepad.Gamepads.Count == 0)
            {
                return;
            }

            var isNavigation =
                e.VirtualKey == VirtualKey.GamepadDPadLeft ||
                e.VirtualKey == VirtualKey.GamepadDPadRight ||
                e.VirtualKey == VirtualKey.GamepadDPadUp ||
                e.VirtualKey == VirtualKey.GamepadDPadDown;
            var isActivation = e.VirtualKey == VirtualKey.GamepadA &&
                AppServices.Settings.SmartKeyboardEnabled;
            var isKeyboardAction = KeyboardOverlay.Visibility == Visibility.Visible &&
                (e.VirtualKey == VirtualKey.GamepadB ||
                 e.VirtualKey == VirtualKey.GamepadMenu ||
                 e.VirtualKey == VirtualKey.GamepadX ||
                 e.VirtualKey == VirtualKey.GamepadY);

            if (isNavigation || isActivation || isKeyboardAction)
                e.Handled = true;
        }

        private void SearchList_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Result navigation is owned by the Gamepad polling loop. Stop
            // XAML from moving focus a second time for D-pad input. Plain
            // directional keys are left to XAML for thumbstick navigation.
            if (e.Key == VirtualKey.GamepadDPadLeft ||
                e.Key == VirtualKey.GamepadDPadRight ||
                e.Key == VirtualKey.GamepadDPadUp ||
                e.Key == VirtualKey.GamepadDPadDown)
            {
                e.Handled = true;
            }
        }

        private async void Query_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.GamepadA)
            {
                if (!AppServices.Settings.SmartKeyboardEnabled)
                    return;

                e.Handled = true;
                OpenCustomKeyboard();
                return;
            }

            if (e.Key != VirtualKey.Enter &&
                e.Key != VirtualKey.GamepadMenu)
            {
                return;
            }

            e.Handled = true;
            await SearchAsync(Query.Text.Trim());
        }

        private void Query_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (AppServices.Settings.SmartKeyboardEnabled)
                OpenCustomKeyboard();
            else
            {
                Query.IsReadOnly = false;
                Query.PreventKeyboardDisplayOnProgrammaticFocus = false;
            }
        }

        private async void Query_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            var text = Query.Text.Trim();
            var id = ++_suggestionSearchId;
            _suggestionCts?.Cancel();
            _suggestionCts?.Dispose();
            _suggestionCts = new CancellationTokenSource();
            var cancellationToken = _suggestionCts.Token;
            _suggestions.Clear();
            SetSuggestionVisibility(false);

            if (text.Length < 2)
                return;

            try
            {
                await Task.Delay(300, cancellationToken);
                if (id != _suggestionSearchId ||
                    !string.Equals(text, Query.Text.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                // Only the debounce delay is cancelled. Once a lookup starts,
                // allow it to finish and discard it if a newer query replaced it.
                var results = await GetSearchResultsAsync(text);
                if (id != _suggestionSearchId)
                    return;

                foreach (var result in RankSuggestions(results, text)
                    .Take(8))
                {
                    _suggestions.Add(result);
                }

                SetSuggestionVisibility(_suggestions.Count > 0);
                AppLog.WriteLine(
                    "[Search][Suggestions] query=" + text +
                    ", results=" + _suggestions.Count);
            }
            catch (OperationCanceledException)
            {
                // A newer keystroke replaced this request.
            }
            catch
            {
                // Suggestions are optional. The full search still reports errors.
                AppLog.WriteLine(
                    "[Search][Suggestions] failed, query=" + text);
                SetSuggestionVisibility(false);
            }
        }

        private void OpenCustomKeyboard()
        {
            if (!AppServices.Settings.SmartKeyboardEnabled)
            {
                Query.IsReadOnly = false;
                Query.PreventKeyboardDisplayOnProgrammaticFocus = false;
                return;
            }

            if (KeyboardOverlay.Visibility == Visibility.Visible)
                return;

            _keyboardShift = false;
            _capsLock = false;
            _lastShiftPress = DateTime.MinValue;
            _lastLeftStickPress = DateTime.MinValue;
            KeyboardMode.Text = "abc";
            UpdateKeyboardShiftVisual();
            Query.IsReadOnly = true;
            Query.PreventKeyboardDisplayOnProgrammaticFocus = true;
            Query.SelectionStart = Query.Text.Length;
            Query.SelectionLength = 0;
            KeyboardOverlay.Visibility = Visibility.Visible;
            SetSuggestionVisibility(_suggestions.Count > 0);
            FocusKeyboardButton(1, 0);
        }

        private void CloseCustomKeyboard(bool showSuggestions = true)
        {
            KeyboardOverlay.Visibility = Visibility.Collapsed;
            _keyboardFocusRow = -1;
            _keyboardFocusButton = null;
            SetSuggestionVisibility(showSuggestions && _suggestions.Count > 0);
            Query.Focus(FocusState.Programmatic);
        }

        private void SetSuggestionVisibility(bool show)
        {
            // Suggestions belong to the custom smart keyboard only. The
            // normal search bar should remain a plain input field.
            SuggestionPanel.Visibility = Visibility.Collapsed;
            KeyboardSuggestionPanel.Visibility = show &&
                KeyboardOverlay.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void ActivateFocusedKeyboardKey()
        {
            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            var suggestionItem = FindParent<ListViewItem>(focused);
            if (suggestionItem?.Content is MetaPreview suggestion)
            {
                SearchSuggestion(suggestion);
                return;
            }

            var button = _keyboardFocusButton ?? focused as Button;
            if (button != null &&
                button.Tag is string key)
            {
                HandleKeyboardKey(key);
            }
        }

        private void MoveKeyboardFocus(int horizontal, int vertical)
        {
            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            var suggestionList = FindParent<ListView>(focused);

            if (ReferenceEquals(suggestionList, KeyboardSuggestions))
            {
                if (vertical > 0 && _keyboardRows.Count > 0)
                    FocusKeyboardButton(0, 0);
                return;
            }

            var button = _keyboardFocusButton ?? focused as Button;
            var rowIndex = -1;
            var buttonIndex = -1;
            var currentColumn = 0;

            if (button != null &&
                _keyboardFocusRow >= 0 &&
                _keyboardFocusRow < _keyboardRows.Count)
            {
                var currentRow = _keyboardRows[_keyboardFocusRow];
                var currentIndex = currentRow.IndexOf(button);
                if (currentIndex >= 0)
                {
                    rowIndex = _keyboardFocusRow;
                    buttonIndex = currentIndex;
                    currentColumn = GetKeyboardColumn(button, currentIndex);
                }
            }

            if (rowIndex < 0)
            {
                for (var row = 0; row < _keyboardRows.Count; row++)
                {
                    var index = _keyboardRows[row].IndexOf(button);
                    if (index >= 0)
                    {
                        rowIndex = row;
                        buttonIndex = index;
                        currentColumn = GetKeyboardColumn(button, index);
                        break;
                    }
                }
            }

            if (rowIndex < 0)
            {
                if (vertical >= 0 && _keyboardRows.Count > 0)
                    FocusKeyboardButton(0, 0);
                return;
            }

            if (horizontal != 0)
            {
                var horizontalIndex = FindKeyboardButton(
                    rowIndex,
                    currentColumn,
                    horizontal);
                if (horizontalIndex >= 0)
                    FocusKeyboardButton(rowIndex, horizontalIndex);
                return;
            }

            var targetRow = rowIndex + vertical;
            if (targetRow < 0)
            {
                _keyboardFocusRow = -1;
                _keyboardFocusButton = null;
                if (_suggestions.Count > 0)
                    FocusSuggestion(KeyboardSuggestions, 0);
                return;
            }

            if (targetRow >= _keyboardRows.Count)
                return;

            if (rowIndex == 4 &&
                targetRow == 3 &&
                currentColumn == 1 &&
                _spaceReturnButton != null)
            {
                var savedIndex = _keyboardRows[3].IndexOf(_spaceReturnButton);
                if (savedIndex >= 0)
                {
                    FocusKeyboardButton(3, savedIndex);
                    return;
                }
            }

            var verticalIndex = rowIndex == 3 && targetRow == 4
                ? FindKeyboardButton(
                    targetRow,
                    currentColumn >= 10 ? 10 : 1,
                    0)
                : FindKeyboardButton(
                    targetRow,
                    currentColumn,
                    0);
            if (rowIndex == 3 &&
                targetRow == 4 &&
                currentColumn < 10)
            {
                _spaceReturnButton = button;
            }
            if (verticalIndex >= 0)
                FocusKeyboardButton(targetRow, verticalIndex);
        }

        private void RegisterKeyboardRow(List<Button> row, int firstColumn)
        {
            _keyboardRows.Add(row);
            for (var index = 0; index < row.Count; index++)
                _keyboardColumns[row[index]] = firstColumn + index;
        }

        private int GetKeyboardColumn(Button button, int fallback)
        {
            return button != null && _keyboardColumns.TryGetValue(
                button,
                out var column)
                ? column
                : fallback;
        }

        private int FindKeyboardButton(int row, int column, int direction)
        {
            if (row < 0 || row >= _keyboardRows.Count)
                return -1;

            var candidates = _keyboardRows[row]
                .Select((button, index) => new
                {
                    Button = button,
                    Index = index,
                    Column = GetKeyboardColumn(button, index)
                });

            if (direction < 0)
            {
                var left = candidates
                    .Where(candidate => candidate.Column < column)
                    .OrderByDescending(candidate => candidate.Column)
                    .FirstOrDefault();
                return left?.Index ?? -1;
            }

            if (direction > 0)
            {
                var right = candidates
                    .Where(candidate => candidate.Column > column)
                    .OrderBy(candidate => candidate.Column)
                    .FirstOrDefault();
                return right?.Index ?? -1;
            }

            var nearest = candidates
                .OrderBy(candidate => Math.Abs(candidate.Column - column))
                .ThenBy(candidate => candidate.Column)
                .FirstOrDefault();
            return nearest?.Index ?? -1;
        }

        private void FocusKeyboardButton(int row, int index)
        {
            if (row < 0 || row >= _keyboardRows.Count ||
                index < 0 || index >= _keyboardRows[row].Count)
            {
                return;
            }

            _keyboardRows[row][index].Focus(FocusState.Programmatic);
            _keyboardFocusRow = row;
            _keyboardFocusButton = _keyboardRows[row][index];
        }

        private void KeyboardKey_Click(object sender, RoutedEventArgs e)
        {
            var key = (sender as Button)?.Tag as string;
            if (key != null)
                HandleKeyboardKey(key);
        }

        private void HandleKeyboardKey(string key)
        {
            if (string.Equals(key, "SYSTEM_KEYBOARD", StringComparison.Ordinal))
            {
                OpenMicrosoftKeyboard();
                return;
            }

            if (string.Equals(key, "SHIFT", StringComparison.Ordinal))
            {
                ToggleKeyboardShift(false);
                return;
            }

            if (string.Equals(key, "BACKSPACE", StringComparison.Ordinal))
            {
                var cursor = Math.Max(
                    0,
                    Math.Min(Query.SelectionStart, Query.Text.Length));
                if (cursor > 0)
                {
                    Query.Text = Query.Text.Remove(cursor - 1, 1);
                    Query.SelectionStart = cursor - 1;
                    Query.SelectionLength = 0;
                }
                return;
            }

            if (string.Equals(key, "CLEAR", StringComparison.Ordinal))
            {
                Query.Text = "";
                Query.SelectionStart = 0;
                return;
            }

            if (string.Equals(key, "SPACE", StringComparison.Ordinal))
            {
                InsertQueryText(" ");
                return;
            }

            if (string.Equals(key, "SEARCH", StringComparison.Ordinal))
            {
                var text = Query.Text.Trim();
                CloseCustomKeyboard(false);
                _ = SearchAsync(text);
                return;
            }

            if (key.Length == 1 &&
                (char.IsLetterOrDigit(key[0]) ||
                 char.IsPunctuation(key[0])))
            {
                InsertQueryText(_keyboardShift
                    ? key.ToUpperInvariant()
                    : key.ToLowerInvariant());
                if (_keyboardShift && !_capsLock)
                {
                    _keyboardShift = false;
                    UpdateKeyboardShiftVisual();
                }
            }
        }

        private void OpenMicrosoftKeyboard()
        {
            KeyboardOverlay.Visibility = Visibility.Collapsed;
            SetSuggestionVisibility(_suggestions.Count > 0);
            Query.IsReadOnly = false;
            Query.PreventKeyboardDisplayOnProgrammaticFocus = false;
            Query.Focus(FocusState.Programmatic);

            try
            {
                var shown = InputPane.GetForCurrentView().TryShow();
                AppLog.WriteLine(
                    "[Search][Keyboard] Microsoft keyboard requested, shown=" +
                    shown);
            }
            catch (Exception ex)
            {
                AppLog.WriteLine(
                    "[Search][Keyboard] Microsoft keyboard failed: " +
                    ex.Message);
            }
        }

        private void ToggleKeyboardShift(bool fromLeftStick)
        {
            var now = DateTime.UtcNow;
            var previous = fromLeftStick
                ? _lastLeftStickPress
                : _lastShiftPress;
            if (previous != DateTime.MinValue &&
                now - previous <= TimeSpan.FromMilliseconds(500))
            {
                _capsLock = !_capsLock;
                _keyboardShift = _capsLock;
            }
            else if (!_capsLock)
            {
                _keyboardShift = !_keyboardShift;
            }

            if (fromLeftStick)
                _lastLeftStickPress = now;
            else
                _lastShiftPress = now;
            UpdateKeyboardShiftVisual();
        }

        private void UpdateKeyboardShiftVisual()
        {
            KeyboardMode.Text = _keyboardShift ? "ABC" : "abc";
            foreach (var button in FindDescendants<Button>(KeyboardGrid))
            {
                if (button.Tag is string key &&
                    key.Length == 1 &&
                    char.IsLetter(key[0]))
                {
                    button.Content = _keyboardShift
                        ? key.ToUpperInvariant()
                        : key.ToLowerInvariant();
                }
            }

            if (_keyboardShift || _capsLock)
            {
                KeyboardShiftButton.Background =
                    new SolidColorBrush(Color.FromArgb(255, 145, 60, 220));
            }
            else
            {
                KeyboardShiftButton.ClearValue(Control.BackgroundProperty);
            }
        }

        private void InsertQueryText(string value)
        {
            if (string.IsNullOrEmpty(value))
                return;

            var cursor = Math.Max(
                0,
                Math.Min(Query.SelectionStart, Query.Text.Length));
            Query.Text = Query.Text.Insert(cursor, value);
            Query.SelectionStart = cursor + value.Length;
            Query.SelectionLength = 0;
        }

        private async Task SearchAsync(string text)
        {
            if (text.Length == 0)
            {
                _suggestions.Clear();
                SetSuggestionVisibility(false);
                return;
            }

            _suggestionSearchId++;
            _suggestionCts?.Cancel();
            _suggestionCts?.Dispose();
            _suggestionCts = null;
            _suggestions.Clear();
            SetSuggestionVisibility(false);

            var id = ++_searchId;
            _loaded = true;
            _rows.Clear();
            Message.Visibility = Visibility.Collapsed;
            LoadingIndicator.IsActive = true;

            try
            {
                await AppServices.EnsureAddonsLoadedAsync();
                var results = await GetSearchResultsAsync(text);

                if (id != _searchId)
                    return;

                var seen = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                results = results
                    .Where(meta => seen.Add((meta.Type ?? "") + "/" + meta.Id))
                    .ToList();

                AddRow(
                    "movies",
                    "Movies",
                    results.Where(IsMovie));
                AddRow(
                    "series",
                    "Series",
                    results.Where(IsSeries));
                AddRow(
                    "other",
                    "Other",
                    results.Where(meta => !IsMovie(meta) && !IsSeries(meta)));

                if (_rows.Count == 0)
                {
                    Message.Text = "No results for \"" + text + "\".";
                    Message.Visibility = Visibility.Visible;
                }
                else
                {
                    RestoreCurrentSelection();
                }
            }
            catch (Exception ex)
            {
                Message.Text = "Couldn't search: " + ex.Message;
                Message.Visibility = Visibility.Visible;
            }
            finally
            {
                if (id == _searchId)
                {
                    LoadingIndicator.IsActive = false;
                    LoadingIndicator.Visibility = Visibility.Collapsed;
                    SetSuggestionVisibility(false);
                }
            }
        }

        private async Task<List<MetaPreview>> GetSearchResultsAsync(
            string text,
            CancellationToken ct = default(CancellationToken))
        {
            await AppServices.EnsureAddonsLoadedAsync();
            var extra = new Dictionary<string, string>
            {
                ["search"] = text
            };

            var sources = AppServices.Addons.GetCatalogs()
                .Where(c => c.SupportsSearch)
                .ToList();

            var batches = await Task.WhenAll(sources.Select(async source =>
            {
                try
                {
                    var metas = await AppServices.Addons.Client.GetCatalogAsync(
                        source.Addon,
                        source.Catalog.Type,
                        source.Catalog.Id,
                        extra,
                        ct);

                    return metas.Select(meta =>
                    {
                        meta.Type = meta.Type ?? source.Catalog.Type;
                        return meta;
                    }).ToList();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    return new List<MetaPreview>();
                }
            }).ToList());

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return batches
                .SelectMany(batch => batch)
                .Where(meta => meta != null &&
                    !string.IsNullOrWhiteSpace(meta.Id) &&
                    seen.Add((meta.Type ?? "") + "/" + meta.Id))
                .ToList();
        }

        private static IEnumerable<MetaPreview> RankSuggestions(
            IEnumerable<MetaPreview> results,
            string text)
        {
            var query = (text ?? "").Trim();
            return (results ?? Enumerable.Empty<MetaPreview>())
                .OrderByDescending(meta =>
                    string.Equals(meta.Name, query,
                        StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(meta =>
                    meta.Name?.StartsWith(query,
                        StringComparison.OrdinalIgnoreCase) == true)
                .ThenBy(meta => meta.Name ?? "",
                    StringComparer.OrdinalIgnoreCase);
        }

        private void Suggestion_ItemClick(object sender, ItemClickEventArgs e)
        {
            SearchSuggestion(e.ClickedItem as MetaPreview);
        }

        private void SearchSuggestion(MetaPreview meta)
        {
            if (meta == null || string.IsNullOrWhiteSpace(meta.Name))
                return;

            var text = meta.Name.Trim();
            Query.Text = text;
            Query.SelectionStart = text.Length;
            Query.SelectionLength = 0;
            CloseCustomKeyboard(false);
            _ = SearchAsync(text);
        }

        private void FocusSuggestion(int index)
        {
            FocusSuggestion(Suggestions, index);
        }

        private void FocusSuggestion(ListView list, int index)
        {
            if (list == null || _suggestions.Count == 0)
                return;

            if (ReferenceEquals(list, KeyboardSuggestions))
                _keyboardFocusButton = null;

            list.UpdateLayout();
            var item = list.ContainerFromIndex(index) as Control;
            if (item == null)
            {
                list.ScrollIntoView(_suggestions[index]);
                list.UpdateLayout();
                item = list.ContainerFromIndex(index) as Control;
            }

            item?.Focus(FocusState.Programmatic);
        }

        private void AddRow(
            string key,
            string title,
            IEnumerable<MetaPreview> items)
        {
            var row = new SearchRow
            {
                Key = key,
                Title = title
            };

            foreach (var item in items)
                row.Items.Add(item);

            if (row.Items.Count > 0)
                _rows.Add(row);
        }

        private static bool IsMovie(MetaPreview meta) =>
            string.Equals(
                meta.Type,
                "movie",
                StringComparison.OrdinalIgnoreCase);

        private static bool IsSeries(MetaPreview meta) =>
            string.Equals(
                meta.Type,
                "series",
                StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                meta.Type,
                "tv",
                StringComparison.OrdinalIgnoreCase);

        private void GamepadTimer_Tick(object sender, object e)
        {
            var gamepad = Gamepad.Gamepads.FirstOrDefault();
            if (gamepad == null)
                return;

            var reading = gamepad.GetCurrentReading();
            var customKeyboardVisible =
                KeyboardOverlay.Visibility == Visibility.Visible;
            var dpadLeft = (reading.Buttons & GamepadButtons.DPadLeft) != 0;
            var dpadRight = (reading.Buttons & GamepadButtons.DPadRight) != 0;
            var dpadUp = (reading.Buttons & GamepadButtons.DPadUp) != 0;
            var dpadDown = (reading.Buttons & GamepadButtons.DPadDown) != 0;
            // Use hysteresis so a held stick cannot cross the activation
            // threshold due to small hardware fluctuations and move twice.
            var analogLeft = customKeyboardVisible &&
                (_analogHorizontalHeld
                    ? reading.LeftThumbstickX < -0.35
                    : reading.LeftThumbstickX < -0.65);
            var analogRight = customKeyboardVisible &&
                (_analogHorizontalHeld
                    ? reading.LeftThumbstickX > 0.35
                    : reading.LeftThumbstickX > 0.65);
            var analogUp = customKeyboardVisible &&
                (_analogVerticalHeld
                    ? reading.LeftThumbstickY > 0.35
                    : reading.LeftThumbstickY > 0.65);
            var analogDown = customKeyboardVisible &&
                (_analogVerticalHeld
                    ? reading.LeftThumbstickY < -0.35
                    : reading.LeftThumbstickY < -0.65);
            var left = dpadLeft || analogLeft;
            var right = dpadRight || analogRight;
            var up = dpadUp || analogUp;
            var down = dpadDown || analogDown;
            var horizontalRepeat = dpadLeft || dpadRight
                ? TimeSpan.FromMilliseconds(160)
                : TimeSpan.FromMilliseconds(500);
            var verticalRepeat = dpadUp || dpadDown
                ? TimeSpan.FromMilliseconds(160)
                : TimeSpan.FromMilliseconds(500);
            var aPressed = (reading.Buttons & GamepadButtons.A) != 0;
            var bPressed = (reading.Buttons & GamepadButtons.B) != 0;
            var xPressed = (reading.Buttons & GamepadButtons.X) != 0;
            var yPressed = (reading.Buttons & GamepadButtons.Y) != 0;
            var menuPressed = (reading.Buttons & GamepadButtons.Menu) != 0;
            var leftStickPressed =
                (reading.Buttons & GamepadButtons.LeftThumbstick) != 0;

            var now = DateTime.UtcNow;

            if (KeyboardOverlay.Visibility == Visibility.Visible)
            {
                if ((analogLeft || analogRight || analogUp || analogDown) &&
                    _keyboardFocusButton != null &&
                    !ReferenceEquals(
                        FocusManager.GetFocusedElement(),
                        _keyboardFocusButton))
                {
                    _keyboardFocusButton.Focus(FocusState.Programmatic);
                }

                if ((left || right) &&
                    (!_horizontalHeld ||
                     now - _lastHorizontalMove >= horizontalRepeat))
                {
                    MoveKeyboardFocus(right ? 1 : -1, 0);
                    _lastHorizontalMove = now;
                }

                if ((up || down) &&
                    (!_verticalHeld ||
                     now - _lastVerticalMove >= verticalRepeat))
                {
                    MoveKeyboardFocus(0, down ? 1 : -1);
                    _lastVerticalMove = now;
                }

                if (aPressed && !_aHeld)
                    ActivateFocusedKeyboardKey();
                if (xPressed && !_xHeld)
                    HandleKeyboardKey("BACKSPACE");
                if (yPressed && !_yHeld)
                    HandleKeyboardKey("SPACE");
                if (leftStickPressed && !_leftStickHeld)
                    ToggleKeyboardShift(true);
                if (bPressed && !_bHeld)
                    CloseCustomKeyboard();
                if (menuPressed && !_menuHeld)
                {
                    var text = Query.Text.Trim();
                    CloseCustomKeyboard(false);
                    _ = SearchAsync(text);
                }

                _horizontalHeld = left || right;
                _verticalHeld = up || down;
                _aHeld = aPressed;
                _bHeld = bPressed;
                _xHeld = xPressed;
                _yHeld = yPressed;
                _menuHeld = menuPressed;
                _leftStickHeld = leftStickPressed;
                _analogHorizontalHeld = analogLeft || analogRight;
                _analogVerticalHeld = analogUp || analogDown;
                return;
            }

            if ((left || right) && !_horizontalHeld)
            {
                MovePosterFocus(right ? 1 : -1);
            }

            if ((up || down) && !_verticalHeld)
            {
                MoveRow(down ? 1 : -1);
            }

            if (aPressed && !_aHeld)
            {
                if (KeyboardOverlay.Visibility == Visibility.Visible)
                    ActivateFocusedKeyboardKey();
                else if (AppServices.Settings.SmartKeyboardEnabled &&
                    ReferenceEquals(
                        FocusManager.GetFocusedElement(),
                        Query))
                    OpenCustomKeyboard();
                else
                    OpenFocusedResult();
            }

            if (bPressed && !_bHeld &&
                KeyboardOverlay.Visibility == Visibility.Visible)
            {
                CloseCustomKeyboard();
            }

            _horizontalHeld = left || right;
            _verticalHeld = up || down;
            _aHeld = aPressed;
            _bHeld = bPressed;
            _xHeld = xPressed;
            _yHeld = yPressed;
            _menuHeld = menuPressed;
            _leftStickHeld = leftStickPressed;
            _analogHorizontalHeld = analogLeft || analogRight;
            _analogVerticalHeld = analogUp || analogDown;
        }

        private void MovePosterFocus(int amount)
        {
            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            var item = FindParent<ListViewItem>(focused);
            var list = FindParent<ListView>(focused);
            if (item == null || list == null)
                return;

            var current = list.IndexFromContainer(item);
            var next = Math.Max(
                0,
                Math.Min(list.Items.Count - 1, current + amount));
            if (next == current)
                return;

            SaveSelection(list, next);
            FocusListItem(list, next);
        }

        private void MoveRow(int amount)
        {
            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            var currentList = FindParent<ListView>(focused);
            var lists = FindDescendants<ListView>(this).ToList();

            if (currentList == null)
            {
                if (amount > 0 && lists.Count > 0)
                    FocusListItem(lists[0], 0);
                return;
            }

            if (ReferenceEquals(currentList, Suggestions) && amount < 0)
            {
                Query.Focus(FocusState.Programmatic);
                return;
            }

            var currentRow = lists.IndexOf(currentList);
            var nextRow = Math.Max(
                0,
                Math.Min(lists.Count - 1, currentRow + amount));
            if (nextRow == currentRow)
                return;

            var target = lists[nextRow];
            var currentItem = FindParent<ListViewItem>(focused);
            var sourceIndex = currentItem == null
                ? 0
                : currentList.IndexFromContainer(currentItem);
            var targetIndex = Math.Max(
                0,
                Math.Min(target.Items.Count - 1, sourceIndex));
            FocusListItem(target, targetIndex);
        }

        private void RestoreCurrentSelection()
        {
            foreach (var list in FindDescendants<ListView>(this))
            {
                if (list.Items.Count == 0)
                    continue;

                var row = FindParent<StackPanel>(list)?.DataContext as SearchRow;
                var index = row != null &&
                            _selectedIndexes.TryGetValue(row.Key, out var saved)
                    ? saved
                    : 0;

                FocusListItem(
                    list,
                    Math.Max(0, Math.Min(list.Items.Count - 1, index)));
                return;
            }

            if (_rows.Count == 0)
                Query.Focus(FocusState.Programmatic);
        }

        private async void FocusListItem(ListView list, int index)
        {
            if (list == null || list.Items.Count == 0)
                return;

            list.UpdateLayout();
            var item = list.ContainerFromIndex(index) as Control;
            for (var attempt = 0;
                item == null && attempt < 4;
                attempt++)
            {
                list.ScrollIntoView(list.Items[index]);
                await Dispatcher.RunAsync(
                    CoreDispatcherPriority.Low,
                    () => list.UpdateLayout());
                item = list.ContainerFromIndex(index) as Control;

                if (item == null)
                    await Task.Delay(16);
            }

            item?.Focus(FocusState.Keyboard);
        }

        private void SaveSelection(ListView list, int index)
        {
            var row = FindParent<StackPanel>(list)?.DataContext as SearchRow;
            if (row != null)
                _selectedIndexes[row.Key] = index;
        }

        private void SearchList_ContainerContentChanging(
            ListViewBase sender,
            ContainerContentChangingEventArgs args)
        {
            var item = args.ItemContainer as ListViewItem;
            if (item == null)
                return;

            item.GotFocus -= PosterItem_GotFocus;
            item.LostFocus -= PosterItem_LostFocus;
            item.GotFocus += PosterItem_GotFocus;
            item.LostFocus += PosterItem_LostFocus;

            if (args.InRecycleQueue)
                SetPosterHighlight(item, false);
        }

        private void PosterItem_GotFocus(object sender, RoutedEventArgs e)
        {
            var item = sender as ListViewItem;
            var list = FindParent<ListView>(item);
            if (item == null || list == null)
                return;

            SaveSelection(list, list.IndexFromContainer(item));
            foreach (var other in FindDescendants<ListViewItem>(this))
                SetPosterHighlight(other, ReferenceEquals(other, item));
        }

        private void PosterItem_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is ListViewItem item)
                SetPosterHighlight(item, false);
        }

        private static void SetPosterHighlight(
            ListViewItem item,
            bool selected)
        {
            var ring = FindDescendants<Border>(item)
                .FirstOrDefault(border => border.Name == "PosterFocusRing");
            if (ring == null)
                return;

            ring.BorderBrush = selected
                ? SelectedPosterBrush
                : TransparentBrush;
            ring.BorderThickness = selected
                ? new Thickness(3)
                : new Thickness(0);
        }

        private void Results_ItemClick(object sender, ItemClickEventArgs e)
        {
            var meta = e.ClickedItem as MetaPreview;
            OpenResult(meta);
        }

        private void OpenFocusedResult()
        {
            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            var item = FindParent<ListViewItem>(focused);
            var list = FindParent<ListView>(focused);
            if (item?.Content is MetaPreview meta)
            {
                if (ReferenceEquals(list, Suggestions) ||
                    ReferenceEquals(list, KeyboardSuggestions))
                {
                    SearchSuggestion(meta);
                }
                else
                {
                    OpenResult(meta);
                }
            }
        }

        private void OpenResult(MetaPreview meta)
        {
            if (meta == null)
                return;

            _suggestionSearchId++;
            _suggestions.Clear();
            SetSuggestionVisibility(false);

            Frame.Navigate(
                typeof(DetailPage),
                new MetaArgs
                {
                    Type = meta.Type,
                    Id = meta.Id
                });
        }

        private static IEnumerable<T> FindDescendants<T>(DependencyObject root)
            where T : DependencyObject
        {
            if (root == null)
                yield break;

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                    yield return match;

                foreach (var descendant in FindDescendants<T>(child))
                    yield return descendant;
            }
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
