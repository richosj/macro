using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

internal enum HuntState { Unknown, Hunting, Returning, Shopping, Dead, Moving, Resuming, Disconnected, Paused, Daily }
internal enum HuntSignal { Dead, Pk, LowHp, Potion, Stuck, Heal }

internal interface IHuntFrame
{
    Task<bool> Signal(HuntSignal signal);
    Task<bool> Image(string reference);
    Task Input(LdAction action);
}

internal sealed class HuntFlow
{
    internal sealed class Settings
    {
        internal readonly Dictionary<HuntSignal, List<LdAction>> Actions = new Dictionary<HuntSignal, List<LdAction>>();
        internal List<LdAction> Route = new List<LdAction>();
        internal string Arrival, ResumeButton, Hunting, Popup, Disconnect, Reconnect;
        internal int PurchaseConfirmSeconds = 30;
        internal DailyWork Daily;
        internal DailyLedger Ledger;
        internal Func<DateTime> LocalTime = () => DateTime.Now;
    }

    private sealed class Stage
    {
        internal HuntState State;
        internal LdAction Action;
    }

    private readonly Settings settings;
    private readonly Action<string> log;
    private readonly Dictionary<HuntSignal, int> hits = new Dictionary<HuntSignal, int>();
    private readonly HashSet<HuntSignal> latched = new HashSet<HuntSignal>();
    private readonly List<Stage> steps = new List<Stage>();
    private static readonly HuntSignal[] Priority =
        { HuntSignal.Dead, HuntSignal.Pk, HuntSignal.LowHp, HuntSignal.Potion, HuntSignal.Stuck, HuntSignal.Heal };
    private int index, recoveryAttempts, reconnectAttempts, deathAttempts, huntingHits, disconnectedHits;
    private bool stageReady, wasDisconnected;
    private TimeSpan stageSince, stateSince, recoveryAt, lastHeal, lastDeath, lastConfirmedCycle;
    private HuntSignal? cause;
    private bool countCycle;
    private DailyTask dailyTask;
    private string dailyName, dailyDay;
    private bool dailyAlreadyDone;
    private TimeSpan nextDaily;

    internal HuntFlow(Settings settings, Action<string> log)
    {
        this.settings = settings;
        this.log = log;
        lastHeal = TimeSpan.FromSeconds(-10);
    }

    internal HuntState State { get; private set; }
    internal int Completed { get; private set; }
    internal string Expected { get; private set; }

    internal void TransportLost(TimeSpan now)
    {
        if (State == HuntState.Paused || wasDisconnected) return;
        if (steps.Exists(s => s.Action.Kind == "recording"))
        {
            Fail(now, "녹화 복귀 중 ADB 연결이 끊겼습니다. 자동 재실행하지 않습니다.");
            return;
        }
        wasDisconnected = true;
        hits.Clear();
        CancelSequence();
        Enter(HuntState.Disconnected, now, "ADB 연결 끊김");
    }

