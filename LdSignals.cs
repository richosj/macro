using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

public sealed class LdSignalKeys
{
    public string Return, Purchase, Stop;
    public string[] Routes = new string[10];
    public bool Random;
    public bool WatchPk = true, WatchPotion = true, Guard = true;
    public int RetrySeconds = 90;
}

internal static class LdHostKey
{
    [DllImport("user32.dll", SetLastError=true)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr key, IntPtr data);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mode);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    internal static bool Supported(string key)
    {
        if (String.IsNullOrEmpty(key)) return false;
        if (key.Length == 1 && ((key[0] >= '0' && key[0] <= '9') || (key[0] >= 'A' && key[0] <= 'Z'))) return true;
        int f;
        return key.Length <= 3 && key[0] == 'F' && Int32.TryParse(key.Substring(1), out f) && f >= 1 && f <= 24 && key == "F" + f;
    }
    internal static uint VerifiedProcess(IntPtr handle)
    {
        uint pid;
        if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out pid) == 0) return 0;
        try
        {
            using (var process = Process.GetProcessById((int)pid))
                return new[] { "dnplayer", "ldplayer" }.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase)
                    && process.MainWindowHandle == handle ? pid : 0;
        }
        catch { return 0; }
    }
    internal static async Task Send(IntPtr handle, uint pid, string key, CancellationToken token)
    {
        if (!Supported(key) || pid == 0 || VerifiedProcess(handle) != pid)
            throw new IOException("LD 창이 바뀌었거나 키가 잘못됐어요. 해당 LD 창을 다시 선택하세요.");
        token.ThrowIfCancellationRequested();
        uint vk = key.Length == 1 ? key[0] : (uint)(111 + Int32.Parse(key.Substring(1)));
        int data = 1 | ((int)MapVirtualKey(vk, 0) << 16);
        if (!PostMessage(handle, 0x100, (IntPtr)vk, (IntPtr)data))
            throw new IOException("LD 창에 키 신호를 보내지 못했어요.");
        await Task.Delay(45);
        if (VerifiedProcess(handle) != pid || !PostMessage(handle, 0x101, (IntPtr)vk, (IntPtr)(data | unchecked((int)0xC0000000))))
            throw new IOException("LD 창에 키 해제 신호를 보내지 못했어요.");
    }
}

internal sealed class LdSignalCycle
{
    internal enum Stage { Boot, Town, Buying, Going, Hunting, Retry, Halt }
    internal Stage State { get; private set; }
    internal string Error { get; private set; }
    internal string RunningRecording { get; private set; }
    private readonly LdSignalKeys keys;
    private readonly List<int> routes;
    private readonly Queue<int> bag = new Queue<int>();
    private readonly Random random = new Random();
    private int current = -1, tries, stable;
    private bool retry, sawNotBought;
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
    internal async Task Tick(TimeSpan now, bool inTown, bool bought, bool arrived, bool pk, bool empty,
        Func<string,Task> signal)
    {
        if (State != Stage.Boot && State != Stage.Hunting && State != Stage.Halt && State != Stage.Retry && now >= deadline)
        {
            Halt(State == Stage.Town ? "마을 도착 시간 초과" : State == Stage.Buying ? "구매 완료 확인 시간 초과" : "사냥터 도착 확인 시간 초과");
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
                if (retry) Move(Stage.Retry, now, keys.RetrySeconds);
                else
                {
                    sawNotBought = !bought;
                    RunningRecording = keys.Purchase;
                    await signal(keys.Purchase);
                    Move(Stage.Buying, now, buySeconds);
                }
                break;
            case Stage.Buying:
                if (!bought) sawNotBought = true;
                if (!Confirm(sawNotBought && bought)) break;
                RunningRecording = null;
                Choose();
                await signal(Go(now));
                break;
            case Stage.Going:
                if (keys.Guard && pk)
                {
                    await signal(keys.Stop);
                    RunningRecording = null;
                    await signal(keys.Return);
                    retry = true;
                    tries++;
                    Move(Stage.Town, now, 45);
                }
                else if (Confirm(arrived && !inTown))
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
                    retry = false;
                    await signal(keys.Return);
                    Move(Stage.Town, now, 45);
                }
                break;
        }
    }
}

