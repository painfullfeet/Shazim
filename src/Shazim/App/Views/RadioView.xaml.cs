using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Radio;

namespace Shazim.App.Views;

/// <summary>
/// Internet radios (Radio Browser), in two views. The list: favourites, popular in a country
/// (chosen in a list, the country of Windows by default) or the world, styles, search. The
/// map: every station that has a position, a dot per place; clicking one lists its radios.
/// </summary>
public partial class RadioView : UserControl, IRefreshable, IDisposable
{
    private static readonly string[] Styles = { "pop", "rock", "dance", "hiphop", "jazz", "classical", "electronic", "lofi", "news" };
    private readonly RadioService _radios;
    private readonly PlayerService _player;
    private readonly AutoShazamService _auto;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, RadioButton> _filters = new();
    private readonly ComboBox _countryBox;
    private List<Row> _rows = new();
    private List<Row> _placeRows = new();
    private List<RadioPlace> _places = new();
    private Dictionary<string, RadioPlace> _placeOf = new();
    private List<RadioStation> _stations = new();
    private readonly DispatcherTimer _globeDebounce = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private int _styleRun, _searchRun;
    private string _filter = "country";
    private CancellationTokenSource? _cts;
    private bool _loaded, _countriesLoaded, _globeLoading, _settingCountries;

    public sealed class Row : ObservableObject
    {
        public Row(RadioStation s, bool fav) { Station = s; _isFavorite = fav; }
        public RadioStation Station { get; }
        public string Name => Station.Name.Trim();
        public string Detail => string.Join(" · ", new[] { CountryName(Station.CountryCode, Station.Country), Station.Detail }.Where(x => x.Length > 0));
        public string Logo => Station.Favicon.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? Station.Favicon : "";
        private bool _isFavorite, _isCurrent, _isPlaying;
        public bool IsFavorite { get => _isFavorite; set => Set(ref _isFavorite, value); }
        public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
        public bool IsPlaying { get => _isPlaying; set => Set(ref _isPlaying, value); }
    }

