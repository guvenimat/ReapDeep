using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace ReapDeep.LoadTest;

static class Demo
{
    public const long ProjectId = 4;
    public const string PublicKey = "pk_demo_shop";

    sealed record Device(string UserAgent, string Type, int Width, int Height);
    sealed record Source(string? UtmSource, string? UtmMedium, string? Referrer, string Landing, double Weight);
    sealed record Ev(string Event, string DistinctId, DateTime Ts, Dictionary<string, object?> Props);
    sealed record Company(string Key, string Plan, string Industry, int Employees);

    static readonly Company[] Companies = Enumerable.Range(1, 30)
        .Select(i => new Company($"example-co-{i:D2}", i % 5 == 0 ? "enterprise" : i % 3 == 0 ? "pro" : "free",
            i % 4 == 0 ? "retail" : i % 4 == 1 ? "software" : i % 4 == 2 ? "media" : "services", 20 + i * 17))
        .ToArray();

    static readonly (Device Device, double Weight)[] Devices =
    [
        (new("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36", "Desktop", 1920, 1080), 0.33),
        (new("Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15", "Desktop", 1512, 982), 0.14),
        (new("Mozilla/5.0 (X11; Linux x86_64; rv:131.0) Gecko/20100101 Firefox/131.0", "Desktop", 1920, 1080), 0.08),
        (new("Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1", "Mobile", 390, 844), 0.27),
        (new("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36", "Mobile", 412, 915), 0.18),
    ];

    static readonly Source[] Sources =
    [
        new("google", "cpc", "https://www.google.com/", "/", 0.30),
        new(null, null, null, "/", 0.25),
        new("newsletter", "email", null, "/blog/spring-collection", 0.15),
        new("instagram", "social", "https://www.instagram.com/", "/products/linen-shirt", 0.18),
        new("producthunt", "referral", "https://www.producthunt.com/", "/pricing", 0.12),
    ];

    static readonly string[] BlogPosts = ["/blog/spring-collection", "/blog/care-guide", "/blog/sizing"];

    static int _signups;

    public const string ExperimentFlag = "one-page-checkout";
    const string ControlVariant = "control";
    const string TestVariant = "one-page";
    const int ExperimentDays = 21;
    static DateTime _experimentStart = DateTime.MaxValue;
    static Random _experimentRng = new(0);