    internal async Task Tick(IHuntFrame frame, TimeSpan now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (State == HuntState.Paused) return;
        if (wasDisconnected)
        {
            wasDisconnected = false;
            recoveryAttempts = reconnectAttempts = 0;
            Enter(HuntState.Unknown, now, "ADB 연결 복구");
        }
        if (await Seen(frame, settings.Disconnect))
        {
            if (++disconnectedHits < 2) return;
            if (steps.Exists(s => s.Action.Kind == "recording"))
            {
                Fail(now, "녹화 복귀 중 게임 연결이 끊겼습니다. 자동 재실행하지 않습니다.");
                return;
            }
            if (State != HuntState.Disconnected)
            {
                CancelSequence();
                Enter(HuntState.Disconnected, now, "게임 연결 끊김 감지");
                recoveryAt = now;
                reconnectAttempts = 0;
            }
            if (now < recoveryAt) return;
            if (reconnectAttempts >= 2 || now - stateSince >= TimeSpan.FromSeconds(35))
            {
                Enter(HuntState.Paused, now, "재접속 확인 실패");
                return;
            }
            if (await Seen(frame, settings.Reconnect))
            {
                await frame.Input(ActionOf("imageTap", settings.Reconnect));
                reconnectAttempts++;
                recoveryAt = now.Add(TimeSpan.FromSeconds(8));
            }
            return;
        }
        disconnectedHits = 0;
        if (State == HuntState.Disconnected) Enter(HuntState.Unknown, now, "게임 재접속 화면 재확인");

        foreach (var signal in Priority)
        {
            List<LdAction> actions;
            if (!settings.Actions.TryGetValue(signal, out actions) || actions.Count == 0) continue;
            if (signal != HuntSignal.Dead && signal != HuntSignal.Pk && signal != HuntSignal.LowHp && State != HuntState.Hunting) continue;
            if (!await frame.Signal(signal))
            {
                hits[signal] = 0;
                latched.Remove(signal);
                continue;
            }
            int count;
            hits.TryGetValue(signal, out count);
            hits[signal] = Math.Min(2, count + 1);
            if (hits[signal] < 2 || cause == signal || (cause == HuntSignal.Dead && signal != HuntSignal.Dead) ||
                (signal != HuntSignal.Heal && latched.Contains(signal))) continue;
            if ((signal == HuntSignal.Pk || signal == HuntSignal.LowHp) &&
                (State == HuntState.Returning || State == HuntState.Shopping ||
                 steps.Exists(s => s.Action.Kind == "recording"))) continue;
            if (signal == HuntSignal.Heal)
            {
                if (now - lastHeal < TimeSpan.FromSeconds(3)) continue;
                lastHeal = now;
                await frame.Input(actions[0]);
                return;
            }
            if (signal == HuntSignal.Dead)
            {
                if (now - lastDeath > TimeSpan.FromMinutes(2)) deathAttempts = 0;
                lastDeath = now;
                if (++deathAttempts > 2) { Enter(HuntState.Paused, now, "2분 내 반복 사망"); return; }
            }
            latched.Add(signal);
            Start(signal, actions, now);
            break;
        }

        if (steps.Count != 0)
        {
            await Advance(frame, now, token);
            return;
        }
        if (State == HuntState.Hunting)
        {
            if (await Seen(frame, settings.Hunting))
            {
                lastConfirmedCycle = now;
                if (StartDaily(now)) await Advance(frame, now, token);
                return;
            }
            if (now - lastConfirmedCycle < TimeSpan.FromSeconds(2)) return;
            Enter(HuntState.Unknown, now, "사냥 상태 표시를 잃음");
        }
        if (await Seen(frame, settings.Hunting))
        {
            if (++huntingHits >= 2) Hunting(now);
            return;
        }
        huntingHits = 0;
        if (now < recoveryAt) return;
        if (recoveryAttempts < 2 && await Seen(frame, settings.Arrival) && await Seen(frame, settings.ResumeButton))
        {
            await frame.Input(ActionOf("imageTap", settings.ResumeButton));
            recoveryAttempts++;
            recoveryAt = now.Add(TimeSpan.FromSeconds(5));
            return;
        }
        if (now - stateSince < TimeSpan.FromSeconds(12)) return;
        if (recoveryAttempts >= 2 || now - stateSince >= TimeSpan.FromSeconds(30))
        {
            Enter(HuntState.Paused, now, "화면 확인 및 복구 한도 초과");
            return;
        }
        if (await Seen(frame, settings.Popup))
            await frame.Input(ActionOf("imageTap", settings.Popup));
        else
            await frame.Input(ActionOf("key", "4"));
        recoveryAttempts++;
        recoveryAt = now.Add(TimeSpan.FromSeconds(5));
    }

