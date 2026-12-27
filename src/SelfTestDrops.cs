#if SELFTEST
using System;
using System.Collections;
using System.IO;
using System.Linq;
using CombolandsCoop.Game;
using CombolandsCoop.Net;
using Entities;
using Entities.Data;
using GameState;
using Interaction;
using Library;
using Progression;
using Shared;
using UnityEngine;

namespace CombolandsCoop
{
    // selftest.ps1 -Drops: the guest leaves, crashes and rejoins at awkward moments.
    static partial class SelfTest
    {
        static readonly string Plan = System.Environment.GetEnvironmentVariable("COMBOLANDS_COOP_TEST_PLAN");
        static readonly bool Drops = Plan == "drops" || Plan == "drops2";

        static IEnumerator Gone() { return Until(() => !_link.HasPartner); }
        static TcpLink _link;

        static IEnumerator NewRun(GamePieceCategory[] guilds)
        {
            MonoSingleton<SceneOrchestrator>.Instance.LoadMain();
            yield return Until(() => !MonoSingleton<SceneOrchestrator>.Instance.IsMainCurrentlyLoaded);
            yield return Until(() => MonoSingleton<SceneOrchestrator>.Instance.IsMainCurrentlyLoaded && MonoSingleton<GameController>.HasInstance);
            yield return new WaitForSeconds(2f);
            if (!MonoSingleton<GameController>.Instance.RunHasBeenStarted) MonoSingleton<GameController>.Instance.SelectStartingCategories(guilds, ProgressionRank.Villager);
            MonoSingleton<MilestoneManager>.Instance.StartNextMilestone();
            yield return Until(() => GameHooks.TurnFullyShown);
        }

        static IEnumerator HostTurn()
        {
            int week = MonoSingleton<GameController>.Instance.WeeksSoFar;
            Vector2Int at;
            var tag = PickPlaceable(out at);
            string refusal = GameHooks.PlaceFrom(GameHooks.OwnHand, tag, at);
            if (refusal != null) throw new Exception("host placement refused: " + refusal);
            while (GameHooks.HasMoreToPlace) if (!GameHooks.PlaceHeld(FindSpot(tag))) throw new Exception("no second spot");
            yield return Until(() => MonoSingleton<GameController>.Instance.WeeksSoFar > week && GameHooks.TurnFullyShown);
        }

        static IEnumerator DropsHost()
        {
            yield return new WaitForSeconds(1f);
            foreach (var m in new[] { GameMechanicUnlock.Shop, GameMechanicUnlock.Heirlooms, GameMechanicUnlock.Blueprints, GameMechanicUnlock.BuildingSupplies, GameMechanicUnlock.Potions, GameMechanicUnlock.Gold })
                SerializedMonoSingleton<UnlockStateController>.Instance.ManuallyUnlockMechanic(m);
            MonoSingleton<SceneOrchestrator>.Instance.LoadMain();
            yield return Until(() => MonoSingleton<MilestoneManager>.HasInstance && MonoSingleton<GameController>.HasInstance && MonoSingleton<GameController>.Instance.RunHasBeenStarted);
            yield return new WaitForSeconds(1f);
            MonoSingleton<MilestoneManager>.Instance.StartNextMilestone();
            yield return Until(() => GameHooks.TurnFullyShown);
            MonoSingleton<GameController>.Instance.DebugSetTarget(100000);
            var guilds = MonoSingleton<GameController>.Instance.GetGuildCategories.Concat(MonoSingleton<GameController>.Instance.GetNeutralCategories).ToArray();
            _link = new TcpLink(true);
            _session = GameHooks.Session = new CoopSession(_link, Note);
            Flag("host.listening");

            // The guest sees one city, leaves, and the host plays on alone.
            yield return HostTurn();
            Flag("host.picA", Picture());
            yield return Until(() => Has("guest.leftA"));
            yield return Gone();
            yield return HostTurn();
            yield return HostTurn();
            Note("host played two turns alone");
            int week = MonoSingleton<GameController>.Instance.WeeksSoFar;
            Flag("host.picB", Picture());
            yield return Until(() => MonoSingleton<GameController>.Instance.WeeksSoFar > week && GameHooks.TurnFullyShown);
            Flag("host.picB2", Picture());
            yield return Until(() => Has("guest.leftB"));
            yield return Gone();

            // The guest comes back while the host is in the shop.
            MonoSingleton<MilestoneManager>.Instance.StartNextMilestone();
            yield return Until(() => IC.CurrentInteractionState == IC.Shopping);
            MonoSingleton<ScoreController>.Instance.ChangeMoney(200, null);
            MonoSingleton<UI.ShopPanel>.Instance.Exterior.EnterShop();
            yield return new WaitForSeconds(2f);
            Flag("host.shop");
            yield return Until(() => Has("guest.bought"));
            yield return new WaitForSeconds(1f);
            MonoSingleton<UI.ShopPanel>.Instance.FinishShopping();
            yield return new WaitForSeconds(0.5f);
            yield return Until(() => GameHooks.TurnFullyShown);
            Flag("host.picC", Picture());
            yield return Until(() => Has("guest.leftC"));
            yield return Gone();

            // The run ends without the guest, who comes back to the end screen.
            EndRun(1, false);
            yield return Until(() => Has("guest.run1"));

            // The guest crashes, the host wins and is already in the next run when they return.
            yield return NewRun(guilds);
            Flag("host.picD", Picture());
            yield return Until(() => Has("guest.crash"));
            yield return Gone();
            Note("the guest crashed");
            EndRun(2, true);
            yield return new WaitForSeconds(2f);
            yield return NewRun(guilds);
            Flag("host.picE", Picture());
            Flag("host.run3");
            yield return Until(() => Has("guest.done"));
        }

