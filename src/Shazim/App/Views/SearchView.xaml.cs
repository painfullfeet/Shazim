using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Catalog;
using Shazim.Core.Services;

namespace Shazim.App.Views;

/// <summary>Search any song (iTunes catalogue), play it in full, like it into the library.</summary>
public partial class SearchView : UserControl, IRefreshable
{
    private readonly CatalogSearchService _catalog;
    private readonly LibraryService _library;
    private readonly PlayerService _player;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private List<TrackItem> _items = new();
    private CancellationTokenSource? _cts;
    private string _lastQuery = "";

    public SearchView(IServiceProvider services)
    {
        _catalog = services.GetRequiredService<CatalogSearchService>();
        _library = services.GetRequiredService<LibraryService>();
        _player = services.GetRequiredService<PlayerService>();
        _settings = services.GetRequiredService<SettingsService>();
        _suggestions = services.GetRequiredService<SuggestionService>();
        InitializeComponent();

        // By lyrics: one search when Enter is pressed (each one asks several services), not at every key.
        _debounce.Tick += async (_, _) => { _debounce.Stop(); if (!ByLyrics) await SearchAsync(QueryBox.Text, remember: false); };
        _player.PropertyChanged += OnPlayerChanged;
        _library.Changed += (_, _) => { _suggestions.Invalidate(); Dispatcher.BeginInvoke(SyncFavoritesAsync); };
        ShowStatus("IconMagnifyingGlass", Loc.T("search.start_title"), Loc.T("search.start_text"));
        UpdateRecent();
        Loaded += (_, _) => QueryBox.Focus();
        _ = ShowSuggestionsAsync();
    }

    private readonly SuggestionService _suggestions;

    public Task RefreshAsync()
    {
        Dispatcher.BeginInvoke(() => QueryBox.Focus(), DispatcherPriority.Input);
        if (_lastQuery.Length == 0 && QueryBox.Text.Trim().Length < 2) _ = ShowSuggestionsAsync();
        return Task.CompletedTask;
    }

    /// <summary>Empty search: "For you", picked from recent listens.</summary>
    private async Task ShowSuggestionsAsync()
    {
        if (_items.Count == 0) ShowStatus("IconMagnifyingGlass", Loc.T("search.for_you_loading"), "");
        Suggestions s;
        try { s = await _suggestions.GetAsync(); }
        catch (Exception) { s = new Suggestions(Array.Empty<Core.Models.Track>(), Array.Empty<string>()); }
        if (_lastQuery.Length > 0 || QueryBox.Text.Trim().Length >= 2) return; // the user typed meanwhile
        if (s.Tracks.Count == 0)
        {
            SuggestHeader.Visibility = Visibility.Collapsed;
            ShowStatus("IconMagnifyingGlass", Loc.T("search.start_title"), Loc.T("search.start_text"));
            return;
        }
        var favorites = await _library.GetFavoritesAsync();
        _items = s.Tracks.Select(t => new TrackItem(t) { IsFavorite = IsLiked(t, favorites) }).ToList();
        foreach (var i in _items) i.SyncWith(_player);
        ResultList.ItemsSource = _items;
        SuggestBasedOn.Text = Loc.F("search.for_you_based", string.Join(", ", s.BasedOn));
        SuggestHeader.Visibility = Visibility.Visible;
        StatusPanel.Visibility = Visibility.Collapsed;
        ResultList.Visibility = Visibility.Visible;
    }

    /// <summary>Dev tool: types a query and searches.</summary>
    internal async void DevSearch(string query)
    {
        QueryBox.Text = query;
        _debounce.Stop();
        await SearchAsync(query, remember: false);
    }

    internal void DevPlay(int index)
    {
        if (index < _items.Count) Play(_items[index]);
    }

