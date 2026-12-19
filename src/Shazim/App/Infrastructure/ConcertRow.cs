using Shazim.Core.Catalog;

namespace Shazim.App.Infrastructure;

/// <summary>A concert as shown in a list: date block, place, time.</summary>
public sealed class ConcertRow
{
    public ConcertRow(Concert concert, bool near = false)
    {
        Concert = concert;
        IsNear = near;
    }

    public Concert Concert { get; }
    public bool IsNear { get; }
    public string Artist => Concert.Artist;
    public string Month => Concert.Date.ToString("MMM", Loc.Instance.Culture).TrimEnd('.').ToUpper(Loc.Instance.Culture);
    public string Day => Concert.Date.Day.ToString(Loc.Instance.Culture);
    public bool HasUrl => Concert.Url.Length > 0;

    /// <summary>"Accor Arena · Paris".</summary>
    public string Place => string.Join(" · ", new[] { Concert.Venue, Concert.City }.Where(s => s.Length > 0));

    /// <summary>"Saturday 14 March 2027 · 20:00".</summary>
    public string When
    {
        get
        {
            var culture = Loc.Instance.Culture;
            var day = Concert.Date.ToString("D", culture);
            return Concert.HasTime ? day + " · " + Concert.Date.ToString("t", culture) : day;
        }
    }

    public string AccessibleName => $"{Artist}, {When}, {Place}";
}