    public static async Task Run(string captureUrl, string pg, int visitors, int days, int seed, string? resetStarRocks)
    {
        await using var db = NpgsqlDataSource.Create(pg);
        if (resetStarRocks is not null) await Reset(db, resetStarRocks);
        await using (var cmd = db.CreateCommand("""
            INSERT INTO projects (id, organization_id, name, public_key, autocapture_enabled) VALUES (@id, 1, 'Demo Shop', @key, true)
            ON CONFLICT (id) DO UPDATE SET autocapture_enabled = true;
            SELECT setval('projects_id_seq', GREATEST((SELECT max(id) FROM projects), 1));
            """))
        {
            cmd.Parameters.AddWithValue("id", ProjectId);
            cmd.Parameters.AddWithValue("key", PublicKey);
            await cmd.ExecuteNonQueryAsync();
        }
        await DemoCatalog.WriteAsync(db, ProjectId);
        await using (var cmd = db.CreateCommand("SELECT count(*) FROM event_definitions WHERE project_id = @id"))
        {
            cmd.Parameters.AddWithValue("id", ProjectId);
            if ((long)(await cmd.ExecuteScalarAsync())! > 0)
            {
                Console.WriteLine("Demo project already has events; catalog updated. Run with -Reset to regenerate the events.");
                return;
            }
        }

        Console.WriteLine("Waiting for the ingestion API to load the demo project key...");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        for (var i = 0; ; i++)
        {
            var probe = await Send(http, captureUrl, null, [new Ev("", "probe", DateTime.UtcNow, [])]);
            if (probe == 202) break;
            if (i > 30) throw new InvalidOperationException($"Ingestion API rejects the demo key (HTTP {probe})");
            await Task.Delay(2000);
        }

        var rng = new Random(seed);
        var now = DateTime.UtcNow;
        _experimentStart = now.Date.AddDays(-ExperimentDays);
        _experimentRng = new Random(seed + 1);
        var start = now.Date.AddDays(-(days - 1));
        var sessions = new List<(Device Device, List<Ev> Events)>();
        var dayWeights = Enumerable.Range(0, days).Select(d =>
        {
            var day = start.AddDays(d);
            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 0.7 : 1.0;
            return (1 + 0.8 * d / days) * weekend;
        }).ToArray();
        var totalWeight = dayWeights.Sum();
        var buyers = new List<(Visitor Visitor, DateTime FirstPurchase)>();

        for (var v = 0; v < visitors; v++)
        {
            var firstDay = Pick(rng, dayWeights, totalWeight);
            var device = PickWeighted(rng, Devices);
            var source = PickWeighted(rng, Sources.Select(s => (s, s.Weight)).ToArray());
            var visitor = new Visitor($"anon-{Guid.CreateVersion7()}", device, source);

            AddSession(rng, sessions, visitor, start.AddDays(firstDay), now, first: true);
            if (visitor.FirstPurchase is { } bought) buyers.Add((visitor, bought));
            for (var week = 1; week < 8; week++)
            {
                var p = visitor.UserId is not null ? 0.48 * Math.Pow(0.86, week - 1) : 0.16 * Math.Pow(0.72, week - 1);
                if (rng.NextDouble() >= p) continue;
                var day = start.AddDays(firstDay + week * 7 - 3 + rng.Next(7));
                if (day > now) break;
                AddSession(rng, sessions, visitor, day, now, first: false);
            }
        }

        foreach (var buyer in buyers)
        {
            if (rng.NextDouble() >= 0.4) continue;
            var repeats = 1 + rng.Next(5);
            var day = buyer.FirstPurchase;
            for (var k = 0; k < repeats; k++)
            {
                day = day.AddDays(3 + rng.Next(12));
                if (day > now) break;
                PurchaseSession(rng, sessions, buyer.Visitor, day, now);
            }
        }
        AddHistoricalCustomers(rng, sessions, now, start, visitors / 3);

        foreach (var company in Companies)
            sessions.Add((Devices[0].Device, [new Ev("$groupidentify", $"company-admin-{company.Key}", now.AddMinutes(-5),
                new Dictionary<string, object?>
                {
                    ["$group_type"] = "company",
                    ["$group_key"] = company.Key,
                    ["$groups"] = new Dictionary<string, string> { ["company"] = company.Key },
                    ["$group_set"] = new Dictionary<string, object?>
                    {
                        ["plan"] = company.Plan,
                        ["industry"] = company.Industry,
                        ["employees"] = company.Employees,
                    },
                })]));

        var events = sessions.Sum(s => s.Events.Count);
        Console.WriteLine($"Sending {events:N0} events in {sessions.Count:N0} sessions from {visitors:N0} visitors ({_signups:N0} sign-ups) over {days} days...");
        var sw = Stopwatch.StartNew();
        var sent = 0;
        await Parallel.ForEachAsync(sessions, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (s, ct) =>
        {
            foreach (var chunk in s.Events.Chunk(100))
            {
                var status = await Send(http, captureUrl, s.Device.UserAgent, chunk);
                if (status != 202) throw new InvalidOperationException($"capture returned HTTP {status}");
            }
            if (Interlocked.Add(ref sent, s.Events.Count) % 5000 < s.Events.Count) Console.WriteLine($"  {sent:N0} / {events:N0}");
        });
        Console.WriteLine($"Sent in {sw.Elapsed.TotalSeconds:0.0} s.");
        await WriteDefinitions(db, sessions.SelectMany(x => x.Events));

        await CreateDashboard(db);
        await CreateCohorts(db);
        await CreateExperiments(db);
        Console.WriteLine("Created the 'Demo Shop overview' dashboard, sample cohorts and the one-page checkout experiment. Select the 'Demo Shop' project and the last 30 days in the dashboard.");
    }

    sealed class Visitor(string anonId, Device device, Source source)
    {
        public string AnonId { get; } = anonId;
        public Device Device { get; } = device;
        public Source Source { get; } = source;
        public string? UserId { get; set; }
        public DateTime? FirstPurchase { get; set; }
        public string Variant { get; } = Fnv(anonId) % 2 == 0 ? ControlVariant : TestVariant;
        public string Country { get; } = CountryOf(anonId);
        public Company Company { get; } = Companies[(int)(Fnv(anonId) % (uint)Companies.Length)];
        public string DistinctId => UserId ?? AnonId;

