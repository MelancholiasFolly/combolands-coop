using System;
using System.Linq;
using System.Reflection;
using Entities;
using Environment;
using GameState;
using GameState.Data;
using HarmonyLib;
using Interaction;
using Interaction.InteractionStates;
using Library;
using UI;
using UnityEngine;
using UnityEngine.EventSystems;

namespace CombolandsCoop.Game
{
    // What the guest wants to do with the shared removes, dismisses, items or heirlooms.
    [Serializable]
    sealed class ItemAsk
    {
        public string Action;
        // Where the item is in the bag or on the shelf, and what it should be.
        public int Slot;
        public GameTag Tag;
        // The building or spot aimed at, and the second one for items that need two.
        public int X, Y, X2, Y2;
        // For the paint that changes what a building looks for.
        public GamePieceCategory Category;

        public Vector2Int At { get { return new Vector2Int(X, Y); } set { X = value.x; Y = value.y; } }
        public Vector2Int At2 { get { return new Vector2Int(X2, Y2); } set { X2 = value.x; Y2 = value.y; } }
    }

    // The items half of GameHooks. The guest aims with the game's own cursors, but the click that
    // would use something up becomes a request, and the host's game does it.
    static class ItemHooks
    {
        static FieldInfo _first, _secondIsTile, _dismissTag, _placing, _skipRest;
        static FieldInfo _catBuilding, _catItem, _catOptions, _catIndex;
        static MethodInfo _valid, _exit, _exitLater, _disable, _clickOne, _clickFirst, _clickSecond, _clickTile, _updateCategory;
        static MethodInfo _canUse, _canSell, _hide, _clearPlacing;
        static FieldInfo _restorePoint;

        static CoopSession Session { get { return GameHooks.Session; } }
        static bool Guest { get { return Session != null && Session.IsGuest; } }
        static InteractionController IC { get { return SerializedMonoSingleton<InteractionController>.Instance; } }

        public static void Install(Harmony harmony)
        {
            var aim = typeof(_BuildingUtilityTargetingState);
            var one = typeof(_SingleTargetConsumable);
            var two = typeof(_CoupleTargetConsumable);
            _valid = GameHooks.Method(aim, "IsTargetTileValid");
            _exit = GameHooks.Method(typeof(InteractionState), "ExitEffectTargetingState");
            _exitLater = GameHooks.Method(typeof(InteractionState), "ExitEffectTargetingWaitForTriggers");
            _disable = GameHooks.Method(typeof(InteractionState), "DisableSpritesAndInput");
            _clickOne = GameHooks.Method(one, "OnClickBuilding");
            _clickFirst = GameHooks.Method(two, "OnClickFirstBuilding");
            _clickSecond = GameHooks.Method(two, "OnClickSecondBuilding");
            _clickTile = GameHooks.Method(two, "OnClickTile");
            _first = GameHooks.Field(two, "_firstBuilding");
            _secondIsTile = GameHooks.Field(two, "_secondTargetIsTile");
            _dismissTag = GameHooks.Field(typeof(DismissButton), "_targetTag");
            _placing = GameHooks.Field(typeof(PlacingBuilding), "_currentlyPlacing");
            _clearPlacing = GameHooks.Method(typeof(PlacingBuilding), "ClearBuildingPlacementHighlights");
            _skipRest = GameHooks.Field(typeof(BuildingChoiceBar), "_skipRemainderButton");
            var category = typeof(ChangeTargetCategoryPanel);
            _catBuilding = GameHooks.Field(category, "_building");
            _catItem = GameHooks.Field(category, "_consumable");
            _catOptions = GameHooks.Field(category, "_newCategoryOptions");
            _catIndex = GameHooks.Field(category, "_newCategoryIndex");
            _updateCategory = GameHooks.Method(category, "UpdateNewCategory");
            var use = typeof(ConsumableAndHeirloomUsePanel);
            _canUse = GameHooks.Method(use, "CanUseCurrentShownConsumable");
            _canSell = GameHooks.Method(use, "CanUseSellButton");
            _hide = GameHooks.Method(use, "Hide");

            _restorePoint = GameHooks.Field(typeof(GamePieceLocalValues), "_localTargetCategoriesRestorePoint");
            harmony.Patch(GameHooks.Method(typeof(GamePieceLocalValues), "RevertToRestorePoint"), null, Hook(nameof(AfterRevert)));

            harmony.Patch(GameHooks.Method(typeof(ConsumablesPanel), "PressRemoveButton"), Hook(nameof(BeforeAim)));
            harmony.Patch(GameHooks.Method(typeof(ConsumablesPanel), "PressDismissButton"), Hook(nameof(BeforeAim)));
            harmony.Patch(GameHooks.Method(typeof(DismissButton), "Press"), Hook(nameof(BeforeDismiss)));
            harmony.Patch(GameHooks.Method(typeof(RemovingBuilding), "OnUpdate"), Hook(nameof(BeforeRemoveUpdate)));
            harmony.Patch(GameHooks.Method(one, "OnUpdate"), Hook(nameof(BeforeOneUpdate)));
            harmony.Patch(GameHooks.Method(two, "OnUpdate"), Hook(nameof(BeforeTwoUpdate)));
            harmony.Patch(GameHooks.Method(category, "PressConfirm"), Hook(nameof(BeforeCategory)));
            harmony.Patch(GameHooks.Method(use, "PressUseButton"), Hook(nameof(BeforeUse)), Hook(nameof(AfterItem)));
            harmony.Patch(GameHooks.Method(use, "PressSellButton"), Hook(nameof(BeforeSell)), Hook(nameof(AfterItem)));
            harmony.Patch(GameHooks.Method(typeof(BuildingChoiceBar), "PressSkipRemainingPlacementButton"), Hook(nameof(BeforeSkipRest)));
        }