    /// <summary>An entry of the country list ("Belgique").</summary>
    public sealed record CountryItem(string Code, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>A style of the map's filter ("" for all).</summary>
    public sealed record StyleItem(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>A line of the map's search.</summary>
    public sealed record HitRow(GlobeHit Hit, string Title, string Detail);

    public RadioView(IServiceProvider services)
    {
        _radios = services.GetRequiredService<RadioService>();
        _player = services.GetRequiredService<PlayerService>();
        _auto = services.GetRequiredService<AutoShazamService>();
        _settings = services.GetRequiredService<SettingsService>();
        InitializeComponent();
        _countryBox = new ComboBox
        {
            Width = 190, MinHeight = 34, Height = 34, Margin = new Thickness(0, 0, 6, 6), MaxDropDownHeight = 420,
            ToolTip = Loc.T("radio.country_tip"), IsTextSearchEnabled = true,
        };
        AutomationProperties.SetName(_countryBox, Loc.T("radio.country"));
        TextSearch.SetTextPath(_countryBox, nameof(CountryItem.Label));
        _countryBox.DisplayMemberPath = nameof(CountryItem.Label);
        _countryBox.SelectionChanged += Country_Changed;
        _countryBox.DropDownOpened += async (_, _) => await LoadCountriesAsync();
        SetCountryItems(new[] { new CountryItem(CountryCode, CountryName(CountryCode, "")) });
        BuildFilters();
        StyleBox.ItemsSource = Styles.Select(s => new StyleItem(s, Loc.T("radio.style_" + s))).Prepend(new StyleItem("", Loc.T("radio.globe_all_styles"))).ToList();
        StyleBox.SelectedIndex = 0;
        _globeDebounce.Tick += async (_, _) => { _globeDebounce.Stop(); await SearchGlobeAsync(); };
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadAsync(); };
        _player.PropertyChanged += OnPlayerChanged;
        _radios.FavoritesChanged += OnFavoritesChanged;
        _auto.StatusChanged += OnAutoChanged;
        Globe.PlaceClicked += ShowPlace;
        Globe.HomeClicked += () => ShowHome(fly: true);
        Globe.RandomClicked += PlayRandom;
        Globe.Failed += () => { Globe.Visibility = Visibility.Collapsed; GlobeStatus.Visibility = Visibility.Visible; };
        UpdateAutoTip();
        if (_settings.GetSettings().Radio.View == "globe") GlobeViewButton.IsChecked = true;
    }

    /// <summary>The page is rebuilt when the language changes: the old one leaves nothing behind (its map is a whole browser page).</summary>
    public void Dispose()
    {
        _player.PropertyChanged -= OnPlayerChanged;
        _radios.FavoritesChanged -= OnFavoritesChanged;
        _auto.StatusChanged -= OnAutoChanged;
        _cts?.Cancel();
        Globe.Dispose();
    }

    private void OnAutoChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(UpdateAutoTip);

    private void OnFavoritesChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        foreach (var r in _rows.Concat(_placeRows)) r.IsFavorite = _radios.IsFavorite(r.Station.Id);
        if (_filter == "favorites" && QueryBox.Text.Trim().Length < 2) _ = LoadAsync();
        MarkFavorites();
    });

    /// <summary>Hides the map while something of the window must show above it.</summary>
    internal void CoverMap(bool covered)
    {
        var v = covered ? Visibility.Hidden : Visibility.Visible;
        if (GlobeStatus.Visibility != Visibility.Visible && Globe.Visibility != v) Globe.Visibility = v;
    }

    public async Task RefreshAsync()
    {
        UpdateAutoTip();
        if (_loaded) return;
        _loaded = true;
        // The map's first download can take a while: the list loads at the same time.
        var globe = GlobeViewButton.IsChecked == true ? LoadGlobeAsync() : Task.CompletedTask;
        if (_radios.Favorites().Count > 0) _filters["favorites"].IsChecked = true;
        else await LoadAsync();
        await globe;
    }

    private RadioSettings Prefs => _settings.GetSettings().Radio;

    /// <summary>The country of "Popular": the one chosen, else the country of Windows, else France.</summary>
    private string CountryCode => Prefs.Country is { Length: 2 } chosen ? chosen
        : RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } c && c.All(char.IsAsciiLetterUpper) ? c : "FR";

    /// <summary>
    /// The country's name in the app's language, else the name Radio Browser gives. Asked to Windows' own ICU:
    /// RegionInfo.DisplayName gives each country in its own language ("Россия", "日本").
    /// </summary>
    internal static string CountryName(string code, string fallback)
    {
        try
        {
            var name = new char[128];
            int error = 0;
            var length = uloc_getDisplayCountry("und_" + code, Loc.Instance.Culture.TwoLetterISOLanguageName, name, name.Length, ref error);
            if (error == 0 && length > 0) return new string(name, 0, length); // an unknown code gives a warning (below 0)
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { } // Windows 10 before 1903
        return fallback.Length > 0 ? fallback : code;
    }

    /// <summary>The place's name; one that only has its country's gets it in the app's language.</summary>
    internal static string PlaceName(RadioPlace p) => p.Name == p.Country ? CountryName(p.CountryCode, p.Country) : p.Name;

    [System.Runtime.InteropServices.DllImport("icu.dll", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int uloc_getDisplayCountry(
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStr)] string locale,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStr)] string displayLocale,
        [System.Runtime.InteropServices.Out, System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPArray,
            ArraySubType = System.Runtime.InteropServices.UnmanagedType.U2)] char[] name, int capacity, ref int error);

    private void BuildFilters()
    {
        var keys = new List<(string Key, string Label)>
        {
            ("favorites", Loc.T("radio.favorites")),
            ("country", Loc.F("radio.top_country", CountryName(CountryCode, ""))),
            ("world", Loc.T("radio.top_world")),
        };
        keys.AddRange(Styles.Select(s => ("tag:" + s, Loc.T("radio.style_" + s))));
        foreach (var (key, label) in keys)
        {
            var b = new RadioButton
            {
                Style = (Style)FindResource("SegmentItem"), GroupName = "radiofilter", Content = label, Tag = key,
                Margin = new Thickness(0, 0, 6, 6), Height = 34,
                IsChecked = key == _filter,
            };
            b.Checked += async (_, _) =>
            {
                _filter = key;
                _countryBox.Visibility = key == "country" ? Visibility.Visible : Visibility.Collapsed;
                if (QueryBox.Text.Length > 0) QueryBox.Text = "";
                else await LoadAsync();
            };
            _filters[key] = b;
            FilterBar.Children.Add(b);
            if (key == "country") FilterBar.Children.Add(_countryBox);
        }
        _countryBox.Visibility = _filter == "country" ? Visibility.Visible : Visibility.Collapsed;
    }

    // ===== Country of "Popular" =====

    private void SetCountryItems(IEnumerable<CountryItem> items)
    {
        _settingCountries = true;
        try
        {
            var list = items.ToList();
            if (list.All(i => i.Code != CountryCode)) list.Insert(0, new CountryItem(CountryCode, CountryName(CountryCode, "")));
            _countryBox.ItemsSource = list;
            _countryBox.SelectedItem = list.First(i => i.Code == CountryCode);
        }
        finally { _settingCountries = false; }
    }

    /// <summary>Fills the list with every country that has radios, once (alphabetical, in Windows' language).</summary>
    private async Task LoadCountriesAsync()
    {
        if (_countriesLoaded) return;
        _countriesLoaded = true;
        try
        {
            var countries = await _radios.CountriesAsync();
            var culture = CultureInfo.CurrentUICulture;
            var items = countries.Select(c => new CountryItem(c.Code, CountryName(c.Code, c.Name)))
                .OrderBy(i => i.Label, StringComparer.Create(culture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace))
                .ToList();
            var wasOpen = _countryBox.IsDropDownOpen;
            SetCountryItems(items);
            if (wasOpen) _countryBox.IsDropDownOpen = true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _countriesLoaded = false; // try again next time the list opens
        }
    }

    private async void Country_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingCountries || _countryBox.SelectedItem is not CountryItem item || item.Code == CountryCode) return;
        Prefs.Country = item.Code;
        _settings.Save();
        _filters["country"].Content = Loc.F("radio.top_country", item.Label);
        if (_filter == "country" && QueryBox.Text.Trim().Length < 2) await LoadAsync();
    }

    // ===== List =====

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var query = QueryBox.Text.Trim();
        if (_rows.Count == 0) ShowStatus(Loc.T("radio.loading"), "");
        try
        {
            List<RadioStation> list;
            if (query.Length >= 2) list = await _radios.SearchAsync(query, byTag: false, cts.Token);
            else if (_filter == "favorites") list = _radios.Favorites().ToList();
            else if (_filter == "world") list = await _radios.TopAsync(null, cts.Token);
            else if (_filter.StartsWith("tag:", StringComparison.Ordinal)) list = await _radios.SearchAsync(_filter[4..], byTag: true, cts.Token);
            else list = await _radios.TopAsync(CountryCode, cts.Token);
            if (cts.IsCancellationRequested) return;
            _rows = list.Select(s => new Row(s, _radios.IsFavorite(s.Id))).ToList();
            Sync();
            StationList.ItemsSource = _rows;
            if (_rows.Count == 0)
                ShowStatus(Loc.T(_filter == "favorites" && query.Length < 2 ? "radio.no_favorites_title" : "radio.none_title"),
                           Loc.T(_filter == "favorites" && query.Length < 2 ? "radio.no_favorites_text" : "radio.none_text"));
            else
            {
                StatusPanel.Visibility = Visibility.Collapsed;
                StationList.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (cts.IsCancellationRequested) return;
            _rows = new();
            StationList.ItemsSource = _rows;
            ShowStatus(Loc.T("search.offline_title"), Loc.T("radio.offline"));
        }
    }

    private void ShowStatus(string title, string text)
    {
        StatusTitle.Text = title;
        StatusText.Text = text;
        StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
        StationList.Visibility = Visibility.Collapsed;
    }

    // ===== Map (named "globe" in the settings and texts, since 3.0) =====

    private async void ViewMode_Checked(object sender, RoutedEventArgs e)
    {
        if (ListPanel == null) return; // during InitializeComponent
        var globe = sender == GlobeViewButton;
        ListPanel.Visibility = globe ? Visibility.Collapsed : Visibility.Visible;
        GlobePanel.Visibility = globe ? Visibility.Visible : Visibility.Collapsed;
        var mode = globe ? "globe" : "list";
        if (Prefs.View != mode) { Prefs.View = mode; _settings.Save(); }
        if (globe && _loaded) await LoadGlobeAsync();
    }

    /// <summary>Loads the world's stations once (from the cache when recent) and shows the user's country.</summary>
    private async Task LoadGlobeAsync()
    {
        if (_stations.Count > 0 || _globeLoading) return;
        _globeLoading = true;
        GlobeCount.Text = Loc.T("radio.globe_loading");
        try
        {
            var progress = new Progress<int>(n =>
            {
                if (_globeLoading) GlobeCount.Text = Loc.F("radio.globe_loading_count", n.ToString("N0", Loc.Instance.Culture));
            });
            _stations = await _radios.GlobeAsync(progress);
            await ShowStyleAsync();
            ShowHome(fly: false);
        }
        catch (Exception)
        {
            // Called from an async void handler: whatever goes wrong (network, odd data), show
            // the offline message rather than bring the app down.
            GlobeCount.Text = Loc.T("radio.offline");
        }
        finally { _globeLoading = false; }
    }

    /// <summary>The user's country, else Europe and Africa.</summary>
    private void ShowHome(bool fly) => Globe.Show(RadioPlace.BoundsOf(_places, CountryCode) ?? (-25, -35, 45, 62), fly);

    /// <summary>Puts the stations of the style chosen on the map.</summary>
    private async Task ShowStyleAsync()
    {
        var run = ++_styleRun;
        var style = (StyleBox.SelectedItem as StyleItem)?.Key ?? "";
        var stations = _stations;
        var (places, placeOf, count) = await Task.Run(() =>
        {
            var chosen = style.Length == 0 ? stations : stations.Where(s => s.HasStyle(style)).ToList();
            var grouped = RadioPlace.Group(chosen);
            return (grouped, grouped.SelectMany(p => p.Stations.Select(s => (s.Id, p))).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().p), chosen.Count);
        });
        if (run != _styleRun) return; // another style was chosen meanwhile
        _places = places;
        _placeOf = placeOf;
        ClosePlace();
        Globe.Places = _places;
        GlobeCount.Text = Loc.F("radio.globe_count", count.ToString("N0", Loc.Instance.Culture), _places.Count.ToString("N0", Loc.Instance.Culture));
        MarkFavorites();
        Sync();
        if (GlobeSearch.Text.Length > 0) await SearchGlobeAsync();
    }

    private async void Style_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_stations.Count > 0) await ShowStyleAsync();
    }

    private void MarkFavorites() =>
        Globe.Marked = _radios.Favorites().Select(s => _placeOf.GetValueOrDefault(s.Id)).OfType<RadioPlace>().Distinct().ToList();

    // ===== Search on the map =====

    private void GlobeSearch_TextChanged(object sender, TextChangedEventArgs? e)
    {
        _globeDebounce.Stop();
        _globeDebounce.Start();
    }

    private void GlobeSearch_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => GlobeSearch_TextChanged(sender, null);

    private void GlobeSearch_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Into the list of results: it stays.
        if (e.NewFocus is Visual v && v.IsDescendantOf(GlobeHits.Child)) return;
        GlobeHits.IsOpen = false;
    }

    private async Task SearchGlobeAsync()
    {
        var run = ++_searchRun;
        var (query, places) = (GlobeSearch.Text, _places);
        var hits = await Task.Run(() => GlobeHit.Search(places, query, CountryName));
        if (run != _searchRun) return;
        GlobeHitList.ItemsSource = hits.Select(h => new HitRow(h, h.Title, h.Station != null ? PlaceName(h.Place!) is var at && at == h.Country ? at : $"{at} · {h.Country}"
            : h.Place != null ? $"{h.Country} · {CountText(h.Count)}" : CountText(h.Count))).ToList();
        GlobeNoHit.Visibility = hits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GlobeHits.IsOpen = query.Trim().Length >= 2 && places.Count > 0;
    }

    private async void GlobeSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && GlobeSearch.Text.Length > 0) { GlobeSearch.Text = ""; e.Handled = true; }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _globeDebounce.Stop();
            await SearchGlobeAsync(); // the last letters may not have been searched yet
            if (GlobeHitList.Items.Count > 0) Open((HitRow)GlobeHitList.Items[0]);
        }
    }

    private void GlobeHit_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HitRow row) Open(row);
    }

    /// <summary>Goes to a country or a place; a station also plays.</summary>
    private void Open(HitRow row)
    {
        GlobeSearch.Text = "";
        GlobeHits.IsOpen = false;
        _globeDebounce.Stop();
        if (row.Hit.Place is not { } place)
        {
            if (RadioPlace.BoundsOf(_places, row.Hit.CountryCode) is { } country) Globe.Show(country, fly: true);
            return;
        }
        ShowPlace(place, 9);
        if (row.Hit.Station is { } station && _placeRows.FirstOrDefault(r => r.Station.Id == station.Id) is { } found)
        {
            PlaceList.ScrollIntoView(found);
            if (!found.IsCurrent) Play(found);
        }
    }

    private void ShowPlace(RadioPlace place) => ShowPlace(place, 0);

    /// <summary>Lists the radios of a place beside the map, which flies to it when a zoom is given.</summary>
    private void ShowPlace(RadioPlace place, double zoom)
    {
        Globe.Selected = place;
        PlaceTitle.Text = PlaceName(place);
        var count = CountText(place.Stations.Count);
        PlaceText.Text = place.Country.Length > 0 && place.Country != place.Name ? $"{CountryName(place.CountryCode, place.Country)} · {count}" : count;
        _placeRows = place.Stations.Select(s => new Row(s, _radios.IsFavorite(s.Id))).ToList();
        Sync();
        PlaceList.ItemsSource = _placeRows;
        if (_placeRows.Count > 0) PlaceList.ScrollIntoView(_placeRows[0]);
        PlaceCard.Visibility = Visibility.Visible;
        Globe.Reveal(place, zoom); // the list has just taken a part of the map
    }

    private static string CountText(int n) => Loc.F(n == 1 ? "radio.globe_place_one" : "radio.globe_place", n.ToString("N0", Loc.Instance.Culture));

    private void ClosePlace_Click(object sender, RoutedEventArgs e) => ClosePlace();

    private void ClosePlace()
    {
        PlaceCard.Visibility = Visibility.Collapsed;
        Globe.Selected = null;
        _placeRows = new();
        PlaceList.ItemsSource = null;
    }

    /// <summary>A random place somewhere in the world, and its most played radio.</summary>
    private void PlayRandom()
    {
        if (_places.Count == 0) return;
        var place = _places[Random.Shared.Next(_places.Count)];
        ShowPlace(place, 5);
        if (_placeRows.Count > 0) Play(_placeRows[0]);
    }

    // ===== Shared =====

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying)) Sync();
    }

    private void Sync()
    {
        var current = _player.CurrentStation?.Id;
        foreach (var r in _rows.Concat(_placeRows))
        {
            r.IsCurrent = r.Station.Id == current;
            r.IsPlaying = r.IsCurrent && _player.IsPlaying;
        }
        Globe.Current = current != null && _placeOf.TryGetValue(current, out var place) ? place : null;
    }

    /// <summary>In a narrow window the tip leaves; Auto Shazim stays in the side bar.</summary>
    private void Header_SizeChanged(object sender, SizeChangedEventArgs e) =>
        AutoTip.Visibility = e.NewSize.Width < 480 ? Visibility.Collapsed : Visibility.Visible;

    private void UpdateAutoTip()
    {
        AutoTipText.Text = Loc.T(_auto.IsEnabled ? "radio.auto_active" : "radio.auto_tip");
        AutoButton.Visibility = _auto.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Auto_Click(object sender, RoutedEventArgs e) => _auto.SetEnabled(true);

    private void Query_TextChanged(object sender, TextChangedEventArgs e)
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private void Play(Row row)
    {
        if (row.IsCurrent) { _player.TogglePlay(); return; }
        _player.PlayRadio(row.Station);
    }

    private void StationList_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list || e.OriginalSource is not DependencyObject source) return;
        for (var d = source; d != null && d != list; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return;
        if (ItemsControl.ContainerFromElement(list, source) is ListBoxItem { DataContext: Row row }) Play(row);
    }

    private void StationList_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is ListBox { SelectedItem: Row row } && e.Key is Key.Enter or Key.Space) { Play(row); e.Handled = true; }
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Row row) return;
        _radios.SetFavorite(row.Station, !row.IsFavorite);
        row.IsFavorite = _radios.IsFavorite(row.Station.Id);
        if (sender is ToggleButton tb) tb.IsChecked = row.IsFavorite;
    }

    /// <summary>Dev tool: searches on the map, says what the list shows, and opens the first line.</summary>
    internal async Task<string> DevSearch(string query)
    {
        GlobeSearch.Text = query;
        await Task.Delay(1500);
        var shown = $"open={GlobeHits.IsOpen}: {string.Join(" | ", GlobeHitList.Items.Cast<HitRow>().Select(h => $"{h.Title} ({h.Detail})"))}";
        if (GlobeHitList.Items.Count > 0) Open((HitRow)GlobeHitList.Items[0]);
        return shown;
    }

    /// <summary>Dev tool: plays the station at <paramref name="index"/> in the list shown.</summary>
    internal void DevPlay(int index)
    {
        if (index < _rows.Count) Play(_rows[index]);
    }
}