        static string CountryOf(string id)
        {
            var r = Fnv(id) % 100;
            return r < 40 ? "TR" : r < 60 ? "DE" : r < 75 ? "US" : r < 85 ? "GB" : r < 95 ? "NL" : "FR";
        }
    }

    static void AddSession(Random rng, List<(Device, List<Ev>)> sessions, Visitor v, DateTime day, DateTime now, bool first)
    {
        var hour = 8 + (int)(Math.Pow(rng.NextDouble(), 0.8) * 15);
        var t = day.AddHours(hour).AddMinutes(rng.Next(60)).AddSeconds(rng.Next(60));
        var sessionId = Guid.CreateVersion7().ToString();
        var list = new List<Ev>();

        Dictionary<string, object?> Props(string path, Dictionary<string, object?>? extra = null)
        {
            var p = new Dictionary<string, object?>
            {
                ["$current_url"] = "https://demo-shop.example" + path,
                ["$host"] = "demo-shop.example",
                ["$pathname"] = path,
                ["$session_id"] = sessionId,
                ["$country_code"] = v.Country,
                ["$groups"] = new Dictionary<string, string> { ["company"] = v.Company.Key },
                ["$screen_width"] = v.Device.Width,
                ["$screen_height"] = v.Device.Height,
                ["$lib"] = "web",
                ["$lib_version"] = "0.1.0",
            };
            if (first && v.Source.UtmSource is not null)
            {
                p["utm_source"] = v.Source.UtmSource;
                p["utm_medium"] = v.Source.UtmMedium;
            }
            if (first && v.Source.Referrer is not null) p["$referrer"] = v.Source.Referrer;
            if (extra is not null) foreach (var (k, val) in extra) p[k] = val;
            return p;
        }
        void Add(string ev, string path, Dictionary<string, object?>? extra = null)
        {
            if (t > now) return;
            list.Add(new Ev(ev, v.DistinctId, t, Props(path, extra)));
            t = t.AddSeconds(8 + rng.Next(80));
        }
        Dictionary<string, object?> ClickProps(string path, string selector, string tag, string text, double x, int y) => Props(path, new()
        {
            ["$el_tag"] = tag,
            ["$el_text"] = text,
            ["$el_selector"] = selector,
            ["$el_chain"] = $"{tag} < main",
            ["$click_x_ratio"] = Math.Round(x, 4),
            ["$click_y"] = y,
            ["$viewport_width"] = v.Device.Width,
            ["$viewport_height"] = v.Device.Height,
            ["$page_height"] = 3000 + rng.Next(2000),
        });
        void Click(string path, string selector, string tag, string text, double x, int y)
        {
            if (t > now) return;
            var props = ClickProps(path, selector, tag, text, x, y);
            props["$event_type"] = "click";
            list.Add(new Ev("$autocapture", v.DistinctId, t, props));
            t = t.AddSeconds(1 + rng.Next(4));
        }
        void Rage(string path, string selector, string tag, string text, double x, int y)
        {
            if (t > now) return;
            list.Add(new Ev("$rageclick", v.DistinctId, t, ClickProps(path, selector, tag, text, x, y)));
            t = t.AddSeconds(1 + rng.Next(3));
        }
        void PageClicks(string path, string selector, string tag, string text, double x, int y)
        {
            var count = rng.Next(0, 4);
            for (var i = 0; i < count; i++) Click(path, selector, tag, text, x + rng.NextDouble() * 0.08, y + rng.Next(80));
        }
        void Identify(string path)
        {
            if (v.UserId is not null) return;
            var n = ++_signups;
            v.UserId = $"user-{n:D5}";
            var plan = rng.NextDouble() < 0.22 ? "pro" : "free";
            if (t > now) return;
            list.Add(new Ev("$identify", v.UserId, t, Props(path, new()
            {
                ["$anon_distinct_id"] = v.AnonId,
                ["$set"] = new Dictionary<string, object?>
                {
                    ["email"] = $"{v.UserId}@example.com",
                    ["name"] = $"Customer {n}",
                    ["plan"] = plan,
                    ["signup_source"] = v.Source.UtmSource ?? "direct",
                },
            })));
            t = t.AddSeconds(5 + rng.Next(20));
        }

        var page = first ? v.Source.Landing : rng.NextDouble() < 0.5 ? "/" : "/account";
        var intent = v.UserId is not null ? 1.4 : 1.0;
        var onePage = false;
        if (t >= _experimentStart && t <= now)
        {
            var variant = !first && _experimentRng.NextDouble() < 0.03 ? (v.Variant == TestVariant ? ControlVariant : TestVariant) : v.Variant;
            list.Add(new Ev("$feature_flag_called", v.DistinctId, t, Props(page, new() { ["$feature_flag"] = ExperimentFlag, ["$feature_flag_response"] = variant })));
            onePage = variant == TestVariant;
        }
        for (var step = 0; step < 9 && page != "exit"; step++)
        {
            if (page.StartsWith("/products/", StringComparison.Ordinal))
            {
                var product = DemoCatalog.Get(page["/products/".Length..]);
                Add("$pageview", page);
                PageClicks(page, $"[data-rd-name=\"product-card-{product.Id}\"]", "button", product.Name, 0.24, 560);
                var item = new Dictionary<string, object?> { ["item_id"] = product.Id, ["product_name"] = product.Name, ["category"] = product.Category, ["price"] = product.Price };
                Add("product_viewed", page, item);
                if (rng.NextDouble() < 0.32 * intent)
                {
                    Add("add_to_cart", page, item);
                    Click(page, "[data-rd-name=\"add-to-cart\"]", "button", "Add to cart", 0.72, 820);
                    if (rng.NextDouble() < 0.14) Rage(page, "[data-rd-name=\"add-to-cart\"]", "button", "Add to cart", 0.73, 824);
                    if (rng.NextDouble() < (onePage ? 0.8 : 0.62) * intent)
                    {
                        Add("$pageview", "/checkout");
                        PageClicks("/checkout", "[data-rd-name=\"checkout-pay\"]", "button", "Pay now", 0.58, 760);
                        Identify("/checkout");
                        Add("checkout_started", "/checkout", new() { ["cart_value"] = product.Price, ["items"] = 1 });
                        if (rng.NextDouble() < (onePage ? 0.88 : 0.71))
                        {
                            Add("purchase", "/checkout", new() { ["amount"] = product.Price, ["currency"] = "EUR", ["item_id"] = product.Id, ["category"] = product.Category, ["order_id"] = $"o-{Guid.CreateVersion7():N}" });
                            v.FirstPurchase ??= day;
                            break;
                        }
                    }
                }
                var similar = Recommendations(rng, () => DemoCatalog.Next(rng, product), product);
                Add("recommendation_shown", page, Shown("co_viewed", "product_page", similar, product.Id));
                if (rng.NextDouble() < 0.3) page = "/products";
                else if (rng.NextDouble() >= 0.75) page = "exit";
                else if (rng.NextDouble() < 0.45)
                {
                    var position = rng.Next(similar.Count);
                    Add("recommendation_clicked", page, Clicked("co_viewed", "product_page", similar[position].Id, position, product.Id));
                    page = "/products/" + similar[position].Id;
                }
                else page = "/products/" + DemoCatalog.Next(rng, product).Id;
                continue;
            }

            Add("$pageview", page);
            if (page == "/")
            {
                PageClicks(page, "[data-rd-name=\"nav-shop\"]", "a", "Shop", 0.12, 80);
                var popular = Recommendations(rng, () => DemoCatalog.Popular(rng), null);
                Add("recommendation_shown", page, Shown("popular", "home", popular, null));
                if (rng.NextDouble() < 0.12)
                {
                    var position = rng.Next(popular.Count);
                    Add("recommendation_clicked", page, Clicked("popular", "home", popular[position].Id, position, null));
                    page = "/products/" + popular[position].Id;
                    continue;
                }
            }
            if (page == "/pricing" && rng.NextDouble() < 0.3) Identify("/pricing");
            if (page == "/" && first && rng.NextDouble() < 0.08) Identify("/");
            page = page switch
            {
                "/" => Next(rng, ("/products", 0.45), ("/pricing", 0.15), (BlogPosts[rng.Next(BlogPosts.Length)], 0.1), ("exit", 0.3)),
                "/products" => Next(rng, (RandomProduct(rng), 0.7), ("/pricing", 0.05), ("exit", 0.25)),
                "/pricing" => Next(rng, ("/products", 0.4), ("/", 0.15), ("exit", 0.45)),
                "/account" => Next(rng, ("/products", 0.5), ("exit", 0.5)),
                _ => Next(rng, (RandomProduct(rng), 0.35), ("/", 0.2), ("exit", 0.45)),
            };
        }
        if (list.Count > 0) sessions.Add((v.Device, list));
    }

