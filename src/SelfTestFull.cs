#if SELFTEST
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CombolandsCoop.Game;
using Entities;
using Entities.Data;
using GameState;
using HarmonyLib;
using Interaction;
using Library;
using Library.UiAnimation;
using Progression;
using Shared;
using UnityEngine;

namespace CombolandsCoop
{
    // selftest.ps1 -Full: whole runs through the game's own milestones, shops, council requests,
    // win, endless play, rewinds and loss. Only the score targets are changed, so it takes minutes.
    static partial class SelfTest
    {
        static readonly bool Full = System.Environment.GetEnvironmentVariable("COMBOLANDS_COOP_TEST_PLAN") == "full";
        const float Speed = 3f;
        static bool _fewWeeks;
        static int _turn, _shops, _quests, _claims, _rewinds, _packs;

        static InteractionController IC { get { return SerializedMonoSingleton<InteractionController>.Instance; } }

        static IEnumerator FullHost()
        {
            yield return new WaitForSeconds(1f);
            foreach (var m in new[] { GameMechanicUnlock.Shop, GameMechanicUnlock.Heirlooms, GameMechanicUnlock.Blueprints, GameMechanicUnlock.BuildingSupplies, GameMechanicUnlock.Potions,
                GameMechanicUnlock.Gold, GameMechanicUnlock.Council, GameMechanicUnlock.Endless, GameMechanicUnlock.Dismisses })
                SerializedMonoSingleton<UnlockStateController>.Instance.ManuallyUnlockMechanic(m);
            foreach (CouncilCharacter c in Enum.GetValues(typeof(CouncilCharacter)))
                if (c != CouncilCharacter.None && c != CouncilCharacter.Wizard && c != CouncilCharacter.Spymaster) SerializedMonoSingleton<UnlockStateController>.Instance.ManuallyUnlockCharacter(c);
            var before = Saved();
            MonoSingleton<SceneOrchestrator>.Instance.LoadMain();
            yield return Until(() => MonoSingleton<MilestoneManager>.HasInstance && MonoSingleton<GameController>.HasInstance && MonoSingleton<GameController>.Instance.RunHasBeenStarted);
            yield return new WaitForSeconds(1f);
            MonoSingleton<MilestoneManager>.Instance.StartNextMilestone();
            yield return Until(() => GameHooks.TurnFullyShown);
            Note("run started");
            _session = GameHooks.Session = new CoopSession(new TcpLink(true), Note);
            Flag("host.listening");
            yield return Until(() => Has("guest.joined"));
            var guilds = MonoSingleton<GameController>.Instance.GetGuildCategories.Concat(MonoSingleton<GameController>.Instance.GetNeutralCategories).ToArray();

            yield return Play(() => IC.CurrentInteractionState == IC.ShowingNewVictoryScreen, false);
            yield return Ended(1, before);
            Note("PASS run 1 reached its real win after " + _turn + " turns, " + _shops + " shops, " + _quests + " council requests, " + _claims + " claimed, " + _packs + " packs");
            var buttons = UnityEngine.Object.FindObjectsByType<UI.EndingScreens.VictoryScreenButtons>(FindObjectsInactive.Include, FindObjectsSortMode.None).First();
            buttons.PressEndlessButton();
            yield return Play(() => MonoSingleton<MilestoneManager>.Instance.EndlessIndex == 1 && GameHooks.TurnFullyShown, false);
            Note("PASS finished an endless milestone");
            _fewWeeks = true;
            yield return Play(() => IC.CurrentInteractionState == IC.ShowingEndlessEndingScreen, true);
            Note("PASS lost in endless play after " + _rewinds + " rewinds");
            Flag("host.endless");
            yield return Until(() => Has("guest.endless"));

            before = Saved();
            _rewinds = 0;
            MonoSingleton<UI.EndingScreen>.Instance.PressRestartButton();
            yield return Until(() => !MonoSingleton<SceneOrchestrator>.Instance.IsMainCurrentlyLoaded);
            yield return Until(() => MonoSingleton<SceneOrchestrator>.Instance.IsMainCurrentlyLoaded && MonoSingleton<GameController>.HasInstance);
            yield return new WaitForSeconds(2f);
            MonoSingleton<GameController>.Instance.SelectStartingCategories(guilds, ProgressionRank.Villager);
            MonoSingleton<MilestoneManager>.Instance.StartNextMilestone();
            yield return Play(() => MonoSingleton<MilestoneManager>.Instance.CurrentMilestoneIndex == 2 && GameHooks.TurnFullyShown, false);
            yield return Play(() => IC.CurrentInteractionState == IC.ShowingNewVictoryScreen, true);
            yield return Ended(2, before);
            Note((_rewinds == 3 ? "PASS" : "FAIL") + " run 2 ran out of weeks and lost for real, " + _rewinds + " rewinds used");
            yield return Until(() => Has("guest.done"));
        }

