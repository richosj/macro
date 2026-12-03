using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal static class VerifyCombat
{
    private static readonly Rectangle Hud = new Rectangle(12, 12, 36, 36);
    private static readonly Rectangle Hp = new Rectangle(60, 25, 120, 12);
    private static readonly Rectangle Location = new Rectangle(12, 65, 78, 18);
    private static readonly Rectangle Experience = new Rectangle(103, 65, 90, 12);

    [STAThread]
    private static int Main()
    {
        try
        {
            Verify().GetAwaiter().GetResult();
            using (var editor = new CombatEditor(new LdPlan(), null, AppDomain.CurrentDomain.BaseDirectory, bitmap => null))
                Require(editor.Text == "자동사냥 상세 설정", "options editor opens with no manual capture");
            Console.WriteLine("PASS: health calibration and priorities, portable options, PK/death/potion sequence, stuck reset, combat options UI");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static async Task Verify()
    {
        using (var frame = Frame(40, 20, 35))
        using (var noHud = Frame(40, 20, 35, false))
        using (var moved = Frame(40, 42, 35))
        using (var xp = Frame(40, 20, 48))
        {
            string reference = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hud.png");
            using (var crop = frame.Clone(Hud, PixelFormat.Format32bppArgb)) crop.Save(reference, ImageFormat.Png);
            var plan = new LdPlan { Route = 3 };
            var config = plan.Combat;
            config.HudImage = "hud.png";
            config.HpBar = Area(Hp, frame.Size);
            config.HpFilled = Color.Crimson.ToArgb();
            config.HpEmpty = Color.Navy.ToArgb();
            config.Location = Area(Location, frame.Size);
            config.Experience = Area(Experience, frame.Size);
            config.Slots[2] = new ScreenPoint { X = .20, Y = .25 };
            config.Slots[6] = new ScreenPoint { X = .70, Y = .75 };
            config.HealSlot = 3; config.ReturnSlot = 7;
            config.Heal = config.HpReturn = true;
            config.HealHp = 50; config.ReturnHp = 45;
            Require(Math.Abs(CombatSignals.ReadHealth(frame, config).Value - 40) <= 1, "health coverage");
            using (var unexpected = new Bitmap(frame.Width, frame.Height))
                Require(!CombatSignals.ReadHealth(unexpected, config).HasValue, "unknown pixels disarm health");
            var messages = new List<string>();
            using (var engine = new Automation(plan, null, true, messages.Add))
            {
                await engine.Step(noHud, CancellationToken.None);
                await engine.Step(noHud, CancellationToken.None);
                Require(messages.Count == 0, "health disarmed without HUD image");
                await engine.Step(frame, CancellationToken.None);
                await engine.Step(frame, CancellationToken.None);
                Require(messages.Any(m => m.Contains("70.0000, 75.0000")) && messages.All(m => !m.Contains("자동 힐")),
                    "low HP return has precedence and uses slot 7");
            }
            config.HpReturn = false;
            messages.Clear();
            using (var engine = new Automation(plan, null, true, messages.Add))
            {
                await engine.Step(frame, CancellationToken.None);
                await engine.Step(frame, CancellationToken.None);
                Require(messages.Any(m => m.Contains("20.0000, 25.0000")), "heal uses slot 3");
            }
            config.Heal = false;

            config.StuckMinutes = 1;
            var watch = new CombatSignals(config);
            for (int elapsed = 0; elapsed < 60; elapsed += 15)
                Require(!watch.Unchanged(frame, TimeSpan.FromSeconds(elapsed)), "stuck waits the full interval");
            Require(watch.Unchanged(frame, TimeSpan.FromSeconds(60)), "stuck if location and experience are both unchanged");
            Require(!watch.Unchanged(moved, TimeSpan.FromSeconds(61)), "location change resets");
            Require(!watch.Unchanged(xp, TimeSpan.FromSeconds(62)), "experience change resets");
            Require(!watch.Unchanged(xp, TimeSpan.FromSeconds(130)), "capture gap disarms timer");

            config.ReturnMinutes = 4; config.PotionMinutes = 7;
            config.ReturnConfirmButton = config.TownImage = config.PkImage = config.PotionImage = "hud.png";
            config.Death = true;
            config.DeathImage = config.ReviveButton = config.RevivedImage = config.HuntImages[2] = "hud.png";
            config.ShopButton = config.PotionItem = config.BuyButton = config.PurchaseConfirmButton = config.BoughtImage = "hud.png";
            plan.Rules[0].Enabled = plan.Rules[1].Enabled = true;
            plan.Routes[2].Add(new LdAction { Kind = "key", Value = "66" });
            var rules = CombatRules.For(plan).ToArray();
            Require(rules[0].Actions.Select(a => a.Kind).SequenceEqual(new[] { "imageTap", "waitImage", "route", "waitImage" }), "revival plus route arrival image");
            Require(rules[1].Actions.Select(a => a.Kind).SequenceEqual(new[] { "tap", "imageTap", "waitImage", "wait" })
                && rules[1].Actions.Last().Value == "240000", "PK return and configured delay");
            Require(rules[2].Actions.Select(a => a.Kind).SequenceEqual(new[] { "tap", "imageTap", "waitImage", "imageTap",
                "imageTap", "imageTap", "imageTap", "waitImage", "wait" }) && rules[2].Actions.Last().Value == "420000",
                "potion depletion returns, buys, confirms, and waits");
            var codec = LdPlan.Codec();
            var saved = codec.Deserialize<LdPlan>(codec.Serialize(plan));
            Require(saved.Combat.HuntImages[2] == "hud.png" && saved.Combat.Slots[6].X == .70 &&
                File.Exists(CombatOptions.ImagePath(saved.Combat.PotionImage)), "persisted editable image references resolve beside exe");
            Require(codec.Deserialize<LdPlan>("{\"Route\":2}").Combat.ImageThreshold == 92, "legacy plans obtain defaults");
        }
    }

    private static Bitmap Frame(int hp, int location, int xp, bool showHud = true)
    {
        var frame = new Bitmap(230, 128, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(frame))
        {
            g.Clear(Color.White);
            if (showHud)
            {
                g.FillRectangle(Brushes.DarkGreen, 15, 15, 28, 28);
                g.FillRectangle(Brushes.Gold, 20, 18, 6, 20);
            }
            g.FillRectangle(Brushes.Navy, Hp);
            g.FillRectangle(Brushes.Crimson, Hp.X, Hp.Y, Hp.Width * hp / 100, Hp.Height);
            g.FillRectangle(Brushes.DarkRed, Location.X + location, Location.Y, 8, 13);
            g.FillRectangle(Brushes.ForestGreen, Experience.X, Experience.Y, xp, Experience.Height);
        }
        return frame;
    }

    private static ScreenArea Area(Rectangle r, Size size)
    {
        return new ScreenArea { X = (double)r.X / size.Width, Y = (double)r.Y / size.Height,
            Width = (double)r.Width / size.Width, Height = (double)r.Height / size.Height };
    }

    private static void Require(bool pass, string name)
    {
        if (!pass) throw new Exception("Failed: " + name);
    }
}
