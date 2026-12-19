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
/// globe: every station that has a position, a dot per place; clicking one lists its radios.
/// </summary>
public partial class RadioView : UserControl, IRefreshable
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
    private string _filter = "country";
    private CancellationTokenSource? _cts;
    private bool _loaded, _countriesLoaded, _globeLoading, _settingCountries;

    public sealed class Row : ObservableObject
    {
        public Row(RadioStation s, bool fav) { Station = s; _isFavorite = fav; }
        public RadioStation Station { get; }
        public string Name => Station.Name.Trim();
        public string Detail => string.Join(" · ", new[] { Station.Country, Station.Detail }.Where(x => x.Length > 0));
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
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadAsync(); };
        _player.PropertyChanged += OnPlayerChanged;
        _radios.FavoritesChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            foreach (var r in _rows.Concat(_placeRows)) r.IsFavorite = _radios.IsFavorite(r.Station.Id);
            if (_filter == "favorites" && QueryBox.Text.Trim().Length < 2) _ = LoadAsync();
        });
        _auto.StatusChanged += (_, _) => Dispatcher.BeginInvoke(UpdateAutoTip);
        UpdateAutoTip();
        if (_settings.GetSettings().Radio.View == "globe") GlobeViewButton.IsChecked = true;
    }

    public async Task RefreshAsync()
    {
        UpdateAutoTip();
        if (_loaded) return;
        _loaded = true;
        // The globe's first download can take a while: the list loads at the same time.
        var globe = GlobeViewButton.IsChecked == true ? LoadGlobeAsync() : Task.CompletedTask;
        if (_radios.Favorites().Count > 0) _filters["favorites"].IsChecked = true;
        else await LoadAsync();
        await globe;
    }

    private RadioSettings Prefs => _settings.GetSettings().Radio;

    /// <summary>The country of "Popular": the one chosen, else the country of Windows, else France.</summary>
    private string CountryCode => Prefs.Country is { Length: 2 } chosen ? chosen
        : RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } c && c.All(char.IsAsciiLetterUpper) ? c : "FR";

    /// <summary>The country's name in Windows' language, else the name Radio Browser gives.</summary>
    private static string CountryName(string code, string fallback)
    {
        try { return new RegionInfo(code).DisplayName; }
        catch (ArgumentException) { return fallback.Length > 0 ? fallback : code; }
    }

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

    // ===== Globe =====

    private async void ViewMode_Checked(object sender, RoutedEventArgs e)
    {
        if (ListPanel == null) return; // during InitializeComponent
        var globe = sender == GlobeViewButton;
        ListPanel.Visibility = globe ? Visibility.Collapsed : Visibility.Visible;
        GlobePanel.Visibility = globe ? Visibility.Visible : Visibility.Collapsed;
        var mode = globe ? "globe" : "list";
        if (Prefs.View != mode) { Prefs.View = mode; _settings.Save(); }
        if (globe && _loaded) await LoadGlobeAsync();
        if (globe) Globe.Focus();
    }

    /// <summary>Loads the world's stations once (from the cache when recent) and turns the globe to the user's country.</summary>
    private async Task LoadGlobeAsync()
    {
        if (_places.Count > 0 || _globeLoading) return;
        _globeLoading = true;
        ShowGlobeStatus(Loc.T("radio.globe_loading"), Loc.T("radio.globe_loading_text"));
        try
        {
            var progress = new Progress<int>(n =>
            {
                if (_globeLoading) GlobeStatusText.Text = Loc.F("radio.globe_loading_count", n.ToString("N0", Loc.Instance.Culture));
            });
            var stations = await _radios.GlobeAsync(progress);
            _places = await Task.Run(() => RadioPlace.Group(stations));
            _placeOf = _places.SelectMany(p => p.Stations.Select(s => (s.Id, p))).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().p);
            Globe.Places = _places;
            GlobeCount.Text = Loc.F("radio.globe_count", stations.Count.ToString("N0", Loc.Instance.Culture), _places.Count.ToString("N0", Loc.Instance.Culture));
            GlobeStatus.Visibility = _places.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_places.Count == 0) ShowGlobeStatus(Loc.T("radio.none_title"), Loc.T("radio.offline"));
            var home = RadioPlace.CenterOf(_places, CountryCode);
            Globe.JumpTo(home?.Lat ?? 30, home?.Lon ?? 10, home != null ? 2.2 : 1);
            Sync();
        }
        catch (Exception)
        {
            // Called from an async void handler: whatever goes wrong (network, odd data), show
            // the offline message rather than bring the app down.
            ShowGlobeStatus(Loc.T("search.offline_title"), Loc.T("radio.offline"));
        }
        finally { _globeLoading = false; }
    }

    private void ShowGlobeStatus(string title, string text)
    {
        GlobeStatusTitle.Text = title;
        GlobeStatusText.Text = text;
        GlobeStatus.Visibility = Visibility.Visible;
    }

    private void Globe_PlaceClicked(object? sender, RadioPlace place) => ShowPlace(place);

    private void ShowPlace(RadioPlace place)
    {
        Globe.Selected = place;
        PlaceTitle.Text = place.Name;
        var count = Loc.F(place.Stations.Count == 1 ? "radio.globe_place_one" : "radio.globe_place", place.Stations.Count.ToString("N0", Loc.Instance.Culture));
        PlaceText.Text = place.Country.Length > 0 && place.Country != place.Name ? $"{place.Country} · {count}" : count;
        _placeRows = place.Stations.Select(s => new Row(s, _radios.IsFavorite(s.Id))).ToList();
        Sync();
        PlaceList.ItemsSource = _placeRows;
        if (_placeRows.Count > 0) PlaceList.ScrollIntoView(_placeRows[0]);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Globe.ZoomBy(1.6);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Globe.ZoomBy(1 / 1.6);

    private void Recenter_Click(object sender, RoutedEventArgs e)
    {
        var home = RadioPlace.CenterOf(_places, CountryCode);
        Globe.FlyTo(home?.Lat ?? 30, home?.Lon ?? 10, home != null ? 2.2 : 1);
    }

    /// <summary>A random place somewhere in the world, and its most played radio.</summary>
    private void Random_Click(object sender, RoutedEventArgs e)
    {
        if (_places.Count == 0) return;
        var place = _places[Random.Shared.Next(_places.Count)];
        Globe.FlyTo(place.Lat, place.Lon, Math.Max(Globe.Zoom, 3));
        ShowPlace(place);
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

    /// <summary>Dev tool: plays the station at <paramref name="index"/> in the list shown.</summary>
    internal void DevPlay(int index)
    {
        if (index < _rows.Count) Play(_rows[index]);
    }
}