        static IEnumerator Ended(int run, IO.SerializedUnlockState before)
        {
            string gained = Gained(before, Saved());
            Note("run " + run + " ended, host gained " + gained);
            Flag("host.achieved", string.Join(" ", _achieved.OrderBy(a => a)));
            Flag("host.rank", SerializedMonoSingleton<UnlockStateController>.Instance.Victories.HighestAccessibleRank + "");
            Flag("host.xp" + run, gained);
            yield return ClickThrough("");
        }

        // Plays the host's side with the game's own buttons until something happens.
        static IEnumerator Play(Func<bool> stop, bool lose)
        {
            int here = -1, turns = 0;
            bool rewinding = false;
            var milestones = MonoSingleton<MilestoneManager>.Instance;
            while (!stop())
            {
                var now = IC.CurrentInteractionState;
                if (now == IC.ShowingRewindPanel) { if (!rewinding) { rewinding = true; _rewinds++; } }
                else rewinding = false;

                if (GameHooks.TurnFullyShown)
                {
                    var game = MonoSingleton<GameController>.Instance;
                    int at = milestones.CurrentMilestoneIndex * 100 + milestones.EndlessIndex;
                    if (at != here) { here = at; turns = 0; Note("milestone " + milestones.CurrentMilestoneIndex + (milestones.EndlessIndex > 0 ? " endless " + milestones.EndlessIndex : "")); }
                    int n = ++_turn;
                    Flag("host.pic" + n, Picture());
                    yield return Until(() => Has("guest.pic" + n));
                    // The second building of each milestone finishes it, unless this one is to be lost.
                    game.DebugSetTarget(!lose && ++turns >= 2 ? 1 : 2000000000);
                    if (lose && _fewWeeks) { _fewWeeks = false; game.DebugChangeWeeks(2); }
                    // Completes the council's request, whatever it was, as the second building goes down.
                    var request = MonoSingleton<UI.Quests.CouncilQuestTextArea>.HasInstance ? MonoSingleton<Quests.CouncilQuestController>.Instance.CurrentQuest() : null;
                    if (!lose && turns >= 2 && request != null && !request.Completed) { Note("completing request for " + request.QuestReward.RewardType); request.ProceedQuestByAmount(1000000); }
                    if (n % 2 == 1)
                    {
                        Vector2Int spot;
                        var tag = PickPlaceable(out spot);
                        string refusal = GameHooks.PlaceFrom(GameHooks.OwnHand, tag, spot);
                        if (refusal != null) throw new Exception("host placement refused: " + refusal);
                        while (GameHooks.HasMoreToPlace) if (!GameHooks.PlaceHeld(FindSpot(tag))) throw new Exception("no second spot");
                    }
                    else Flag("host.yourturn" + n);
                    yield return Until(() => !GameHooks.TurnFullyShown && !GameHooks.HasMoreToPlace && IC.CurrentInteractionState != IC.PlacingBuilding);
                    Flag("host.placed" + n);
                }
                else if (now == IC.CompletingMilestone && SerializedMonoSingleton<UI.MilestoneScreen.MilestoneScreen>.Instance.WaitingForClick)
                    SerializedMonoSingleton<UI.MilestoneScreen.MilestoneScreen>.Instance.ProcessClick();
                else if (now == IC.Shopping && MonoSingleton<UI.ShopPanel>.Instance.Exterior.IsShown)
                {
                    int visit = ++_shops;
                    MonoSingleton<UI.ShopPanel>.Instance.Exterior.EnterShop();
                    Flag("host.shop" + visit);
                    float limit = Time.realtimeSinceStartup + 6f;
                    yield return Until(() => Has("guest.bought" + visit) || Time.realtimeSinceStartup > limit);
                    yield return ClosePacks();
                    if (IC.CurrentInteractionState == IC.Shopping)
                    {
                        var item = ShopHooks.HostSale.FirstOrDefault(i => !i.IsBooster && i.CanPurchase());
                        if (item) Press(item);
                        yield return new WaitForSeconds(1f);
                        yield return ClosePacks();
                        MonoSingleton<UI.ShopPanel>.Instance.FinishShopping();
                    }
                    yield return Until(() => IC.CurrentInteractionState != IC.Shopping);
                }
                else if (now == IC.Shopping) throw new Exception("left standing in the shop");
                else if (now == IC.OpeningPack) yield return ClosePacks();
                else if (now == IC.SelectingQuest)
                {
                    yield return Until(() => UnityEngine.Object.FindObjectsByType<UI.Quests.CouncilQuestOptionButton>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length > 0);
                    yield return new WaitForSeconds(0.5f);
                    var panel = MonoSingleton<UI.Quests.QuestSelectionPanel>.Instance;
                    // The host and the guest take turns rerolling and picking.
                    bool mine = _quests % 2 == 0;
                    if (mine)
                    {
                        panel.PressRerollButton();
                        yield return new WaitForSeconds(0.5f);
                    }
                    int shownTo = _quests + 1;
                    Flag("host.council" + shownTo, CouncilHooks.OnScreen);
                    yield return Until(() => Has("guest.council" + shownTo));
                    var option = ((Transform)AccessTools.Field(typeof(UI.Quests.QuestSelectionPanel), "_questOptionsParent").GetValue(panel)).GetComponentsInChildren<UI.Quests.CouncilQuestOptionButton>(true).First();
                    Note("council request: " + option.Quest.Type);
                    _quests++;
                    if (mine)
                    {
                        panel.SelectQuest(option);
                        yield return new WaitForSeconds(1.5f);
                        panel.Confirm();
                    }
                    else
                    {
                        // The guest picks while the host has clicked another one and is looking at the map.
                        panel.SelectQuest(option);
                        panel.PressViewMap();
                        yield return Until(() => CouncilHooks.Current != "");
                        string want = File.ReadAllText(Path.Combine(Dir, "guest.picked" + shownTo));
                        Note((CouncilHooks.Current == want ? "PASS" : "FAIL") + " the guest's council pick was taken");
                    }
                    yield return Until(() => IC.CurrentInteractionState != IC.SelectingQuest);
                }
                else if (now == IC.ClaimingQuestReward)
                {
                    _claims++;
                    MonoSingleton<UI.Quests.CouncilQuestTextArea>.Instance.PressClaimRewardButton();
                    yield return new WaitForSeconds(1.5f);
                    // A full bag or shelf: the game waits for the player to sell something.
                    if (IC.CurrentInteractionState == IC.ClaimingQuestReward && _claims % 3 == 0)
                    {
                        Note("selling to make room");
                        var heirloom = MonoSingleton<ItemHeirloomController>.Instance.Items.FirstOrDefault(i => i);
                        if (heirloom) MonoSingleton<ItemHeirloomController>.Instance.SellItem(heirloom);
                        var thing = MonoSingleton<UI.ConsumablesPanel>.Instance.Slots.Where(x => x.CurrentUiObject).Select(x => x.CurrentUiObject.GetComponent<UI.Consumable>()).FirstOrDefault();
                        if (thing) MonoSingleton<ConsumablesController>.Instance.DestroyConsumable(thing);
                    }
                }
                else if (now == IC.DisplayingMessage)
                {
                    // What any key press does.
                    var message = MonoSingleton<UI.MessagePanel>.Instance;
                    message.StopAllCoroutines();
                    ((UiAnimator)AccessTools.Field(typeof(UI.MessagePanel), "_messageAnimator").GetValue(message)).Hide();
                    milestones.ContinueStartOfMilestoneSequence();
                    yield return Until(() => IC.CurrentInteractionState != IC.DisplayingMessage);
                }
                yield return null;
            }
        }

