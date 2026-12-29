using static TrueBIM.App.Modules.Acoustics.Spectrum;
namespace TrueBIM.App.Modules.Acoustics;

public enum Verdict { Pass, Review, Exceeded }

public sealed class Assessment
{
    public PathCase Pair { get; set; } = new();
    public string Name { get; set; } = "";
    public string Receiver { get; set; } = "";
    public List<string> Details { get; } = new();
    public List<string> Gaps { get; } = new();
    public List<string> Failures { get; } = new();
    public List<string> Advice { get; } = new();
    public string JournalNote { get; internal set; } = "";
    public double? Rw { get; set; }
    public double? Ln { get; set; }
    public double? AirA { get; set; }
    public double? Total { get; set; }
    public double? Limit { get; set; }
    public double? Wm { get; set; }
    public double? Margin { get; set; }
    public int? Critical { get; set; }
    public double[]? Pressure { get; set; }
    public double[]? Limits { get; set; }
    public double[]? Isolation { get; set; }
    public double[]? DirectIsolation { get; set; }
    internal double[]? Transmitted { get; set; }
    internal List<double[]> Local { get; } = new();
    internal List<double> Bounds { get; } = new();
    internal bool CompleteInput { get; set; }
    public Verdict Verdict => Failures.Count > 0 ? Verdict.Exceeded : Gaps.Count > 0 ? Verdict.Review : Verdict.Pass;
    public string Status => Verdict switch
    {
        Verdict.Pass => "Соответствует",
        Verdict.Exceeded when Gaps.Count > 0 => "Расчётное превышение*",
        Verdict.Exceeded => "Превышение",
        _ => "Уточнить данные"
    };
    public string Summary => string.Join(" · ", Failures.Concat(Gaps).Distinct().Take(2));
    public IEnumerable<string> Lines()
    {
        yield return Name + " → " + Receiver;
        yield return $"{Pair.Kind} · {Pair.Key} · {Status}";
        foreach (var x in Failures.Distinct()) yield return "Превышение · " + x;
        foreach (var x in Gaps.Distinct()) yield return "Уточнить · " + x;
        if (JournalNote.Length > 0) yield return JournalNote;
        foreach (var x in Details) yield return x;
        foreach (var x in Advice.Distinct()) yield return "Подбор · " + x;
        yield return Verdict == Verdict.Pass ? "Критерии выбранного сценария выполнены. Ограничения на размещение проверяют отдельно."
            : "До устранения замечаний вывод о допустимости смежности не выдаётся.";
    }
}

public static class AssessmentEngine
{
    public static List<Assessment> Run(Study s, IEnumerable<PathCase> pairs, Action<string>? progress = null)
    {
        s.Library.Validate();
        var rooms = s.Rooms.ToDictionary(r => r.Key);
        var sources = s.Sources.Where(x => x.On).ToLookup(x => x.Zone);
        var inserts = s.Inserts.ToLookup(x => x.Pair);
        var list = new List<Assessment>();
        var keys = new HashSet<string>(s.Pairs.Select(x => x.Key));
        var orphan = sources.FirstOrDefault(g => !rooms.ContainsKey(g.Key))?.First();
        if (orphan != null)
            throw new FormatException($"У включённого источника «{orphan.Name}» {orphan.Id} нет помещения. Выберите его в «Источниках» или снимите «Вкл.».");
        if (inserts.Any(g => !keys.Contains(g.Key)))
            throw new FormatException("В «Заполнениях» есть проём без существующего ключа пары.");
        var issues = new PairIssues(s.ModelIssues);
        foreach (var p in pairs)
        {
            progress?.Invoke($"Расчёт {list.Count + 1} · {p.From} → {p.To}");
            var result = new Assessment { Pair = p, Name = p.From, Receiver = p.To };
            list.Add(result);
            if (!rooms.TryGetValue(p.From, out var a) || !rooms.TryGetValue(p.To, out var b) || a == b)
            { result.Gaps.Add("Нужны два разных помещения из списка."); continue; }
            result.Name = a.Label;
            result.Receiver = b.Label;
            issues.Apply(result, inserts[p.Key], sources[p.From].Concat(sources[p.To]));
            try { Evaluate(s.Library, a, b, p, inserts[p.Key], sources[p.From], sources[p.To], result); }
            catch (FormatException ex) { result.Gaps.Add(ex.Message); }
        }
        foreach (var group in list.GroupBy(x => x.Pair.To))
        {
            progress?.Invoke("Суммарные уровни · " + group.Key);
            var incoming = group.Where(x => sources.Contains(x.Pair.From)).ToArray();
            var incomplete = incoming.Where(x => !x.CompleteInput || x.Transmitted == null || x.Gaps.Count > 0).ToArray();
            foreach (var r in group.Where(x => x.CompleteInput))
            {
                if (incomplete.Any(x => x != r)) r.Gaps.Add("В смежных помещениях есть неуточнённые источники или пути.");
                var p = r.Pair;
                if (incoming.Any(x => x != r && (x.Pair.ReceiverB != p.ReceiverB || x.Pair.ReceiverDistance != p.ReceiverDistance ||
                    x.Pair.Duct != p.Duct || x.Pair.Structural != p.Structural || x.Pair.Other != p.Other || x.Pair.Criterion != p.Criterion)))
                    r.Gaps.Add("Для общего приёмника различаются условия. Уточните точку, критерий и суммарные фон, каналы и структурный шум.");
                try { Finish(s.Library, r, incoming); }
                catch (FormatException ex) { r.Gaps.Add(ex.Message); }
            }
        }
        return list;
    }

