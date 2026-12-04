using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public sealed class LdAction
{
    public string Kind;
    public string Value;
}

public sealed class LdRule
{
    public string Name;
    public bool Enabled;
    public bool All = true;
    public int Consecutive = 2;
    public int Cooldown = 15;
    public int Threshold = 92;
    public bool Repeat;
    public string Text;
    internal string CombatSignal;
    internal HuntSignal? ManagedSignal;
    public List<string> Images = new List<string>();
    public List<LdAction> Actions = new List<LdAction>();
}

public sealed class LdPlan
{
    internal const int RouteCount = 10;
    public int Route = 1;
    public int AvailableRoutes = RouteCount;
    public CombatOptions Combat = new CombatOptions();
    public LdSignalKeys SignalKeys = new LdSignalKeys();
    public List<LdRule> Rules = new List<LdRule> {
        new LdRule { Name = "PK 자동복귀" }, new LdRule { Name = "물약 자동구매" }
    };
    public List<List<LdAction>> Routes = Enumerable.Range(0, RouteCount).Select(i => new List<LdAction>()).ToList();

    internal void NormalizeRoutes()
    {
        AvailableRoutes = Math.Max(1, Math.Min(RouteCount, AvailableRoutes));
        if (Route > AvailableRoutes) Route = AvailableRoutes;
        if (Routes != null && Routes.Count == 5)
            while (Routes.Count < RouteCount) Routes.Add(new List<LdAction>());
        if (Combat == null) Combat = new CombatOptions();
        if (SignalKeys == null) SignalKeys = new LdSignalKeys();
        if (SignalKeys.Routes == null) SignalKeys.Routes = new string[RouteCount];
        if (SignalKeys.Routes.Length != RouteCount) Array.Resize(ref SignalKeys.Routes,RouteCount);
        if (Combat.HuntImages == null) Combat.HuntImages = new string[RouteCount];
        else if (Combat.HuntImages.Length != RouteCount) Array.Resize(ref Combat.HuntImages, RouteCount);
        if (Combat.HuntListNames == null) Combat.HuntListNames = new string[RouteCount];
        else if (Combat.HuntListNames.Length != RouteCount) Array.Resize(ref Combat.HuntListNames, RouteCount);
        if (Combat.HuntTargets == null) Combat.HuntTargets = new ScreenPoint[RouteCount];
        else if (Combat.HuntTargets.Length != RouteCount) Array.Resize(ref Combat.HuntTargets, RouteCount);
    }

    internal List<LdAction> RouteActions(int number)
    {
        var point = Combat == null || Combat.HuntTargets == null || Combat.HuntTargets.Length < number
            ? null : Combat.HuntTargets[number - 1];
        if (point == null) return Routes[number - 1];
        if (!point.Valid) throw new InvalidDataException("사냥터 " + number + "번 클릭 좌표를 확인하세요.");
        return new List<LdAction> { HuntFlow.ActionOf("tap", point.Percentages) };
    }

    public static JavaScriptSerializer Codec()
    {
        return new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
    }
}

internal sealed class Automation : IDisposable
{
    private sealed class RuleState
    {
        public LdRule Rule;
        public int Hits;
        public bool Latched;
        public DateTime Next;
    }

    private readonly Dictionary<string, TemplateMatcher> images = new Dictionary<string, TemplateMatcher>(StringComparer.OrdinalIgnoreCase);
    private readonly List<RuleState> rules = new List<RuleState>();
    private readonly LdPlan plan;
    private readonly AdbDevice device;
    private readonly bool dryRun;
    private readonly Action<string> log;
    private readonly CombatOptions combat;
    private readonly CombatSignals signals;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly HuntFlow flow;
    private readonly Dictionary<HuntSignal, LdRule> flowRules = new Dictionary<HuntSignal, LdRule>();
    private bool lowHp;

    internal static readonly string[] Kinds = { "tap", "imageTap", "waitImage", "key", "wait", "route", "swipe" };
    internal static readonly string[] Labels = { "좌표 터치 (%)", "이미지 찾아 터치", "이미지 나올 때까지 대기",
        "Android 키", "시간 대기", "사냥터 실행", "스와이프 / 길게 누르기" };

