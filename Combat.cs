using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;

public sealed class ScreenPoint
{
    public double X, Y;
    internal bool Valid { get { return X >= 0 && X <= 1 && Y >= 0 && Y <= 1; } }
    internal string Percentages { get { return String.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4}", X * 100, Y * 100); } }
}

public sealed class ScreenArea
{
    public double X, Y, Width, Height;
    internal bool Valid { get { return X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1.000001 && Y + Height <= 1.000001; } }

    internal Rectangle Pixels(Size size)
    {
        if (!Valid) return Rectangle.Empty;
        return Rectangle.Intersect(new Rectangle(Point.Empty, size), Rectangle.FromLTRB(
            (int)Math.Round(X * size.Width), (int)Math.Round(Y * size.Height),
            (int)Math.Round((X + Width) * size.Width), (int)Math.Round((Y + Height) * size.Height)));
    }
}

public sealed class SupplyCheck
{
    public int Slot;
    public bool Enabled;
    public string EmptyImage;
}

public sealed class CombatOptions
{
    public bool Heal, HpReturn, Death, Stuck, UseStateMachine;
    public bool UsePurchaseRecording;
    public bool WatchUnexpectedTown, GuardReturn, RotateHuntList;
    public int UnexpectedTownMinutes = 5, ReturnGuardSeconds = 90, HuntListScrolls;
    public string ReturnHitImage, HuntListOpenImage, HuntListVisibleImage;
    public ScreenArea HuntListArea;
    public string[] HuntListNames = new string[LdPlan.RouteCount];
    internal bool AdvancedRecovery { get { return WatchUnexpectedTown || GuardReturn || RotateHuntList; } }
    public string PurchaseRecordingName;
    public List<LdAction> PurchaseRecording = new List<LdAction>();
    public int PurchaseConfirmSeconds = 30;
    internal bool RecordingRecovery { get { return UsePurchaseRecording; } }
    public bool MatchMultipleScales = true;
    public int HealSlot = 1, HealHp = 50, ReturnHp = 25, ReturnSlot = 1, ReturnMinutes, PotionMinutes, StuckMinutes = 3, ImageThreshold = 92;
    public string ReturnType = "귀환 주문서";
    public ScreenPoint[] Slots = new ScreenPoint[8];
    public ScreenArea HpBar, Location, Experience;
    public int? HpFilled, HpEmpty;
    public string HudImage, ReturnConfirmButton, TownImage, PkImage, DeathImage, ReviveButton, RevivedImage,
        PotionImage, ShopButton, PotionItem, BuyButton, PurchaseConfirmButton, BoughtImage;
    public string[] HuntImages = new string[LdPlan.RouteCount];
    public ScreenPoint[] HuntTargets = new ScreenPoint[LdPlan.RouteCount];
    public string HuntingActiveImage, StartHuntButton, RecoveryPopup, DisconnectImage, ReconnectButton;
    public DailyWork Daily = new DailyWork();
    public SupplyCheck TransformScroll = new SupplyCheck(), Arrows = new SupplyCheck(), OtherSupply = new SupplyCheck();

    internal IEnumerable<KeyValuePair<string, SupplyCheck>> SupplyItems()
    {
        yield return new KeyValuePair<string, SupplyCheck>("변신 주문서", TransformScroll);
        yield return new KeyValuePair<string, SupplyCheck>("화살", Arrows);
        yield return new KeyValuePair<string, SupplyCheck>("기타 소모품", OtherSupply);
    }

    internal bool HasSupplyChecks
    {
        get
        {
            foreach (var item in SupplyItems()) if (item.Value != null && item.Value.Enabled) return true;
            return false;
        }
    }

    internal bool Active { get { return Heal || HpReturn || Death || Stuck || UseStateMachine || RecordingRecovery || HasSupplyChecks || AdvancedRecovery || (Daily != null && Daily.Active); } }

    internal static string ImagePath(string path)
    {
        return String.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ? path : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path);
    }
}