    private static void Evaluate(Library lib, Zone a, Zone b, PathCase p, IEnumerable<Part> openings,
        IEnumerable<Emitter> emitters, IEnumerable<Emitter> local, Assessment r)
    {
        void Gap(string value) { if (!string.IsNullOrWhiteSpace(value)) r.Gaps.Add(value); }
        void Add(string value) => r.Details.Add(value);
        void Check(string title, double? x, double? max)
        {
            if (max.HasValue && x > max + 1e-8) r.Failures.Add($"{title} · {F(x)} > {F(max)}");
        }
        if (!p.Verified || string.IsNullOrWhiteSpace(p.Basis)) Gap("Проверьте геометрию, режимы, пути, фон и критерии. Запишите основание.");
        if (!p.Verified) { Gap(p.Warning); Gap(a.Info); Gap(b.Info); }
        if (!(p.Area > 0 && a.Volume > 0 && b.Volume > 0)) throw new FormatException("Нужны S и оба объёма больше нуля.");
        Add($"V₁ = {F(a.Volume)} м³ · V₂ = {F(b.Volume)} м³ · S = {F(p.Area)} м² · h = {F(p.Thickness)} мм");
        Add(string.Join(" · ", new[] { p.Element, p.Material, p.Layers }.Where(x => !string.IsNullOrWhiteSpace(x))));
        if (p.Warning.Length > 0) Add("Проверка модели · " + p.Warning);
        Add("Основание · " + p.Basis);
        var c = lib.Criteria.FirstOrDefault(x => x.Name == p.Criterion);
        if (c == null || string.IsNullOrWhiteSpace(c.Basis)) Gap("Выберите критерий с нормативным основанием.");
        else Add($"Критерий · {c.Name} · {c.Basis} · LA ≤ {F(c.Equivalent)} · максимум ≤ {F(c.Peak)} дБА · Rw ≥ {F(c.MinRw)} · Lnw ≤ {F(c.MaxLn)} · Wm ≤ {F(c.MaxWm)} дБ");
        r.Limit = c?.Equivalent;
        if (c?.Equivalent == null || string.IsNullOrWhiteSpace(c.Limits)) Gap("Нет пределов LA или по октавам.");
        else r.Limits = Read(c!.Limits, 8, "Пределы");
        if (c?.Peak != null && p.Maximum == null) Gap("Нужен суммарный максимум при пуске.");
        if (p.Maximum != null) Add("Суммарный максимум по исходным данным · " + F(p.Maximum) + " дБА");
        Check("Максимум, дБА", p.Maximum, c?.Peak);

        var leaves = new Dictionary<(string, double), double[]>();
        double[] Leaf(string key, double mm)
        {
            if (!leaves.TryGetValue((key, mm), out var values)) leaves[(key, mm)] = values = ReadLeaf(key, mm);
            return values;
        }
        double[] ReadLeaf(string key, double mm)
        {
            var m = lib.Materials.FirstOrDefault(x => x.Name == key) ?? throw new FormatException($"Укажите конструкцию или протокол «{key}».");
            if (m.Analogue || string.IsNullOrWhiteSpace(m.Reference)) Gap("Аналог или нет протокола · " + key);
            Add($"Конструкция · {key}" + (mm > 0 ? $" {F(mm)} мм" : "") + " · " + m.Reference);
            if (!string.IsNullOrWhiteSpace(m.Spectrum)) return Read(m.Spectrum, 16, key, -30, 180);
            if (m.Density == null || m.K == null) throw new FormatException("Нет 16 значений R или плотности и K · " + key);
            Add($"СП 275, п. 9.1 · m = ρh = {F(m.Density * mm / 1000)} кг/м² · K = {F(m.K)} · RB = 20 lg (mK) − 12");
            return Solid(mm, m.Density.Value, m.K.Value);
        }
        var mat = lib.Materials.FirstOrDefault(x => x.Name == p.Material);
        double[]? direct = null;
        if (p.NoImpact && !string.IsNullOrEmpty(p.Impact)) Gap("Исключён ударный шум, но задан спектр Ln.");
        if (!p.NoImpact || c?.MaxLn != null)
        {
            string ln = string.IsNullOrWhiteSpace(p.Impact) ? mat?.Impact ?? "" : p.Impact;
            if (ln.Length > 0)
            {
                var lv = Read(ln, 16, "Ln");
                var ix = Rate(lv, true);
                r.Ln = ix.Index;
                Add($"Ln · {Row(lv)}. СП 51 п. 9.5 · Lnw = {ix.Index} дБ · сумма отклонений вверх {F(ix.Sum)} дБ");
                if (string.IsNullOrWhiteSpace(p.Impact) && mat?.Analogue == true) Gap("Ударный шум по аналогу.");
            }
            else
            {
                if (p.Kind == "Перекрытие" && mat?.Density >= 1800 && mat.K == 1)
                    r.Ln = BareImpact(p.Thickness * mat.Density.Value / 1000);
                if (r.Ln.HasValue) Add("СП 275 табл. 19 · оценка голой плиты Lnw₀ = " + F(r.Ln) + " дБ без покрытия и поправок.");
                Gap("Нужен спектр Ln конструкции или обоснование неприменимости.");
            }
            if (c?.MaxLn == null) Gap("Предел Lnw для выбранной пары.");
            Check("Ударный шум, дБ", r.Ln, c?.MaxLn);
        }
        else Add("Ударный шум исключён пользователем. См. основание.");
        if (!p.NoVibration || !string.IsNullOrWhiteSpace(p.Wm) || !string.IsNullOrWhiteSpace(p.Speed))
        {
            if (!string.IsNullOrWhiteSpace(p.Wm))
            {
                var xyz = Read(p.Wm, 3, "aWm по XYZ, мм/с²", 0.0000001, 1e6);
                r.Wm = 20 * Math.Log10(xyz.Max() / .001);
                Add($"aWm XYZ, мм/с² · {Row(xyz)}. Максимум 20 lg (a/0,001) = {F(r.Wm)} дБ");
                Check("Вибрация Wm, дБ", r.Wm, c?.MaxWm);
            }
            else if (!string.IsNullOrWhiteSpace(p.Speed))
            {
                double d = p.VibrationLoss ?? 0;
                double v = Read(p.Speed, 3, "Виброскорость XYZ", .0000001, 1e6).Max();
                r.Wm = 20 * Math.Log10(v / .028 / .001) - d;
                Add($"Оценка сверху Wm ≤ {F(r.Wm)} дБ · v = {F(v)} мм/с · снижение {F(d)} дБ. ГОСТ 31191.2, приложение А, 1–80 Гц, aWm ≤ v/0,028.");
                Gap("Верхняя граница Wm не является фактическим уровнем. Проверьте передачу на рабочее место.");
                if (r.Wm > c?.MaxWm) r.Advice.Add("Для верхней оценки дополнительно снизить вибрацию на " + F(r.Wm - c.MaxWm) + " дБ.");
            }
            else Gap("Нужны aWm по XYZ или виброскорость с ослаблением по пути до пола.");
            if (c?.MaxWm == null) Gap("Предел вибрации Wm.");
            if (c?.MaxWm != null) Add($"Достаточная суммарная виброскорость по каждой оси ≤ {(.028 * .001 * Math.Pow(10, c.MaxWm.Value / 20)):0.0000} мм/с при применимости Wm.");
        }
        else Add("Вибрация исключена пользователем. См. основание.");
        if (r.Wm > c?.MaxWm) r.Advice.Add("Проверить опоры, фундамент, подвесы и гибкие вставки оборудования.");
        if (r.Ln > c?.MaxLn)
        {
            var floor = Floating(r.Ln!.Value);
            if (floor != null && string.IsNullOrWhiteSpace(p.Impact) && string.IsNullOrWhiteSpace(mat?.Impact))
                r.Advice.Add($"СП 275, табл. 18, строка 3 · стяжка 60 кг/м² на упругом слое при f₀ = 80 Гц. Оценка Lnw = {floor} дБ. Уточнить динамический модуль и толщину.");
        }

        try
        {
            var list = new List<(double, double[])>();
            foreach (var o in openings)
            {
                Add($"Заполнение · {o.Id} · {o.Kind} · {F(o.Area)} м² · {o.Notes}");
                list.Add((o.Area, Leaf(o.Material, 0)));
            }
            direct = Composite(p.Area, Leaf(p.Material, p.Thickness), list);
            var rate = Rate(direct);
            r.DirectIsolation = Octaves(direct);
            r.Rw = rate.Index;
            Add("R прямого пути 100–3150 Гц · " + Row(direct));
            Add($"СП 51 п. 9.4 · Rw = 52 + ({rate.Shift}) = {r.Rw} дБ. Σ отклонений {F(rate.Sum)} ≤ 32, на шаг выше {F(rate.Next)} дБ.");
            if (r.Rw < c?.MinRw) r.Failures.Add($"Rw · {F(r.Rw)} < {F(c.MinRw)} дБ");
        }
        catch (FormatException ex) { Gap(ex.Message); }
        if (!string.IsNullOrWhiteSpace(p.EffectiveR))
        {
            r.Isolation = Read(p.EffectiveR, 8, "R′", -30, 180);
            Add("Введён итоговый R′ со всеми примыканиями и заполнениями. Дополнительные пути R не складываются повторно.");
        }
        else if (direct != null)
        {
            var t = direct;
            if (!string.IsNullOrWhiteSpace(p.Junctions))
            {
                t = WithPaths(t, p.Area, p.Junctions, Leaf);
                var lines = p.Junctions.Split(new[] { '\n', ';' }, StringSplitOptions.RemoveEmptyEntries);
                Add($"ГОСТ Р ЕН 12354-1, п. 4.2.2, прим. 1 · в первом приближении Tₛ,нат / Tₛ,лаб = 1, поправка 0 дБ. Путей {lines.Length}. Расчёт R′ в третьоктавных полосах даёт индекс {Rate(t).Index} дБ.");
                Add("Длина стыка, м / K, дБ / элемент i / мм / элемент j / мм");
                foreach (var g in lines.GroupBy(x => x.Trim())) Add($"{g.Count()} × {g.Key.Replace("/", " / ")}");
            }
            r.Isolation = Octaves(t);
            Gap("63, 4000, 8000 Гц по крайним полосам. Для проверки введите итоговый R′.");
            if (!string.IsNullOrWhiteSpace(p.FlankR))
            {
                var extra = Read(p.FlankR, 8, "Дополнительный обходной R");
                r.Isolation = Eight(i => -Sum(new[] { -r.Isolation[i], -extra[i] }));
                Add("Дополнительный независимый обходной R · " + Row(extra));
            }
            else if (string.IsNullOrWhiteSpace(p.Junctions)) Gap("Не оценены обходные пути.");
        }
        if (r.Isolation == null) Gap("Нет данных для передачи через ограждение.");
        else Add("R′ по октавам, дБ · " + Row(r.Isolation));
        var b1 = RoomB(p.SourceB, a.Volume, true);
        var b2 = RoomB(p.ReceiverB, b.Volume, false);
        if (a.Volume > 200 || b.Volume > 200) Gap("Проверьте частотные множители B для объёмов более 200 м³.");
        Add("B₁ · " + Row(b1) + " м². B₂ · " + Row(b2) + " м². По аналогии с СП 271, табл. 8.2, 8.3, до 200 м³.");
        var air = new List<double[]>(); var fixedPaths = r.Local;
        var scalar = r.Bounds;
        void Include(Emitter e, bool inside)
        {
            var dev = lib.Devices.FirstOrDefault(d => d.Model == e.Device);
            if (dev == null) { Gap("Нет данных источника " + e.Name + " " + e.Id); return; }
            if (dev.Analogue || string.IsNullOrWhiteSpace(dev.Reference)) Gap("Аналог или нет паспорта · " + dev.Model);
            if (!(e.Percent > 0 && e.Percent <= 100 && e.Count > 0 && Math.Abs(e.Correction) <= 150))
                throw new FormatException("Проверьте число, время и поправку источника " + e.Name);
            var dist = e.Distance ?? (inside ? p.ReceiverDistance : p.Distance);
            if (!dist.HasValue) { Gap("Расстояние до точки или границы · " + e.Name); return; }
            double corr = Db(e.Count * e.Percent / 100) + e.Correction;
            Add($"{e.Zone} · {e.Id} {e.Name} · {dev.Model} × {e.Count}, {F(e.Percent)} %, r = {F(dist)} м, поправка {F(e.Correction)} дБ. {dev.Reference}");
            if (string.IsNullOrWhiteSpace(dev.Power))
            {
                Gap("Нет октав Lw · " + dev.Model);
                if (dev.TotalA.HasValue && (inside || r.Isolation != null))
                {
                    var q = Eight(i => inside ? Lift(dist.Value, b2[i]) : Lift(dist.Value, b1[i]) + Db(p.Area / b2[i]) - r.Isolation![i]);
                    var upper = dev.TotalA.Value + corr + q.Max();
                    scalar.Add(upper);
                    Add($"Только LwA {F(dev.TotalA)} дБА. Верхняя оценка вклада в восьми полосах {F(upper)} дБА, вне основной суммы.");
                }
                return;
            }
            var lw = Read(dev.Power, 8, dev.Model);
            Add("Lw, дБ · " + Row(lw));
            if (inside) fixedPaths.Add(Eight(i => lw[i] + corr + Lift(dist.Value, b2[i])));
            else if (r.Isolation != null) air.Add(Airborne(Eight(i => lw[i] + corr), dist.Value, b1, b2, p.Area, r.Isolation));
        }
        foreach (var e in emitters) Include(e, false);
        foreach (var e in local) Include(e, true);
        if (air.Count == 0) Gap("Нет рассчитанного источника за ограждением.");
        void Path(string values, string title)
        {
            if (string.IsNullOrWhiteSpace(values)) { if (!p.Verified) Gap(title + " · проверьте наличие."); return; }
            // Either pressure at the receiver or pressure at the reference point / measured path attenuation.
            var split = values.Split('/');
            if (split.Length > 2) throw new FormatException(title + " · используйте один разделитель /.");
            var v = Read(split[0], 8, title);
            if (split.Length == 2)
            {
                var drop = Read(split[1], 8, title + " · ослабление");
                Add(title + " · опорный L " + Row(v) + " минус потери " + Row(drop));
                v = Eight(i => v[i] - drop[i]);
            }
            fixedPaths.Add(v); Add(title + " в точке · " + Row(v));
        }
        Path(p.Structural, "Структурный шум"); Path(p.Duct, "Каналы"); Path(p.Other, "Прочий фон");
        if (air.Count > 0)
        {
            r.Transmitted = Combined(air);
            r.AirA = Weighted(r.Transmitted);
        }
        r.CompleteInput = true;
    }