    private bool StartDaily(TimeSpan now)
    {
        var daily = settings.Daily;
        if (daily == null || !daily.Active || now < nextDaily) return false;
        string day = daily.Day(settings.LocalTime());
        foreach (var pair in new[] {
            new KeyValuePair<string, DailyTask>("출석체크", daily.Attendance),
            new KeyValuePair<string, DailyTask>("혈맹기부", daily.Donation) })
        {
            if (pair.Value == null || !pair.Value.Enabled || settings.Ledger.Recorded(pair.Key, day)) continue;
            CancelSequence();
            dailyTask = pair.Value;
            dailyName = pair.Key;
            dailyDay = day;
            steps.Add(new Stage { State = HuntState.Daily, Action = ActionOf("imageTap", dailyTask.Menu) });
            steps.Add(new Stage { State = HuntState.Daily, Action = ActionOf("dailyAction", dailyTask.Action) });
            if (!String.IsNullOrWhiteSpace(dailyTask.Confirm))
                steps.Add(new Stage { State = HuntState.Daily, Action = ActionOf("dailyConfirm", dailyTask.Confirm) });
            steps.Add(new Stage { State = HuntState.Daily, Action = ActionOf("dailyDone", dailyTask.Done) });
            steps.Add(new Stage { State = HuntState.Daily, Action = ActionOf("imageTap", dailyTask.Close) });
            steps.Add(new Stage { State = HuntState.Resuming, Action = ActionOf("resume", settings.ResumeButton) });
            steps.Add(new Stage { State = HuntState.Resuming, Action = ActionOf("verify", settings.Hunting) });
            Enter(HuntState.Daily, now, dailyName);
            return true;
        }
        return false;
    }

    private void Start(HuntSignal signal, List<LdAction> actions, TimeSpan now)
    {
        CancelSequence();
        recoveryAttempts = 0;
        cause = signal;
        countCycle = true;
        HuntState current = signal == HuntSignal.Dead ? HuntState.Dead : HuntState.Returning;
        foreach (var action in actions)
        {
            if (action.Kind == "route") break;
            if (action.Kind == "recording") current = HuntState.Shopping;
            if (signal == HuntSignal.Potion && action.Kind == "imageTap" && current == HuntState.Returning &&
                steps.Exists(s => s.Action.Kind == "waitImage")) current = HuntState.Shopping;
            steps.Add(new Stage { State = current, Action = action });
        }
        foreach (var action in settings.Route) steps.Add(new Stage { State = HuntState.Moving, Action = action });
        steps.Add(new Stage { State = HuntState.Moving, Action = ActionOf("waitImage", settings.Arrival) });
        steps.Add(new Stage { State = HuntState.Resuming, Action = ActionOf("resume", settings.ResumeButton) });
        steps.Add(new Stage { State = HuntState.Resuming, Action = ActionOf("verify", settings.Hunting) });
        Enter(steps[0].State, now, signal.ToString());
    }