    static List<DemoItem> Recommendations(Random rng, Func<DemoItem> pick, DemoItem? source)
    {
        var items = new List<DemoItem>();
        for (var tries = 0; items.Count < 4 && tries < 40; tries++)
        {
            var item = pick();
            if (item != source && item.InStock && !items.Contains(item)) items.Add(item);
        }
        return items;
    }

    static Dictionary<string, object?> Shown(string model, string placement, List<DemoItem> items, string? source)
    {
        var props = new Dictionary<string, object?> { ["model"] = model, ["placement"] = placement, ["item_ids"] = items.Select(i => i.Id).ToArray() };
        if (source is not null) props["source_item_id"] = source;
        return props;
    }

    static Dictionary<string, object?> Clicked(string model, string placement, string itemId, int index, string? source)
    {
        var props = new Dictionary<string, object?> { ["model"] = model, ["placement"] = placement, ["item_id"] = itemId, ["position"] = index + 1 };
        if (source is not null) props["source_item_id"] = source;
        return props;
    }

    static Dictionary<string, object?> BaseProps(Visitor v, string sessionId, string path) => new()
    {
        ["$current_url"] = "https://demo-shop.example" + path,
        ["$host"] = "demo-shop.example",
        ["$pathname"] = path,
        ["$session_id"] = sessionId,
        ["$country_code"] = v.Country,
        ["$groups"] = new Dictionary<string, string> { ["company"] = v.Company.Key },
        ["$screen_width"] = v.Device.Width,
        ["$screen_height"] = v.Device.Height,
        ["$lib"] = "web",
        ["$lib_version"] = "0.1.0",
    };

