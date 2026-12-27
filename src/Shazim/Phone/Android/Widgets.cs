using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace Kelzik;

/// <summary>The home screen widgets. Android asks for them now and then; the app draws them again when something changes.</summary>
public abstract class Widget : AppWidgetProvider
{
    protected static Api Api => App.Current.Api;
    protected abstract RemoteViews Draw(Context context);
    protected virtual IEnumerable<string> Covers => [];

    public override async void OnUpdate(Context? context, AppWidgetManager? manager, int[]? ids)
    {
        if (context == null || manager == null || ids is not { Length: > 0 }) return;
        var pending = GoAsync(); // null when it is the app that asks
        try
        {
            // At once, then again with the covers that had to come from the network.
            manager.UpdateAppWidget(ids, Draw(context));
            var missing = Covers.Where(u => u.Length > 0 && Pictures.Kept(u) == null).ToList();
            foreach (var url in missing) await Pictures.SmallAsync(url);
            if (missing.Count > 0) manager.UpdateAppWidget(ids, Draw(context));
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or InvalidOperationException) { } // removed meanwhile
        finally { pending?.Finish(); }
    }

    public static void Refresh<T>() where T : Widget, new()
    {
        var manager = AppWidgetManager.GetInstance(App.Current);
        var ids = manager?.GetAppWidgetIds(new ComponentName(App.Current, Java.Lang.Class.FromType(typeof(T))));
        if (ids is { Length: > 0 }) new T().OnUpdate(App.Current, manager, ids);
    }

    protected static RemoteViews Views(Context c, int layout) => new(c.PackageName, layout);

    /// <summary>Opens the app, on a page when one is named.</summary>
    protected static PendingIntent Open(Context c, string go = "") => PendingIntent.GetActivity(c, 0,
        new Intent(c, typeof(MainActivity)).SetAction("open:" + go)!.PutExtra(MainActivity.Go, go)!.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop)!,
        PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

    /// <summary>Asks the player, without opening the app.</summary>
    protected static PendingIntent Order(Context c, string action) =>
        PendingIntent.GetForegroundService(c, 1, new Intent(c, typeof(PlaybackService)).SetAction(action)!, PendingIntentFlags.Immutable)!;

    protected static void Picture(RemoteViews v, int view, string url)
    {
        if (Pictures.Kept(url) is { } b) v.SetImageViewBitmap(view, b); else v.SetImageViewResource(view, Resource.Drawable.glyph);
    }
}

