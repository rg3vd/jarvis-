using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Itachi.Core;
using Itachi.Core.Wire;
using static Itachi.Control.Kit;

namespace Itachi.Control;

public static class SettingsHost
{
    static readonly object Gate = new();
    static Window_? _open;

    public static void Open(string page = "AI")
    {
        lock (Gate)
        {
            if (_open is { } w)
            {
                w.Dispatcher.BeginInvoke(() =>
                {
                    if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                    w.Topmost = true; w.Activate(); w.Topmost = false; w.Focus();
                    _ = w.OpenPage(page);
                });
                return;
            }
            var t = new Thread(() =>
            {
                var win = new Window_(page);
                lock (Gate) _open = win;
                win.Closed += (_, _) => { lock (Gate) _open = null; System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); };
                win.Topmost = true; win.Show(); win.Activate(); win.Topmost = false; win.Focus();
                System.Windows.Threading.Dispatcher.Run();
            }) { IsBackground = true, Name = "settings" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }
}

#if !SPATIAL_HOST
static class Program
{
    [STAThread] static void Main(string[] a) { using var one = new Mutex(true, @"Local\ItachiSettings-" + Peer.Name, out var mine); if (!mine) return; var app = new Application(); app.Run(new Window_(a.FirstOrDefault() ?? "AI")); }
}
#endif

/// <summary>Everything the owner can inspect or change. It runs only while open and holds nothing itself.</summary>
sealed partial class Window_ : Window
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint h, int a, ref int v, int n);
    readonly PipeClient _core = new(); readonly StackPanel _page = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 860, Margin = new(0, 0, 14, 0) }; readonly StackPanel _nav = new(); readonly TextBlock _say = Text("", 15, Mist); readonly ScrollViewer _scroll; string _at = ""; int _turn;
    readonly (string Name, string Label, Func<Task> Draw)[] _pages; Dictionary<string, string> _set = [];

    public Window_(string first)
    {
        Title = "Налаштування ITACHI"; Width = 1160; Height = 800; MinWidth = 860; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = Ground; FontFamily = Anek; UseLayoutRounding = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        _pages = [("Start", "Початок", Start), ("You", "Ви", You), ("AI", "ШІ", Ai), ("Offline", "Офлайн", Offline), ("Voice", "Голос", Voice), ("Connections", "Підключення", Connections), ("Permissions", "Дозволи", Permissions), ("Memory", "Пам'ять", Memory_), ("Day", "День", Day), ("Behaviour", "Поведінка", Behaviour), ("History", "Історія", History), ("Usage", "Використання", Usage), ("About", "Про програму", About)];
        foreach (var (n, label, _) in _pages) { var b = Do(label, () => Go(n), Faint, 18); b.Tag = n; b.Margin = new(0, 0, 0, 7); _nav.Children.Add(b); }
        _scroll = new() { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }; _scroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), Thin);
        var g = new Grid { Margin = new(36, 30, 28, 20) }; g.ColumnDefinitions.Add(new() { Width = new(176) }); g.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); g.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) }); g.RowDefinitions.Add(new() { Height = GridLength.Auto });
        g.Children.Add(_nav); Grid.SetColumn(_scroll, 1); g.Children.Add(_scroll); Grid.SetRow(_say, 1); Grid.SetColumn(_say, 1); _say.Margin = new(0, 12, 0, 0); _say.MinHeight = 24; AutomationProperties.SetLiveSetting(_say, AutomationLiveSetting.Polite); g.Children.Add(_say); Content = g;
        Say = s => Dispatcher.Invoke(() => { _say.Text = s; }); SourceInitialized += (_, _) => { var h = new WindowInteropHelper(this).Handle; int on = 1, ground = 0x110F0D; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref ground, 4); DwmSetWindowAttribute(h, 34, ref ground, 4); };
        Loaded += async (_, _) =>
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try { await _core.Connect(1500); await Go(_pages.Any(p => p.Name == first) ? first : "AI"); return; }
                catch (Exception e) when (e is TimeoutException or IOException) { await Task.Delay(500); }
            }
            _page.Children.Add(Text("ITACHI не запущено. Запустіть його, а потім знову відкрийте це вікно.", 20).Gap(t: 60));
        }; Closed += (_, _) => _core.Dispose();
    }

    public Task OpenPage(string name) => _core.IsConnected ? Go(_pages.Any(p => p.Name == name) ? name : "AI") : Task.CompletedTask;

    async Task Go(string name)
    {
        var n = ++_turn; _at = name; foreach (var b in _nav.Children.OfType<Button>()) ((TextBlock)b.Content).Foreground = (string?)b.Tag == name ? Ice : Faint;
        _set = (await Call("settings")).Deserialize<Dictionary<string, string>>() ?? []; if (n != _turn) return; _page.Children.Clear(); _say.Text = ""; _scroll.ScrollToTop(); await _pages.First(p => p.Name == name).Draw();
    }
    Task<JsonElement> Call(string m, object? a = null) => _core.Call(m, a ?? new { }, 600_000);
    Func<string, Task> Keep(string key) => async v => { await Call("settings.set", new { key, value = v }); _set[key] = v; Say?.Invoke("Збережено."); };
    string V(string k, string d) => _set.GetValueOrDefault(k) is { Length: > 0 } v ? v : d; bool On(string k) => V(k, "false") is "true" or "1" or "on";
    void Put(params UIElement[] e) { foreach (var x in e) _page.Children.Add(x); }
    static string When(JsonElement e, string n) => DateTimeOffset.TryParse(e.Str(n), out var t) ? t.LocalDateTime.Date == DateTime.Today ? t.LocalDateTime.ToString("HH:mm") : t.LocalDateTime.ToString("d MMM, HH:mm", System.Globalization.CultureInfo.GetCultureInfo("uk-UA")) : "ніколи";

    async Task Connections()
    {
        var list = await Call("connectors"); var google = list.EnumerateArray().Any(c => c.Str("id") is "gmail" or "calendar" && c.Str("state") is not "setup");
        foreach (var c in list.EnumerateArray())
        {
            var st = c.Str("state"); var (word, ink) = st switch { "connected" => ("Підключено", Good), "broken" => ("Не працює", Amber), "waiting" => ("Ще не перевірено", Mist), "limited" => ("Обмежено", Mist), "unsupported" => ("Недоступно", Faint), _ => ("Не підключено", Faint) };
            var does = string.Join("; ", c.GetProperty("abilities").EnumerateArray().Select(a => a.Str("what"))); Put(Row(c.Str("name")!, $"{(does.Length > 0 ? char.ToUpper(does[0]) + does[1..] + ". " : "")}{c.Str("detail")}{(c.Str("synced") != null ? $" Остання перевірка: {When(c, "synced")}." : "")}", Text(word, 16, ink)));
        }
        Put(Head("Google"), Text("Створіть десктопний OAuth-клієнт у власному проєкті Google Cloud і вставте його ID та секрет. Це безкоштовно і займає близько десяти хвилин один раз. Значення шифруються для вашого облікового запису Windows і більше не показуються.", 15, Mist), Do("Відкрити інструкцію", () => { Guide("INTEGRATIONS.md"); return Task.CompletedTask; }).Gap(t: 6));
        Put(Row("Client ID", "Натисніть Enter, щоб зберегти.", Secret("google.client")), Row("Client secret", null, Secret("google.secret")), Row("Дозволити чернетки відповідей у Gmail", "Додає дозвіл створювати чернетки. ITACHI не має можливості надсилати листи.", Switch("Дозволити чернетки відповідей у Gmail", On("google.drafts"), Keep("google.drafts"))), Row("Вести таблицю спонсорств", "Одна таблиця, яку створює ITACHI. Він не бачить інших ваших таблиць.", Switch("Вести таблицю спонсорств", On("sheets.sponsorships"), Keep("sheets.sponsorships"))));
        Put(Do("Увійти в Google", async () => { Say?.Invoke("Завершіть вхід у браузері."); await Call("google.signin"); await Go("Connections"); }).Gap(t: 14), Do("Вийти та відкликати доступ", async () => { await Call("google.signout"); await Go("Connections"); }, Mist).Gap(t: 4));
        Put(Head("GitHub"), Row("Токен GitHub", "Достатньо fine-grained токена лише для читання.", Secret("github")));
        var code = new StackPanel(); Put(Head("Телефон"), Text("Сторінка для телефону працює на вашому безкоштовному акаунті Cloudflare, який зберігає лише зашифрований текст. Кроки є в інструкції.", 15, Mist), Row("Адреса вашого вузла", "Введіть її, щоб створити нові ключі та код прив'язки. Раніше прив'язаний телефон перестане працювати.", Field("Адреса вашого вузла", V("phone.url", ""), async u => { if (u.Length == 0) { await Call("phone.unpair"); await Go("Connections"); return; } var r = await Call("phone.pair", new { url = u }); ShowPairing(code, r); }, 340)), code);
        Put(Do("Перевірити все зараз", async () => { Say?.Invoke("Перевіряю."); await Call("connectors.sync"); await Go("Connections"); }).Gap(t: 22));
        Put(Head("Інші асистенти на цьому ПК"), Row("Дозволити їм використовувати ITACHI", "Claude Desktop або Claude Code зможуть читати ваш план і пам'ять та додавати завдання. Більше нічого. Прочитане надсилається їхньому провайдеру. Кроки є в інструкції.", Switch("Дозволити іншим асистентам використовувати ITACHI", On("mcp"), Keep("mcp"))));
        var chats = await Call("chats"); Put(Head("Попередні розмови"), Text(chats.GetArrayLength() == 0 ? "Нічого не імпортовано. Використовуйте файл експорту з ChatGPT, Claude або Google Takeout." : string.Join("   ", chats.EnumerateArray().Select(c => $"{c.Str("source")}: {c.Num("conversations")}")), 15, Mist), Do("Імпортувати файл експорту", async () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Експорти|*.zip;*.json" }; if (d.ShowDialog(this) != true) return; var r = await Call("chats.import", new { file = d.FileName }); await Go("Connections"); Say?.Invoke($"Додано: {r.Num("added")}, оновлено: {r.Num("updated")}."); }).Gap(t: 8));
    }
    /// <summary>The code is the key. It is drawn here, on this screen, and kept nowhere else.</summary>
    static void ShowPairing(StackPanel at, JsonElement r)
    {
        using var g = new QRCoder.QRCodeGenerator(); using var d = g.CreateQrCode(r.Str("link")!, QRCoder.QRCodeGenerator.ECCLevel.M); var png = new QRCoder.PngByteQRCode(d).GetGraphic(8); var i = new System.Windows.Media.Imaging.BitmapImage(); i.BeginInit(); i.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; i.StreamSource = new MemoryStream(png); i.EndInit();
        FrameworkElement Copy(string n, string v) => Row(n, v, Do("Копіювати", () => { Clipboard.SetText(v); Say?.Invoke("Скопійовано."); return Task.CompletedTask; })); at.Children.Clear(); at.Children.Add(Text("Задайте ці два значення на вузлі, а потім відскануйте код телефоном. Не дозволяйте нікому іншому його фотографувати.", 15, Mist).Gap(t: 12)); at.Children.Add(Copy("PC_HASH", r.Str("pcHash")!)); at.Children.Add(Copy("PHONE_HASH", r.Str("phoneHash")!)); at.Children.Add(new Image { Source = i, Width = 230, Height = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 18, 0, 0) });
    }
    FrameworkElement Secret(string n, Func<Task>? then = null) => Field(n, "", async v => { await Call("secret.set", new { name = n, value = v }); Say?.Invoke("Збережено та зашифровано."); if (then != null) await then(); }, 260, true);

    async Task Permissions()
    {
        Put(Row("Скільки я можу робити самостійно", "Спостерігач лише пропонує і не діє. Збалансований робить те, що можна скасувати, і питає про решту. Автономний також клікає і вводить текст у дозволених програмах.", Pick("Автономність", [("observer", "Спостерігач"), ("balanced", "Збалансований"), ("autonomous", "Автономний")], V("autonomy", "balanced"), Keep("autonomy"))));
        var caps = await Call("capabilities"); var grants = (await Call("grants")).EnumerateArray().ToList();
        foreach (var (risk, head, about) in new[] { ("reversible", "Можна скасувати", ""), ("consequential", "Змінює щось ззовні", ""), ("irreversible", "Не можна скасувати", "Ці дії завжди запитують дозвіл, незалежно від налаштувань вище.") })
        {
            Put(Head(head)); if (about.Length > 0) Put(Text(about, 15, Mist)); foreach (var c in caps.EnumerateArray().Where(c => c.Str("risk") == risk && c.Bool("ownerOnly") != true))
            {
                var id = c.Str("id")!; var g = grants.FirstOrDefault(x => x.Str("capability") == id && x.Str("scope") == "*"); var now = g.ValueKind == JsonValueKind.Object ? g.Str("mode")! : "ask"; var what = c.Str("what")!; (string, string)[] of = risk == "irreversible" ? [("ask", "Питати"), ("never", "Ніколи")] : [("ask", "Звичайно"), ("always", "Завжди"), ("never", "Ніколи")];
                Put(Row(char.ToUpper(what[0]) + what[1..], null, Pick(what, of, now, async v => { await Call("grants.set", new { capability = id, mode = v }); Say?.Invoke("Збережено."); })));
            }
        }
        var narrow = grants.Where(g => g.Str("scope") != "*").ToList(); if (narrow.Count > 0) { Put(Head("Дозволено для однієї програми або сайту")); foreach (var g in narrow) Put(Row($"{g.Str("capability")}, {g.Str("scope")}", g.Str("mode"), Do("Прибрати", async () => { await Call("grants.set", new { capability = g.Str("capability"), scope = g.Str("scope"), mode = "ask" }); await Go("Permissions"); }, Mist))); }
    }

    async Task Memory_()
    {
        var found = new StackPanel(); async Task Find(string q)
        {
            var r = await Call("memory", new { query = q }); found.Children.Clear(); if (r.GetArrayLength() == 0) found.Children.Add(Text(q.Length == 0 ? "У пам'яті ще нічого немає. Скажіть ITACHI «запам'ятай, що…»." : "Нічого не знайдено.", 17, Mist).Gap(t: 24)); string last = "";
            foreach (var f in r.EnumerateArray())
            {
                if (f.Str("entity") != last) { last = f.Str("entity")!; found.Children.Add(Head(char.ToUpper(last[0]) + last[1..])); } var id = f.Str("id")!; var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(Field(f.Str("key")!, f.Str("value")!, async v => { await Call("memory.correct", new { id, value = v }); await Find(q); }, 340)); row.Children.Add(Do("Забути", async () => { await Call("memory.forget", new { id }); await Find(q); }, Mist).Gap(18));
                found.Children.Add(Row(f.Str("key")!, $"{char.ToUpper(f.Str("certainty")![0])}{f.Str("certainty")![1..]}. {(f.Str("source") is "you told me" or "owner" ? "Ви сказали" : "З: " + f.Str("source"))}, {When(f, "updated")}", row));
            }
        }
        var box = (TextBox)Field("Пошук у пам'яті", "", Find, 420); box.TextAlignment = TextAlignment.Left; box.HorizontalAlignment = HorizontalAlignment.Left; Put(Text("Шукайте в тому, що я пам'ятаю, змінюйте або видаляйте. Натисніть Enter.", 15, Mist), box, found); await Find("");
    }

    async Task Voice()
    {
        var sound = await Call("audio"); var ai = await Call("ai"); var gemini = ai.Str("voice") == "gemini"; (string, string)[] Of(string n) => [("", "За вибором Windows"), .. sound.GetProperty(n).EnumerateArray().Select(d => (d.Str("id")!, d.Str("name")!))];
        FrameworkElement Device(string title, string list, string key) { var at = new StackPanel(); var all = Of(list); var now = V(key, ""); return Stack(Row(title, null, Side(Text(all.FirstOrDefault(d => d.Item1 == now) is { Item2: { } w } ? w : "Не підключено", 16, Mist), Do("Змінити", () => { Offer(at, all, now, async v => { await Keep(key)(v); await Go("Voice"); Say?.Invoke("Збережено. Застосується наступного разу, коли заговорите зі мною."); }); return Task.CompletedTask; }))), at); }
        var s = await Call("status"); if (s.TryGetProperty("voice", out var v) && v.ValueKind == JsonValueKind.Object) Put(Row("Зараз говорю через", v.Str("fallback") ?? "Це те, що реально використовується зараз.", Text(v.Str("provider") == "gemini-live" ? "Gemini Live" : "Цей ПК", 16, Good)));
        if (!gemini) Put(Row("Ключ Gemini", "Дає мені природний голос. Безкоштовно в межах лімітів Google. Вставте і натисніть Enter.", Side(Secret("gemini", () => Go("Voice")), Link("Отримати ключ", "https://aistudio.google.com/apikey"))));
        Put(Device("Мікрофон", "microphones", "voice.microphone"), Device("Динаміки", "speakers", "voice.speakers"), Row("Я використовую навушники", "Тоді ви завжди можете перебити мене голосом.", Switch("Я використовую навушники", On("voice.headphones"), Keep("voice.headphones"))));
        Put(Row("Голосовий сервіс", "Gemini дає природний голос і потребує ключа. Без нього або офлайн я використовую можливості цього ПК.", Pick("Голосовий сервіс", [("gemini", "Спочатку Gemini"), ("local", "Лише цей ПК")], V("voice.provider", "gemini"), Keep("voice.provider"))), Row("Слово активації", "Слухає «Itachi» або «Jarvis» на цьому ПК. Мікрофон лишається відкритим, поки це увімкнено.", Switch("Слово активації", On("voice.wake"), Keep("voice.wake"))), Row("Озвучувати відповіді вголос", null, Pick("Озвучувати відповіді вголос", [("false", "Так"), ("true", "Ні")], On("voice.silent") ? "true" : "false", Keep("voice.silent"))));
        Put(Row("Англійський голос на цьому ПК", "Потрібен офлайн-голос.", Pick("Англійський голос", [("26", "George"), ("27", "Lewis"), ("24", "Daniel"), ("16", "Michael"), ("21", "Emma"), ("3", "Heart")], V("voice.local.en", "26"), Keep("voice.local.en"))), Row("Голос гінді на цьому ПК", null, Pick("Голос гінді", [("33", "Omega"), ("34", "Psi"), ("31", "Alpha"), ("32", "Beta")], V("voice.local.hi", "33"), Keep("voice.local.hi"))), Row("Голос Gemini", "Назва одного з готових голосів Google.", Field("Голос Gemini", V("voice.gemini", "Charon"), Keep("voice.gemini"), 160)));
        Put(Row("Швидкість голосу на цьому ПК", "1 — звичайна.", Field("Швидкість", V("voice.speed", "1"), Keep("voice.speed"), 60)), Row("Пауза після вашої фрази", "Секунди тиші, які завершують ваш хід. Збільште, якщо я перебиваю.", Field("Пауза", V("voice.pause", "0.55"), Keep("voice.pause"), 60)), Row("Продовжувати слухати після відповіді", "Секунди.", Field("Продовжувати слухати", V("voice.followup", "8"), Keep("voice.followup"), 60)), Row("Слова, які я маю знати", "Імена, які я часто не розчуваю, через кому.", Field("Слова, які я маю знати", V("voice.words", ""), Keep("voice.words"), 340)), Row("Вимова", "Слово=як звучить, через кому.", Field("Вимова", V("voice.say", ""), Keep("voice.say"), 340)), Head("Звук"), Row("Голос", "від 0 до 1", Field("Гучність голосу", V("volume.voice", "0.9"), Keep("volume.voice"), 80)), Row("Інтерфейс", null, Field("Гучність інтерфейсу", V("volume.interface", "0.7"), Keep("volume.interface"), 80)), Row("Запуск", null, Field("Гучність запуску", V("volume.startup", "0.8"), Keep("volume.startup"), 80)), Row("Вимкнути весь звук", null, Switch("Вимкнути весь звук", On("mute"), Keep("mute"))));
    }

    Task Day()
    {
        Put(Row("Вдома з", "Починається особистий час.", Field("Вдома з", V("routine.home", "13:00"), Keep("routine.home"), 90)), Row("Робота починається", "У цей час приходить брифінг, а за десять хвилин до того — нагадування.", Field("Робота починається", V("routine.start", "15:00"), Keep("routine.start"), 90)), Row("Робота закінчується", "Після цього часу нічого не планується.", Field("Робота закінчується", V("routine.end", "21:00"), Keep("routine.end"), 90)), Row("Публікувати кожні", "Днів між відео.", Field("Публікувати кожні", V("cadence.days", "3"), Keep("cadence.days"), 60)), Row("Теми для ідей", "Через кому.", Field("Теми", V("creator.topics", ""), Keep("creator.topics"), 340)));
        Put(Head("Дисципліна"), Row("Коли розваги заходять на робочий час", "М'яка нагадує один раз. Контекстна говорить лише за ризику дедлайну. Сувора може також ставити на паузу і згортати вказані програми.", Pick("Дисципліна", [("disabled", "Вимк."), ("gentle", "М'яка"), ("contextual", "Контекстна"), ("enforced", "Сувора")], V("discipline", "gentle"), Keep("discipline"))), Row("Програми, які можна ставити на паузу", "Використовується лише у Суворій. Нічого ніколи не закривається.", Field("Програми, які можна ставити на паузу", V("discipline.apps", ""), Keep("discipline.apps"), 340))); return Task.CompletedTask;
    }

    async Task Behaviour()
    {
        Put(Row("Послідовність запуску", null, Pick("Послідовність запуску", [("full", "Повна"), ("off", "Вимк.")], V("startup.sequence", "full"), Keep("startup.sequence"))), Row("Око під час глибоких роздумів", "Шарінган — червоний. Оригінал — власний дизайн ITACHI, золотий.", Pick("Око під час глибоких роздумів", [("sharingan", "Шарінган"), ("original", "Оригінал")], V("eye", "sharingan"), Keep("eye"))), Row("Менше руху", "Замінює рух плавною появою. Налаштування Windows також враховуються.", Switch("Менше руху", On("motion.reduced"), Keep("motion.reduced"))), Row("Запускати разом з Windows", null, Switch("Запускати разом з Windows", Startup.On, v => { Startup.Set(v == "true"); Say?.Invoke("Збережено."); return Task.CompletedTask; })));
        var list = await Call("workflows"); Put(Head("Ваші фрази")); if (list.GetArrayLength() == 0) Put(Text("Поки немає. Спробуйте: «коли я скажу час зйомки, відкрий OBS, потім не турбувати».", 17, Mist).Gap(t: 12));
        foreach (var w in list.EnumerateArray()) { var n = w.Str("name")!; Put(Row(n, string.Join(", потім ", w.GetProperty("steps").EnumerateArray().Select(x => x.ToString())), Do("Забути", async () => { await Call("workflows.forget", new { name = n }); await Go("Behaviour"); }))); }
    }

    async Task History()
    {
        var s = await Call("status"); Put(Text(s.Bool("historyIntact") == true ? "Кожна дія записана тут, і журнал не змінювався." : "Цей журнал був змінений поза ITACHI.", 15, s.Bool("historyIntact") == true ? Mist : Amber)); var h = await Call("history", new { limit = 80 }); if (h.GetArrayLength() == 0) Put(Text("Дій ще не було.", 17, Mist).Gap(t: 24));
        foreach (var e in h.EnumerateArray().GroupBy(e => e.Str("action")).Select(g => g.OrderByDescending(x => x.Num("seq")).First())) { var ph = e.Str("phase")!; Put(Row(e.Str("objective") is { Length: > 0 } o ? o : e.Str("capability")!, $"{When(e, "at")}, запитав: {(e.Str("origin") switch { "owner" => "ви", "model" => "модель", "system" => "ITACHI", var x => x })}", Text(ph == "done-unverified" ? "Не підтверджено" : ph == "verified" ? "Підтверджено" : ph == "denied" ? "Відхилено" : ph == "failed" ? "Помилка" : ph == "stopped" ? "Зупинено" : ph == "planned" ? "Заплановано" : char.ToUpper(ph[0]) + ph[1..], 16, ph is "verified" ? Good : ph is "denied" or "failed" or "stopped" ? Amber : Mist))); }
    }

    async Task Usage()
    {
        Put(Text("Що було надіслано цього місяця. Я не бачу тарифів сервісу — їх можна перевірити на його сторінці. Денний ліміт задається в розділі ШІ.", 15, Mist)); var u = await Call("usage"); if (u.GetArrayLength() == 0) Put(Text("Цього місяця ще нічого не використовувалося.", 17, Mist).Gap(t: 24));
        foreach (var x in u.EnumerateArray()) Put(Row(x.Str("provider")!, $"{x.Num("requests"):N0} запитів{(x.Num("unitsIn") > 0 ? $", {x.Num("unitsIn"):N0} вх. і {x.Num("unitsOut"):N0} вих." : "")}", Text(x.Str("provider") == "local" ? "На цьому ПК" : "Онлайн", 16, Mist)));
        var s = await Call("status"); Put(Head("Зараз"), Row("Пам'ять ядра", null, Text($"{s.Num("memoryMb"):0} МБ", 16, Mist)), Row("Локальна модель", s.GetProperty("localModel").Str("suspended") is { } w ? $"Призупинено, бо {w}." : null, Text(s.GetProperty("localModel").Bool("running") == true ? "Завантажена" : "Спить", 16, Mist)));
    }
}

/// <summary>A shortcut in the owner's own Startup folder: visible in Task Manager, removable by hand.</summary>
static class Startup
{
    static string Link => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "ITACHI.lnk");
    public static bool On => File.Exists(Link);
    public static void Set(bool on)
    {
        if (!on) { File.Delete(Link); return; }
        dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!; var l = sh.CreateShortcut(Link); var look = Path.Combine(AppContext.BaseDirectory, "ItachiSpatial.exe"); if (!File.Exists(look)) look = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "v2", "ItachiSpatial.exe")); var now = File.Exists(look);
        l.TargetPath = now ? look : Path.Combine(AppContext.BaseDirectory, "Itachi.exe"); if (now) l.Arguments = "--quiet-start --rest"; l.WorkingDirectory = Path.GetDirectoryName((string)l.TargetPath); l.Save(); // at sign-in only the small eye appears, never the whole cockpit
    }
}
