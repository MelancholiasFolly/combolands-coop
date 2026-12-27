#if SELFTEST
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CombolandsCoop.Game;
using Entities;
using Entities.Data;
using Environment;
using GameState;
using GameState.Data;
using HarmonyLib;
using Interaction;
using Interaction.InteractionStates;
using Library;
using UnityEngine;

namespace CombolandsCoop
{
    // The guest uses every kind of item, removes, dismisses and sells, through the game's own
    // buttons and cursors. Both screens are compared after each step.
    static partial class SelfTest
    {
        static readonly GameTag[] Items =
        {
            GameTag.BsStatModMult, GameTag.BsStatModRange, GameTag.BsStatModCooldown, GameTag.BsGoldPaint, GameTag.BsRedPaint, GameTag.BsSpectralPaint,
            GameTag.SpellTrigger, GameTag.SpellTransformBuildingIntoCopy, GameTag.SpellMoveBuilding, GameTag.SpellGainBlueprint, GameTag.SpellRemoveBuildingGainVote,
            GameTag.SpellGainHeirloomSlot, GameTag.SpellCreateRandomHeirloom, GameTag.SpellCreateRandomVotes, GameTag.SpellCreateRandomBuildingSupplies,
            GameTag.SpellGainGoldSellValue, GameTag.FavourDruid, GameTag.WheatField, GameTag.WheatField, GameTag.SpellPlaceAnywhere, GameTag.Herbalist
        };

        static bool _clicking;
        static bool FakeClick(ref bool __result) { __result = _clicking; return false; }

        static IEnumerable<UI.Consumable> Bag
        {
            get { return MonoSingleton<UI.ConsumablesPanel>.Instance.Slots.Where(s => s.CurrentUiObject).Select(s => s.CurrentUiObject.GetComponent<UI.Consumable>()); }
        }

        static IEnumerator HostItems()
        {
            var score = MonoSingleton<ScoreController>.Instance;
            var bag = MonoSingleton<UI.ConsumablesPanel>.Instance;
            // Neither is there on a new profile.
            while (bag.Slots.Count < 6) bag.CreateConsumableSlot();
            SerializedMonoSingleton<Progression.UnlockStateController>.Instance.ManuallyUnlockMechanic(GameMechanicUnlock.Dismisses);
            score.ChangeRemoves(1, null, false);
            // A new profile has only four buildings, so one is left.
            score.ChangeDismisses(3);
            _session.SuppliesChanged();
            yield return new WaitForSeconds(1f);
            yield return BadData("host", "guest", BadForGuest());
            string mine = GameHooks.OwnHand + "";
            for (int step = 0; step < Items.Length + 3; step++)
            {
                // Before the items: a remove and four dismisses. After them: selling everything.
                if (step == 2)
                {
                    SerializedMonoSingleton<BuildingPool>.Instance.DismissedTags.Clear();
                    // Something that looks for a kind of building, for the paint that changes the kind.
                    var picky = Enum.GetValues(typeof(GameTag)).Cast<GameTag>().Where(t => t != GameTag.None && t.IsBuildingTag()).First(t =>
                    {
                        var b = Entities.BuildingBehaviours.BuildingBehaviours.Instance.GetBehaviourFor(t);
                        return b != null && b.GetBehaviourTargetCategories().Count > 0;
                    });
                    var at = FindSpot(picky);
                    Note("host adds " + picky + " at " + at);
                    MonoSingleton<BuildingController>.Instance.InstantiateAndBuildBuildingAt(picky, at.x, at.y, true, false, null);
                }
                if (step >= 2 && step < Items.Length + 2) bag.AddConsumable(Items[step - 2], Items[step - 2] == GameTag.WheatField ? 3 : 0);
                _session.SuppliesChanged();
                Flag("host.item" + step);
                int s = step;
                yield return Until(() => Has("guest.item" + s));
                yield return new WaitForSeconds(0.3f);
                yield return Until(() => GameHooks.TurnFullyShown);
                Flag("host.itempicture" + step, Picture());
                Flag("host.itemdone" + step);
                yield return Until(() => Has("guest.itemdone" + s));
            }
            Note((GameHooks.OwnHand + "" == mine ? "PASS" : "FAIL") + " the host's choices stayed the same all along");
        }

        // A click on the map at this spot, in whatever the player is doing.
        static void ClickMap(Vector2Int at)
        {
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            var tile = SerializedMonoSingleton<MapController>.Instance.Grid.GetTile(at);
            _clicking = true;
            try { ic.CurrentInteractionState.OnUpdate(new Vector3(at.x, at.y), at, tile, true); }
            finally { _clicking = false; }
        }