    static void PurchaseSession(Random rng, List<(Device, List<Ev>)> sessions, Visitor v, DateTime day, DateTime now, string? identifyAs = null)
    {
        var t = day.AddHours(9 + rng.Next(13)).AddMinutes(rng.Next(60)).AddSeconds(rng.Next(60));
        if (t > now) return;
        var sessionId = Guid.CreateVersion7().ToString();
        var list = new List<Ev>();
        void Add(string ev, string path, Dictionary<string, object?>? extra = null)
        {
            var props = BaseProps(v, sessionId, path);
            if (extra is not null) foreach (var (k, val) in extra) props[k] = val;
            if (t <= now) list.Add(new Ev(ev, v.DistinctId, t, props));
            t = t.AddSeconds(8 + rng.Next(70));
        }

        var products = new List<DemoItem> { DemoCatalog.Popular(rng) };
        if (rng.NextDouble() < 0.3) products.Add(DemoCatalog.Next(rng, products[0]));
        foreach (var product in products)
        {
            var path = "/products/" + product.Id;
            var item = new Dictionary<string, object?> { ["item_id"] = product.Id, ["product_name"] = product.Name, ["category"] = product.Category, ["price"] = product.Price };
            Add("$pageview", path);
            Add("product_viewed", path, item);
            Add("add_to_cart", path, item);
        }
        Add("$pageview", "/checkout");
        if (identifyAs is not null)
        {
            v.UserId = identifyAs;
            Add("$identify", "/checkout", new()
            {
                ["$anon_distinct_id"] = v.AnonId,
                ["$set"] = new Dictionary<string, object?>
                {
                    ["email"] = $"{identifyAs}@example.com",
                    ["name"] = $"Customer {identifyAs["user-".Length..]}",
                    ["plan"] = rng.NextDouble() < 0.3 ? "pro" : "free",
                    ["signup_source"] = "direct",
                },
            });
        }
        Add("checkout_started", "/checkout", new() { ["cart_value"] = products.Sum(p => p.Price), ["items"] = products.Count });
        var order = $"o-{Guid.CreateVersion7():N}";
        foreach (var product in products)
            Add("purchase", "/checkout", new() { ["amount"] = product.Price, ["currency"] = "EUR", ["item_id"] = product.Id, ["category"] = product.Category, ["order_id"] = order });
        if (list.Count > 0) sessions.Add((v.Device, list));
    }