    public Automation(LdPlan plan, AdbDevice device, bool dryRun, Action<string> log, bool includeCombat = true,
        DailyLedger dailyLedger = null)
    {
        this.plan = plan;
        this.device = device;
        this.dryRun = dryRun;
        this.log = log;
        plan.NormalizeRoutes();
        combat = plan.Combat;
        signals = new CombatSignals(combat);
        bool hasDaily = combat.Daily != null && combat.Daily.Active;
        bool useFlow = includeCombat && (combat.UseStateMachine || combat.RecordingRecovery || combat.AdvancedRecovery || hasDaily);
        try
        {
            if (plan.Rules.Count < 2 || plan.Routes == null || plan.Routes.Count != LdPlan.RouteCount || plan.Route < 1 || plan.Route > LdPlan.RouteCount)
                throw new InvalidDataException("규칙 또는 사냥터 설정의 형식이 올바르지 않습니다.");
            if (includeCombat && (combat.Heal || combat.HpReturn || combat.Stuck))
            {
                if (String.IsNullOrWhiteSpace(combat.HudImage)) throw new InvalidDataException("사냥 화면 확인 PNG를 등록하세요.");
                Matcher(combat.HudImage);
            }
            var source = includeCombat ? CombatRules.For(plan) : plan.Rules.Where((r, i) =>
                (i != 0 || String.IsNullOrWhiteSpace(combat.PkImage)) &&
                (i != 1 || String.IsNullOrWhiteSpace(combat.PotionImage)));
            foreach (var rule in source.Where(r => r.Enabled))
            {
                if (String.IsNullOrWhiteSpace(rule.Name) ||
                    (rule.CombatSignal == null && rule.Images.Count == 0 && String.IsNullOrWhiteSpace(rule.Text)) || rule.Actions.Count == 0 ||
                    rule.Threshold < 50 || rule.Threshold > 100 || rule.Consecutive < 1 || rule.Consecutive > 10 ||
                    rule.Cooldown < 1 || rule.Cooldown > 3600)
                    throw new InvalidDataException(rule.Name + " 규칙의 감지 이미지, 동작 또는 실행 조건을 확인하세요.");
                foreach (var image in rule.Images) Matcher(image);
                Validate(rule.Actions, true);
                if (useFlow && rule.ManagedSignal.HasValue)
                    flowRules.Add(rule.ManagedSignal.Value, rule);
                else rules.Add(new RuleState { Rule = rule });
            }
            if (useFlow)
            {
                var config = new HuntFlow.Settings {
                    Hunting = combat.HuntingActiveImage, ResumeButton = combat.StartHuntButton,
                    Arrival = combat.HuntImages == null || combat.HuntImages.Length != LdPlan.RouteCount ? null : combat.HuntImages[plan.Route - 1],
                    Popup = combat.RecoveryPopup, Disconnect = combat.DisconnectImage, Reconnect = combat.ReconnectButton,
                    Route = combat.RotateHuntList ? new List<LdAction>() : plan.RouteActions(plan.Route),
                    PurchaseConfirmSeconds = combat.PurchaseConfirmSeconds
                };
                if (String.IsNullOrWhiteSpace(config.Hunting) || String.IsNullOrWhiteSpace(config.ResumeButton))
                    throw new InvalidDataException("자동사냥 진행 및 시작 버튼 PNG를 등록하세요.");
                foreach (string path in new[] { config.Hunting, config.ResumeButton, config.Arrival, config.Popup, config.Disconnect, config.Reconnect })
                    if (!String.IsNullOrWhiteSpace(path)) Matcher(path);
                if (combat.RotateHuntList)
                {
                    config.ListVisible = combat.HuntListVisibleImage;
                    config.ListOpen = combat.HuntListOpenImage;
                    config.ListScrolls = combat.HuntListScrolls;
                    config.ListArea = combat.HuntListArea;
                    Matcher(config.ListVisible);
                    if (!String.IsNullOrWhiteSpace(config.ListOpen)) Matcher(config.ListOpen);
                    if (config.ListScrolls < 0 || config.ListScrolls > 8 ||
                        (config.ListScrolls > 0 && (config.ListArea == null || !config.ListArea.Valid || config.ListArea.Height < 0.08)))
                        throw new InvalidDataException("목록 스크롤을 쓰려면 사냥터 목록 영역을 먼저 지정하세요.");
                    for (int i = 0; i < plan.AvailableRoutes; i++)
                    {
                        var name = combat.HuntListNames[i];
                        if (String.IsNullOrWhiteSpace(name)) continue;
                        var arrival = combat.HuntImages[i];
                        if (String.IsNullOrWhiteSpace(arrival))
                            throw new InvalidDataException("사냥터 " + (i + 1) + "번의 도착 PNG를 등록하세요.");
                        Matcher(name); Matcher(arrival);
                        config.Candidates.Add(new HuntFlow.Candidate { Number = i + 1, Name = name, Arrival = arrival });
                    }
                    if (config.Candidates.Count == 0) throw new InvalidDataException("이 LD의 범위 안에 사냥터 목록 이름표 PNG를 하나 이상 등록하세요.");
                }
                else
                {
                    if (String.IsNullOrWhiteSpace(config.Arrival)) throw new InvalidDataException("선택한 사냥터 도착 PNG를 등록하세요.");
                    if (config.Route.Count == 0) throw new InvalidDataException("선택한 사냥터 " + plan.Route + "번의 클릭 위치 또는 이동 순서를 등록하세요.");
                    Validate(config.Route, false);
                }
                if (combat.WatchUnexpectedTown || combat.GuardReturn)
                {
                    config.Town = combat.TownImage;
                    Matcher(config.Town);
                }
                if (combat.WatchUnexpectedTown)
                {
                    if (combat.UnexpectedTownMinutes < 1 || combat.UnexpectedTownMinutes > 15)
                        throw new InvalidDataException("마을 복귀 확인 대기는 1~15분입니다.");
                    config.TownWaitMinutes = combat.UnexpectedTownMinutes;
                    config.TownWork = CombatRules.UnexpectedTownActions(combat);
                    if (config.TownWork.Count != 0) Validate(config.TownWork, true);
                }
                if (combat.GuardReturn)
                {
                    config.ReturnHit = combat.ReturnHitImage;
                    config.RetrySeconds = combat.ReturnGuardSeconds;
                    Matcher(config.ReturnHit);
                    if (config.RetrySeconds < 60 || config.RetrySeconds > 120)
                        throw new InvalidDataException("피격 후 재시도 대기는 60~120초입니다.");
                    config.Escape = CombatRules.GuardReturnActions(combat);
                    Validate(config.Escape, false);
                }
                if (hasDaily)
                {
                    if (combat.Daily.ResetHour < 0 || combat.Daily.ResetHour > 23)
                        throw new InvalidDataException("일일 초기화 시각은 0~23 중에서 선택하세요.");
                    ValidateDaily("출석체크", combat.Daily.Attendance);
                    ValidateDaily("혈맹기부", combat.Daily.Donation);
                    config.Daily = combat.Daily;
                    config.Ledger = dailyLedger ?? new DailyLedger();
                }
                foreach (var pair in flowRules) config.Actions.Add(pair.Key, pair.Value.Actions);
                flow = new HuntFlow(config, log);
            }
        }
        catch { Dispose(); throw; }
    }