        static HarmonyMethod Hook(string name) { return new HarmonyMethod(typeof(ItemHooks), name); }

        // The game leaves nothing here after its category panel is cancelled, and then fails to
        // save that building. Sending the city to the guest uses the same code.
        static void AfterRevert(GamePieceLocalValues __instance)
        {
            if (_restorePoint.GetValue(__instance) == null) _restorePoint.SetValue(__instance, Activator.CreateInstance(_restorePoint.FieldType));
        }

        // Choosing a target for a remove or an item.
        public static bool Aiming
        {
            get
            {
                if (!SerializedMonoSingleton<InteractionController>.HasInstance) return false;
                var state = IC.CurrentInteractionState;
                return state is _BuildingUtilityTargetingState || state != null && state == IC.ChangingTargetCategory;
            }
        }

        public static void StopAiming()
        {
            if (!Aiming) return;
            if (IC.CurrentInteractionState == IC.ChangingTargetCategory) MonoSingleton<ChangeTargetCategoryPanel>.Instance.PressCancel();
            else _exit.Invoke(IC.CurrentInteractionState, null);
        }

        // Items that act on the city are aimed first. The rest work at once.
        static bool NeedsTarget(Consumable item)
        {
            if (item.ConsumableType == GameItemType.Blueprint || item.ConsumableType == GameItemType.BuildingUpgrade) return true;
            switch (item.GameTag)
            {
                case GameTag.SpellTrigger:
                case GameTag.SpellTransformBuildingIntoCopy:
                case GameTag.SpellMoveBuilding:
                case GameTag.SpellGainBlueprint:
                case GameTag.SpellRemoveBuildingGainVote:
                    return true;
            }
            return false;
        }

        // ---- Clicks on the guest's screen

        static bool BeforeAim() { return !Guest || Session.CanAct; }

        static bool BeforeDismiss(DismissButton __instance)
        {
            if (!Guest) return true;
            var tag = (GameTag)_dismissTag.GetValue(__instance);
            MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            Session.RequestItem(new ItemAsk { Action = "dismiss", Tag = tag });
            return false;
        }

