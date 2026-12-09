using System.ComponentModel;
using System.Globalization;
using System.Windows;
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

/// <summary>Internet radios (Radio Browser): favourites, popular in the user's country or the world, styles, search.</summary>
public partial class RadioView : UserControl, IRefreshable
{
    private static readonly string[] Styles = { "pop", "rock", "dance", "hiphop", "jazz", "classical", "electronic", "lofi", "news" };
    private readonly RadioService _radios;
    private readonly PlayerService _player;
    private readonly AutoShazamService _auto;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, RadioButton> _filters = new();
    private List<Row> _rows = new();
    private string _filter = "country";
    private CancellationTokenSource? _cts;
    private bool _loaded;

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

    public RadioView(IServiceProvider services)
    {
        _radios = services.GetRequiredService<RadioService>();
        _player = services.GetRequiredService<PlayerService>();
        _auto = services.GetRequiredService<AutoShazamService>();
        InitializeComponent();
        BuildFilters();
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadAsync(); };
        _player.PropertyChanged += OnPlayerChanged;
        _radios.FavoritesChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            foreach (var r in _rows) r.IsFavorite = _radios.IsFavorite(r.Station.Id);
            if (_filter == "favorites" && QueryBox.Text.Trim().Length < 2) _ = LoadAsync();
        });
        _auto.StatusChanged += (_, _) => Dispatcher.BeginInvoke(UpdateAutoTip);
        UpdateAutoTip();
    }

    public async Task RefreshAsync()
    {
        UpdateAutoTip();
        if (_loaded) return;
        _loaded = true;
        if (_radios.Favorites().Count > 0) _filters["favorites"].IsChecked = true;
        else await LoadAsync();
    }

    private static string CountryCode => RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } c ? c : "FR";

    private void BuildFilters()
    {
        var keys = new List<(string Key, string Label)>
        {
            ("favorites", Loc.T("radio.favorites")),
            ("country", Loc.F("radio.top_country", new RegionInfo(CountryCode).DisplayName)),
            ("world", Loc.T("radio.top_world")),
        };
        keys.AddRange(Styles.Select(s => ("tag:" + s, Loc.T("radio.style_" + s))));
        foreach (var (key, label) in keys)
        {
            var b = new RadioButton
            {
                Style = (Style)FindResource("SegmentItem"), GroupName = "radiofilter", Content = label, Tag = key,
                Margin = new Thickness(0, 0, 6, 6), Height = 34, Padding = new Thickness(14, 0, 14, 0),
                IsChecked = key == _filter,
            };
            b.Checked += async (_, _) =>
            {
                _filter = key;
                if (QueryBox.Text.Length > 0) QueryBox.Text = "";
                else await LoadAsync();
            };
            _filters[key] = b;
            FilterBar.Children.Add(b);
        }
    }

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

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying)) Sync();
    }

    private void Sync()
    {
        var current = _player.CurrentStation?.Id;
        foreach (var r in _rows)
        {
            r.IsCurrent = r.Station.Id == current;
            r.IsPlaying = r.IsCurrent && _player.IsPlaying;
        }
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
        if (e.OriginalSource is not DependencyObject source) return;
        for (var d = source; d != null && d != StationList; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return;
        if (ItemsControl.ContainerFromElement(StationList, source) is ListBoxItem { DataContext: Row row }) Play(row);
    }

    private void StationList_KeyDown(object sender, KeyEventArgs e)
    {
        if (StationList.SelectedItem is Row row && e.Key is Key.Enter or Key.Space) { Play(row); e.Handled = true; }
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
