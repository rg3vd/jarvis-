using Itachi.Core.Store;

namespace Itachi.Core.Planning;

/// <summary>One price seen at one shop at one moment. Observations are never rewritten: history is the series of them.</summary>
public sealed record ShopOffer(string Id, string Store, string Title, double Price, string Currency, string? Url, string? City, DateTimeOffset ObservedAt, DateTimeOffset Created, string? Note);
/// <summary>One day's closing price for a product (the last observation that day).</summary>
public sealed record PricePoint(DateTimeOffset Day, double Price);
public sealed record PriceStats(int Observations, int Days, double First, double Latest, double Min, double Max, double ChangePercent);
public sealed record DealAlert(ShopOffer Offer, double ReferencePrice, double DropPercent);
/// <summary>Whether now looks like a good moment to buy, from observed prices only. Verdict keys: no_data, insufficient_data, good_time, wait_for_a_drop, neutral.</summary>
public sealed record PurchaseMoment(string Verdict, double? BestPrice, double? HistoryMin, double? HistoryMax, int Observations);

/// <summary>A shop bundle: a named set for one price, and what is included in it.</summary>
public sealed record ShopBundle(string Id, string? Mission, string Name, double Price, string Currency, string[] Includes, string? Store, DateTimeOffset Created, DateTimeOffset Updated);
public sealed record BundleCompare(ShopBundle Bundle, string[] ExtrasVsCheapest, double ExtraCostVsCheapest);

/// <summary>A place to start looking, not a promise: open it, read the real price, then record an observation.</summary>
public sealed record StoreSource(string Store, string Url);

/// <summary>Shop radar, price history, deal scanning and bundle comparison over dated observations. A price exists here only when somebody recorded seeing it; nothing is scraped or guessed in this layer.</summary>
public sealed class Shops(Db db, EventLog events, IClock clock)
{
    static ShopOffer Map(Row r) => new(r.Str("id"), r.Str("store"), r.Str("title"), r.Num("price"), r.Str("currency"), r.StrN("url"), r.StrN("city"), r.Time("observed_at"), r.Time("created"), r.StrN("note"));
    static ShopBundle MapBundle(Row r) => new(r.Str("id"), r.StrN("mission"), r.Str("name"), r.Num("price"), r.Str("currency"), Json.Read<string[]>(r.Str("includes")), r.StrN("store"), r.Time("created"), r.Time("updated"));

    /// <summary>Ukrainian and big-box shops for a first look, including delivery to Sumy. URLs are search pages to open and verify, not live stock.</summary>
    public static readonly StoreSource[] RadarSources =
    [
        new("Rozetka", "https://rozetka.com.ua/search/?text=PlayStation+5"),
        new("MOYO", "https://www.moyo.ua/search/?q=PlayStation+5"),
        new("Eldorado", "https://eldorado.ua/search/?q=PlayStation+5"),
        new("Citrus", "https://www.citrus.ua/search/?q=PlayStation+5"),
        new("Telemart", "https://telemart.ua/search/?q=PlayStation%205"),
        new("KTC", "https://ktc.ua/search/?q=PlayStation+5"),
        new("Click", "https://click.ua/search/?q=PlayStation+5"),
        new("Hotline", "https://hotline.ua/sr/?q=PlayStation+5"),
    ];

    /// <summary>"PS5", "PlayStation 5" and "PlayStation 5 Slim" are the same product line for history purposes; variant words (slim, disc, digital, pro) still separate it.</summary>
    static string Canonical(string title)
    {
        var n = Memory.Norm(title);
        var tokens = n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isPs5 = n.Contains("ps5") || n.Contains("playstation") || n.Contains("плейстейшн");
        if (!isPs5) return n;
        var variant = string.Join(" ", tokens.Where(t => t is "slim" or "disc" or "digital" or "pro" or "диск" or "цифровая" or "цифрова"));
        return variant.Length == 0 ? "ps5" : "ps5 " + variant;
    }
    static bool SameTitle(string a, string b) => Canonical(a) == Canonical(b);