        static bool Clicked(_BuildingUtilityTargetingState state, Tile tile)
        {
            return InputKeys.LMBDown && tile != null && (bool)_valid.Invoke(state, new object[] { tile });
        }

        static bool BeforeRemoveUpdate(RemovingBuilding __instance, Tile currentlyTargeting)
        {
            if (!Guest || !Clicked(__instance, currentlyTargeting)) return true;
            _exit.Invoke(__instance, null);
            Session.RequestItem(new ItemAsk { Action = "remove", At = Spot(currentlyTargeting) });
            return false;
        }

        static bool BeforeOneUpdate(_SingleTargetConsumable __instance, Tile currentlyTargeting)
        {
            if (!Guest || !Clicked(__instance, currentlyTargeting) || currentlyTargeting.IsEmpty) return true;
            var item = MonoSingleton<ConsumablesPanel>.Instance.CurrentlySelected;
            // This paint asks one more question first.
            if (item && item.GameTag == GameTag.BsSpectralPaint) return true;
            _exit.Invoke(__instance, null);
            AskToUse(item, Spot(currentlyTargeting));
            return false;
        }

        static bool BeforeTwoUpdate(_CoupleTargetConsumable __instance, Tile currentlyTargeting)
        {
            if (!Guest) return true;
            var first = (Building)_first.GetValue(__instance);
            if (!first || !Clicked(__instance, currentlyTargeting) || !SecondFits(__instance, currentlyTargeting)) return true;
            var from = Spot(first.Tile);
            _exit.Invoke(__instance, null);
            AskToUse(MonoSingleton<ConsumablesPanel>.Instance.CurrentlySelected, from, Spot(currentlyTargeting));
            return false;
        }

        static bool SecondFits(_CoupleTargetConsumable state, Tile tile)
        {
            return (bool)_secondIsTile.GetValue(state) ? tile.IsEmpty || tile.Building.Data.CanBeBuiltOver : !tile.IsEmpty;
        }

        static bool BeforeCategory(ChangeTargetCategoryPanel __instance)
        {
            if (!Guest) return true;
            var at = Spot(((Building)_catBuilding.GetValue(__instance)).Tile);
            var wanted = ((GamePieceCategory[])_catOptions.GetValue(__instance))[(int)_catIndex.GetValue(__instance)];
            var item = (Consumable)_catItem.GetValue(__instance);
            __instance.PressCancel();
            AskToUse(item, at, default(Vector2Int), wanted);
            return false;
        }

        static bool BeforeUse(ConsumableAndHeirloomUsePanel __instance)
        {
            if (!Guest) return true;
            var item = __instance.CurrentConsumable;
            // The game's button does nothing for heirlooms.
            if (!item) return true;
            if (Session.CanAct && NeedsTarget(item)) return true;
            _hide.Invoke(__instance, null);
            if (Session.CanAct || Session.InShop) AskToUse(item, default(Vector2Int));
            return false;
        }

        static bool BeforeSell(ConsumableAndHeirloomUsePanel __instance)
        {
            if (!Guest) return true;
            var item = __instance.CurrentConsumable;
            var heirloom = __instance.CurrentHeirloom;
            _hide.Invoke(__instance, null);
            int slot = item ? SlotOf(item) : heirloom ? SlotOf(heirloom) : -1;
            if (slot < 0) Session.Tell("Only the host can sell that");
            else Session.RequestItem(new ItemAsk { Action = item ? "sell" : "sellheirloom", Slot = slot, Tag = item ? item.GameTag : heirloom.Tag });
            return false;
        }

        // The host used or sold something. Some of that changes nothing else on screen, so say so.
        static void AfterItem()
        {
            if (Session != null && Session.InSession && !Session.IsGuest) Session.SuppliesChanged();
        }

        static bool BeforeSkipRest()
        {
            if (!Guest) return true;
            Session.RequestItem(new ItemAsk { Action = "enough" });
            return false;
        }