    static void AddHistoricalCustomers(Random rng, List<(Device, List<Ev>)> sessions, DateTime now, DateTime start, int count)
    {
        var historyStart = now.Date.AddDays(-330);
        var historyDays = Math.Max(1, (int)(start - historyStart).TotalDays);
        for (var i = 1; i <= count; i++)
        {
            var visitor = new Visitor($"anon-{Guid.CreateVersion7()}", PickWeighted(rng, Devices), Sources[1]);
            var persona = rng.NextDouble();
            var orders = persona < 0.3 ? 3 + rng.Next(6) : persona < 0.75 ? 1 : 1 + rng.Next(3);
            var day = historyStart.AddDays(rng.Next(Math.Max(1, historyDays - orders * 14)));
            for (var k = 0; k < orders; k++)
            {
                PurchaseSession(rng, sessions, visitor, day, now, k == 0 ? $"user-h{i:D5}" : null);
                day = day.AddDays(5 + rng.Next(25));
            }
            if (persona >= 0.75 && rng.NextDouble() < 0.6)
                PurchaseSession(rng, sessions, visitor, start.AddDays(rng.Next(Math.Max(1, (int)(now - start).TotalDays))), now);
        }
    }

    static string RandomProduct(Random rng) => "/products/" + DemoCatalog.Popular(rng).Id;

    static string Next(Random rng, params (string Page, double Weight)[] options) => PickWeighted(rng, options);

    static T PickWeighted<T>(Random rng, (T Item, double Weight)[] items)
    {
        var r = rng.NextDouble() * items.Sum(i => i.Weight);
        foreach (var (item, w) in items)
        {
            if ((r -= w) <= 0) return item;
        }
        return items[^1].Item;
    }

    static int Pick(Random rng, double[] weights, double total)
    {
        var r = rng.NextDouble() * total;
        for (var i = 0; i < weights.Length; i++)
            if ((r -= weights[i]) <= 0) return i;
        return weights.Length - 1;
    }

    static async Task<int> Send(HttpClient http, string url, string? userAgent, IEnumerable<Ev> events)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("api_key", PublicKey);
            w.WriteStartArray("batch");
            foreach (var e in events)
            {
                w.WriteStartObject();
                w.WriteString("event", e.Event);
                w.WriteString("distinct_id", e.DistinctId);
                w.WriteString("timestamp", e.Ts.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
                w.WritePropertyName("properties");
                JsonSerializer.Serialize(w, e.Props);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        var body = buffer.ToArray();
        for (var attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            if (userAgent is not null) req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            using var res = await http.SendAsync(req);
            if (res.StatusCode != HttpStatusCode.TooManyRequests || attempt >= 30) return (int)res.StatusCode;
            await Task.Delay(res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1));
        }
    }