// Common image references are stored separately. Coordinates, toggles and recordings stay in the LD plan.
internal sealed class SharedJudgmentImages
{
    public SharedJudgmentImages() { }
    public Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public List<string> Conflicts = new List<string>();
    private static readonly string[] CombatFields = {
        "HudImage", "ReturnConfirmButton", "TownImage", "PkImage", "DeathImage", "ReviveButton", "RevivedImage",
        "PotionImage", "ShopButton", "PotionItem", "BuyButton", "PurchaseConfirmButton", "BoughtImage",
        "HuntingActiveImage", "StartHuntButton", "RecoveryPopup", "DisconnectImage", "ReconnectButton",
        "ReturnHitImage", "HuntListOpenImage", "HuntListVisibleImage" };
    private static readonly string[] DailyFields = { "Menu", "Action", "Confirm", "Done", "Close" };

    private static string Key(LdPlan plan, int index)
    {
        return index < 2 ? "rule:" + index : "custom:" + (plan.Rules[index].Name ?? "").Trim();
    }

    private static string Get(Dictionary<string, string> fields, string key)
    {
        string value;
        return fields.TryGetValue(key, out value) ? value : null;
    }

    private static void Put(Dictionary<string, string> fields, string key, string value)
    {
        if (!String.IsNullOrWhiteSpace(value)) fields[key] = value;
    }

    private static void Fields(Dictionary<string, string> result, object obj, string prefix, string[] names, bool apply)
    {
        if (obj == null) return;
        foreach (var name in names)
        {
            var field = obj.GetType().GetField(name);
            if (apply) field.SetValue(obj, Get(result, prefix + name));
            else Put(result, prefix + name, (string)field.GetValue(obj));
        }
    }

    private static void Visit(LdPlan plan, Dictionary<string, string> fields, bool apply)
    {
        plan.NormalizeRoutes();
        var o = plan.Combat;
        Fields(fields, o, "combat:", CombatFields, apply);
        if (o.Daily != null)
        {
            Fields(fields, o.Daily.Attendance, "daily:attendance:", DailyFields, apply);
            Fields(fields, o.Daily.Donation, "daily:donation:", DailyFields, apply);
        }
        var supplies = new[] { o.TransformScroll, o.Arrows, o.OtherSupply };
        for (int i = 0; i < supplies.Length; i++)
        {
            if (supplies[i] == null) continue;
            string key = "supply:" + i;
            if (apply) supplies[i].EmptyImage = Get(fields, key);
            else Put(fields, key, supplies[i].EmptyImage);
        }
        for (int i = 0; i < LdPlan.RouteCount; i++)
        {
            string key = "arrival:" + (i + 1);
            if (apply) o.HuntImages[i] = Get(fields, key);
            else Put(fields, key, o.HuntImages[i]);
            string menuKey = "route-menu:" + (i + 1);
            if (apply) o.HuntListNames[i] = Get(fields, menuKey);
            else Put(fields, menuKey, o.HuntListNames[i]);
        }
        for (int i = 0; i < plan.Rules.Count; i++)
        {
            var rule = plan.Rules[i];
            if (rule == null) continue;
            string key = Key(plan,i) + ":images";
            if (apply)
            {
                string json = Get(fields,key);
                rule.Images = json == null ? new List<string>() : LdPlan.Codec().Deserialize<List<string>>(json);
            }
            else if (rule.Images != null && rule.Images.Count != 0)
                Put(fields,key,LdPlan.Codec().Serialize(rule.Images));
        }
    }