        // Gives the guest a moment to pick first.
        static IEnumerator ClosePacks()
        {
            while (IC.CurrentInteractionState == IC.OpeningPack)
            {
                yield return Until(() => ShopHooks.PackOpen || IC.CurrentInteractionState != IC.OpeningPack);
                if (!ShopHooks.PackOpen) break;
                float limit = Time.realtimeSinceStartup + 2f;
                yield return Until(() => !ShopHooks.PackOpen || Time.realtimeSinceStartup > limit);
                if (!ShopHooks.PackOpen) { _packs++; continue; }
                string did;
                if (ShopHooks.Act("buy", ShopHooks.Capture().PickIds[0], out did) != null) ShopHooks.Act("skippack", 0, out did);
                _packs++;
                yield return new WaitForSeconds(0.5f);
            }
        }

        // The clicks a player makes on the end screen.
        static IEnumerator ClickThrough(string photo)
        {
            var screen = MonoSingleton<UI.EndingScreens.VictoryScreenSequence>.Instance;
            var popup = MonoSingleton<UI.EndingScreens.UnlockPopup>.Instance;
            var unlocks = MonoSingleton<UI.EndingScreens.UnlockScreenController>.Instance;
            bool first = photo != "", second = first;
            float shown = 0f;
            while (screen && screen.InProgress)
            {
                screen.SpeedUp();
                if (screen.CanHoverOverMilestones && first) { first = false; yield return new WaitForSeconds(0.3f); Photo("-end" + photo); }
                if (popup.gameObject.activeInHierarchy) { yield return new WaitForSeconds(0.4f); popup.PressNext(); }
                if (unlocks.gameObject.activeInHierarchy)
                {
                    unlocks.Sequence.SpeedUp();
                    shown += Time.unscaledDeltaTime;
                    if (shown > 1.5f && !unlocks.Sequence.InProgress) { if (second) { second = false; Photo("-unlocks" + photo); } unlocks.Hide(); }
                }
                yield return null;
            }
        }

