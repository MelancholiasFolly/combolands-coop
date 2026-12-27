using System.Collections.Generic;
using System.Linq;
using Entities;
using Environment;
using GameState;
using IO.GameState;
using Library;
using UI;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // Makes the guest's city match the host's without reloading the scene.
    static class GuestMirror
    {
        // False when the difference needs a full reload.
        public static bool TryMatchCity(SerializedGameState host)
        {
            var map = SerializedMonoSingleton<MapController>.Instance;
            if (host.Width != map.Width || host.Height != map.Height) return false;
            var renderer = MonoSingleton<MapRenderer>.Instance;
            if (!SameSpots(host.PlateauCoords, renderer.PlateauTiles.Keys) || !SameSpots(host.CanalCoords, renderer.CanalTiles.Keys)) return false;

            var buildings = MonoSingleton<BuildingController>.Instance;
            bool changed = false;
            foreach (var theirs in host.Map)
            {
                var tile = map.Grid.GetTile(theirs.X, theirs.Y);
                if (tile == null) return false;
                if (tile.Type != theirs.TileType) return false;
                var wanted = theirs.Building != null && theirs.Building.GameTag != GameTag.None ? theirs.Building : null;
                var mine = tile.IsEmpty ? null : tile.Building;
                if (wanted == null && !mine) continue;
                if (wanted != null && mine && mine.Tag == wanted.GameTag)
                {
                    if (JsonUtility.ToJson(new SerializedBuilding(mine)) == JsonUtility.ToJson(wanted)) continue;
                    CopyValues(mine, wanted);
                    changed = true;
                    continue;
                }
                if (mine) buildings.RemoveBuilding(mine, null, true, false);
                if (wanted != null) buildings.InstantiateBuildingFromSave(tile, wanted);
                changed = true;
            }
            if (changed) { BuildingExtensions.ResetCaches(); buildings.RefreshBuildings(GameTag.None); }
            return true;
        }

        // Heirlooms, items and council votes. The same steps the game uses when it loads a save.
        public static void MatchSupplies(SerializedGameState host)
        {
            var panel = MonoSingleton<HeirloomsPanel>.Instance;
            var items = MonoSingleton<ItemHeirloomController>.Instance;
            while (panel.SlotCount < host.HeirloomSlotCount) panel.AddSlot();
            for (int i = 0; i < panel.SlotCount; i++)
            {
                var slot = panel.Slots[i];
                var wanted = host.Heirlooms.FirstOrDefault(h => h.HeirloomSlotIndex == i);
                var mine = slot.CurrentUiObject ? slot.CurrentUiObject.GetComponent<ItemHeirloom>() : null;
                if (mine && (wanted == null || mine.Tag != wanted.GameTag)) { items.RemoveItem(mine); mine = null; }
                if (wanted == null) continue;
                if (!mine) mine = items.InstantiateAndEquipItem(wanted.GameTag, slot, false, false, new GamePieceCategory[0]);
                else if (JsonUtility.ToJson(new SerializedHeirloom(mine, i)) == JsonUtility.ToJson(wanted)) continue;
                if (mine.GamePieceWithCount) mine.GamePieceWithCount.LoadValuesFromSave(wanted);
                if (mine.GamePieceWithStoredValue) mine.GamePieceWithStoredValue.LoadValuesFromSave(wanted);
                if (mine.Values) mine.Values.LoadValuesFromSave(wanted);
            }
            MatchExtra(panel.JewelryBoxPanel, host.Gems);
            MatchExtra(panel.BookshelfPanel, host.Tomes);

            var bag = MonoSingleton<ConsumablesPanel>.Instance;
            var consumables = MonoSingleton<ConsumablesController>.Instance;
            while (bag.Slots.Count < host.ConsumableSlotCount) bag.CreateConsumableSlot();
            for (int i = 0; i < bag.Slots.Count; i++)
            {
                var slot = bag.Slots[i];
                var wanted = host.Consumables.FirstOrDefault(c => c.ConsumableSlotIndex == i);
                var mine = slot.CurrentUiObject ? slot.CurrentUiObject.GetComponent<Consumable>() : null;
                if (mine && wanted != null && mine.GameTag == wanted.ConsumableTag && mine.PlacementCount == wanted.OverridePlacementCount) continue;
                if (mine) consumables.DestroyConsumable(mine);
                if (wanted != null) consumables.AddConsumableToPanel(wanted.ConsumableTag, slot, wanted.ConsumableType, wanted.OverridePlacementCount);
            }

            var dismissed = SerializedMonoSingleton<BuildingPool>.Instance.DismissedTags;
            dismissed.Clear();
            dismissed.UnionWith(host.DismissedTags);

            CouncilHooks.MatchRequest(host.CurrentQuest);

            var council = SerializedMonoSingleton<CouncilFavour>.Instance;
            council.Council.Clear();
            foreach (var c in host.Council) council.Council[c.CouncilCharacter] = c.Votes;
        }

        static void MatchExtra(ExtraItemHeirloomPanel panel, GameTag[] wanted)
        {
            if (panel.Items.Select(i => i.Tag).SequenceEqual(wanted)) return;
            panel.ClearAll();
            foreach (var tag in wanted) panel.AddItem(tag);
        }

        static bool SameSpots(Vector2Int[] theirs, IEnumerable<Vector2Int> mine)
        {
            return new HashSet<Vector2Int>(theirs ?? new Vector2Int[0]).SetEquals(mine);
        }

        // The same steps the game uses when it loads a building from a save.
        static void CopyValues(Building b, SerializedBuilding saved)
        {
            if (b.Values) { b.Values.LoadValuesFromSave(saved); b.Values.ResetCaches(); }
            if (b.GamePieceWithCount) b.GamePieceWithCount.LoadValuesFromSave(saved);
            if (b.GamePieceWithStoredValue) b.GamePieceWithStoredValue.LoadValuesFromSave(saved);
            if (b.BuildingPaint) b.BuildingPaint.LoadPaintFromSave(saved);
            b.IsCorrupted = saved.IsCorrupted;
        }
    }
}