        // Without the guest's choices, which the host doesn't show while the guest is away.
        static string WithoutGuest(string picture)
        {
            var lines = picture.Split('\n');
            lines[1] = lines[1].Substring(0, lines[1].IndexOf(" / guest has"));
            return string.Join("\n", lines);
        }

        static IEnumerator Matches(string name, string what)
        {
            yield return Until(() => Has("host." + name));
            string want = WithoutGuest(File.ReadAllText(Path.Combine(Dir, "host." + name))), got = "";
            float limit = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < limit && !(MonoSingleton<GameController>.HasInstance && GameHooks.TurnFullyShown && (got = WithoutGuest(Picture())) == want)) yield return null;
            Flag("guest." + name, got);
            Note((got == want ? "PASS " : "FAIL ") + what);
        }

        static void Leave(string flag)
        {
            _link.Leave();
            Note("left");
            Flag(flag);
        }

        static IEnumerator DropsGuest()
        {
            bool back = Plan == "drops2";
            yield return Until(() => Has("host.listening"));
            if (!back)
            {
                SerializedMonoSingleton<UnlockStateController>.Instance.AddXp(GamePieceCategory.Neutral, 30);
                File.WriteAllText(SaveFile("GameState.save"), "solo run");
            }
            _original = File.ReadAllText(SaveFile(back ? "Unlocks.save.before-coop" : "Unlocks.save"));
            string saved = File.ReadAllText(SaveFile("Unlocks.save"));
            _link = new TcpLink(false);
            _session = GameHooks.Session = new CoopSession(_link, Note);
            _link.Connect();
            if (back)
            {
                yield return RunEnds(2, true, saved, true);
                yield return Matches("picE", "guest went on to the host's next run after a crash");
                string achieved = string.Join(" ", _achieved.OrderBy(a => a)), hosts = File.ReadAllText(Path.Combine(Dir, "host.achieved"));
                Note((achieved == hosts && achieved != "" ? "PASS" : "FAIL") + " achievements: guest " + achieved + ", host " + hosts);
                Note(File.ReadAllText(SaveFile("GameState.save")) == "solo run" ? "PASS guest's solo run untouched" : "FAIL guest's solo run changed");
                Flag("guest.done");
                yield break;
            }

            yield return Matches("picA", "guest joined");
            Leave("guest.leftA");
            yield return Until(() => Has("host.picB"));
            _link.Connect();
            yield return Matches("picB", "guest rejoined and has the turns it missed");
            Vector2Int at;
            var tag = PickPlaceable(out at);
            Click(IC, tag, at);
            int shown = _session.StatesShown;
            while (!Has("host.picB2"))
            {
                // Some buildings are placed several times in one turn.
                if (_session.StatesShown > shown && GameHooks.TurnFullyShown && GameHooks.OwnHand.Buildings.Length == 1 && GameHooks.OwnHand.Buildings[0] == tag)
                {
                    shown = _session.StatesShown;
                    Click(IC, tag, FindSpot(tag));
                }
                yield return null;
            }
            yield return Matches("picB2", "guest placed a building after rejoining");
            Leave("guest.leftB");

            yield return Until(() => Has("host.shop"));
            _link.Connect();
            yield return Until(() => ShopHooks.SceneLoaded && IC.CurrentInteractionState == IC.Shopping && ShopHooks.OnSale.Count > 0);
            Note("PASS guest rejoined in the shop: " + string.Join(", ", ShopHooks.OnSale.Values.Select(i => i.Name)));
            yield return new WaitForSeconds(0.5f);
            Photo("-rejoined-shop");
            var item = ShopHooks.OnSale.First(p => !p.Value.IsBooster);
            Press(item.Value);
            yield return Until(() => !ShopHooks.OnSale.ContainsKey(item.Key));
            Flag("guest.bought");
            yield return Matches("picC", "guest followed out of the shop");
            Note(File.ReadAllText(SaveFile("Unlocks.save")) == saved ? "PASS guest's profile untouched by leaving and rejoining" : "FAIL guest's profile changed");
            Leave("guest.leftC");

            yield return Until(() => Has("host.xp1"));
            // The host never hears that this one was saved.
            _link.Lose = MessageKind.RunSaved;
            _link.Connect();
            yield return RunEnds(1, false, saved, true);
            saved = File.ReadAllText(SaveFile("Unlocks.save"));
            _link.Leave();
            yield return new WaitForSeconds(1f);
            _link.Lose = 0;
            _link.Connect();
            yield return Until(() => _lastLog.Contains("already saved"));
            Note(File.ReadAllText(SaveFile("Unlocks.save")) == saved ? "PASS rejoining again added nothing twice" : "FAIL the run was added twice");
            Flag("guest.run1");
            yield return Matches("picD", "guest followed into the next run");
            Flag("guest.crash");
            yield return new WaitForSeconds(20f);
            throw new Exception("the test didn't stop this copy");
        }
    }
}
#endif
