using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Itachi.Core;
using static Itachi.Control.Kit;

namespace Itachi.Control;

/// <summary>The pages that make a new copy of ITACHI usable: the first steps, the AI it thinks with, and what can run on this PC.</summary>
sealed partial class Window_
{
    static void Web(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    static Button Link(string word, string url) => Do(word, () => { Web(url); return Task.CompletedTask; });
    /// <summary>The written guide that came with this copy.</summary>
    static void Guide(string name) { for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) { var f = Path.Combine(d.FullName, "docs", name); if (File.Exists(f)) { Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { f }, UseShellExecute = false })?.Dispose(); return; } } Say?.Invoke("Інструкції немає поруч із цією копією. Вона знаходиться в папці docs вихідного коду."); }
    static StackPanel Side(params UIElement[] e) { var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; foreach (var x in e) { if (p.Children.Count > 0 && x is FrameworkElement f) f.Margin = new(14, 0, 0, 0); if (x is FrameworkElement m) m.VerticalAlignment = VerticalAlignment.Center; p.Children.Add(x); } return p; }
    static string Gb(double n) => n >= 1e9 ? $"{n / 1e9:0.0} ГБ" : $"{n / 1e6:0} МБ";

    // ------------------------------------------------------------------ first steps

    async Task Start()
    {
        var ai = await Call("ai"); var ready = ai.Bool("ready") == true; var voice = ai.Str("voice") == "gemini";
        Put(Text("Вітаю. Три короткі кроки — і я готовий.", 19, Mist));
        Put(Head("1.  Чим думати"));
        if (ready) Put(Row("Готово", ai.Bool("on") == true ? $"Я думаю за допомогою {ai.GetProperty("providers").EnumerateArray().First(p => p.Str("id") == ai.Str("chosen")).Str("name")}." : "Я думаю на цьому ПК.", Do("Змінити", () => Go("AI"))));
        else Put(Row("Найшвидший спосіб: безкоштовний ключ Gemini", "Увійдіть через акаунт Google, натисніть Create API key, скопіюйте і вставте сюди. Той самий ключ дає природний голос. На безкоштовному тарифі Google може використовувати ваші запити для покращення продуктів.", Link("Отримати безкоштовний ключ", "https://aistudio.google.com/apikey")),
            Row("Вставте ключ", "Натисніть Enter. Він шифрується для вашого облікового запису Windows і не покидає цей ПК, окрім звернень до Google.", Secret("gemini", async () => { Say?.Invoke("Перевіряю ключ."); await Use("gemini"); await Go("Start"); Say?.Invoke("Ключ працює. Спробуйте: натисніть Ctrl+Alt+V і скажіть привіт."); })),
            Row("Або інший спосіб", "ChatGPT, Claude, OpenRouter, Groq або власний сервер.", Do("Вибрати інший ШІ", () => Go("AI"))), Row("Або без інтернету", "Потрібна потужна відеокарта NVIDIA і велике завантаження.", Do("Запускати на цьому ПК", () => Go("Offline"))));
        if (ready && !voice) Put(Row("Природний голос", "Без ключа Gemini я говорю і слухаю засобами цього ПК.", Do("Налаштувати голос", () => Go("Voice"))));
        Put(Head("2.  Про вас")); You_(true);
        Put(Head("3.  Як мене викликати"), Keys("Ctrl+Alt+V", "Поговорити зі мною. Натисніть ще раз, щоб зупинити."), Keys("Ctrl+Alt+Space", "Написати мені. Якщо зайнято — Ctrl+Alt+I."), Keys("Ctrl+Alt+H", "Відкрити або закрити кокпіт."), Keys("Ctrl+Alt+X", "Закрити все і замовкнути."), Keys("Ctrl+Alt+Y  або  N", "Відповісти так чи ні, коли я питаю дозвіл."), Keys("Ctrl+Alt+End", "Екстрена зупинка, доки не введете «продовж»."));
        Put(Row("Викликати на ім'я", "Мікрофон лишається відкритим на цьому ПК і чекає на «Itachi» або «Jarvis».", Switch("Викликати на ім'я", On("voice.wake"), Keep("voice.wake"))), Row("Запускати разом з Windows", null, Switch("Запускати разом з Windows", Startup.On, v => { Startup.Set(v == "true"); Say?.Invoke("Збережено."); return Task.CompletedTask; })));
        Put(Text("Усе тут можна змінити пізніше. Напишіть мені «налаштування», щоб повернутися.", 15, Mist).Gap(t: 24), Do("Готово", () => { Close(); return Task.CompletedTask; }, size: 19).Gap(t: 10, b: 30));
    }
    static FrameworkElement Keys(string key, string what) => Row(key, null, Text(what, 15, Mist));

    void You_(bool brief)
    {
        Put(Row("Як до вас звертатися", "Звернення у відповідях.", Field("Як до вас звертатися", V("address", "сер"), Keep("address"), 160)), Row("Чим ви займаєтеся", "Одне речення, наприклад «фотограф з власною студією». Це допомагає давати кращі відповіді. Надсилається обраному ШІ.", Field("Чим ви займаєтеся", V("about", ""), Keep("about"), 340)), Row("Ваше місто", "Для погоди.", Field("Ваше місто", V("city", ""), Keep("city"), 200)));
        if (brief) return;
        Put(Row("Трохи гумору", "Не частіше разу на день і ніколи про серйозні речі.", Switch("Трохи гумору", V("humour", "true") == "true", Keep("humour"))), Row("Улюблений канал YouTube", "Для команди «увімкни останнє відео з улюбленого каналу».", Field("Улюблений канал", V("youtube.favorite", ""), Keep("youtube.favorite"), 260)));
        Put(Head("Де ваші файли"), Row("Папки для пошуку", "Через крапку з комою. Порожньо — Робочий стіл, Документи, Завантаження та медіа.", Field("Папки для пошуку", V("files.folders", ""), Keep("files.folders"), 340)), Row("Папки записів", "Через крапку з комою. Порожньо — Відео.", Field("Папки записів", V("recordings.folders", ""), Keep("recordings.folders"), 340)));
    }
    Task You() { You_(false); return Task.CompletedTask; }

    // ------------------------------------------------------------------ the AI

    /// <summary>Checks the key, takes the suggested model if none was chosen, and switches this service on.</summary>
    async Task Use(string id)
    {
        var r = await Call("ai.models", new { id }); if (V("cloud.model." + id, "").Length == 0) { var best = r.Str("suggested") ?? throw new InvalidOperationException("Ключ працює, але підходящої моделі не знайдено. Введіть назву моделі вручну."); await Call("settings.set", new { key = "cloud.model." + id, value = best }); }
        await Call("settings.set", new { key = "cloud.provider", value = id }); await Call("settings.set", new { key = "mind.cloud", value = "true" });
    }

    async Task Ai()
    {
        var ai = await Call("ai"); var on = ai.Bool("on") == true; var local = ai.Bool("local") == true; var chosen = ai.Str("chosen");
        Put(Row("Зараз думаю за допомогою", on && local ? "Налаштовані обидва. Якщо перший не відповість, відповість інший." : null, Text(ai.Bool("ready") != true ? "Ще нічого" : on && ai.GetProperty("providers").EnumerateArray().Any(p => p.Str("id") == chosen && p.Bool("ready") == true) && (!local || V("mind.prefer", "local") == "cloud") ? ai.GetProperty("providers").EnumerateArray().First(p => p.Str("id") == chosen).Str("name")! : local ? "Цей ПК" : "Ще нічого", 16, ai.Bool("ready") == true ? Good : Amber)));
        if (local) Put(Row("Питати спочатку", null, Pick("Питати спочатку", [("local", "Цей ПК"), ("cloud", "Онлайн ШІ")], V("mind.prefer", "local"), Keep("mind.prefer"))));
        Put(Row("Використовувати онлайн ШІ", "Ваші запити надсилаються до вибраного нижче сервісу з вашим ключем.", Switch("Використовувати онлайн ШІ", on, async v => { await Keep("mind.cloud")(v); await Go("AI"); })));
        Put(Head("Сервіс"));
        foreach (var p in ai.GetProperty("providers").EnumerateArray())
        {
            var id = p.Str("id")!; var name = p.Str("name")!; var mine = id == chosen; var key = p.Bool("key") == true; var open = _open == id || _open == null && mine;
            Put(Row(name, p.Str("cost"), Side(Text(mine && on && p.Bool("ready") == true ? "Активний" : key ? "Ключ збережено" : "", 16, mine && on ? Good : Mist), Do(open ? "Закрити" : "Налаштувати", async () => { _open = open ? "" : id; await Go("AI"); })), mine ? Ice : null)); if (!open) continue;
            var inside = new StackPanel { Margin = new(28, 0, 0, 14) }; Put(inside); void In(params UIElement[] e) { foreach (var x in e) inside.Children.Add(x); }
            if (id == "custom") In(Row("Адреса", "Для Ollama: http://localhost:11434/v1   Для LM Studio: http://localhost:1234/v1", Field("Адреса", V("cloud.url", ""), Keep("cloud.url"), 320)));
            In(Row(id == "custom" ? "Ключ (якщо потрібен)" : "Ключ", key ? "Ключ збережено. Вставте новий, щоб замінити. Натисніть Enter." : "Вставте і натисніть Enter. Він шифрується для вашого акаунта Windows і більше не показується.", p.Str("keyPage") is { Length: > 0 } page ? Side(Secret(p.Str("id") == "gemini" ? "gemini" : "ai." + id, async () => { Say?.Invoke("Перевіряю ключ."); await Use(id); _open = id; await Go("AI"); Say?.Invoke("Ключ працює, сервіс активовано."); }), Link("Отримати ключ", page)) : Secret("ai." + id, () => Go("AI"))));
            var list = new StackPanel(); In(Row("Модель", "Натисніть «Показати моделі», щоб вибрати з доступних для вашого ключа.", Side(Field("Модель", p.Str("model") ?? "", Keep("cloud.model." + id), 220), Do("Показати моделі", async () => { Say?.Invoke("Отримую список."); var r = await Call("ai.models", new { id }); Say?.Invoke("Ключ працює."); Offer(list, r.GetProperty("models").EnumerateArray().Select(m => (m.ToString(), m.ToString())).ToArray(), p.Str("model"), async v => { await Keep("cloud.model." + id)(v); _open = id; await Go("AI"); Say?.Invoke("Збережено."); }); }))), list);
            var acts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 12, 0, 0) }; if (!mine || !on) acts.Children.Add(Do("Використовувати цей", async () => { Say?.Invoke("Перевіряю."); await Use(id); _open = id; await Go("AI"); Say?.Invoke($"{name} активовано."); }).Gap(r: 26));
            acts.Children.Add(Do("Перевірити", async () => { Say?.Invoke("Ставлю одне тестове питання."); var r = await Call("ai.try", new { id }); Say?.Invoke(r.Bool("tools") == true ? $"{r.Str("model")} відповів за {r.Num("ms") / 1000:0.0} с і вміє користуватися інструментами." : $"{r.Str("model")} відповідає, але не викликав інструмент. Може говорити, але не виконувати дії. Оберіть іншу модель."); }).Gap(r: 26));
            if (key) acts.Children.Add(Do("Видалити ключ", async () => { await Call("secret.set", new { name = id == "gemini" ? "gemini" : "ai." + id, value = "" }); _open = id; await Go("AI"); Say?.Invoke("Видалено."); }, Mist)); In(acts);
        }
        Put(Head("Приватність і ліміти"), Row("Дозволити онлайн ШІ бачити приватні дані", "Вимк.: листи, пам'ять та старі чати приховані. Увімк.: надсилаються сервісу за потреби. Локальний сервер завжди їх бачить.", Switch("Дозволити онлайн ШІ бачити приватні дані", On("cloud.private"), Keep("cloud.private"))), Row("Максимум запитів на день", "Після цього числа я перестану звертатися до онлайн ШІ. Одне питання може потребувати кількох запитів.", Field("Максимум запитів на день", V("cloud.day", "200"), Keep("cloud.day"), 80)));
    }
    string? _open;

    // ------------------------------------------------------------------ what runs on this PC

    async Task Offline()
    {
        var r = await Call("parts"); var gpu = r.TryGetProperty("gpu", out var g) && g.ValueKind == JsonValueKind.Object ? g : default; var gb = gpu.Num("gb") ?? 0;
        Put(Text("Ці компоненти дозволяють мені працювати без інтернету і тримати все на цьому ПК. Кожен із них необов'язковий. Вони завантажуються від видавців і перевіряються перед використанням.", 15, Mist));
        Put(Row("Відеокарта", gb == 0 ? "Карту NVIDIA не знайдено, тому працюватиме лише офлайн-голос. Використовуйте онлайн ШІ." : null, Text(gb == 0 ? "Немає" : $"{gpu.Str("name")}, {gb:0} ГБ", 16, Mist)), Row("Папка", $"{r.Str("folder")}\n{Gb(r.Num("free") ?? 0)} вільно на цьому диску. Вже завантажені файли не переміщуються.", Do("Змінити", async () => { var d = new Microsoft.Win32.OpenFolderDialog { Title = "Куди зберігати великі файли?" }; if (d.ShowDialog(this) != true) return; await Call("parts.folder", new { folder = d.FolderName }); await Go("Offline"); }))); if (r.Bool("runtime") == false) Put(Row("Середовище Microsoft Visual C++", "Офлайн ШІ та розпізнавання мови потребують цього безкоштовного компонента Windows. Голос працює і без нього.", Do("Завантажити з Microsoft", () => { Web("https://aka.ms/vs/17/release/vc_redist.x64.exe"); return Task.CompletedTask; }))); Put(Head("Компоненти"));
        var rows = new Dictionary<string, (StackPanel Right, TextBlock Note)>();
        foreach (var p in r.GetProperty("parts").EnumerateArray()) { var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; var note = Text("", 14.5, Mist); Put(Row(p.Str("name")!, $"{p.Str("what")} {p.Str("needs")}".Trim(), right), note); rows[p.Str("id")!] = (right, note); }
        void Fill(JsonElement now)
        {
            var busy = now.Bool("busy") == true;
            foreach (var p in now.GetProperty("parts").EnumerateArray())
            {
                var id = p.Str("id")!; var (right, note) = rows[id]; var have = p.Bool("installed") == true; var mine = p.Bool("busy") == true; var state = $"{have}{mine}{busy}"; var total = p.Num("total") ?? 0;
                note.Text = mine ? $"{p.Str("doing")}, {Gb(p.Num("got") ?? 0)} з {Gb(total)}" : p.Str("failed") ?? ""; note.Foreground = mine ? Signal : Amber; note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; if ((string?)right.Tag == state) continue; right.Tag = state; right.Children.Clear();
                if (mine) right.Children.Add(Do("Зупинити", async () => await Call("parts.stop"), Mist));
                else if (have) { right.Children.Add(Text("Встановлено", 16, Good)); if (!busy) right.Children.Add(Do("Видалити", async () => { if (_sure != id) { _sure = id; Say?.Invoke("Натисніть «Видалити» ще раз, щоб стерти файли з цього ПК."); return; } _sure = null; Fill(await Call("parts.remove", new { id })); Say?.Invoke("Видалено."); }, Mist).Gap(20)); }
                else if (!busy) right.Children.Add(Do($"Завантажити {Gb(p.Num("left") ?? 0)}", async () => { var need = p.Num("gpuGb") ?? 0; if (gb + .6 < need && _sure != id) { _sure = id; Say?.Invoke($"Потрібна карта на {need:0} ГБ, а {(gb == 0 ? "її не знайдено" : $"у вас {gb:0} ГБ")}. Ймовірно, не працюватиме. Натисніть ще раз для завантаження."); return; } _sure = null; await Call("parts.get", new { id }); Fill(await Call("parts")); }));
            }
        }
        Fill(r); var turn = _turn; var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) }; t.Tick += async (_, _) => { if (turn != _turn || !IsLoaded) { t.Stop(); return; } try { Fill(await Call("parts")); } catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { t.Stop(); } }; t.Start();
        Put(Head("Як використовується ПК"), Row("Використовувати офлайн ШІ", "Вимк. залишає файли на місці.", Switch("Використовувати офлайн ШІ", V("mind.local", "true") == "true", Keep("mind.local"))), Row("Розмір моделі", "Якщо встановлено більше однієї.", Pick("Розмір моделі", [("small", "Мала"), ("medium", "Середня"), ("large", "Велика")], V("mind.size", "large"), Keep("mind.size"))), Row("Власний файл моделі", "Повний шлях до файлу .gguf. Порожньо — використовується вибір вище.", Field("Власний файл моделі", V("mind.path", ""), Keep("mind.path"), 340)));
        Put(Row("Режим роботи", "Еко швидко звільняє відеокарту. Продуктивність тримає модель у пам'яті. Ігри та запис завжди отримують відеокарту назад.", Pick("Режим роботи", [("eco", "Еко"), ("balanced", "Збалансований"), ("performance", "Продуктивність")], V("profile", "balanced"), Keep("profile"))), Row("Звільняти відеокарту через", "Хвилини без використання. Порожньо — за режимом вище.", Field("Звільняти відеокарту через", V("mind.release", ""), Keep("mind.release"), 60)), Row("Ставити офлайн ШІ на паузу під час рендеру", null, Switch("Ставити офлайн ШІ на паузу під час рендеру", On("yield.render"), Keep("yield.render"))));
    }
    string? _sure;

    Task About()
    {
        Put(Row("ITACHI", "Персональний асистент для Windows. Безкоштовний з відкритим кодом під ліцензією MIT.", Text(typeof(Window_).Assembly.GetName().Version!.ToString(3), 16, Mist)), Row("Ваші дані", "Пам'ять, завдання, ключі та журнали. Усе лишається на цьому ПК.", Do("Відкрити папку", () => { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Paths.Data }, UseShellExecute = false })?.Dispose(); return Task.CompletedTask; })), Row("Підключення акаунтів", "Google, GitHub, телефон.", Do("Відкрити інструкцію", () => { Guide("INTEGRATIONS.md"); return Task.CompletedTask; })), Row("Безпека", "Що я можу робити і що покидає цей ПК.", Do("Відкрити інструкцію", () => { Guide("SECURITY.md"); return Task.CompletedTask; })), Row("Ліцензії", "Проєкти інших авторів, на яких я побудований.", Do("Відкрити список", () => { Guide("THIRD_PARTY_LICENSES.md"); return Task.CompletedTask; })));
        Put(Text("Це фанатський проєкт. Він не пов'язаний із творцями жодного аніме, фільму чи гри та не схвалений ними.", 15, Mist).Gap(t: 24)); return Task.CompletedTask;
    }
}
