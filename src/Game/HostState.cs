using System;
using System.IO;
using System.Linq;
using Entities;
using Entities.Data;
using Environment;
using GameState;
using IO;
using IO.GameState;
using Library;
using Progression;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // Everything the guest needs to look like the host. City is the game's own save
    // format. The rest is what that format leaves out.
    [Serializable]
    sealed class HostState
    {
        public SerializedGameState City;
        public int RunId;
        public long Score;
        public long ScoreRequired;
        public int WeeksSoFar;
        public int WeeksAllowed;
        // Flat arrays, because Unity's JSON drops nested classes that come from a mod.
        public GameTag[] HostBuildings, HostExtras, GuestBuildings, GuestExtras;
        // The guest is part-way through a building that is placed several times.
        public bool GuestPlacing;
        // Potions that last until the next building.
        public bool PlaceAnywhere, RareRoll;

        // Which parts of the game the host has unlocked, such as heirlooms. A guest who
        // hasn't unlocked them would otherwise have nowhere to show them.
        public GameMechanicUnlock[] Mechanics;
        public bool HeirloomPanel, ConsumablePanel;

        public Hand HostHand { get { return new Hand { Buildings = HostBuildings, Extras = HostExtras }; } }
        public Hand GuestHand { get { return new Hand { Buildings = GuestBuildings, Extras = GuestExtras }; } }

        public static HostState Capture(Hand hostHand, Hand guestHand)
        {
            var score = MonoSingleton<ScoreController>.Instance;
            var game = MonoSingleton<GameController>.Instance;
            var unlocks = SerializedMonoSingleton<UnlockStateController>.Instance;
            var state = new HostState
            {
                City = StateSerializer.CreateSerializedGameState(SerializedMonoSingleton<MapController>.Instance.Grid),
                RunId = game.GetInstanceID(),
                Score = score.Score,
                ScoreRequired = game.ScoreRequired,
                WeeksSoFar = game.WeeksSoFar,
                WeeksAllowed = GameHooks.WeeksAllowedBase,
                HostBuildings = hostHand.Buildings,
                HostExtras = hostHand.Extras,
                GuestBuildings = guestHand.Buildings,
                GuestExtras = guestHand.Extras,
                PlaceAnywhere = MonoSingleton<BuildingController>.Instance.CanPlaceNextBuildingAnywhere,
                RareRoll = MonoSingleton<PoolGuarantees>.Instance.IsCloverExtractOn,
                Mechanics = unlocks.UnlockState.UnlockedMechanics.ToArray(),
                HeirloomPanel = unlocks.TutorialState.HasUnlockedHeirloomPanel,
                ConsumablePanel = unlocks.TutorialState.HasUnlockedConsumablePanel
            };
            return state;
        }

        // Only in memory. The guest's saves are off until the game restarts.
        public void UseUnlocks()
        {
            var mine = SerializedMonoSingleton<UnlockStateController>.Instance;
            mine.UnlockState.UnlockedMechanics.Clear();
            foreach (var m in Mechanics ?? new GameMechanicUnlock[0]) mine.UnlockState.UnlockedMechanics.Add(m);
            mine.TutorialState.HasUnlockedHeirloomPanel = HeirloomPanel;
            mine.TutorialState.HasUnlockedConsumablePanel = ConsumablePanel;
        }

        public string Pack() { return Packed.Pack(JsonUtility.ToJson(this)); }

        public static HostState Unpack(string text)
        {
            var state = Packed.Unpack<HostState>(text);
            if (state == null || state.City == null || !state.City.IsValid || !state.HostHand.IsValid || !state.GuestHand.IsValid || !Sensible(state.City))
                throw new InvalidDataException("City data is not valid");
            return state;
        }

        // Far above anything the game makes, but low enough that a broken or changed copy on the
        // other side can't fill the memory or keep this one busy forever.
        static bool Sensible(SerializedGameState c)
        {
            return c.Width <= 500 && c.Height <= 500 && c.Map != null && c.Map.Length <= c.Width * c.Height
                && c.HeirloomSlotCount <= 200 && c.ConsumableSlotCount <= 200
                && c.Heirlooms != null && c.Heirlooms.Length <= 200 && c.Consumables != null && c.Consumables.Length <= 200
                && c.Gems != null && c.Gems.Length <= 200 && c.Tomes != null && c.Tomes.Length <= 200;
        }
    }
}