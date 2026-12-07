using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public sealed class LdSignalKeys
{
    public string Return, Purchase, Stop;
    public string[] Routes = new string[10];
    public bool Random;
    public bool WatchPk = true, WatchPotion = true, Guard = true;
    public int RetrySeconds = 90;
}

internal sealed class LdSignalCycle
{
    internal enum Stage { Boot, Town, Buying, Going, Hunting, Retry, Halt, VerifyingHunt }
    internal Stage State { get; private set; }
    internal string Error { get; private set; }
    internal string RunningRecording { get; private set; }
    private readonly LdSignalKeys keys;
    private readonly List<int> routes;
    private readonly Queue<int> bag = new Queue<int>();
    private readonly Random random = new Random();
    private int current = -1, tries, stable;
    private bool retry, stopInTown;
    private static readonly TimeSpan RecoveryWindow = TimeSpan.FromMinutes(10);
    private const int RecoveryLimit = 3;
    private readonly Queue<TimeSpan> recentRecoveries = new Queue<TimeSpan>();
    private TimeSpan deadline;
    private readonly int buySeconds;
    internal LdSignalCycle(LdSignalKeys keys, List<int> routes, int buySeconds)
    {
        this.keys = keys; this.routes = routes; this.buySeconds = buySeconds;
    }
    internal int Route { get { return current; } }
    internal TimeSpan RetryRemaining(TimeSpan now) { return State == Stage.Retry && tries <= 3 && now < deadline ? deadline - now : TimeSpan.Zero; }
    private void Move(Stage next, TimeSpan now, int seconds)
    {
        State = next; deadline = now + TimeSpan.FromSeconds(seconds); stable = 0;
    }
    private bool Confirm(bool value) { if (value) stable++; else stable = 0; return stable >= 2; }
    internal void LostFrame() { stable = 0; }
    private bool AllowRecovery(TimeSpan now)
    {
        while (recentRecoveries.Count > 0 && now - recentRecoveries.Peek() >= RecoveryWindow)
            recentRecoveries.Dequeue();
        if (recentRecoveries.Count >= RecoveryLimit) return false;
        recentRecoveries.Enqueue(now);
        return true;
    }

    private void Halt(string error) { Error = error; State = Stage.Halt; }
    private string Go(TimeSpan now)
    {
        Move(Stage.Going, now, 180);
        RunningRecording = keys.Routes[current];
        return RunningRecording;
    }
    private void Choose()
    {
        if (bag.Count == 0)
        {
            var all = routes.OrderBy(n => random.Next()).ToList();
            if (all.Count > 1 && all[0] == current) { int first = all[0]; all.RemoveAt(0); all.Add(first); }
            foreach (var value in all) bag.Enqueue(value);
        }
        current = bag.Dequeue();
    }
    internal async Task Tick(TimeSpan now, bool inTown, bool bought, bool arrived, bool pk, bool empty, bool hunting,
        Func<string,Task> signal)
    {
        if (State != Stage.Boot && State != Stage.Hunting && State != Stage.Halt && State != Stage.Retry && now >= deadline)
        {
            Halt(State == Stage.Town ? "마을 도착 시간 초과" : State == Stage.Buying ? "구매 완료 확인 시간 초과" : State == Stage.VerifyingHunt ? "자동사냥 진행 확인 시간 초과" : "사냥터 도착 확인 시간 초과");
            return;
        }
        switch (State)
        {
            case Stage.Boot:
                await signal(keys.Return);
                Move(Stage.Town, now, 45);
                break;
            case Stage.Town:
                if (!Confirm(inTown)) break;
                if (stopInTown) { Halt("10분 내 복구 3회 초과 시도로 마을에서 중지합니다."); break; }
                if (retry) Move(Stage.Retry, now, keys.RetrySeconds);
                else
                {
                    if (bought) { Halt("구매 전부터 완료 표시가 보여 구매 키를 보내지 않습니다."); break; }
                    RunningRecording = keys.Purchase;
                    await signal(keys.Purchase);
                    Move(Stage.Buying, now, buySeconds);
                }
                break;
            case Stage.Buying:
                if (!Confirm(bought && !empty)) break;
                RunningRecording = null;
                Choose();
                await signal(Go(now));
                break;
            case Stage.Going:
            case Stage.VerifyingHunt:
                if (keys.Guard && pk)
                {
                    await signal(keys.Stop);
                    RunningRecording = null;
                    await signal(keys.Return);
                    retry = true;
                    stopInTown = !AllowRecovery(now);
                    tries++;
                    Move(Stage.Town, now, 45);
                }
                else if (State == Stage.Going)
                {
                    if (Confirm(arrived && !inTown)) Move(Stage.VerifyingHunt, now, 20);
                }
                else if (Confirm(hunting && !inTown))
                {
                    RunningRecording = null;
                    tries = 0;
                    retry = false;
                    Move(Stage.Hunting, now, 0);
                }
                break;
            case Stage.Retry:
                if (tries > 3) { Halt("이동 중 PK가 반복됐어요. 마을에서 중지합니다."); break; }
                if (now >= deadline)
                {
                    if (!inTown) { Halt("마을 화면이 달라져 이동을 재개하지 않습니다."); break; }
                    await signal(Go(now));
                }
                break;
            case Stage.Hunting:
                if (Confirm((keys.WatchPk && pk) || empty))
                {
                    if (!AllowRecovery(now)) { Halt("10분 내 복구 3회 초과 시도로 추가 귀환 없이 중지합니다."); break; }
                    retry = false;
                    await signal(keys.Return);
                    Move(Stage.Town, now, 45);
                }
                break;
        }
    }
}