    private void UpdateRecent()
    {
        var recent = _settings.GetSettings().Player.RecentSearches;
        RecentList.ItemsSource = recent.ToList();
        RecentPanel.Visibility = recent.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Remember(string query)
    {
        var p = _settings.GetSettings().Player;
        p.RecentSearches.RemoveAll(q => string.Equals(q, query, StringComparison.OrdinalIgnoreCase));
        p.RecentSearches.Insert(0, query);
        if (p.RecentSearches.Count > 8) p.RecentSearches.RemoveRange(8, p.RecentSearches.Count - 8);
        _settings.Save();
        UpdateRecent();
    }

    private async Task SearchAsync(string query, bool remember)
    {
        query = query.Trim();
        if (query.Length < 2)
        {
            _cts?.Cancel();
            _lastQuery = "";
            ResultList.ItemsSource = _items = new();
            await ShowSuggestionsAsync();
            return;
        }
        SuggestHeader.Visibility = Visibility.Collapsed;
        if (query == _lastQuery) { if (remember && _items.Count > 0) Remember(query); return; }

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _lastQuery = query;
        if (_items.Count == 0 || ByLyrics) ShowStatus(ByLyrics ? "IconLyrics" : "IconMagnifyingGlass", Loc.T(ByLyrics ? "search.lyrics_searching" : "search.searching"), "");
        try
        {
            var tracks = ByLyrics ? await SearchByLyricsAsync(query, cts.Token) : await _catalog.SearchAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            var favorites = await _library.GetFavoritesAsync();
            _items = tracks.Select(t => new TrackItem(t) { IsFavorite = IsLiked(t, favorites) }).ToList();
            foreach (var i in _items) i.SyncWith(_player);
            ResultList.ItemsSource = _items;
            if (_items.Count == 0) ShowStatus(ByLyrics ? "IconLyrics" : "IconMagnifyingGlass", Loc.T("home.no_result"),
                ByLyrics ? Loc.T("search.lyrics_none") : Loc.F("lib.no_match", query));
            else
            {
                StatusPanel.Visibility = Visibility.Collapsed;
                ResultList.Visibility = Visibility.Visible;
                if (remember) Remember(query);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (cts.IsCancellationRequested) return;
            _lastQuery = "";
            ShowStatus("IconGlobe", Loc.T("search.offline_title"), Loc.T("search.offline_text"));
        }
    }

    private bool ByLyrics => ModeLyrics.IsChecked == true;

    /// <summary>Songs whose lyrics contain the words, then found in the catalog so they can be played.</summary>
    private async Task<List<Core.Models.Track>> SearchByLyricsAsync(string phrase, CancellationToken ct)
    {
        var finder = App.Current.Services.GetRequiredService<Core.Lyrics.LyricsFinder>();
        var hits = await finder.FindAsync(phrase, ct) ?? throw new System.Net.Http.HttpRequestException("lyrics search offline");
        var lookups = hits.Select(async h =>
        {
            try
            {
                var found = await _catalog.SearchAsync($"{h.Artist} {h.Title}", ct);
                return found.FirstOrDefault(t => Same(t.Artist, h.Artist) && Same(t.Title, h.Title)) ?? found.FirstOrDefault();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
        });
        var tracks = (await Task.WhenAll(lookups)).Where(t => t != null).Select(t => t!).ToList();
        return tracks.GroupBy(t => t.Id).Select(g => g.First()).ToList();
    }

    private static bool Same(string a, string b)
    {
        static string F(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        string x = F(a), y = F(b);
        return x.Length > 0 && y.Length > 0 && (x.Contains(y) || y.Contains(x));
    }

    private async void Mode_Checked(object sender, RoutedEventArgs e)
    {
        Placeholder.Text = Loc.T(ByLyrics ? "search.placeholder_lyrics" : "search.placeholder");
        if (!IsLoaded) return;
        _lastQuery = ""; // same words, other kind of search
        await SearchAsync(QueryBox.Text, remember: false);
    }

    private static bool IsLiked(Core.Models.Track t, List<Core.Models.Track> favorites) =>
        favorites.Any(f => f.Id == t.Id ||
            (string.Equals(f.Artist, t.Artist, StringComparison.OrdinalIgnoreCase) && string.Equals(f.Title, t.Title, StringComparison.OrdinalIgnoreCase)));

    private async void SyncFavoritesAsync()
    {
        if (_items.Count == 0) return;
        var favorites = await _library.GetFavoritesAsync();
        foreach (var i in _items) i.IsFavorite = IsLiked(i.Track, favorites);
    }

    private void ShowStatus(string icon, string title, string text)
    {
        StatusIcon.Data = IconView.Get(icon);
        StatusTitle.Text = title;
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
        ResultList.Visibility = Visibility.Collapsed;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying))) return;
        foreach (var i in _items) i.SyncWith(_player);
    }

    // ===== Events =====

    private void Query_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearButton.Visibility = QueryBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _debounce.Stop();
        _debounce.Start();
    }

    private async void Query_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _debounce.Stop();
            e.Handled = true;
            await SearchAsync(QueryBox.Text, remember: true);
        }
        else if (e.Key == Key.Down && _items.Count > 0)
        {
            ResultList.SelectedIndex = 0;
            (ResultList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        QueryBox.Clear();
        QueryBox.Focus();
    }

    private async void Recent_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string q) return;
        QueryBox.Text = q;
        QueryBox.CaretIndex = q.Length;
        _debounce.Stop();
        await SearchAsync(q, remember: true);
    }

    /// <summary>A click on a row plays it in full, then the following results.</summary>
    private void ResultList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        for (var d = source; d != null && d != ResultList; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return;
        if (ItemsControl.ContainerFromElement(ResultList, source) is ListBoxItem { DataContext: TrackItem item })
            Play(item);
    }

    private void ResultList_KeyDown(object sender, KeyEventArgs e)
    {
        if (ResultList.SelectedItem is TrackItem item && e.Key is Key.Enter or Key.Space) { Play(item); e.Handled = true; }
    }

    private void Play(TrackItem item)
    {
        if (item.IsCurrent) { _player.TogglePlay(); return; }
        if (_lastQuery.Length > 0) Remember(_lastQuery);
        _player.PlayList(_items.Select(i => i.Track).ToList(), _items.IndexOf(item));
    }

    private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackItem item } b) PlaylistMenu.Open(b, item.Track);
    }

    private void Enqueue_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TrackItem item) _player.Enqueue(item.Track);
    }

    private async void Like_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not TrackItem item) return;
        bool like = !item.IsFavorite;
        item.IsFavorite = like;
        try
        {
            var saved = await _library.LikeAsync(item.Track, like);
            item.IsFavorite = saved.IsFavorite;
        }
        catch (Exception) { item.IsFavorite = !like; }
        if (sender is ToggleButton tb)
        {
            tb.IsChecked = item.IsFavorite;
            if (item.IsFavorite && !Shell.ReduceMotion) PlayerBar.Pop(tb);
        }
    }
}