        static Tile Target(Func<Tile, bool> also = null)
        {
            var map = SerializedMonoSingleton<MapController>.Instance;
            var state = SerializedMonoSingleton<InteractionController>.Instance.CurrentInteractionState;
            var valid = AccessTools.Method(state.GetType(), "IsTargetTileValid");
            for (int x = 0; x < map.Width; x++)
                for (int y = 0; y < map.Height; y++)
                {
                    var tile = map.Grid.GetTile(x, y);
                    if (tile != null && (bool)valid.Invoke(state, new object[] { tile }) && (also == null || also(tile))) return tile;
                }
            return null;
        }

        static void PressOn(UI.ConsumableAndHeirloomUsePanel panel, Component thing, bool sell)
        {
            var click = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
            thing.GetComponent<UnityEngine.EventSystems.IPointerClickHandler>().OnPointerClick(click);
            if (sell) panel.PressSellButton(); else panel.PressUseButton();
        }

        static IEnumerator GuestItems(Harmony harmony)
        {
            harmony.Patch(AccessTools.PropertyGetter(typeof(InputKeys), "LMBDown"), new HarmonyMethod(typeof(SelfTest), nameof(FakeClick)));
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            var score = MonoSingleton<ScoreController>.Instance;
            var bag = MonoSingleton<UI.ConsumablesPanel>.Instance;
            yield return Until(() => Has("host.baddataready"));
            yield return BadData("guest", "host", BadForHost());
            int good = 0;
            for (int step = 0; step < Items.Length + 3; step++)
            {
                int s = step;
                var tag = step >= 2 && step < Items.Length + 2 ? Items[step - 2] : GameTag.None;
                string what = step == 0 ? "remove" : step == 1 ? "dismiss" : tag == GameTag.None ? "sell" : tag.ToString();
                yield return Until(() => Has("host.item" + s) && GameHooks.TurnFullyShown);
                if (step == 0)
                {
                    yield return Until(() => score.Removes == 1);
                    bag.PressRemoveButton();
                    var tile = Target();
                    var at = new Vector2Int(tile.X, tile.Y);
                    Photo("-remove");
                    ClickMap(at);
                    yield return Until(() => score.Removes == 0);
                    yield return Until(() => GameHooks.TurnFullyShown);
                    Note((SerializedMonoSingleton<MapController>.Instance.Grid.GetTile(at).IsEmpty ? "PASS" : "FAIL") + " guest removed a building");
                    _session.RequestItem(new ItemAsk { Action = "remove", At = at });
                    yield return Until(() => _refusal.Contains("no removes left"));
                    Note("PASS guest can't remove without removes");
                }
                else if (step == 1)
                {
                    yield return Until(() => score.Dismisses == 3);
                    for (int left = 2; left >= 0; left--)
                    {
                        var had = GameHooks.OwnHand;
                        bag.PressDismissButton();
                        var parent = (Transform)AccessTools.Field(typeof(UI.BuildingChoiceBar), "_dismissParent").GetValue(MonoSingleton<UI.BuildingChoiceBar>.Instance);
                        if (left == 2) { yield return null; Photo("-dismiss"); }
                        parent.GetComponentsInChildren<UI.DismissButton>().First().Press();
                        yield return Until(() => score.Dismisses == left && GameHooks.TurnFullyShown);
                        var now = GameHooks.OwnHand;
                        bool right = had.Buildings.Length == 1 ? now.Buildings.Length > 0 : now.Buildings.SequenceEqual(had.Buildings.Skip(1));
                        Note((right && !now.Buildings.Contains(had.Buildings[0]) ? "PASS" : "FAIL") + " guest dismissed " + had.Buildings[0] + ", from " + had + " to " + now);
                    }
                }
                else if (tag == GameTag.None)
                {
                    string refused = "";
                    while (Bag.Any())
                    {
                        var item = Bag.First();
                        int money = score.Money, price = item.IsBlueprint ? 1 : item.SellPrice, count = Bag.Count();
                        PressOn(bag.ConsumablesUsePanel, item, true);
                        yield return Until(() => Bag.Count() == count - 1);
                        if (score.Money != money + price) refused += " item paid " + (score.Money - money) + " instead of " + price;
                    }
                    var shelf = MonoSingleton<UI.HeirloomsPanel>.Instance;
                    while (shelf.HasAny())
                    {
                        var heirloom = shelf.Slots.First(x => x.CurrentUiObject).CurrentUiObject.GetComponent<ItemHeirloom>();
                        int count = shelf.GetNumberOfEmptySlots();
                        yield return Until(() => GameHooks.TurnFullyShown);
                        PressOn(shelf.HeirloomUsePanel, heirloom, true);
                        yield return Until(() => shelf.GetNumberOfEmptySlots() == count + 1);
                    }
                    Note((refused == "" ? "PASS" : "FAIL") + " guest sold every item and heirloom" + refused);
                }
                else
                {
                    yield return Until(() => Bag.Any(i => i.GameTag == tag));
                    var item = Bag.First(i => i.GameTag == tag);
                    int count = Bag.Count(i => i.GameTag == tag);
                    int slot = bag.Slots.FindIndex(x => x.CurrentUiObject == item.gameObject);
                    int shown = _session.StatesShown;
                    PressOn(bag.ConsumablesUsePanel, item, false);
                    if (ItemHooks.Aiming)
                    {
                        var first = Target();
                        if (first == null)
                        {
                            Note("no building here can take " + tag);
                            ItemHooks.StopAiming();
                            _session.RequestItem(new ItemAsk { Action = "use", Slot = slot, Tag = tag });
                            _refusal = "";
                            yield return Until(() => _refusal != "");
                            Note((_refusal.Contains("doesn't work there") ? "PASS" : "FAIL") + " and the host refuses it too");
                        }
                        else
                        {
                            ClickMap(new Vector2Int(first.X, first.Y));
                            if (ic.CurrentInteractionState is _CoupleTargetConsumable)
                            {
                                var second = Target(t => tag != GameTag.SpellMoveBuilding || t.IsEmpty);
                                ClickMap(new Vector2Int(second.X, second.Y));
                            }
                            if (ic.CurrentInteractionState == ic.ChangingTargetCategory)
                            {
                                var ask = MonoSingleton<UI.ChangeTargetCategoryPanel>.Instance;
                                ask.PressRightArrow();
                                Photo("-category");
                                ask.PressConfirm();
                            }
                            // Taken off the bag by the host, in the next state.
                            yield return Until(() => _session.StatesShown > shown && Bag.Count(i => i.GameTag == tag) < count);
                        }
                    }
                    else if (ic.CurrentInteractionState == ic.PlacingBuilding)
                    {
                        bool anywhere = MonoSingleton<BuildingController>.Instance.CanPlaceNextBuildingAnywhere;
                        var at = FindSpot(tag);
                        if (anywhere)
                        {
                            // On top of something, which only the potion allows.
                            var taken = MonoSingleton<BuildingController>.Instance.Buildings.First(b => !b.Data.CanBeBuiltOver && b.Tag != tag).Tile;
                            at = new Vector2Int(taken.X, taken.Y);
                        }
                        AccessTools.Method(typeof(PlacingBuilding), "PlaceCurrentBuilding").Invoke(ic.PlacingBuilding, new object[] { at });
                        if (tag == GameTag.WheatField)
                        {
                            bool all = step - 2 != Array.IndexOf(Items, tag);
                            var rest = (UnityEngine.UI.Button)AccessTools.Field(typeof(UI.BuildingChoiceBar), "_skipRemainderButton").GetValue(MonoSingleton<UI.BuildingChoiceBar>.Instance);
                            int placed = 1;
                            while (true)
                            {
                                yield return Until(() => _session.StatesShown > shown && GameHooks.TurnFullyShown);
                                shown = _session.StatesShown;
                                if (GameHooks.OwnHand.Buildings.Length != 1 || !rest.gameObject.activeSelf) break;
                                if (!all) { Photo("-rest"); MonoSingleton<UI.BuildingChoiceBar>.Instance.PressSkipRemainingPlacementButton(); }
                                else { Click(ic, tag, FindSpot(tag)); placed++; }
                            }
                            Note("placed " + placed + " " + tag + ", left in the bag: " + string.Join(" ", Bag.Where(i => i.GameTag == tag).Select(i => i.PlacementCount + "")));
                        }
                        else
                        {
                            yield return Until(() => _session.StatesShown > shown && Bag.All(i => i.GameTag != tag));
                            if (anywhere) Note((IsAt(tag, at) ? "PASS" : "FAIL") + " guest used the place-anywhere potion");
                        }
                    }
                    else yield return Until(() => _session.StatesShown > shown && Bag.Count(i => i.GameTag == tag) < count);
                }
                Flag("guest.item" + step);
                yield return Until(() => Has("host.itemdone" + s));
                string want = File.ReadAllText(Path.Combine(Dir, "host.itempicture" + step)), got;
                float limit = Time.realtimeSinceStartup + 3f;
                do { yield return null; got = Picture(); } while (got != want && Time.realtimeSinceStartup < limit);
                if (got == want) good++;
                else
                {
                    Flag("guest.itempicture" + step, got);
                    var a = want.Split('\n'); var b = got.Split('\n');
                    int line = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i]);
                    Note("FAIL screens differ after " + what + "\n  host  " + a[line] + "\n  guest " + b[line]);
                }
                // Room for what the next potions make.
                while (step < Items.Length && Bag.Count() > 3)
                {
                    int count = Bag.Count();
                    PressOn(bag.ConsumablesUsePanel, Bag.First(), true);
                    yield return Until(() => Bag.Count() < count);
                }
                Flag("guest.itemdone" + step);
            }
            Note("PASS both screens matched after " + good + " of " + (Items.Length + 3) + " uses");
            harmony.Unpatch(AccessTools.PropertyGetter(typeof(InputKeys), "LMBDown"), AccessTools.Method(typeof(SelfTest), nameof(FakeClick)));
        }
    }
}
#endif
