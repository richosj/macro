using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

internal static class LdSignalCycleTests
{
    private sealed class Scenario
    {
        internal readonly List<string> Sent = new List<string>();
        internal readonly LdSignalCycle Cycle = new LdSignalCycle(
            new LdSignalKeys { Return = "R", Purchase = "B", Stop = "S", Routes = new[] { "G" }, RetrySeconds = 60 },
            new List<int> { 0 }, 15);
        private TimeSpan now;
        internal Task Tick(bool town = false, bool bought = false, bool arrived = false,
            bool pk = false, bool empty = false, bool hunting = false, int seconds = 1)
        {
            now += TimeSpan.FromSeconds(seconds);
            return Cycle.Tick(now, town, bought, arrived, pk, empty, hunting, key =>
            {
                Sent.Add(key);
                return Task.CompletedTask;
            });
        }
        internal async Task BeginPurchase()
        {
            await Tick();
            await Tick(town: true);
            await Tick(town: true);
        }
        internal async Task FinishPurchaseAndHunt()
        {
            await Tick(bought: true);
            await Tick(bought: true);
            await VerifyHunting();
        }
        internal async Task VerifyHunting()
        {
            await Tick(arrived: true);
            await Tick(arrived: true);
            Assert(Cycle.State == LdSignalCycle.Stage.VerifyingHunt, "arrival alone is not hunting");
            await Tick(hunting: true);
            await Tick(hunting: true);
            Assert(Cycle.State == LdSignalCycle.Stage.Hunting, "two hunting frames confirm");
        }
    }

    private static void Assert(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    public static async Task Main()
    {
        var stale = new Scenario();
        await stale.Tick();
        await stale.Tick(town: true, bought: true);
        await stale.Tick(town: true, bought: true);
        Assert(stale.Cycle.State == LdSignalCycle.Stage.Halt && stale.Sent.SequenceEqual(new[] { "R" }),
            "pre-existing completion cannot trigger purchase or movement");

        var empty = new Scenario();
        await empty.BeginPurchase();
        await empty.Tick(bought: true, empty: true);
        await empty.Tick(bought: true, empty: true);
        await empty.Tick(bought: true, empty: true, seconds: 15);
        Assert(empty.Cycle.State == LdSignalCycle.Stage.Halt && empty.Sent.SequenceEqual(new[] { "R", "B" }),
            "completion while still empty must not send a route key");

        var failedPurchase = new Scenario();
        await failedPurchase.BeginPurchase();
        await failedPurchase.Tick(seconds: 15);
        Assert(failedPurchase.Cycle.State == LdSignalCycle.Stage.Halt && failedPurchase.Sent.SequenceEqual(new[] { "R", "B" }),
            "no completion: halt without replaying purchase");

        var interrupted = new Scenario();
        await interrupted.BeginPurchase();
        await interrupted.Tick(bought: true);
        interrupted.Cycle.LostFrame();
        await interrupted.Tick(bought: true);
        Assert(interrupted.Cycle.State == LdSignalCycle.Stage.Buying, "frame loss breaks consecutive confirmation");
        await interrupted.Tick(bought: true);
        await interrupted.Tick(arrived: true);
        await interrupted.Tick(arrived: true);
        await interrupted.Tick(seconds: 20);
        Assert(interrupted.Cycle.State == LdSignalCycle.Stage.Halt, "arrival without hunting times out");

        var repeated = new Scenario();
        await repeated.BeginPurchase();
        await repeated.FinishPurchaseAndHunt();
        for (int n = 0; n < 3; n++)
        {
            await repeated.Tick(pk: true);
            await repeated.Tick(pk: true);
            await repeated.Tick(town: true);
            await repeated.Tick(town: true);
            await repeated.FinishPurchaseAndHunt();
        }
        await repeated.Tick(pk: true);
        await repeated.Tick(pk: true);
        Assert(repeated.Cycle.State == LdSignalCycle.Stage.Halt && repeated.Sent.Count(x => x == "R") == 4,
            "confirmed hunts must not reset the rolling limit");
        await repeated.Tick(pk: true);
        Assert(repeated.Sent.Count(x => x == "R") == 4, "halted cycle sends no more keys");

        var guard = new Scenario();
        await guard.BeginPurchase();
        await guard.Tick(bought: true);
        await guard.Tick(bought: true);
        for (int n = 0; n < 4; n++)
        {
            await guard.Tick(pk: true);
            await guard.Tick(town: true);
            await guard.Tick(town: true);
            if (n < 3) await guard.Tick(town: true, seconds: 60);
        }
        Assert(guard.Cycle.State == LdSignalCycle.Stage.Halt && guard.Sent.Count(x => x == "S") == 4 &&
            guard.Sent.Count(x => x == "B") == 1 && guard.Sent.Count(x => x == "G") == 4,
            "fourth interrupted route returns to town without repurchase or another route");

        var other = new Scenario();
        await other.BeginPurchase();
        await other.FinishPurchaseAndHunt();
        for (int n = 0; n < 4; n++)
        {
            await other.Tick(empty: true, seconds: 601);
            await other.Tick(empty: true);
            Assert(other.Cycle.State == LdSignalCycle.Stage.Town, "separate instance; old attempts expire");
            await other.Tick(town: true);
            await other.Tick(town: true);
            await other.FinishPurchaseAndHunt();
        }
        Console.WriteLine("PASS: 7 scenario groups (purchase, frame loss, hunting proof, bounded recovery, instance isolation)");
    }
}