    public ShopOffer Observe(string store, string title, double price, string currency = "UAH", string? url = null, string? city = null, string? note = null, DateTimeOffset? observedAt = null)
    {
        if (string.IsNullOrWhiteSpace(store)) throw new ArgumentException("An offer needs a store.");
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("An offer needs a product title.");
        if (price <= 0 || double.IsNaN(price) || double.IsInfinity(price)) throw new ArgumentException("The price must be positive.");
        var cur = string.IsNullOrWhiteSpace(currency) ? "UAH" : currency.Trim().ToUpperInvariant();
        var now = clock.Now;
        var o = new ShopOffer(Ids.New("off"), store.Trim(), title.Trim(), price, cur, url?.Trim(), string.IsNullOrWhiteSpace(city) ? null : city.Trim(), observedAt ?? now, now, note?.Trim());
        db.Exec("INSERT INTO shop_offers VALUES($Id,$Store,$Title,$Price,$Currency,$Url,$City,$ObservedAt,$Created,$Note)", o);
        events.Publish("shop.observed", new { o.Id, o.Store, o.Title, o.Price, o.Currency, o.City }, Origin.System, "shops");
        return o;
    }

    static readonly (string Store, string Template)[] SearchTemplates =
    [
        ("Rozetka", "https://rozetka.com.ua/search/?text={q}"),
        ("MOYO", "https://www.moyo.ua/search/?q={q}"),
        ("Eldorado", "https://eldorado.ua/search/?q={q}"),
        ("Citrus", "https://citrus.ua/search/?q={q}"),
        ("Telemart", "https://telemart.ua/search/?q={q}"),
        ("KTC", "https://ktc.ua/search/?q={q}"),
        ("Click", "https://click.ua/search/?q={q}"),
        ("Hotline", "https://hotline.ua/sr/?q={q}"),
    ];

    /// <summary>The search page of a known shop for a product. Unknown shops fall back to a web search, which is honest about being a starting point.</summary>
    public static string SearchUrl(string store, string product)
    {
        var q = Uri.EscapeDataString(product ?? "");
        var hit = SearchTemplates.FirstOrDefault(x => string.Equals(Memory.Norm(x.Store), Memory.Norm(store ?? ""), StringComparison.Ordinal));
        return hit.Store != null ? hit.Template.Replace("{q}", q) : "https://www.google.com/search?q=" + Uri.EscapeDataString($"{store} {product}");
    }

    /// <summary>The browser agent's route through the shops for a product: the first <paramref name="max"/> search pages, best-known shops first.</summary>
    public static StoreSource[] Route(string product, int max = 5) =>
        [.. SearchTemplates.Take(Math.Clamp(max, 1, SearchTemplates.Length)).Select(x => new StoreSource(x.Store, SearchUrl(x.Store, product)))];

    /// <summary>City-filtered means: recorded for that city, or with no city recorded (nationwide delivery). Offers for other cities are excluded.</summary>
    List<ShopOffer> AllOffers(string? city = null) => city == null
        ? db.Query("SELECT * FROM shop_offers ORDER BY observed_at, created", null, Map)
        : db.Query("SELECT * FROM shop_offers WHERE city=$city OR city IS NULL ORDER BY observed_at, created", new { city }, Map);

    /// <summary>Removes a wrong observation (the owner's correction, used as undo). History keeps the remaining observations.</summary>
    public bool RemoveOffer(string offerId)
    {
        var n = db.Exec("DELETE FROM shop_offers WHERE id=$id", new { id = offerId });
        if (n > 0) events.Publish("shop.removed", new { offerId }, Origin.System, "shops");
        return n > 0;
    }

    /// <summary>The newest price per shop and product: what each shop was last seen charging.</summary>
    public List<ShopOffer> LatestOffers(string? title = null, string? city = null)
    {
        var seen = new HashSet<string>(); var result = new List<ShopOffer>();
        foreach (var o in AllOffers(city).AsEnumerable().Reverse())
        {
            if (title != null && !SameTitle(o.Title, title)) continue;
            var key = Memory.Norm(o.Store) + "|" + Canonical(o.Title);
            if (seen.Add(key)) result.Add(o);
        }
        return result.OrderBy(o => o.Price).ToList();
    }

    public List<ShopOffer> OffersFor(string title, string? store = null, string? city = null) =>
        AllOffers(city).Where(o => SameTitle(o.Title, title) && (store == null || string.Equals(Memory.Norm(o.Store), Memory.Norm(store), StringComparison.Ordinal))).ToList();

    public List<PricePoint> PriceHistory(string title, string? store = null, string? city = null)
    {
        var byDay = new Dictionary<DateTimeOffset, double>();
        foreach (var o in OffersFor(title, store, city)) byDay[o.ObservedAt.Date] = o.Price;
        return byDay.Select(x => new PricePoint(x.Key, x.Value)).OrderBy(x => x.Day).ToList();
    }