    static async Task WriteDefinitions(NpgsqlDataSource db, IEnumerable<Ev> events)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var eventProps = new Dictionary<string, string?>(StringComparer.Ordinal);
        var personProps = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            names.Add(e.Event);
            foreach (var (key, value) in e.Props)
            {
                eventProps.TryAdd(key, TypeOf(value));
                if (key is "$set" or "$set_once" && value is Dictionary<string, object?> set)
                    foreach (var (name, v) in set) personProps.TryAdd(name, TypeOf(v));
            }
        }
        await using var cmd = db.CreateCommand("""
            INSERT INTO event_definitions (project_id, name) SELECT @id, unnest(@names)
            ON CONFLICT (project_id, name) DO UPDATE SET last_seen_at = now();
            INSERT INTO property_definitions (project_id, scope, name, property_type) SELECT @id, 'event', n, t FROM unnest(@en, @et) AS x(n, t)
            ON CONFLICT (project_id, scope, name) DO UPDATE SET last_seen_at = now();
            INSERT INTO property_definitions (project_id, scope, name, property_type) SELECT @id, 'person', n, t FROM unnest(@pn, @pt) AS x(n, t)
            ON CONFLICT (project_id, scope, name) DO UPDATE SET last_seen_at = now();
            """);
        cmd.Parameters.AddWithValue("id", ProjectId);
        cmd.Parameters.AddWithValue("names", names.ToArray());
        cmd.Parameters.AddWithValue("en", eventProps.Keys.ToArray());
        cmd.Parameters.AddWithValue("et", eventProps.Values.ToArray());
        cmd.Parameters.AddWithValue("pn", personProps.Keys.ToArray());
        cmd.Parameters.AddWithValue("pt", personProps.Values.ToArray());
        await cmd.ExecuteNonQueryAsync();
        Console.WriteLine($"Recorded {names.Count} event names and {eventProps.Count + personProps.Count} property names for the editors' suggestions.");
    }

    static string? TypeOf(object? value) => value switch
    {
        string => "string",
        bool => "boolean",
        int or long or double or decimal or float => "number",
        _ => null,
    };

    static async Task Reset(NpgsqlDataSource db, string sr)
    {
        await using (var conn = new MySqlConnector.MySqlConnection(sr))
        {
            await conn.OpenAsync();
            foreach (var table in new[] { "events", "persons", "person_distinct_ids", "cohort_members", "`groups`" })
            {
                await using var cmd = new MySqlConnector.MySqlCommand($"DELETE FROM analytics.{table} WHERE project_id = {ProjectId}", conn) { CommandTimeout = 600 };
                await cmd.ExecuteNonQueryAsync();
            }
        }
        foreach (var table in new[] { "experiments", "feature_flags", "dashboards", "insights", "cohorts", "item_recommendations", "recommendation_runs", "items",
                     "person_distinct_ids", "persons", "group_types", "groups", "group_deletions", "event_definitions", "property_definitions" })
        {
            await using var cmd = db.CreateCommand($"DELETE FROM {table} WHERE project_id = {ProjectId}");
            await cmd.ExecuteNonQueryAsync();
        }
        Console.WriteLine("Removed the previous demo data (project 4).");
    }

    static uint Fnv(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text) hash = (hash ^ c) * 16777619u;
        return hash;
    }

    static async Task CreateExperiments(NpgsqlDataSource db)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            WITH owner AS (SELECT user_id FROM organization_members WHERE organization_id = 1 AND role = 'owner' ORDER BY user_id LIMIT 1),
            flag AS (
                INSERT INTO feature_flags (project_id, key, name, description, enabled, rollout_percentage, variants, salt, created_by, updated_by)
                SELECT @p, @key, 'One-page checkout', 'Replaces the three-step checkout with a single page', true, 100, @variants::jsonb, @salt, user_id, user_id FROM owner
                RETURNING id, created_by
            )
            INSERT INTO experiments (project_id, flag_id, name, description, status, metric, control_variant, start_date, created_by, updated_by)
            SELECT @p, flag.id, x.name, x.description, 'running', x.metric::jsonb, @control, @start, flag.created_by, flag.created_by
            FROM flag, (VALUES
                ('One-page checkout: purchase conversion', 'Visitors who see the one-page checkout buy more often', '{"kind":"conversion","event":"purchase"}', 1),
                ('One-page checkout: revenue per visitor', 'Revenue per exposed visitor, including those who do not buy', '{"kind":"revenue","event":"purchase","property":"amount"}', 2)
            ) AS x(name, description, metric, ord)
            ORDER BY x.ord DESC
            """, conn);
        cmd.Parameters.AddWithValue("p", ProjectId);
        cmd.Parameters.AddWithValue("key", ExperimentFlag);
        cmd.Parameters.AddWithValue("variants", $"[{{\"key\":\"{ControlVariant}\",\"percentage\":50}},{{\"key\":\"{TestVariant}\",\"percentage\":50}}]");
        cmd.Parameters.AddWithValue("salt", "0d3e5f7a9b1c2d4e");
        cmd.Parameters.AddWithValue("control", ControlVariant);
        cmd.Parameters.AddWithValue("start", _experimentStart);
        await cmd.ExecuteNonQueryAsync();
    }

    static async Task CreateCohorts(NpgsqlDataSource db)
    {
        (string Name, string Description, string Definition)[] cohorts =
        [
            ("Champions", "Recent customers who buy often (RFM)",
                """{"groups":[{"conditions":[{"type":"rfm_segment","segments":["champions"],"within_days":365}]}]}"""),
            ("Customers at risk", "Frequent buyers who have not bought for a while (RFM at risk and can't lose)",
                """{"groups":[{"conditions":[{"type":"rfm_segment","segments":["at_risk","cant_lose"],"within_days":365}]}]}"""),
            ("Window shoppers", "Viewed 3+ products in the last 30 days without buying",
                """{"groups":[{"conditions":[{"type":"performed_event","event":"product_viewed","count_op":"gte","count":3,"within_days":30},{"type":"not_performed_event","event":"purchase","within_days":30}]}]}"""),
            ("Abandoned carts", "Added to cart but did not buy within a day, in the last 30 days (funnel)",
                """{"groups":[{"conditions":[{"type":"funnel","steps":["product_viewed","add_to_cart","purchase"],"outcome":"dropped","step":2,"window_seconds":86400,"within_days":30}]}]}"""),
            ("Pro plan", "Persons on the pro plan",
                """{"groups":[{"conditions":[{"type":"person_property","property":"plan","op":"eq","value":"pro"}]}]}"""),
        ];
        await using var conn = await db.OpenConnectionAsync();
        foreach (var (name, description, definition) in cohorts)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO cohorts (project_id, name, description, kind, definition, created_by)
                VALUES (@p, @n, @d, 'dynamic', @def::jsonb,
                        (SELECT user_id FROM organization_members WHERE organization_id = 1 AND role = 'owner' ORDER BY user_id LIMIT 1))
                """, conn);
            cmd.Parameters.AddWithValue("p", ProjectId);
            cmd.Parameters.AddWithValue("n", name);
            cmd.Parameters.AddWithValue("d", description);
            cmd.Parameters.AddWithValue("def", definition);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    static async Task CreateDashboard(NpgsqlDataSource db)
    {
        (string Name, string Kind, string Query)[] insights =
        [
            ("Daily visitors", "trends", """{"series":[{"event":"$pageview","metric":"unique_users"}],"filters":[],"deduplicate":false,"chart":"line"}"""),
            ("Purchase funnel", "funnels", """{"steps":["product_viewed","add_to_cart","checkout_started","purchase"],"window_seconds":86400,"filters":[],"sampling":1}"""),
            ("Sign-ups by source", "trends", """{"series":[{"event":"$identify","metric":"unique_users"}],"interval":"week","filters":[],"breakdown":{"scope":"event","property":"utm_source"},"deduplicate":false,"chart":"bar"}"""),
            ("Weekly retention after sign-up", "retention", """{"start_event":"$identify","return_event":"$pageview","period":"week","periods":6,"filters":[]}"""),
            ("Purchases by device", "trends", """{"series":[{"event":"purchase","metric":"total"}],"interval":"week","filters":[],"breakdown":{"scope":"event","property":"$device_type"},"deduplicate":false,"chart":"bar"}"""),
            ("Journeys after the first page", "paths", """{"start_event":"$pageview","depth":4,"window_seconds":3600,"pageview_paths":true,"filters":[]}"""),
            ("Customer segments (RFM)", "rfm", """{"window_days":365,"purchase_event":"purchase","amount_property":"amount","filters":[]}"""),
            ("Weekly visitor lifecycle", "lifecycle", """{"event":"","period":"week","lookback_days":90,"filters":[]}"""),
        ];
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        long? owner;
        await using (var cmd = new NpgsqlCommand("SELECT user_id FROM organization_members WHERE organization_id = 1 AND role = 'owner' ORDER BY user_id LIMIT 1", conn, tx))
            owner = await cmd.ExecuteScalarAsync() as long?;

        var ids = new List<long>();
        foreach (var (name, kind, query) in insights)
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO insights (project_id, name, kind, query, created_by) VALUES (@p, @n, @k, @q::jsonb, @u) RETURNING id", conn, tx);
            cmd.Parameters.AddWithValue("p", ProjectId);
            cmd.Parameters.AddWithValue("n", name);
            cmd.Parameters.AddWithValue("k", kind);
            cmd.Parameters.AddWithValue("q", query);
            cmd.Parameters.AddWithValue("u", (object?)owner ?? DBNull.Value);
            ids.Add((long)(await cmd.ExecuteScalarAsync())!);
        }
        await using (var cmd = new NpgsqlCommand("""
            WITH d AS (
                INSERT INTO dashboards (project_id, name, description, created_by)
                VALUES (@p, 'Demo Shop overview', 'Traffic, conversion and retention of the demo store', @u) RETURNING id
            )
            INSERT INTO dashboard_items (dashboard_id, insight_id, position)
            SELECT d.id, u.id, u.ord FROM d, unnest(@ids) WITH ORDINALITY AS u(id, ord)
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("p", ProjectId);
            cmd.Parameters.AddWithValue("u", (object?)owner ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ids", ids.ToArray());
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }
}