    private void ValidateDaily(string name, DailyTask task)
    {
        if (task == null || !task.Enabled) return;
        if (String.IsNullOrWhiteSpace(task.Menu) || String.IsNullOrWhiteSpace(task.Action) ||
            String.IsNullOrWhiteSpace(task.Done) || String.IsNullOrWhiteSpace(task.Close))
            throw new InvalidDataException(name + " 메뉴·실행·완료·닫기 PNG를 등록하세요.");
        foreach (string path in new[] { task.Menu, task.Action, task.Confirm, task.Done, task.Close })
            if (!String.IsNullOrWhiteSpace(path)) Matcher(path);
    }

    private TemplateMatcher Matcher(string path)
    {
        if (String.IsNullOrWhiteSpace(path)) throw new InvalidDataException("기준 PNG를 선택하세요.");
        path = CombatOptions.ImagePath(path);
        TemplateMatcher matcher;
        if (!images.TryGetValue(path, out matcher))
        {
            using (var bitmap = new Bitmap(path))
                matcher = new TemplateMatcher(bitmap, combat.MatchMultipleScales);
            images.Add(path, matcher);
        }
        return matcher;
    }

    private void Validate(List<LdAction> actions, bool allowRoute)
    {
        if (actions.Count == 0) throw new InvalidDataException("실행 동작이 비어 있습니다.");
        foreach (var action in actions)
        {
            string value = action.Value ?? "";
            switch (action.Kind)
            {
                case "tap": Numbers(value, 2); break;
                case "swipe": Numbers(value, 5); break;
                case "imageTap":
                case "waitImage":
                case "purchaseDone": Matcher(value); break;
                case "recording":
                    Matcher(value);
                    if (!allowRoute || combat.PurchaseRecording == null ||
                        combat.PurchaseRecording.Any(a => a == null || (a.Kind != "tap" && a.Kind != "swipe" && a.Kind != "wait")))
                        throw new InvalidDataException("녹화에는 가져온 터치 및 시간 대기만 사용할 수 있습니다.");
                    Validate(combat.PurchaseRecording, false);
                    break;
                case "wait": Number(value, 0, 86400000); break;
                case "key": Number(value, 0, 400); break;
                case "route":
                    if (!allowRoute) throw new InvalidDataException("사냥터 동작에서 다른 사냥터를 호출할 수 없습니다.");
                    Validate(plan.RouteActions(Route(value)), false);
                    break;
                default: throw new InvalidDataException("알 수 없는 실행 동작입니다.");
            }
        }
    }