    private async Task Advance(IHuntFrame frame, TimeSpan now, CancellationToken token)
    {
        var stage = steps[index];
        if (!stageReady)
        {
            stageSince = now;
            stageReady = true;
            huntingHits = 0;
            if (State != stage.State) Enter(stage.State, now, null);
            Expected = stage.Action.Value;
        }
        var action = stage.Action;
        if (action.Kind == "dailyAction" || action.Kind == "dailyConfirm" || action.Kind == "dailyDone")
        {
            try
            {
                if (await AdvanceDaily(frame, action, token)) { Next(now); return; }
                if (now - stageSince >= TimeSpan.FromSeconds(12)) Fail(now, "일일 작업 확인 시간 초과 · " + action.Value);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { Fail(now, error.Message); }
            return;
        }
        if (action.Kind == "recording")
        {
            try
            {
                if (await Seen(frame, action.Value))
                    throw new InvalidOperationException("녹화 전부터 구매 완료 이미지가 보입니다. 새 구매를 구분할 수 있는 PNG를 등록하세요.");
                await frame.Input(action);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { Fail(now, error.Message); return; }
        }
        else if (action.Kind == "purchaseDone")
        {
            if (!await Seen(frame, action.Value))
            {
                if (now - stageSince < TimeSpan.FromSeconds(settings.PurchaseConfirmSeconds)) return;
                Fail(now, "구매 완료 확인 시간 초과 · 녹화를 재실행하지 않습니다.");
                return;
            }
        }
        else if (action.Kind == "wait")
        {
            if (now - stageSince < TimeSpan.FromMilliseconds(Int32.Parse(action.Value))) return;
        }
        else if (action.Kind == "verify" || action.Kind == "resume" || action.Kind == "waitImage" || action.Kind == "imageTap")
        {
            if (action.Kind == "resume" && await Seen(frame, settings.Hunting)) { Next(now); return; }
            if (!await Seen(frame, action.Value))
            {
                huntingHits = 0;
                if (now - stageSince < TimeSpan.FromSeconds(12)) return;
                Fail(now, "확인 시간 초과 · " + action.Value);
                return;
            }
            if (action.Kind == "verify" && ++huntingHits < 2) return;
            if (action.Kind == "imageTap" || action.Kind == "resume")
            {
                try { await frame.Input(ActionOf("imageTap", action.Value)); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { Fail(now, error.Message); return; }
            }
        }
        else
        {
            token.ThrowIfCancellationRequested();
            try { await frame.Input(action); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { Fail(now, error.Message); return; }
        }
        Next(now);
    }

    private async Task<bool> AdvanceDaily(IHuntFrame frame, LdAction step, CancellationToken token)
    {
        if (step.Kind == "dailyDone")
        {
            if (!dailyAlreadyDone && !await Seen(frame, dailyTask.Done)) return false;
            settings.Ledger.Set(dailyName, dailyDay, true);
            log(dailyName + (dailyAlreadyDone ? " · 이미 완료됨" : " · 완료 확인"));
            return true;
        }
        if (dailyAlreadyDone || await Seen(frame, dailyTask.Done))
        {
            if (step.Kind == "dailyAction") dailyAlreadyDone = true;
            return true;
        }
        if (!await Seen(frame, step.Value)) return false;
        token.ThrowIfCancellationRequested();
        if (settings.Daily.Day(settings.LocalTime()) != dailyDay)
            throw new InvalidOperationException("일일 초기화 시간이 지나 작업을 중단했습니다.");
        if (step.Kind == "dailyAction" && !settings.Ledger.Set(dailyName, dailyDay, false))
            throw new InvalidOperationException("이미 실행 기록이 있는 일일 작업입니다.");
        await frame.Input(ActionOf("imageTap", step.Value));
        return true;
    }

    private void Next(TimeSpan now)
    {
        stageReady = false;
        if (++index == steps.Count)
        {
            if (countCycle) Completed++;
            CancelSequence();
            Hunting(now);
        }
    }

    private void Hunting(TimeSpan now)
    {
        lastConfirmedCycle = now;
        recoveryAttempts = 0;
        Enter(HuntState.Hunting, now, "사냥 확인 · 완료 " + Completed + "회");
    }

    private void Fail(TimeSpan now, string reason)
    {
        if (steps.Exists(s => s.Action.Kind == "recording"))
        {
            CancelSequence();
            Enter(HuntState.Paused, now, reason);
            return;
        }
        if (dailyTask != null) nextDaily = now.Add(TimeSpan.FromMinutes(1));
        CancelSequence();
        recoveryAttempts = 0;
        recoveryAt = now;
        Enter(HuntState.Unknown, now, reason);
    }

    private void CancelSequence()
    {
        steps.Clear(); index = 0; stageReady = false; cause = null; countCycle = false; huntingHits = 0;
        dailyTask = null; dailyName = dailyDay = null; dailyAlreadyDone = false;
    }

    private void Enter(HuntState state, TimeSpan now, string reason)
    {
        State = state;
        stateSince = now;
        Expected = null;
        log(state + (reason == null ? "" : " · " + reason));
    }

    private static Task<bool> Seen(IHuntFrame frame, string image)
    {
        return String.IsNullOrEmpty(image) ? Task.FromResult(false) : frame.Image(image);
    }

    internal static LdAction ActionOf(string kind, string value) { return new LdAction { Kind = kind, Value = value }; }
}