    private static double[] Combined(IEnumerable<double[]> arr) => Eight(i => Sum(arr.Select(x => x[i])));
    private static double Weighted(double[] v) => Sum(Eight(i => v[i] + A[i]));

    // Sum adjacent airborne contributions once each. Local plant, background and auxiliary
    // paths belong to the receiving point and must only be included once per assessment.
    private static void Finish(Library lib, Assessment r, Assessment[] incoming)
    {
        var p = r.Pair;
        var c = lib.Criteria.FirstOrDefault(x => x.Name == p.Criterion);
        var air = new List<double[]>();
        if (r.Transmitted != null) air.Add(r.Transmitted);
        var fixedPaths = r.Local;
        void Add(string value) => r.Details.Add(value);
        foreach (var other in incoming.Where(x => x != r && x.Transmitted != null))
        {
            fixedPaths.Add(other.Transmitted!);
            Add($"Через другое ограждение · {other.Pair.Key} · {F(other.AirA)} дБА · " + Row(other.Transmitted!));
        }
        if (air.Count + fixedPaths.Count > 0)
        {
            r.Pressure = Combined(air.Concat(fixedPaths));
            r.Total = Weighted(r.Pressure);
            Add("L₂ = Lw + 10 lg [1/(2πr²) + 4/B₁] + 10 lg (S/B₂) − R′. Независимые вклады складываются по энергии.");
            Add("Октавы 63–8000 Гц · " + Row(r.Pressure));
            Add($"Воздушный путь {F(r.AirA)} дБА · сумма учтённых {F(r.Total)} дБА · предел {F(c?.Equivalent)} дБА");
            if (r.Total > r.Limit + 1e-8) r.Failures.Add($"Сумма, дБА · {F(r.Total)} > {F(r.Limit)}");
            if (r.Limits != null)
            {
                Add("Пределы · " + Row(r.Limits));
                var margin = Eight(i => r.Limits[i] - r.Pressure[i]);
                r.Margin = margin.Min(); r.Critical = Hz[Array.IndexOf(margin, r.Margin.Value)];
                Add("Запас · " + Row(margin) + " дБ");
                if (r.Margin < -1e-8) r.Failures.Add("Худшая октава " + r.Critical + " Гц · превышение " + F(-r.Margin) + " дБ");
            }
        }
        if (r.Bounds.Count > 0) Add("С учётом верхних оценок LwA данной пары · " + F(Sum(r.Bounds.Concat(r.Total.HasValue ? new[] { r.Total.Value } : Array.Empty<double>()))) + " дБА. Не применяется для решения.");
        SelectProtection(lib, p, c, r, air, fixedPaths);
    }