    private int Route(string value)
    {
        if (value == "선택 사냥터") return plan.Route;
        int route;
        if (!Int32.TryParse(value, out route) || route < 1 || route > plan.AvailableRoutes)
            throw new InvalidDataException("사냥터 번호는 이 LD에서 쓰는 1~" + plan.AvailableRoutes + " 중에서 선택하세요.");
        return route;
    }

    private static double Number(string value, double min, double max)
    {
        double result;
        if (!Double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result)
            || !(result >= min && result <= max) || (max > 100 && result != Math.Truncate(result)))
            throw new InvalidDataException("동작 값이 올바르지 않습니다: " + value);
        return result;
    }

    private static double[] Numbers(string value, int count)
    {
        var parts = value.Split(',');
        if (parts.Length != count) throw new InvalidDataException("좌표 값의 개수가 올바르지 않습니다: " + value);
        return parts.Select((p, i) => Number(p.Trim(), i == 4 ? 1 : 0, i == 4 ? 60000 : 100)).ToArray();
    }

    private static int Position(double percentage, int size)
    {
        return (int)Math.Round((size - 1) * percentage / 100);
    }

    private Task<MatchResult> Match(string path, Bitmap frame, CancellationToken token)
    {
        var matcher = Matcher(path);
        return Task.Run(() => matcher.Find(frame, new Rectangle(Point.Empty, frame.Size), () => token.IsCancellationRequested), token);
    }

    private Task<MatchResult> Match(string path, TemplateMatcher.Pixels frame, CancellationToken token)
    {
        var matcher = Matcher(path);
        return Task.Run(() => matcher.Find(frame, new Rectangle(0, 0, frame.Width, frame.Height), () => token.IsCancellationRequested), token);
    }

    public async Task Step(Bitmap frame, CancellationToken token, Lazy<TemplateMatcher.Pixels> pixels = null)
    {
        pixels = pixels ?? new Lazy<TemplateMatcher.Pixels>(() => new TemplateMatcher.Pixels(frame));
        if (flow != null)
        {
            var live = new LiveHuntFrame(this, frame, pixels, token);
            HuntState previous = flow.State;
            await flow.Tick(live, clock.Elapsed, token);
            if (previous != HuntState.Hunting || flow.State != HuntState.Hunting || live.Acted) return;
        }
        var scores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        string recognized = null;
        bool? hud = null;
        int? health = null;
        foreach (var state in rules)
        {
            var rule = state.Rule;
            bool hit = rule.All;
            if (rule.CombatSignal != null)
            {
                if (!hud.HasValue) hud = await Score(combat.HudImage, pixels, scores, token) >= rule.Threshold;
                if (!hud.Value)
                {
                    signals.Reset();
                    hit = false;
                }
                else if (rule.CombatSignal == "stuck") hit = signals.Unchanged(frame, clock.Elapsed);
                else
                {
                    if (!health.HasValue) health = CombatSignals.ReadHealth(frame, combat);
                    int threshold = rule.CombatSignal == "heal" ? combat.HealHp : combat.ReturnHp;
                    hit = health.HasValue && health.Value <= threshold;
                }
            }
            else
            {
                foreach (string path in rule.Images)
                {
                    bool match = await Score(path, pixels, scores, token) >= rule.Threshold;
                    if (match != rule.All) { hit = match; break; }
                }
                if (hit == rule.All && !String.IsNullOrWhiteSpace(rule.Text))
                {
                    if (recognized == null) recognized = Normalize(await Ocr.Read(frame, token));
                    hit = recognized.IndexOf(Normalize(rule.Text), StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            token.ThrowIfCancellationRequested();
            if (!hit) { state.Hits = 0; state.Latched = false; continue; }
            state.Hits = Math.Min(state.Hits + 1, rule.Consecutive);
            if (state.Hits != rule.Consecutive || (state.Latched && !rule.Repeat) || DateTime.UtcNow < state.Next) continue;
            state.Latched = true;
            if (rule.CombatSignal != "heal") signals.Reset();
            log((dryRun ? "[테스트] " : "") + rule.Name + " 조건 감지");
            try
            {
                await Execute(rule.Actions, rule.Threshold, frame.Size, token);
                log((dryRun ? "[테스트] " : "") + rule.Name + " 완료");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { log(rule.Name + " 중단 — " + error.Message); }
            finally { state.Next = DateTime.UtcNow.AddSeconds(rule.Cooldown); }
            // A second rule must observe a new frame after any action sequence.
            return;
        }
    }

    private async Task<double> Score(string path, Lazy<TemplateMatcher.Pixels> pixels, Dictionary<string, double> scores, CancellationToken token)
    {
        path = CombatOptions.ImagePath(path);
        double score;
        if (scores.TryGetValue(path, out score)) return score;
        score = (await Match(path, pixels.Value, token)).Score;
        scores[path] = score;
        return score;
    }

    private static string Normalize(string text)
    {
        return new string(text.Normalize(NormalizationForm.FormKC).Where(c => !Char.IsWhiteSpace(c)).ToArray());
    }

    public void BreakStreak()
    {
        foreach (var state in rules) state.Hits = 0;
        signals.Reset();
        if (flow != null) flow.TransportLost(clock.Elapsed);
    }

    internal bool IsPaused { get { return flow != null && flow.State == HuntState.Paused; } }
    internal HuntState? State { get { return flow == null ? (HuntState?)null : flow.State; } }

    private sealed class LiveHuntFrame : IHuntFrame, IRouteHuntFrame
    {
        private readonly Automation owner;
        private readonly Bitmap frame;
        private readonly Lazy<TemplateMatcher.Pixels> pixels;
        private readonly CancellationToken token;
        private readonly Dictionary<string, MatchResult> matches = new Dictionary<string, MatchResult>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MatchResult> listMatches = new Dictionary<string, MatchResult>(StringComparer.OrdinalIgnoreCase);
        private bool? hud;
        internal bool Acted;

        internal LiveHuntFrame(Automation owner, Bitmap frame, Lazy<TemplateMatcher.Pixels> pixels, CancellationToken token)
        {
            this.owner = owner; this.frame = frame; this.pixels = pixels; this.token = token;
        }

        private async Task<MatchResult> Result(string reference)
        {
            string path = CombatOptions.ImagePath(reference);
            MatchResult result;
            if (!matches.TryGetValue(path, out result))
            {
                result = await owner.Match(path, pixels.Value, token);
                matches.Add(path, result);
            }
            return result;
        }

        public async Task<bool> Image(string reference)
        {
            return (await Result(reference)).Score >= owner.combat.ImageThreshold;
        }

        public async Task<bool> Signal(HuntSignal signal)
        {
            var rule = owner.flowRules[signal];
            if (rule.Images.Count != 0)
            {
                foreach (var reference in rule.Images)
                {
                    bool matched = await Image(reference);
                    if (matched != rule.All) return !rule.All;
                }
                return rule.All;
            }
            if (!hud.HasValue) hud = await Image(owner.combat.HudImage);
            if (!hud.Value) { owner.lowHp = false; owner.signals.Reset(); return false; }
            if (signal == HuntSignal.Stuck) return owner.signals.Unchanged(frame, owner.clock.Elapsed);
            int? hp = CombatSignals.ReadHealth(frame, owner.combat);
            if (!hp.HasValue) return false;
            if (signal == HuntSignal.Heal) return hp.Value <= owner.combat.HealHp;
            owner.lowHp = hp.Value <= owner.combat.ReturnHp || (owner.lowHp && hp.Value < Math.Min(100, owner.combat.ReturnHp + 5));
            return owner.lowHp;
        }

        public async Task<bool> ListImage(string reference, ScreenArea area)
        {
            return (await ListResult(reference, area)).Score >= owner.combat.ImageThreshold;
        }

        private async Task<MatchResult> ListResult(string reference, ScreenArea area)
        {
            MatchResult result;
            if (listMatches.TryGetValue(reference,out result)) return result;
            var matcher = owner.Matcher(reference);
            var source = pixels.Value;
            var bounds = area != null && area.Valid ? area.Pixels(frame.Size) : new Rectangle(Point.Empty, frame.Size);
            result = await Task.Run(() => matcher.Find(source, bounds, () => token.IsCancellationRequested), token);
            listMatches.Add(reference,result);
            return result;
        }

        public async Task ListTap(string reference, ScreenArea area)
        {
            var result = await ListResult(reference, area);
            if (result.Score < owner.combat.ImageThreshold) throw new InvalidOperationException("사냥터 이름표가 목록에서 사라졌습니다.");
            Acted = true;
            owner.log((owner.dryRun ? "[예정] " : "[실행] ") + "목록에서 사냥터 선택 · " + Path.GetFileName(reference));
            if (!owner.dryRun) await owner.device.Tap(result.Bounds.X + result.Bounds.Width / 2, result.Bounds.Y + result.Bounds.Height / 2, token);
        }

        public Task Motion(LdAction action, CancellationToken cancellation)
        {
            Acted = true;
            if (owner.dryRun) { owner.log("[예정] " + action.Kind + " · " + action.Value); return Task.FromResult(0); }
            return owner.Execute(new List<LdAction> { action }, owner.combat.ImageThreshold, frame.Size, cancellation);
        }

        public async Task Input(LdAction action)
        {
            token.ThrowIfCancellationRequested();
            Acted = true;
            owner.log((owner.dryRun ? "[예정] " : "[실행] ") + action.Kind + " · " + action.Value);
            if (owner.dryRun) return;
            if (action.Kind == "recording")
                await owner.Execute(owner.combat.PurchaseRecording, owner.combat.ImageThreshold, frame.Size, token);
            else if (action.Kind == "imageTap")
            {
                var result = await Result(action.Value);
                if (result.Score < owner.combat.ImageThreshold) throw new InvalidOperationException("입력 기준 이미지가 사라졌습니다.");
                await owner.device.Tap(result.Bounds.X + result.Bounds.Width / 2, result.Bounds.Y + result.Bounds.Height / 2, token);
            }
            else await owner.Execute(new List<LdAction> { action }, owner.combat.ImageThreshold, frame.Size, token);
        }
    }

    private async Task Execute(List<LdAction> actions, int threshold, Size startingSize, CancellationToken token)
    {
        foreach (var action in actions)
        {
            token.ThrowIfCancellationRequested();
            string value = action.Value ?? "";
            log((dryRun ? "[예정] " : "[실행] ") + Labels[Array.IndexOf(Kinds, action.Kind)] + " " +
                ((action.Kind == "waitImage" || action.Kind == "imageTap") ? Path.GetFileName(value) : value));
            if (action.Kind == "route")
            {
                await Execute(plan.RouteActions(Route(value)), threshold, startingSize, token);
                continue;
            }
            if (dryRun) continue;
            switch (action.Kind)
            {
                case "tap":
                case "swipe":
                    var positions = Numbers(value, action.Kind == "tap" ? 2 : 5);
                    using (var current = await device.Capture(token))
                    {
                        if (current.Size != startingSize) throw new InvalidOperationException("화면 크기 또는 방향이 바뀌었습니다.");
                        int x = Position(positions[0], current.Width), y = Position(positions[1], current.Height);
                        if (action.Kind == "tap") await device.Tap(x, y, token);
                        else await device.Swipe(x, y, Position(positions[2], current.Width),
                            Position(positions[3], current.Height), (int)positions[4], token);
                    }
                    break;
                case "key": await device.Key((int)Number(value, 0, 400), token); break;
                case "wait": await Task.Delay((int)Number(value, 0, 86400000), token); break;
                case "imageTap":
                case "waitImage":
                    var timer = Stopwatch.StartNew();
                    bool found = false;
                    do
                    {
                        using (var current = await device.Capture(token))
                        {
                            if (current.Size != startingSize) throw new InvalidOperationException("화면 크기 또는 방향이 바뀌었습니다.");
                            var result = await Match(value, current, token);
                            if (result.Score >= threshold)
                            {
                                if (action.Kind == "imageTap") await device.Tap(result.Bounds.X + result.Bounds.Width / 2,
                                    result.Bounds.Y + result.Bounds.Height / 2, token);
                                found = true;
                                break;
                            }
                        }
                        await Task.Delay(350, token);
                    } while (timer.Elapsed < TimeSpan.FromSeconds(12));
                    if (!found) throw new InvalidOperationException("12초 안에 확인 이미지를 찾지 못했습니다.");
                    break;
            }
        }
    }

    public void Dispose()
    {
        foreach (var matcher in images.Values) matcher.Dispose();
        images.Clear();
    }
}