internal sealed class LdSignalWatcher : IDisposable
{
    private readonly Dictionary<string,TemplateMatcher> cache = new Dictionary<string,TemplateMatcher>(StringComparer.OrdinalIgnoreCase);
    private readonly LdPlan plan;
    private readonly LdSignalKeys keys;
    private readonly List<string> supplies = new List<string>();
    private readonly LdSignalCycle cycle;
    private readonly List<int> routes = new List<int>();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    internal LdSignalWatcher(LdPlan plan)
    {
        this.plan = plan;
        keys = plan.SignalKeys;
        try
        {
            RequiredKey(keys.Return, "귀환");
            RequiredKey(keys.Purchase, "물약 구매 재생");
            if (keys.Guard || !String.IsNullOrEmpty(keys.Stop)) RequiredKey(keys.Stop, "녹화 중지");
            if (keys.RetrySeconds < 60 || keys.RetrySeconds > 120) throw new InvalidDataException("PK 후 대기는 60~120초로 설정하세요.");
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var key in new[] { keys.Return, keys.Purchase, keys.Stop }) if (!String.IsNullOrEmpty(key) && !used.Add(key))
                throw new InvalidDataException("귀환, 구매, 중지에는 서로 다른 키를 지정하세요.");
            Need(plan.Combat.TownImage, "마을 도착");
            Need(plan.Combat.BoughtImage, "구매 완료");
            if (String.Equals(plan.Combat.TownImage,plan.Combat.BoughtImage,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("마을 도착과 구매 완료 이미지를 따로 등록하세요.");
            if (keys.Guard || keys.WatchPk) Need(plan.Combat.PkImage, "PK 판정");
            if (keys.WatchPotion) supplies.Add(Need(plan.Combat.PotionImage, "물약 소진"));
            foreach(var item in plan.Combat.SupplyItems())
                if(item.Value != null && item.Value.Enabled) supplies.Add(Need(item.Value.EmptyImage, item.Key + " 소진"));
            for(int i=0;i<plan.AvailableRoutes;i++)
            {
                if ((!keys.Random && i != plan.Route - 1) || (keys.Random && String.IsNullOrEmpty(keys.Routes[i]))) continue;
                RequiredKey(keys.Routes[i], "사냥터 " + (i+1) + " 이동 재생");
                if (!used.Add(keys.Routes[i])) throw new InvalidDataException("사냥터별 재생 키는 서로 달라야 합니다.");
                Need(plan.Combat.HuntImages[i], "사냥터 " + (i+1) + " 도착");
                routes.Add(i);
            }
            if (routes.Count == 0) throw new InvalidDataException("사냥터 이동 녹화 재생 키를 하나 이상 설정하세요.");
            cycle = new LdSignalCycle(keys,routes,Math.Max(5,Math.Min(180,plan.Combat.PurchaseConfirmSeconds)));
        }
        catch { Dispose(); throw; }
    }
    private static void RequiredKey(string key,string label)
    { if(!LdHostKey.Supported(key)) throw new InvalidDataException(label + " 키를 선택하세요."); }
    private string Need(string path,string label)
    {
        if (String.IsNullOrWhiteSpace(path) || !File.Exists(CombatOptions.ImagePath(path)))
            throw new InvalidDataException(label + " 이미지를 등록하세요.");
        if (!cache.ContainsKey(path))
            using(var bitmap = new Bitmap(CombatOptions.ImagePath(path)))
                cache.Add(path,new TemplateMatcher(bitmap,plan.Combat.MatchMultipleScales));
        return path;
    }
    internal LdSignalCycle Cycle { get { return cycle; } }
    internal Task WaitForNextFrame(CancellationToken token) { return Task.Delay(cycle.RetryRemaining(clock.Elapsed), token); }
    internal async Task Tick(Bitmap frame, CancellationToken token, Func<string,Task> signal)
    {
        var state = cycle.State;
        bool[] hits = await Task.Run(() =>
        {
            var pixels = new Lazy<TemplateMatcher.Pixels>(() => new TemplateMatcher.Pixels(frame));
            var area = new Rectangle(0,0,frame.Width,frame.Height);
            var found = new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            Func<string,bool> hit = path =>
            {
                TemplateMatcher pattern;
                bool match;
                if (String.IsNullOrEmpty(path) || !cache.TryGetValue(path,out pattern)) return false;
                if (!found.TryGetValue(path,out match))
                {
                    match = pattern.Find(pixels.Value,area,() => token.IsCancellationRequested).Score >= plan.Combat.ImageThreshold;
                    found.Add(path,match);
                }
                return match;
            };
            return new[] {
                (state == LdSignalCycle.Stage.Town || state == LdSignalCycle.Stage.Going || state == LdSignalCycle.Stage.Retry && keys.RetrySeconds > 0) && hit(plan.Combat.TownImage),
                (state == LdSignalCycle.Stage.Town || state == LdSignalCycle.Stage.Buying) && hit(plan.Combat.BoughtImage),
                state == LdSignalCycle.Stage.Going && hit(plan.Combat.HuntImages[cycle.Route]),
                ((state == LdSignalCycle.Stage.Going && keys.Guard) || (state == LdSignalCycle.Stage.Hunting && keys.WatchPk)) && hit(plan.Combat.PkImage),
                state == LdSignalCycle.Stage.Hunting && supplies.Any(hit) };
        },token);
        token.ThrowIfCancellationRequested();
        await cycle.Tick(clock.Elapsed,hits[0],hits[1],hits[2],hits[3],hits[4],signal);
    }
    public void Dispose() { foreach (var matcher in cache.Values) matcher.Dispose(); cache.Clear(); }
}