[BroadcastReceiver(Name = "io.github.painfullfeet.kelzik.PlayerWidget", Label = "@string/widget_player", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData(AppWidgetManager.MetaDataAppwidgetProvider, Resource = "@xml/widget_player")]
public sealed class PlayerWidget : Widget
{
    protected override RemoteViews Draw(Context c)
    {
        var p = Api.Player;
        var v = Views(c, Resource.Layout.widget_player);
        v.SetTextViewText(Resource.Id.title, p.Current?.DisplayTitle ?? Api.TextOf("phone.nothing_playing"));
        v.SetTextViewText(Resource.Id.line, p.Current?.DisplayArtist ?? "Kelzik");
        v.SetImageViewResource(Resource.Id.play, p.IsPlaying ? Android.Resource.Drawable.IcMediaPause : Android.Resource.Drawable.IcMediaPlay);
        v.SetOnClickPendingIntent(Resource.Id.root, Open(c));
        v.SetOnClickPendingIntent(Resource.Id.play, p.Current == null ? Open(c) : Order(c, PlaybackService.Toggle));
        bool moves = p.Kind is PlayKind.Music or PlayKind.Podcast;
        foreach (var (view, action) in new[] { (Resource.Id.back, PlaybackService.Back), (Resource.Id.forward, PlaybackService.Forward) })
        {
            v.SetViewVisibility(view, moves ? ViewStates.Visible : ViewStates.Gone);
            if (moves) v.SetOnClickPendingIntent(view, Order(c, action));
        }
        Picture(v, Resource.Id.art, p.Current?.AlbumArtUrl ?? "");
        return v;
    }

    protected override IEnumerable<string> Covers => [Api.Player.Current?.AlbumArtUrl ?? ""];
}

[BroadcastReceiver(Name = "io.github.painfullfeet.kelzik.FindWidget", Label = "@string/widget_find", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData(AppWidgetManager.MetaDataAppwidgetProvider, Resource = "@xml/widget_find")]
public sealed class FindWidget : Widget
{
    protected override RemoteViews Draw(Context c)
    {
        var v = Views(c, Resource.Layout.widget_find);
        v.SetOnClickPendingIntent(Resource.Id.root, Open(c, "listen"));
        return v;
    }
}

[BroadcastReceiver(Name = "io.github.painfullfeet.kelzik.PodcastWidget", Label = "@string/widget_podcast", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData(AppWidgetManager.MetaDataAppwidgetProvider, Resource = "@xml/widget_podcast")]
public sealed class PodcastWidget : Widget
{
    protected override RemoteViews Draw(Context c)
    {
        var e = Api.LastEpisode;
        bool playing = Api.Player is { Kind: PlayKind.Podcast, IsPlaying: true };
        var v = Views(c, Resource.Layout.widget_podcast);
        v.SetTextViewText(Resource.Id.title, e?.Episode.Title ?? Api.TextOf("phone.no_resume"));
        double length = e == null ? 0 : e.Duration > 0 ? e.Duration : e.Episode.DurationSeconds;
        var left = length > 0 ? string.Format(Api.TextOf("podcast.left"), Math.Max(1, (int)((length - e!.Position) / 60)) + " min") : "";
        v.SetTextViewText(Resource.Id.line, e == null ? "Kelzik" : left.Length > 0 ? $"{e.Show.Title}, {left}" : e.Show.Title);
        v.SetProgressBar(Resource.Id.bar, 1000, length > 0 ? (int)(e!.Position / length * 1000) : 0, false);
        v.SetImageViewResource(Resource.Id.play, playing ? Android.Resource.Drawable.IcMediaPause : Android.Resource.Drawable.IcMediaPlay);
        v.SetOnClickPendingIntent(Resource.Id.root, Open(c, "podcasts"));
        v.SetOnClickPendingIntent(Resource.Id.play, e == null ? Open(c, "podcasts") : Order(c, playing ? PlaybackService.Toggle : PlaybackService.Podcast));
        Picture(v, Resource.Id.art, Cover(e));
        return v;
    }

    private static string Cover(Shazim.Core.Podcasts.EpisodeState? e) => e == null ? "" : e.Episode.ArtworkUrl.Length > 0 ? e.Episode.ArtworkUrl : e.Show.ArtworkUrl;
    protected override IEnumerable<string> Covers => [Cover(Api.LastEpisode)];
}

[BroadcastReceiver(Name = "io.github.painfullfeet.kelzik.RadiosWidget", Label = "@string/widget_radios", Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData(AppWidgetManager.MetaDataAppwidgetProvider, Resource = "@xml/widget_radios")]
public sealed class RadiosWidget : Widget
{
    private static readonly (int Cell, int Art, int Name)[] Cells =
    {
        (Resource.Id.cell1, Resource.Id.art1, Resource.Id.name1), (Resource.Id.cell2, Resource.Id.art2, Resource.Id.name2),
        (Resource.Id.cell3, Resource.Id.art3, Resource.Id.name3), (Resource.Id.cell4, Resource.Id.art4, Resource.Id.name4),
    };

    protected override RemoteViews Draw(Context c)
    {
        var l = Api.Favorites;
        var v = Views(c, Resource.Layout.widget_radios);
        v.SetViewVisibility(Resource.Id.none, l.Count == 0 ? ViewStates.Visible : ViewStates.Gone);
        v.SetTextViewText(Resource.Id.none, Api.TextOf("phone.no_radios"));
        v.SetOnClickPendingIntent(Resource.Id.root, Open(c, "radio"));
        for (int i = 0; i < Cells.Length; i++)
        {
            v.SetViewVisibility(Cells[i].Cell, l.Count == 0 ? ViewStates.Gone : i < l.Count ? ViewStates.Visible : ViewStates.Invisible);
            if (i >= l.Count) continue;
            v.SetTextViewText(Cells[i].Name, l[i].Name.Trim());
            v.SetOnClickPendingIntent(Cells[i].Cell, Order(c, PlaybackService.Radio + l[i].Id));
            Picture(v, Cells[i].Art, l[i].ToTrack().AlbumArtUrl);
        }
        return v;
    }

    protected override IEnumerable<string> Covers => Api.Favorites.Take(Cells.Length).Select(r => r.ToTrack().AlbumArtUrl);
}