    public PriceStats? Stats(string title, string? store = null, string? city = null)
    {
        var history = PriceHistory(title, store, city);
        if (history.Count == 0) return null;
        var first = history[0].Price; var latest = history[^1].Price;
        return new(OffersFor(title, store, city).Count, history.Count, first, latest, history.Min(x => x.Price), history.Max(x => x.Price), first > 0 ? (latest - first) / first * 100 : 0);
    }

    public ShopOffer? BestNow(string title, string? city = null) => LatestOffers(title, city).FirstOrDefault();

    /// <summary>Latest prices that dropped at least the threshold percent below the cheapest earlier price at the same shop.</summary>
    public List<DealAlert> FindDeals(string title, string? city = null, double thresholdPercent = 5)
    {
        var deals = new List<DealAlert>();
        foreach (var group in OffersFor(title, null, city).GroupBy(o => Memory.Norm(o.Store) + "|" + Canonical(o.Title)))
        {
            var obs = group.ToList();
            if (obs.Count < 2) continue;
            var latest = obs[^1]; var reference = obs.Take(obs.Count - 1).Min(x => x.Price);
            if (reference <= 0) continue;
            var drop = (reference - latest.Price) / reference * 100;
            if (drop >= thresholdPercent) deals.Add(new(latest, reference, drop));
        }
        return deals.OrderByDescending(d => d.DropPercent).ToList();
    }

    public PurchaseMoment BestMoment(string title, string? city = null)
    {
        var latest = LatestOffers(title, city);
        if (latest.Count == 0) return new("no_data", null, null, null, 0);
        var all = OffersFor(title, null, city);
        var best = latest.Min(o => o.Price);
        if (all.Count < 2) return new("insufficient_data", best, best, best, all.Count);
        var min = all.Min(o => o.Price); var max = all.Max(o => o.Price);
        var verdict = best <= min * 1.02 ? "good_time" : best >= max * 0.98 ? "wait_for_a_drop" : "neutral";
        return new(verdict, best, min, max, all.Count);
    }

    // ---- bundles

    public ShopBundle AddBundle(string name, double price, IEnumerable<string> includes, string? missionId = null, string currency = "UAH", string? store = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A bundle needs a name.");
        if (price <= 0 || double.IsNaN(price) || double.IsInfinity(price)) throw new ArgumentException("The bundle price must be positive.");
        if (missionId != null && db.Scalar("SELECT 1 FROM missions WHERE id=$id", new { id = missionId }) == null) throw new KeyNotFoundException("No such mission.");
        var items = includes.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (items.Length == 0) throw new ArgumentException("A bundle needs at least one included item.");
        var cur = string.IsNullOrWhiteSpace(currency) ? "UAH" : currency.Trim().ToUpperInvariant();
        var now = clock.Now; var b = new ShopBundle(Ids.New("bnd"), missionId, name.Trim(), price, cur, items, store?.Trim(), now, now);
        db.Exec("INSERT INTO bundles VALUES($Id,$Mission,$Name,$Price,$Currency,$Includes,$Store,$Created,$Updated)", new { b.Id, b.Mission, b.Name, b.Price, b.Currency, Includes = Json.Write(items), b.Store, b.Created, b.Updated });
        events.Publish("bundle.added", new { b.Id, b.Name, b.Price, missionId }, Origin.System, "shops");
        return b;
    }

    public List<ShopBundle> Bundles(string? missionId = null) => missionId == null
        ? db.Query("SELECT * FROM bundles ORDER BY price, name", null, MapBundle)
        : db.Query("SELECT * FROM bundles WHERE mission=$id ORDER BY price, name", new { id = missionId }, MapBundle);

    /// <summary>Each bundle against the cheapest one: what extra it brings and what that extra costs.</summary>
    public List<BundleCompare> CompareBundles(string missionId)
    {
        var all = Bundles(missionId);
        if (all.Count == 0) return [];
        var cheapest = all[0]; var baseItems = cheapest.Includes.Select(x => x.ToLowerInvariant()).ToHashSet();
        return all.Select(b => new BundleCompare(b, b == cheapest ? [] : b.Includes.Where(x => !baseItems.Contains(x.ToLowerInvariant())).ToArray(), b.Price - cheapest.Price)).ToList();
    }

    /// <summary>The bundle with the most included items within a budget; ties go to the cheaper one.</summary>
    public ShopBundle? BestBundleForBudget(string missionId, double budget) =>
        Bundles(missionId).Where(b => b.Price <= budget).OrderByDescending(b => b.Includes.Length).ThenBy(b => b.Price).FirstOrDefault();
}