    private static void SelectProtection(Library lib, PathCase p, Criterion? c, Assessment r, List<double[]> air, List<double[]> other)
    {
        if (c == null) return;
        double deficit = Math.Max(0, (c.MinRw - r.Rw) ?? 0);
        double impact = Math.Max(0, (r.Ln - c.MaxLn) ?? 0);
        double[] need = new double[8];
        bool impossible = false;
        if (r.Limits != null && r.Pressure != null)
        {
            for (int i = 0; i < 8; i++)
            {
                double residual = Energy(r.Limits[i]) - other.Sum(v => Energy(v[i]));
                if (residual <= 0) { impossible = true; continue; }
                if (air.Count > 0) need[i] = Math.Max(0, Db(air.Sum(v => Energy(v[i])) / residual));
            }
            if (need.Any(v => v > 0)) r.Advice.Add("Требуемое улучшение всего воздушного пути по октавам, дБ · " + Row(need));
        }
        if (r.Total > r.Limit)
        {
            double residual = Energy(r.Limit!.Value) - other.Sum(v => Energy(Weighted(v)));
            if (residual <= 0) impossible = true;
            else if (r.AirA.HasValue)
                r.Advice.Add("Для соблюдения LA при неизменных остальных путях требуется снижение воздушного вклада минимум на " +
                    F(Math.Ceiling(100 * (r.AirA.Value - Db(residual))) / 100) + " дБА. Проверьте каждую октаву.");
        }
        if (impossible) r.Advice.Add("Другие пути исчерпали допустимый уровень. Усиление ограждения само по себе недостаточно.");
        if (deficit > 0) r.Advice.Add("Требуется увеличить Rw минимум на " + F(deficit) + " дБ.");
        if (impact > 0) r.Advice.Add("Требуется снизить Lnw минимум на " + F(impact) + " дБ.");
        int n = 0;
        foreach (var s in lib.Solutions.Where(s => s.Where == p.Kind).OrderBy(s => s.Mm))
        {
            bool byIndex = deficit > 0 && s.GainRw >= deficit && (s.Name.IndexOf("ЗИПС", StringComparison.Ordinal) < 0 ||
                (p.Thickness >= 80 && lib.Materials.Any(x => x.Name == p.Material && x.Density >= 600)));
            bool byLn = impact > 0 && s.DropLn >= impact;
            bool byBands = false;
            if (!impossible && air.Count > 0 && !string.IsNullOrWhiteSpace(s.GainBands) && (r.Margin < 0 || r.Total > r.Limit))
            {
                var gain = Read(s.GainBands, 8, "ΔR′ " + s.Name);
                var after = Eight(i => Sum(air.Select(v => v[i] - gain[i]).Concat(other.Select(v => v[i]))));
                byBands = r.Limits != null && after.Zip(r.Limits, (v, l) => v <= l).All(x => x) && Sum(Eight(i => after[i] + A[i])) <= r.Limit;
            }
            if (byIndex || byLn || byBands)
            {
                n++;
                r.Advice.Add($"{s.Name}, {F(s.Mm)} мм · " + (byIndex ? $"ΔRw {F(s.GainRw)} дБ " : "") + (byLn ? $"ΔLnw {F(s.DropLn)} дБ " : "") +
                    (byBands ? "октавы и LA проходят по заданному ΔR′. " : "Только по индексу. ") + s.Reference + ". Проверить применимость к узлу.");
            }
        }
        if (n == 0 && (deficit > 0 || impact > 0 || r.Margin < 0 || r.Total > r.Limit)) r.Advice.Add("Нет подходящего варианта в каталоге. Проверьте заполнения, виброопоры и глушители, запросите ΔR′ по полосам.");
    }
}