        static IEnumerator FullGuest()
        {
            yield return Until(() => Has("host.listening"));
            var link = new TcpLink(false);
            SerializedMonoSingleton<UnlockStateController>.Instance.AddXp(GamePieceCategory.Neutral, 30);
            File.WriteAllText(SaveFile("GameState.save"), "solo run");
            string saved = _original = File.ReadAllText(SaveFile("Unlocks.save"));
            _session = GameHooks.Session = new CoopSession(link, Note);
            link.Connect();

            yield return Until(() => _session.StatesShown == 1 && GameHooks.TurnFullyShown);
            Flag("guest.joined");
            int n = 1, run = 1, visit = 1, same = 0, different = 0, council = 1;
            bool endless = false;
            while (run <= 2)
            {
                if (File.ReadAllText(SaveFile("Unlocks.save")) != saved && !RunEnd.Showing) throw new Exception("the guest's progress file changed outside the end of a run");
                if (RunEnd.Showing)
                {
                    yield return RunEnds(run, run == 1, saved, true);
                    saved = File.ReadAllText(SaveFile("Unlocks.save"));
                    run++;
                }
                else if (!endless && Has("host.endless"))
                {
                    yield return Until(() => _lastLog.Contains("endless run is over"));
                    endless = true;
                    Note(File.ReadAllText(SaveFile("Unlocks.save")) == saved ? "PASS endless play changed nothing in the guest's profile" : "FAIL endless play changed the guest's profile");
                    Flag("guest.endless");
                }
                else if (Has("host.pic" + n))
                {
                    string want = File.ReadAllText(Path.Combine(Dir, "host.pic" + n)), got = "";
                    float limit = Time.realtimeSinceStartup + 25f;
                    while (Time.realtimeSinceStartup < limit)
                    {
                        if (RunEnd.Showing) break;
                        if (MonoSingleton<GameController>.HasInstance && GameHooks.TurnFullyShown && (got = Picture()) == want) break;
                        yield return null;
                    }
                    if (RunEnd.Showing) continue;
                    if (got == want) same++;
                    else
                    {
                        different++;
                        Flag("guest.pic" + n, got);
                        var a = want.Split('\n'); var b = got.Split('\n');
                        Note("DIFF turn " + n + ": " + string.Join(" || ", a.Except(b).Take(3)) + " >>> " + string.Join(" || ", b.Except(a).Take(3)));
                    }
                    Flag("guest.pic" + n, got);
                    int turn = n++;
                    if (turn % 2 == 0)
                    {
                        yield return Until(() => Has("host.yourturn" + turn));
                        Vector2Int at;
                        var tag = PickPlaceable(out at);
                        int shown = _session.StatesShown;
                        Click(IC, tag, at);
                        // Some buildings are placed several times in one turn.
                        while (!Has("host.placed" + turn))
                        {
                            if (_session.StatesShown > shown && GameHooks.TurnFullyShown && GameHooks.OwnHand.Buildings.Length == 1 && GameHooks.OwnHand.Buildings[0] == tag)
                            {
                                shown = _session.StatesShown;
                                Click(IC, tag, FindSpot(tag));
                            }
                            yield return null;
                        }
                    }
                }
                else if (Has("host.council" + council))
                {
                    string want = File.ReadAllText(Path.Combine(Dir, "host.council" + council));
                    float limit = Time.realtimeSinceStartup + 10f;
                    while (CouncilHooks.OnScreen != want && Time.realtimeSinceStartup < limit) yield return null;
                    string got = CouncilHooks.OnScreen;
                    Note((got == want ? "PASS" : "FAIL") + " guest sees the host's council requests" + (got == want ? "" : "\nwant " + want + "\ngot " + got));
                    var chooser = MonoSingleton<UI.Quests.QuestSelectionPanel>.Instance;
                    Flag("guest.council" + council);
                    yield return new WaitForSeconds(1f);
                    if (council == 1) { chooser.SelectQuest(CouncilHooks.Shown[1]); yield return null; Photo("-council"); }
                    if (council % 2 == 0)
                    {
                        chooser.PressRerollButton();
                        yield return Until(() => CouncilHooks.OnScreen != want);
                        Note("PASS guest rerolled the council requests");
                        yield return new WaitForSeconds(0.5f);
                        var pick = CouncilHooks.Shown[1];
                        Flag("guest.picked" + council, CouncilHooks.Save(pick));
                        chooser.SelectQuest(pick);
                        chooser.Confirm();
                    }
                    council++;
                    yield return Until(() => !CouncilHooks.Open);
                }
                else if (ShopHooks.ToPick.Count > 0 && IC.CurrentInteractionState == IC.OpeningPack)
                {
                    var pick = ShopHooks.ToPick.First();
                    Press(pick.Value);
                    float limit = Time.realtimeSinceStartup + 3f;
                    yield return Until(() => !ShopHooks.ToPick.ContainsKey(pick.Key) || Time.realtimeSinceStartup > limit);
                }
                else if (Has("host.shop" + visit) && ShopHooks.SceneLoaded && IC.CurrentInteractionState == IC.Shopping && ShopHooks.OnSale.Count > 0)
                {
                    // Packs on every other visit, single things on the rest.
                    bool packs = visit % 2 == 0;
                    var item = ShopHooks.OnSale.Where(p => p.Value.IsBooster == packs && p.Value.CanPurchase()).Select(p => p.Value).FirstOrDefault();
                    if (item) { Press(item); yield return new WaitForSeconds(1.5f); }
                    Flag("guest.bought" + visit++);
                }
                yield return null;
            }
            Note((different == 0 ? "PASS " : "FAIL ") + same + " turns matched the host's screen, " + different + " didn't");
            Note((council > 1 ? "PASS " : "FAIL ") + (council - 1) + " council choices seen");
            Note((PointsShow.Matched > 0 && PointsShow.Missed == 0 ? "PASS" : "FAIL") + " points counted up to the host's score on " + PointsShow.Matched + " turns, not on " + PointsShow.Missed + ", " + PointsShow.Shown + " numbers shown");
            Note(File.ReadAllText(SaveFile("GameState.save")) == "solo run" ? "PASS guest's solo run untouched" : "FAIL guest's solo run changed");
            string got2 = string.Join(" ", _achieved.OrderBy(a => a)), want2 = File.ReadAllText(Path.Combine(Dir, "host.achieved"));
            Note((got2 == want2 && got2 != "" ? "PASS" : "FAIL") + " achievements: guest " + got2 + ", host " + want2);
            Flag("guest.done");
        }
    }
}
#endif