        public static void AskToUse(Consumable item, Vector2Int at, Vector2Int at2 = default(Vector2Int), GamePieceCategory category = default(GamePieceCategory))
        {
            // The host may have used it in the meantime.
            int slot = item ? SlotOf(item) : -1;
            if (slot < 0) { Session.Tell("That item is already gone"); return; }
            Session.RequestItem(new ItemAsk { Action = "use", Slot = slot, Tag = item.GameTag, At = at, At2 = at2, Category = category });
        }

        static int SlotOf(Consumable item) { return MonoSingleton<ConsumablesPanel>.Instance.Slots.FindIndex(s => s.CurrentUiObject == item.gameObject); }
        static int SlotOf(ItemHeirloom item) { return MonoSingleton<HeirloomsPanel>.Instance.Slots.FindIndex(s => s.CurrentUiObject == item.gameObject); }
        static Vector2Int Spot(Tile tile) { return new Vector2Int(tile.X, tile.Y); }

        // The game's button to stop placing the rest of a building that is placed several times.
        public static void ShowSkipRest()
        {
            var button = (Component)_skipRest.GetValue(MonoSingleton<BuildingChoiceBar>.Instance);
            button.gameObject.SetActive(true);
            button.transform.SetAsLastSibling();
        }

        // ---- Host

        const string Busy = "the host is busy, try again", Gone = "that item is already gone";

        // These do what the guest asked with the same steps as a click by the host.
        // They return null when it worked, otherwise the reason it didn't.

        public static string Remove(Vector2Int at)
        {
            if (!GameHooks.TurnFullyShown) return Busy;
            var score = MonoSingleton<ScoreController>.Instance;
            if (score.Removes <= 0) return "there are no removes left";
            var tile = SerializedMonoSingleton<MapController>.Instance.Grid.GetTile(at);
            var state = IC.RemovingBuilding;
            if (tile == null || !(bool)_valid.Invoke(state, new object[] { tile })) return "that can't be removed";
            MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            IC.ChangeToState(state);
            MonoSingleton<BuildingController>.Instance.RemoveBuilding(tile.Building, null, true);
            _disable.Invoke(state, null);
            SerializedMonoSingleton<TriggerQueue>.Instance.Run(() => _exitLater.Invoke(state, null), false);
            score.ChangeRemoves(-1, null, false);
            return null;
        }

        // The hand is the guest's. The host's own choices stay.
        public static string Dismiss(Hand hand, GameTag tag, Action done)
        {
            if (!GameHooks.TurnFullyShown) return Busy;
            var score = MonoSingleton<ScoreController>.Instance;
            if (score.Dismisses <= 0) return "there are no dismisses left";
            if (hand == null || !hand.Buildings.Contains(tag)) return "that building isn't one of your choices any more";
            SerializedMonoSingleton<BuildingPool>.Instance.DismissTag(tag);
            MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            score.ChangeDismisses(-1);
            MonoSingleton<TriggerController>.Instance.AddDismissUsedTrigger(tag);
            IC.ChangeToState(IC.InputDisabled);
            SerializedMonoSingleton<TriggerQueue>.Instance.Run(() =>
            {
                IC.ChangeToState(IC.SelectingBuilding);
                done();
            }, false);
            return null;
        }

        public static string Use(ItemAsk ask)
        {
            var bag = MonoSingleton<ConsumablesPanel>.Instance;
            if (ask.Slot < 0 || ask.Slot >= bag.Slots.Count) return Gone;
            var slot = bag.Slots[ask.Slot];
            var item = slot.CurrentUiObject ? slot.CurrentUiObject.GetComponent<Consumable>() : null;
            if (!item || item.GameTag != ask.Tag) return Gone;
            bool aimed = NeedsTarget(item);
            if (Aiming || GameHooks.HeldBuilding != GameTag.None || aimed && !GameHooks.TurnFullyShown) return Busy;

            var panel = bag.ConsumablesUsePanel;
            item.Behaviour.OnPointerClick(LeftClick);
            if (panel.CurrentConsumable != item || !(bool)_canUse.Invoke(panel, null)) { _hide.Invoke(panel, null); return "that can't be used right now"; }
            if (aimed) MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            panel.PressUseButton();
            if (!aimed) return slot.CurrentUiObject == item.gameObject ? "that can't be used right now" : null;
            string refusal = Aim(ask);
            if (refusal != null) { GameHooks.DropHeldBuilding(); bag.DeselectCurrentlySelectedConsumable(); }
            return refusal;
        }