    internal static Dictionary<string, string> Snapshot(LdPlan plan)
    {
        var fields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        Visit(plan, fields, false);
        return fields;
    }
    internal void Apply(LdPlan plan) { Visit(plan, Paths, true); }
    internal bool MergeChanges(Dictionary<string,string> before, LdPlan plan)
    {
        var after = Snapshot(plan);
        bool changed = false;
        var keys = new HashSet<string>(before.Keys, StringComparer.OrdinalIgnoreCase);
        keys.UnionWith(after.Keys);
        var survivingRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < plan.Rules.Count; i++) if (plan.Rules[i] != null) survivingRules.Add(Key(plan,i)+":images");
        foreach (var key in keys)
        {
            if (key.StartsWith("custom:", StringComparison.OrdinalIgnoreCase) && !survivingRules.Contains(key)) continue;
            string old = Get(before,key), next = Get(after,key);
            if (String.Equals(old,next,StringComparison.Ordinal)) continue;
            if (next == null) Paths.Remove(key);
            else Paths[key] = next;
            Conflicts.RemoveAll(v => String.Equals(v,key,StringComparison.OrdinalIgnoreCase));
            changed = true;
        }
        return changed;
    }

    internal void MergeLegacy(LdPlan plan)
    {
        foreach (var field in Snapshot(plan))
        {
            if (Conflicts.Exists(v => String.Equals(v,field.Key,StringComparison.OrdinalIgnoreCase))) continue;
            string previous = Get(Paths,field.Key);
            if (previous == null) Paths.Add(field.Key,field.Value);
            else if (!String.Equals(previous,field.Value,StringComparison.OrdinalIgnoreCase))
            {
                Paths.Remove(field.Key);
                Conflicts.Add(field.Key);
            }
        }
    }

    internal static SharedJudgmentImages Load(string path)
    {
        if (File.Exists(path))
        {
            var doc = LdPlan.Codec().Deserialize<SharedJudgmentImages>(File.ReadAllText(path));
            if (doc == null || doc.Paths == null || doc.Conflicts == null) throw new InvalidDataException("공통 판정 이미지 설정을 읽을 수 없습니다.");
            doc.Paths = new Dictionary<string,string>(doc.Paths,StringComparer.OrdinalIgnoreCase);
            return doc;
        }
        var migrated = new SharedJudgmentImages();
        foreach (string legacy in Directory.GetFiles(Path.GetDirectoryName(path),"LD-*.json"))
        {
            if (legacy.EndsWith(".daily.json",StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var plan = LdPlan.Codec().Deserialize<LdPlan>(File.ReadAllText(legacy));
                if (plan != null && plan.Rules != null && plan.Rules.Count >= 2) migrated.MergeLegacy(plan);
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
        }
        return migrated;
    }
}

internal sealed class CombatSignals
{
    private readonly CombatOptions options;
    private byte[] baseline;
    private Size lastSize;
    private TimeSpan unchangedSince, lastObserved;

    internal CombatSignals(CombatOptions options) { this.options = options; }

    internal static int? ReadHealth(Bitmap frame, CombatOptions options)
    {
        if (options.HpBar == null || !options.HpFilled.HasValue || !options.HpEmpty.HasValue) return null;
        var area = options.HpBar.Pixels(frame.Size);
        if (area.Width < 12 || area.Height < 3) return null;
        Color fill = Color.FromArgb(options.HpFilled.Value), empty = Color.FromArgb(options.HpEmpty.Value);
        int separation = Distance(fill, empty);
        if (separation < 50) return null;
        int tolerance = Math.Min(95, Math.Max(26, separation * 35 / 100));
        int known = 0, loaded = 0, emptyRun = 0, reversed = 0;
        int columns = Math.Min(100, area.Width);
        for (int col = 0; col < columns; col++)
        {
            int f = 0, e = 0;
            for (int row = 1; row <= 3; row++)
            {
                var pixel = frame.GetPixel(area.Left + col * area.Width / columns, area.Top + row * area.Height / 4);
                int dFill = Distance(pixel, fill), dEmpty = Distance(pixel, empty);
                if (dFill <= tolerance && dFill < dEmpty) f++;
                if (dEmpty <= tolerance && dEmpty < dFill) e++;
            }
            if (e >= 2) { known++; emptyRun++; }
            if (f >= 2)
            {
                known++;
                loaded++;
                if (emptyRun >= 3) reversed++;
            }
        }
        if (known < columns * 0.85 || reversed > Math.Max(2, columns / 30)) return null;
        return (int)Math.Round(100.0 * loaded / known);
    }

    internal static int Distance(Color a, Color b)
    {
        return Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
    }

    internal bool Unchanged(Bitmap frame, TimeSpan now)
    {
        var location = options.Location.Pixels(frame.Size);
        var experience = options.Experience.Pixels(frame.Size);
        if (location.Width < 4 || location.Height < 2 || experience.Width < 4 || experience.Height < 2)
        {
            Reset();
            return false;
        }
        var pixels = new List<byte>();
        Sample(frame, location, pixels);
        Sample(frame, experience, pixels);
        if (baseline == null || lastSize != frame.Size || now - lastObserved > TimeSpan.FromSeconds(30) || Changed(pixels))
        {
            baseline = pixels.ToArray();
            unchangedSince = now;
        }
        lastSize = frame.Size;
        lastObserved = now;
        return now - unchangedSince >= TimeSpan.FromMinutes(options.StuckMinutes);
    }

    private static void Sample(Bitmap frame, Rectangle area, List<byte> whole)
    {
        int rows = Math.Min(18, area.Height), columns = Math.Min(96, area.Width);
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            var pixel = frame.GetPixel(area.X + x * area.Width / columns, area.Y + y * area.Height / rows);
            whole.Add(pixel.R); whole.Add(pixel.G); whole.Add(pixel.B);
        }
    }

    private bool Changed(List<byte> current)
    {
        if (baseline.Length != current.Count) return true;
        int different = 0;
        for (int i = 0; i < baseline.Length; i += 3)
        {
            int delta = Math.Abs(baseline[i] - current[i]) + Math.Abs(baseline[i + 1] - current[i + 1]) + Math.Abs(baseline[i + 2] - current[i + 2]);
            if (delta > 50 && ++different >= 2) return true;
        }
        return false;
    }

    internal void Reset() { baseline = null; }
}

