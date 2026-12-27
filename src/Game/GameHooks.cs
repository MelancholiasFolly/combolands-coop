using System;
using System.Linq;
using System.Reflection;
using Entities;
using External;
using GameState;
using HarmonyLib;
using IO;
using IO.GameState;
using Interaction;
using Interaction.InteractionStates;
using Library;
using Quests;
using UI;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // Every private or patched piece of the game the mod relies on is in this file or the other files it installs below.
    // A game update that breaks one of them makes Install throw, and the mod turns itself off.
    static class GameHooks
    {
        static FieldInfo _placing, _canPlace, _isBlueprint, _remaining, _roll, _weeksAllowed, _cardPrefab, _rareRoll;
        static MethodInfo _place, _cancel, _updateCanPlace, _syncScoreText;
        static MethodInfo _setWeeks, _setRequired, _setScore, _setMoney, _setRerolls, _setRemoves, _setDismisses, _setRewinds, _setEnchant;

        public static CoopSession Session;

        public static void Install(Harmony harmony)
        {
            var state = typeof(PlacingBuilding);
            _placing = Field(state, "_currentlyPlacing");
            _canPlace = Field(state, "_canPlaceCurrentBuilding");
            _isBlueprint = Field(state, "_isBlueprint");
            _remaining = Field(state, "_countRemainingToPlace");
            _place = Method(state, "PlaceCurrentBuilding");
            _cancel = Method(state, "CancelPlacingBuilding");
            _updateCanPlace = Method(state, "UpdateCanPlaceCurrentBuilding");
            _roll = Field(typeof(SelectingBuilding), "_buildingRoll");
            _cardPrefab = Field(typeof(BuildingChoiceBar), "buildingButton");
            _weeksAllowed = Field(typeof(GameController), "_weeksAllowed");
            _setWeeks = Setter(typeof(GameController), "WeeksSoFar");
            _setRequired = Setter(typeof(GameController), "ScoreRequired");
            _setScore = Setter(typeof(ScoreController), "Score");
            _setMoney = Setter(typeof(ScoreController), "Money");
            _setRerolls = Setter(typeof(ScoreController), "Rerolls");
            _setRemoves = Setter(typeof(ScoreController), "Removes");
            _setDismisses = Setter(typeof(ScoreController), "Dismisses");
            _setRewinds = Setter(typeof(ScoreController), "Rewinds");
            _setEnchant = Setter(typeof(ScoreController), "Enchant");
            _syncScoreText = Method(typeof(ScorePanel), "SyncScoreText");
            _rareRoll = Field(typeof(PoolGuarantees), "_cloverExtract");

            harmony.Patch(_place, Hook(nameof(BeforePlace)), Hook(nameof(AfterPlace)));
            harmony.Patch(Method(typeof(BuildingPlaceConsumableWhenCreated), "Randomize"), Hook(nameof(BeforeRandomize)));

            ShopHooks.Install(harmony);
            RunEnd.Install(harmony);
            PointsShow.Install(harmony);
            CouncilHooks.Install(harmony);
            ItemHooks.Install(harmony);
            PartnerPanel.Install();

            var guard = Hook(nameof(SkipWhenGuest));
            harmony.Patch(Method(typeof(StateSaver), "SaveUnlockState"), guard);
            harmony.Patch(Method(typeof(StateSaver), "SaveGameState"), guard);
            harmony.Patch(Method(typeof(StateSaver), "DeleteSavedGameState"), guard);
            harmony.Patch(Method(typeof(StateSaver), "DeleteUnlockSaveData"), guard);
            harmony.Patch(Method(typeof(SteamAchievements), "CompleteAchievement"), Hook(nameof(SkipAchievement)));
            // The host's game runs these and the guest receives the result.
            harmony.Patch(Method(typeof(TriggerController), "AddMilestoneStartedTrigger"), guard);
            var hostOnly = Hook(nameof(SkipForGuest));
            harmony.Patch(Method(typeof(GameController), "EndTurn"), hostOnly);
            harmony.Patch(Method(typeof(MilestoneManager), "CompleteCurrentMilestone"), hostOnly);
            harmony.Patch(Method(typeof(CouncilQuestController), "CreateBuilding"), hostOnly);
            harmony.Patch(Method(typeof(CouncilQuestController), "RemoveBuilding"), hostOnly);

            // Buttons that would change the city or the shared supplies.
            var button = Hook(nameof(SkipButtonForGuest));
            harmony.Patch(Method(typeof(ConsumablesPanel), "PressRerollButton"), Hook(nameof(BeforeReroll)));

            harmony.Patch(Method(typeof(SkipBuildingPanel), "PressSkipButton"), button);
            harmony.Patch(Method(typeof(BribeButton), "PressButton"), button);
            harmony.Patch(Method(typeof(ScorePanel), "PressCompleteMilestoneEarlyButton"), button);
            harmony.Patch(Method(typeof(Shared.UI.OptionsMenu), "PressRestartButton"), button);
            harmony.Patch(Method(typeof(UI.EndingScreens.VictoryScreenButtons), "PressNewRunButton"), button);
            harmony.Patch(Method(typeof(UI.EndingScreens.VictoryScreenButtons), "PressEndlessButton"), button);
        }

        public static FieldInfo Field(Type t, string name)
        {
            return AccessTools.Field(t, name) ?? throw new MissingFieldException(t.Name, name);
        }

        public static MethodInfo Method(Type t, string name)
        {
            return AccessTools.Method(t, name) ?? throw new MissingMethodException(t.Name, name);
        }

        static MethodInfo Setter(Type t, string name)
        {
            return AccessTools.PropertySetter(t, name) ?? throw new MissingMethodException(t.Name, "set_" + name);
        }

        static HarmonyMethod Hook(string name)
        {
            return new HarmonyMethod(typeof(GameHooks), name);
        }

        // A guest plays in the host's city, so nothing from it may touch the guest's own
        // saves, unlocks or achievements. This stays on until the game is restarted,
        // because the game keeps the changed progress in memory. A finished run is the one
        // exception, and ProfileFile writes that itself.
        static bool SkipWhenGuest()
        {
            return Session == null || !Session.WasGuest;
        }

        static bool SkipAchievement()
        {
            return SkipWhenGuest() || RunEnd.Awarding;
        }

        static bool SkipForGuest()
        {
            return Session == null || !Session.IsGuest;
        }

        static bool SkipButtonForGuest()
        {
            if (SkipForGuest()) return true;
            Session.Tell("Only the host can do that for now");
            return false;
        }

        static bool BeforeReroll()
        {
            if (SkipForGuest()) return true;
            if (SerializedMonoSingleton<InteractionController>.Instance.CanInteractWithUi) Session.RequestReroll();
            return false;
        }

        // Pays for new choices for the guest. The same steps as the game's reroll button, except
        // that the host's own choices stay. Returns null when it worked, otherwise the reason it didn't.
        public static string RerollForGuest(Action rolled)
        {
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            var score = MonoSingleton<ScoreController>.Instance;
            if (!TurnFullyShown) return "the host is busy, try again";
            if (score.Rerolls <= 0) return "there are no rerolls left";
            score.ChangeRerolls(-1, null);
            MonoSingleton<TriggerController>.Instance.AddRerollUsedTrigger();
            MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            ic.ChangeToState(ic.InputDisabled);
            SerializedMonoSingleton<TriggerQueue>.Instance.Run(() =>
            {
                ic.ChangeToState(ic.SelectingBuilding);
                rolled();
            }, false);
            return null;
        }

        // The guest shows the host's drawback for each choice instead of rolling its own.
        static bool BeforeRandomize(BuildingPlaceConsumableWhenCreated __instance)
        {
            if (SkipForGuest()) return true;
            var extra = Session.ExtraForChoice(MonoSingleton<BuildingChoiceBar>.Instance.Choices.Count);
            if (extra != GameTag.None) __instance.Set(extra);
            return false;
        }

        struct Placed { public GameTag Tag; public Vector2Int At; public bool Send; }

        static bool BeforePlace(PlacingBuilding __instance, Vector2Int coords, out Placed __state)
        {
            __state = default(Placed);
            if (Session == null || !Session.InSession) return true;
            var building = (Building)_placing.GetValue(__instance);
            if (Session.IsGuest)
            {
                bool blueprint = (bool)_isBlueprint.GetValue(__instance);
                var tag = building.Tag;
                _cancel.Invoke(__instance, null);
                if (blueprint) ItemHooks.AskToUse(MonoSingleton<ConsumablesPanel>.Instance.CurrentlySelected, coords);
                else Session.RequestPlacement(tag, coords);
                return false;
            }
            var alternate = building.Data.AlternatePlacedType;
            __state = new Placed { Tag = alternate == GameTag.None ? building.Tag : alternate, At = coords, Send = true };
            return true;
        }

        static void AfterPlace(Placed __state)
        {
            if (__state.Send) Session.HostPlaced(__state.Tag, __state.At);
        }

        public static bool ReadyForTurn
        {
            get
            {
                if (!SerializedMonoSingleton<InteractionController>.HasInstance) return false;
                var ic = SerializedMonoSingleton<InteractionController>.Instance;
                return ic.CurrentInteractionState != null && ic.CurrentInteractionState == ic.SelectingBuilding
                    && !SerializedMonoSingleton<TriggerQueue>.Instance.IsRunning;
            }
        }

        // Ready, and all the building choices have been dealt.
        public static bool TurnFullyShown
        {
            get { return ReadyForTurn && !MonoSingleton<BuildingChoiceBar>.Instance.IsCurrentlyAnimating; }
        }

        public static GameTag HeldBuilding
        {
            get
            {
                if (!SerializedMonoSingleton<InteractionController>.HasInstance) return GameTag.None;
                var ic = SerializedMonoSingleton<InteractionController>.Instance;
                if (ic.CurrentInteractionState != ic.PlacingBuilding) return GameTag.None;
                var held = (Building)_placing.GetValue(ic.PlacingBuilding);
                return held ? held.Tag : GameTag.None;
            }
        }

        public static int WeeksAllowedBase
        {
            get { return (int)_weeksAllowed.GetValue(MonoSingleton<GameController>.Instance); }
        }

        public static bool TryParseBuilding(string name, out GameTag tag)
        {
            tag = GameTag.None;
            if (!Enum.IsDefined(typeof(GameTag), name)) return false;
            tag = (GameTag)Enum.Parse(typeof(GameTag), name);
            return tag != GameTag.None && tag.IsBuildingTag();
        }

        // The choices on this player's own screen.
        public static Hand OwnHand
        {
            get
            {
                var cards = MonoSingleton<BuildingChoiceBar>.Instance.Choices.Where(b => b).ToArray();
                return new Hand
                {
                    Buildings = cards.Select(b => b.GameTag).ToArray(),
                    Extras = cards.Select(b => b.BuildingPlaceConsumableWhenCreated.GetTag()).ToArray()
                };
            }
        }

        // What is left of a building that is placed several times.
        public static Hand HeldHand
        {
            get
            {
                var held = SerializedMonoSingleton<InteractionController>.Instance.PlacingBuilding;
                return new Hand { Buildings = new[] { HeldBuilding }, Extras = new[] { held.ConsumableToApplyWhenCreated } };
            }
        }

        // Rolls the guest's choices with the host's pool, the same way the game rolls the host's.
        public static Hand RollHand()
        {
            int count = 3 + MonoSingleton<ItemHeirloomController>.Instance.GetCountOfItemWithTagEquipped(GameTag.CrystalBall);
            var buildings = SerializedMonoSingleton<BuildingPool>.Instance.GetRoll(count, true, false);
            // An inactive parent keeps the spare card from being drawn or making a sound.
            var parent = new GameObject("CoopRoll");
            parent.SetActive(false);
            try
            {
                return new Hand
                {
                    Buildings = buildings,
                    Extras = buildings.Select(tag =>
                    {
                        var extra = UnityEngine.Object.Instantiate(CardPrefab, parent.transform).GetComponent<BuildingPlaceConsumableWhenCreated>();
                        extra.Randomize(tag);
                        return extra.GetTag();
                    }).ToArray()
                };
            }
            finally { UnityEngine.Object.Destroy(parent); }
        }

        static BuildingChoiceButton CardPrefab
        {
            get { return (BuildingChoiceButton)_cardPrefab.GetValue(MonoSingleton<BuildingChoiceBar>.Instance); }
        }

        public static BuildingChoiceButton CreateCard(Transform parent, GameTag tag, GameTag extra)
        {
            var card = UnityEngine.Object.Instantiate(CardPrefab, parent);
            card.Init(tag, 0, extra);
            return card;
        }

        // Places a building from a hand on the host's game.
        // Returns null when it worked, otherwise the reason it didn't.
        public static string PlaceFrom(Hand hand, GameTag tag, Vector2Int at)
        {
            if (!TurnFullyShown) return "the host is busy, try again";
            int index = hand == null ? -1 : Array.IndexOf(hand.Buildings, tag);
            if (index < 0) return "that building isn't one of your choices any more";
            var behaviour = Entities.BuildingBehaviours.BuildingBehaviours.Instance.GetBehaviourFor(tag);
            int count = behaviour == null ? 1 : Math.Max(behaviour.GetPlacementCount(null, tag), 1);
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            ic.ChangeToState(ic.PlacingBuilding, tag, count, false, hand.Extras[index]);
            if (PlaceHeld(at)) return null;
            _cancel.Invoke(ic.PlacingBuilding, null);
            return "can't build there";
        }
        // Runs the same steps as a click on the host's own screen, so the turn ends normally.
        public static bool PlaceHeld(Vector2Int at)
        {
            var state = SerializedMonoSingleton<InteractionController>.Instance.PlacingBuilding;
            ((Building)_placing.GetValue(state)).transform.position = new Vector3(at.x, at.y);
            _updateCanPlace.Invoke(state, new object[] { at });
            if (!(bool)_canPlace.GetValue(state)) return false;
            _place.Invoke(state, new object[] { at });
            return true;
        }

        public static bool HasMoreToPlace
        {
            get
            {
                return HeldBuilding != GameTag.None
                    && (int)_remaining.GetValue(SerializedMonoSingleton<InteractionController>.Instance.PlacingBuilding) > 0;
            }
        }

        public static void ShowPlacement(GameTag tag, Vector2Int at)
        {
            DropHeldBuilding();
            MonoSingleton<BuildingController>.Instance.InstantiateAndBuildBuildingAt(tag, at.x, at.y, true, false, null);
            // The host's game is finishing the turn. New choices arrive with its next state.
            MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            MonoSingleton<BuildingChoiceBar>.Instance.ClearChoices();
        }

        // Whatever this player was about to place, remove or use an item on.
        public static void DropHeldBuilding()
        {
            ItemHooks.StopAiming();
            if (HeldBuilding != GameTag.None)
                _cancel.Invoke(SerializedMonoSingleton<InteractionController>.Instance.PlacingBuilding, null);
        }

        public static void ShowNumbers(HostState s)
        {
            ShowSupplies(s.City);
            var game = MonoSingleton<GameController>.Instance;
            _setWeeks.Invoke(game, new object[] { s.WeeksSoFar });
            _setRequired.Invoke(game, new object[] { s.ScoreRequired });
            _weeksAllowed.SetValue(game, s.WeeksAllowed);
            ShowScore(s.Score);
            MonoSingleton<BuildingController>.Instance.SetCanPlaceNextBuildingAnywhere(s.PlaceAnywhere);
            _rareRoll.SetValue(MonoSingleton<PoolGuarantees>.Instance, s.RareRoll);
            MonoSingleton<ScorePanel>.Instance.UpdateGoalText(false);
        }

        public static void ShowScore(long points)
        {
            _setScore.Invoke(MonoSingleton<ScoreController>.Instance, new object[] { points });
            _syncScoreText.Invoke(MonoSingleton<ScorePanel>.Instance, null);
            long required = MonoSingleton<GameController>.Instance.ScoreRequired;
            MonoSingleton<MilestoneProgressBar>.Instance.UpdateCurrentScore(required > 0 ? Mathf.Clamp01((float)points / required) : 0f);
        }

        public static void SetMoney(int amount)
        {
            _setMoney.Invoke(MonoSingleton<ScoreController>.Instance, new object[] { amount });
        }

        // Money, rerolls and the other counted things.
        public static void ShowSupplies(SerializedGameState s)
        {
            var score = MonoSingleton<ScoreController>.Instance;
            _setMoney.Invoke(score, new object[] { s.MoneyCount });
            _setRerolls.Invoke(score, new object[] { s.RerollCount });
            _setRemoves.Invoke(score, new object[] { s.RemoveCount });
            _setDismisses.Invoke(score, new object[] { s.DismissCount });
            _setRewinds.Invoke(score, new object[] { s.RewindsCount });
            _setEnchant.Invoke(score, new object[] { s.EnchantCount });
            MonoSingleton<ScorePanel>.Instance.SyncEnchantText(false);
            SerializedMonoSingleton<MoneyPanel>.Instance.UpdateMoneyCount();
            MonoSingleton<ConsumablesPanel>.Instance.RefreshSpecialConsumablesUI(true, true, true);
        }

        // Without this, the guest's game rolls its own choices when it goes back to the city.
        public static void KeepChoices()
        {
            var state = SerializedMonoSingleton<InteractionController>.Instance.SelectingBuilding;
            if (_roll.GetValue(state) == null) _roll.SetValue(state, new GameTag[0]);
        }

        public static void ShowHand(Hand hand)
        {
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            _roll.SetValue(ic.SelectingBuilding, hand.Buildings);
            MonoSingleton<BuildingChoiceBar>.Instance.ToggleDismisses(false);
            MonoSingleton<BuildingChoiceBar>.Instance.CreateNewChoices(hand.Buildings);
        }
    }
}