        static string Aim(ItemAsk ask)
        {
            const string wrong = "that doesn't work there";
            var state = IC.CurrentInteractionState;
            if (state == IC.PlacingBuilding) return GameHooks.PlaceHeld(ask.At) ? null : "can't build there";
            var grid = SerializedMonoSingleton<MapController>.Instance.Grid;
            var tile = grid.GetTile(ask.At);
            if (!Fits(state, tile) || tile.IsEmpty) return wrong;
            var building = tile.Building;
            if (state is _SingleTargetConsumable)
            {
                _clickOne.Invoke(state, new object[] { building });
                if (IC.CurrentInteractionState != IC.ChangingTargetCategory) return null;
                var panel = MonoSingleton<ChangeTargetCategoryPanel>.Instance;
                int index = Array.IndexOf((GamePieceCategory[])_catOptions.GetValue(panel), ask.Category);
                if (index < 0) return wrong;
                _catIndex.SetValue(panel, index);
                _updateCategory.Invoke(panel, null);
                panel.PressConfirm();
                return null;
            }
            var pair = state as _CoupleTargetConsumable;
            if (pair == null) return wrong;
            _clickFirst.Invoke(pair, new object[] { building });
            var second = grid.GetTile(ask.At2);
            if (!Fits(state, second) || !SecondFits(pair, second)) return wrong;
            if ((bool)_secondIsTile.GetValue(pair)) _clickTile.Invoke(pair, new object[] { second });
            else _clickSecond.Invoke(pair, new object[] { second.Building });
            return null;
        }

        static bool Fits(InteractionState state, Tile tile)
        {
            return tile != null && state is _BuildingUtilityTargetingState && (bool)_valid.Invoke(state, new object[] { tile });
        }

        public static string Sell(ItemAsk ask, bool heirloom)
        {
            var slots = heirloom ? MonoSingleton<HeirloomsPanel>.Instance.Slots : MonoSingleton<ConsumablesPanel>.Instance.Slots;
            if (ask.Slot < 0 || ask.Slot >= slots.Count || !slots[ask.Slot].CurrentUiObject) return Gone;
            var thing = slots[ask.Slot].CurrentUiObject;
            if (Aiming) return Busy;
            ConsumableAndHeirloomUsePanel panel;
            if (heirloom)
            {
                var item = thing.GetComponent<ItemHeirloom>();
                if (!item || item.Tag != ask.Tag) return Gone;
                panel = MonoSingleton<HeirloomsPanel>.Instance.HeirloomUsePanel;
                if (!(bool)_canSell.Invoke(panel, null)) return Busy;
                item.OnPointerClick(LeftClick);
            }
            else
            {
                var item = thing.GetComponent<Consumable>();
                if (!item || item.GameTag != ask.Tag) return Gone;
                panel = MonoSingleton<ConsumablesPanel>.Instance.ConsumablesUsePanel;
                if (!(bool)_canSell.Invoke(panel, null)) return Busy;
                item.Behaviour.OnPointerClick(LeftClick);
            }
            panel.PressSellButton();
            return null;
        }

        // The same steps as when the host stops placing a blueprint early.
        public static void StopPlacing()
        {
            var state = IC.PlacingBuilding;
            var held = (Building)_placing.GetValue(state);
            _clearPlacing.Invoke(state, null);
            UnityEngine.Object.Destroy(held.gameObject, 0.01f);
            state.FinishPlacingBuilding();
        }

        static PointerEventData LeftClick
        {
            get { return new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left }; }
        }
    }
}