internal static class CombatRules
{
    internal static IEnumerable<LdRule> For(LdPlan plan)
    {
        var o = plan.Combat ?? new CombatOptions();
        if (o.Active && (o.Heal || o.HpReturn || o.Stuck)) Need(o.HudImage, "사냥 화면 확인 PNG");
        if (o.Heal || o.HpReturn)
        {
            if (o.HpBar == null || !o.HpBar.Valid || !o.HpFilled.HasValue || !o.HpEmpty.HasValue ||
                CombatSignals.Distance(Color.FromArgb(o.HpFilled.Value), Color.FromArgb(o.HpEmpty.Value)) < 50)
                throw new InvalidDataException("HP 바 영역과 서로 다른 채움색·빈색을 등록하세요.");
        }
        CheckRange(o.HealHp, 1, 100, "힐 발동 HP");
        CheckRange(o.ReturnHp, 1, 100, "귀환 발동 HP");
        CheckRange(o.ReturnMinutes, 0, 60, "귀환 대기 시간");
        CheckRange(o.PotionMinutes, 0, 1440, "물약 구매 대기 시간");
        CheckRange(o.StuckMinutes, 1, 60, "스턱 감지 시간");
        CheckRange(o.ImageThreshold, 50, 100, "이미지 일치 점수");

        var supplies = new List<string>();
        foreach (var item in o.SupplyItems())
        {
            if (item.Value == null || !item.Value.Enabled) continue;
            if (!o.RecordingRecovery)
                throw new InvalidDataException(item.Key + " 소진 확인을 쓰려면 ‘녹화로 구매·복귀’를 먼저 켜세요.");
            Need(item.Value.EmptyImage, item.Key + " 소진 PNG");
            supplies.Add(item.Value.EmptyImage);
        }

        if (o.RecordingRecovery)
        {
            if (!o.Death && !plan.Rules[0].Enabled && !plan.Rules[1].Enabled && supplies.Count == 0)
                throw new InvalidDataException("녹화 복귀를 시작할 PK·사망·소모품 소진 중 하나를 켜세요.");
            Need(o.TownImage, "마을 도착 PNG");
            Need(o.BoughtImage, "구매 완료 PNG");
            if (String.Equals(Path.GetFullPath(CombatOptions.ImagePath(o.TownImage)), Path.GetFullPath(CombatOptions.ImagePath(o.BoughtImage)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("마을 도착과 구매 완료에는 서로 다른 PNG를 등록하세요.");
            CheckRange(o.PurchaseConfirmSeconds, 5, 180, "구매 완료 대기(초)");
            if (o.PurchaseRecording == null || o.PurchaseRecording.Count == 0)
                throw new InvalidDataException("물약 구매 LD 녹화를 가져오세요.");
            if (plan.Rules[0].Enabled) Need(o.PkImage, "PK 감지 PNG");
            if (plan.Rules[1].Enabled) Need(o.PotionImage, "물약 소진 PNG");
        }

        if (o.Death)
        {
            Need(o.DeathImage, "사망 감지 PNG");
            Need(o.ReviveButton, "부활 버튼 PNG");
            if (o.RecordingRecovery)
            {
                var recovery = new List<LdAction> { Act("imageTap", o.ReviveButton) };
                if (!String.IsNullOrWhiteSpace(o.RevivedImage) &&
                    !String.Equals(o.RevivedImage, o.TownImage, StringComparison.OrdinalIgnoreCase))
                    recovery.Add(Act("waitImage", o.RevivedImage));
                AddPurchaseRecording(recovery, o);
                yield return Make(o, HuntSignal.Dead, "사망 · 부활 및 녹화 구매", o.DeathImage, null, false, recovery.ToArray());
            }
            else
            {
            Need(o.RevivedImage, "부활 완료 PNG");
            var steps = new List<LdAction> {
                Act("imageTap", o.ReviveButton), Act("waitImage", o.RevivedImage), Act("route", "선택 사냥터")
            };
            if (o.HuntImages != null && o.HuntImages.Length >= plan.Route && !String.IsNullOrWhiteSpace(o.HuntImages[plan.Route - 1]))
                steps.Add(Act("waitImage", o.HuntImages[plan.Route - 1]));
            yield return Make(o, HuntSignal.Dead, "사망 · 부활 후 사냥터 복귀", o.DeathImage, null, false, steps.ToArray());
            }
        }
        yield return plan.Rules[0].Enabled && !String.IsNullOrWhiteSpace(o.PkImage)
            ? Make(o, HuntSignal.Pk, "PK 감지 · 귀환", o.PkImage, null, false, RecoveryReturn(o).ToArray())
            : plan.Rules[0];
        if (o.HpReturn)
            yield return Make(o, HuntSignal.LowHp, "HP " + o.ReturnHp + "% 이하 · 귀환", null, "lowReturn", false, Return(o, false).ToArray());
        if ((plan.Rules[1].Enabled && !String.IsNullOrWhiteSpace(o.PotionImage)) || supplies.Count > 0)
        {
            if (o.RecordingRecovery)
            {
                var refill = Make(o, HuntSignal.Potion, "소모품 소진 · 귀환 및 녹화 구매",
                    plan.Rules[1].Enabled ? o.PotionImage : null, null, false, RecoveryReturn(o).ToArray());
                refill.Images.AddRange(supplies);
                refill.All = false;
                yield return refill;
            }
            else
            {
            Need(o.TownImage, "귀환 완료 PNG");
            Need(o.ShopButton, "상점 열기 PNG");
            Need(o.PotionItem, "물약 항목 PNG");
            Need(o.BuyButton, "구매 버튼 PNG");
            Need(o.BoughtImage, "구매 완료 PNG");
            var steps = Return(o, true);
            steps.Add(Act("imageTap", o.ShopButton));
            steps.Add(Act("imageTap", o.PotionItem));
            steps.Add(Act("imageTap", o.BuyButton));
            if (!String.IsNullOrWhiteSpace(o.PurchaseConfirmButton)) steps.Add(Act("imageTap", o.PurchaseConfirmButton));
            steps.Add(Act("waitImage", o.BoughtImage));
            AddWait(steps, o.PotionMinutes);
            yield return Make(o, HuntSignal.Potion, "물약 소진 · 귀환 및 구매", o.PotionImage, null, false, steps.ToArray());
            }
        }
        else yield return plan.Rules[1];
        if (o.Stuck)
        {
            if (o.Location == null || !o.Location.Valid || o.Experience == null || !o.Experience.Valid)
                throw new InvalidDataException("스턱 감지에 위치 영역과 경험치 영역이 모두 필요합니다.");
            yield return Make(o, HuntSignal.Stuck, "위치·경험치 변화 없음 · 귀환", null, "stuck", false, Return(o, false).ToArray());
        }
        if (o.Heal)
            yield return Make(o, HuntSignal.Heal, "HP " + o.HealHp + "% 이하 · 자동 힐", null, "heal", true, Slot(o, o.HealSlot, "힐"));
        for (int i = 2; i < plan.Rules.Count; i++) yield return plan.Rules[i];
    }

    private static void Need(string path, string label)
    {
        if (String.IsNullOrWhiteSpace(path)) throw new InvalidDataException(label + "을 등록하세요.");
    }

    private static void CheckRange(int value, int min, int max, string label)
    {
        if (value < min || value > max) throw new InvalidDataException(label + " 범위를 확인하세요.");
    }

    private static LdAction Act(string kind, string value) { return new LdAction { Kind = kind, Value = value }; }

    private static LdAction Slot(CombatOptions options, int slot, string label)
    {
        CheckRange(slot, 1, 8, label + " 퀵슬롯 번호");
        var point = options.Slots != null && options.Slots.Length >= slot ? options.Slots[slot - 1] : null;
        if (point == null || !point.Valid) throw new InvalidDataException(label + " 퀵슬롯 " + slot + "의 위치를 지정하세요.");
        return Act("tap", point.Percentages);
    }

    private static void AddWait(List<LdAction> actions, int minutes)
    {
        if (minutes > 0) actions.Add(Act("wait", (minutes * 60000).ToString(CultureInfo.InvariantCulture)));
    }

    internal static List<LdAction> GuardReturnActions(CombatOptions options)
    {
        Need(options.TownImage, "마을 도착 PNG");
        var steps = new List<LdAction> { Slot(options, options.ReturnSlot, options.ReturnType) };
        if (!String.IsNullOrWhiteSpace(options.ReturnConfirmButton)) steps.Add(Act("imageTap", options.ReturnConfirmButton));
        steps.Add(Act("waitImage", options.TownImage));
        return steps;
    }

    internal static List<LdAction> UnexpectedTownActions(CombatOptions options)
    {
        var actions = new List<LdAction>();
        if (options.RecordingRecovery) AddPurchaseRecording(actions, options);
        return actions;
    }

    private static List<LdAction> RecoveryReturn(CombatOptions options)
    {
        if (!options.RecordingRecovery) return Return(options, false);
        var steps = new List<LdAction> { Slot(options, options.ReturnSlot, options.ReturnType) };
        if (!String.IsNullOrWhiteSpace(options.ReturnConfirmButton)) steps.Add(Act("imageTap", options.ReturnConfirmButton));
        AddPurchaseRecording(steps, options);
        return steps;
    }

    private static void AddPurchaseRecording(List<LdAction> steps, CombatOptions options)
    {
        steps.Add(Act("waitImage", options.TownImage));
        steps.Add(Act("recording", options.BoughtImage));
        steps.Add(Act("purchaseDone", options.BoughtImage));
        AddWait(steps, options.PotionMinutes);
    }

    private static List<LdAction> Return(CombatOptions options, bool shopping)
    {
        var steps = new List<LdAction> { Slot(options, options.ReturnSlot, options.ReturnType) };
        if (!String.IsNullOrWhiteSpace(options.ReturnConfirmButton)) steps.Add(Act("imageTap", options.ReturnConfirmButton));
        if (!String.IsNullOrWhiteSpace(options.TownImage)) steps.Add(Act("waitImage", options.TownImage));
        if (!shopping) AddWait(steps, options.ReturnMinutes);
        return steps;
    }

    private static LdRule Make(CombatOptions options, HuntSignal managed, string name, string image, string signal, bool repeat, params LdAction[] actions)
    {
        var rule = new LdRule { Name = name, Enabled = true, CombatSignal = signal,
            Cooldown = repeat ? 3 : 15, Repeat = repeat, Threshold = options.ImageThreshold, ManagedSignal = managed };
        if (image != null) rule.Images.Add(image);
        rule.Actions.AddRange(actions);
        return rule;
    }
}
