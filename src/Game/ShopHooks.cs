using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Entities;
using Environment;
using GameState;
using GameState.Data;
using GameState.Packs;
using HarmonyLib;
using IO;
using Interaction;
using Interaction.InteractionStates;
using Library;
using Library.UiAnimation;
using Progression;
using UI;
using UI.Shop;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CombolandsCoop.Game
{
    // The shop half of GameHooks. The host's game owns the shop. The guest sees the same
    // things on the game's own shop screen, and every click there is a request to the host.
    static class ShopHooks
    {
        static FieldInfo _populated, _bought, _singles, _packs, _refreshCost, _refreshText, _specialPrice;
        static FieldInfo _options, _optionsParent, _picksLeft, _pickType, _rerolledOnce, _pickedAny, _dealing, _layout, _info, _items, _score;
        static MethodInfo _addOption, _updateSpecialPrice;
        static FieldInfo[] _special, _front;

        // The guest's copies, by the host's id.
        static readonly Dictionary<int, ShopItem> _onSale = new Dictionary<int, ShopItem>();
        static readonly Dictionary<int, ShopItem> _toPick = new Dictionary<int, ShopItem>();
        static ShopPanel _panel;
        // The host's random heirloom targets for the copy being made.
        static GamePieceCategory[] _targets;

        static CoopSession Session { get { return GameHooks.Session; } }

        public static void Install(Harmony harmony)
        {
            _populated = GameHooks.Field(typeof(Shopping), "_hasBeenPopulated");
            _bought = GameHooks.Field(typeof(ShopItem), "_alreadyBought");
            _singles = GameHooks.Field(typeof(ShopPanel), "_individualItemsParent");
            _packs = GameHooks.Field(typeof(ShopPanel), "_packsParent");
            _refreshCost = GameHooks.Field(typeof(ShopPanel), "_refreshCost");
            _refreshText = GameHooks.Field(typeof(ShopPanel), "_refreshCostText");
            _special = new[] { "_purchaseRerolls", "_purchaseRemoves", "_purchaseDismisses" }.Select(n => GameHooks.Field(typeof(ShopPanel), n)).ToArray();
            _specialPrice = GameHooks.Field(typeof(SpecialConsumablesPurchaseButton), "_price");
            _updateSpecialPrice = GameHooks.Method(typeof(SpecialConsumablesPurchaseButton), "UpdatePriceText");
            _front = new[] { "_skipButton", "_enterButton", "_repairButton", "_skipRewardParent", "_exterior", "_lights", "_broken" }
                .Select(n => GameHooks.Field(typeof(ShopExterior), n)).ToArray();

            var picker = typeof(PackSelectionPanel);
            _options = GameHooks.Field(picker, "_options");
            _optionsParent = GameHooks.Field(picker, "_optionsParent");
            _picksLeft = GameHooks.Field(picker, "_picksRemaining");
            _pickType = GameHooks.Field(picker, "_contentsType");
            _rerolledOnce = GameHooks.Field(picker, "_hasRerolledOnce");
            _pickedAny = GameHooks.Field(picker, "_hasPickedAny");
            _dealing = GameHooks.Field(picker, "_showPackContentsRoutine");
            _layout = GameHooks.Field(picker, "_layoutGroup");
            _info = GameHooks.Field(picker, "_pickSelectionInfoPanel");
            _items = GameHooks.Field(picker, "IC");
            _score = GameHooks.Field(picker, "SC");
            _addOption = GameHooks.Method(picker, "InstantiateOption");

            harmony.Patch(GameHooks.Method(typeof(ShopItem), "OnPointerClick"), Hook(nameof(BeforeItemClick)));
            harmony.Patch(GameHooks.Method(typeof(SpecialConsumablesPurchaseButton), "Press"), Hook(nameof(BeforeSpecial)));
            harmony.Patch(GameHooks.Method(typeof(ShopPanel), "PressRefreshButton"), Hook(nameof(BeforeRefresh)));
            harmony.Patch(GameHooks.Method(typeof(ShopPanel), "FinishShopping"), Hook(nameof(BeforeFinish)));
            harmony.Patch(GameHooks.Method(picker, "SkipSelection"), Hook(nameof(BeforeSkipPack)));
            harmony.Patch(GameHooks.Method(picker, "PressRerollButton"), Hook(nameof(BeforeRerollPack)));
            harmony.Patch(GameHooks.Method(typeof(TargetCategoryRandomizer), "GetTargetCategories"), Hook(nameof(BeforeTargets)));
        }

        static HarmonyMethod Hook(string name) { return new HarmonyMethod(typeof(ShopHooks), name); }

        // ---- Clicks on the guest's screen

        static bool Guest { get { return Session != null && Session.IsGuest; } }

        static bool Ask(string action, int id = 0)
        {
            if (!Guest) return true;
            Session.RequestShop(action, id);
            return false;
        }

        static bool BeforeItemClick(ShopItem __instance, PointerEventData eventData)
        {
            if (!Guest) return true;
            if (!InputKeys.EventIsLMB(eventData)) return false;
            foreach (var pair in _onSale.Concat(_toPick))
                if (pair.Value == __instance) return Ask("buy", pair.Key);
            return false;
        }

        static bool BeforeSpecial(SpecialConsumablesPurchaseButton __instance) { return Ask("special", (int)__instance.GameItemType); }
        static bool BeforeRefresh() { return Ask("refresh"); }
        static bool BeforeSkipPack() { return Ask("skippack"); }
        static bool BeforeRerollPack() { return Ask("rerollpack"); }

        static bool BeforeFinish()
        {
            if (Ask("done")) return true;
            Session.Tell("Waiting for the host to leave the shop");
            return false;
        }

        static bool BeforeTargets(ref GamePieceCategory[] __result)
        {
            if (!Guest || _targets == null) return true;
            __result = _targets;
            return false;
        }

        // ---- Host

        static InteractionController IC { get { return SerializedMonoSingleton<InteractionController>.Instance; } }

        static bool HasScene
        {
            get { return MonoSingleton<ShopPanel>.HasInstance && MonoSingleton<PackSelectionPanel>.HasInstance && SerializedMonoSingleton<InteractionController>.HasInstance; }
        }

        // Past the shop front, and not finished yet.
        public static bool ShopOpen
        {
            get
            {
                if (!HasScene) return false;
                return (bool)_populated.GetValue(IC.Shopping) && !MonoSingleton<ShopPanel>.Instance.Exterior.IsShown;
            }
        }

        public static bool PackOpen { get { return HasScene && PackItems().Any(); } }

        static IEnumerable<ShopItem> SaleItems()
        {
            var panel = MonoSingleton<ShopPanel>.Instance;
            return new[] { _singles, _packs }.SelectMany(f => ((Transform)f.GetValue(panel)).Cast<Transform>())
                .Select(t => t.GetComponent<ShopItem>()).Where(Available);
        }

        static IEnumerable<ShopItem> PackItems()
        {
            var picker = MonoSingleton<PackSelectionPanel>.Instance;
            if (_dealing.GetValue(picker) != null || IC.CurrentInteractionState != IC.OpeningPack) return Enumerable.Empty<ShopItem>();
            return ((List<ShopSingle>)_options.GetValue(picker)).Where(o => o).Select(o => o.GetComponent<ShopItem>()).Where(Available);
        }

        static bool Available(ShopItem item) { return item && !(bool)_bought.GetValue(item); }

        static string TargetsOf(ShopItem item)
        {
            var targets = item.RandomTargetCategories;
            return targets == null ? "" : string.Join(",", targets.Select(t => ((int)t).ToString()));
        }

        public static ShopState Capture()
        {
            var state = new ShopState { Open = ShopOpen, Picking = PackOpen };
            if (!state.Open && !state.Picking) return state;
            var panel = MonoSingleton<ShopPanel>.Instance;
            if (state.Open)
            {
                var sale = SaleItems().ToArray();
                state.Ids = sale.Select(i => i.GetInstanceID()).ToArray();
                state.Packs = sale.Select(i => i.IsBooster).ToArray();
                state.Types = sale.Select(i => i.Type).ToArray();
                state.Tags = sale.Select(i => i.Tag).ToArray();
                state.Prices = sale.Select(i => i.PriceTag.Price).ToArray();
                state.Details = sale.Select(i => i.IsBooster ? JsonUtility.ToJson(i.PackData) : TargetsOf(i)).ToArray();
                state.RefreshCost = (int)_refreshCost.GetValue(panel);
            }
            if (state.Picking)
            {
                var picker = MonoSingleton<PackSelectionPanel>.Instance;
                var picks = PackItems().ToArray();
                state.PickType = (GameItemType)_pickType.GetValue(picker);
                state.PicksLeft = (int)_picksLeft.GetValue(picker);
                state.PackRerolled = (bool)_rerolledOnce.GetValue(picker);
                state.PackPicked = (bool)_pickedAny.GetValue(picker);
                state.PickIds = picks.Select(i => i.GetInstanceID()).ToArray();
                state.PickTags = picks.Select(i => i.Tag).ToArray();
                state.PickDetails = picks.Select(TargetsOf).ToArray();
            }
            state.Supplies = StateSerializer.CreateSerializedGameState(SerializedMonoSingleton<MapController>.Instance.Grid);
            state.Supplies.Map = null;
            var seen = SerializedMonoSingleton<UnlockStateController>.Instance.TutorialState;
            state.HeirloomPanel = seen.HasUnlockedHeirloomPanel;
            state.ConsumablePanel = seen.HasUnlockedConsumablePanel;
            return state;
        }

        // Does what the guest clicked, through the same code as a click by the host.
        // Returns null when it worked, otherwise the reason it didn't.
        public static string Act(string action, int id, out string did)
        {
            did = null;
            bool open = ShopOpen, picking = PackOpen;
            var money = MonoSingleton<ScoreController>.HasInstance ? MonoSingleton<ScoreController>.Instance : null;
            if (action == "buy")
            {
                var item = (open ? SaleItems() : Enumerable.Empty<ShopItem>()).Concat(picking ? PackItems() : Enumerable.Empty<ShopItem>())
                    .FirstOrDefault(i => i.GetInstanceID() == id);
                if (!item) return "that one is already gone";
                if (!item.CanPurchase()) return "not enough gold";
                string name = item.Name;
                if (picking) StopViewingMap();
                item.OnPointerClick(new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left });
                if (Available(item)) return "there is no free slot for it";
                did = "Your friend picked " + name;
                return null;
            }
            if (action == "skippack" || action == "rerollpack")
            {
                if (!picking) return "that pack is already closed";
                var picker = MonoSingleton<PackSelectionPanel>.Instance;
                if (action == "rerollpack" && ((bool)_rerolledOnce.GetValue(picker) || (bool)_pickedAny.GetValue(picker) || money.Rerolls <= 0
                    || !MonoSingleton<ItemHeirloomController>.Instance.IsItemWithTagEquipped(GameTag.DiceCup))) return "that pack can't be rerolled";
                StopViewingMap();
                if (action == "skippack") picker.SkipSelection(); else picker.PressRerollButton();
                did = action == "skippack" ? "Your friend skipped the pack" : "Your friend rerolled the pack";
                return null;
            }
            if (!open) return "the shop is closed";
            var panel = MonoSingleton<ShopPanel>.Instance;
            if (action == "done") { did = "Your friend is done shopping"; return null; }
            if (action == "refresh")
            {
                if (money.Money < (int)_refreshCost.GetValue(panel)) return "not enough gold";
                panel.PressRefreshButton();
                did = "Your friend refreshed the shop";
                return null;
            }
            if (action == "special")
            {
                var button = _special.Select(f => (SpecialConsumablesPurchaseButton)f.GetValue(panel)).FirstOrDefault(b => (int)b.GameItemType == id && b.gameObject.activeSelf);
                if (!button) return "that isn't for sale";
                if (!money.CanAfford(button.Price)) return "not enough gold";
                button.Press();
                did = "Your friend bought a " + button.GameItemType.ToString().ToLowerInvariant();
                return null;
            }
            return "unknown request";
        }

        // The host may be looking at the map while a pack is open. Come back first,
        // or the pack's screen stays hidden after it closes.
        static void StopViewingMap()
        {
            var parent = (Transform)_optionsParent.GetValue(MonoSingleton<PackSelectionPanel>.Instance);
            if (!parent.gameObject.activeSelf) SerializedMonoSingleton<UiElementStateController>.Instance.PressShowPackSelectionButton();
        }

        // ---- Guest

        // False while the guest has another screen open, such as the menu.
        public static bool CanShow
        {
            get
            {
                if (!HasScene || SerializedMonoSingleton<TriggerQueue>.Instance.IsRunning) return false;
                var s = IC.CurrentInteractionState;
                return s == IC.SelectingBuilding || s == IC.PlacingBuilding || s == IC.Shopping || s == IC.OpeningPack || s == IC.SelectingQuest || ItemHooks.Aiming;
            }
        }

        public static bool SceneLoaded { get { return HasScene; } }

        public static void Show(ShopState state)
        {
            var panel = MonoSingleton<ShopPanel>.Instance;
            if (panel != _panel)
            {
                _panel = panel;
                _onSale.Clear();
                _toPick.Clear();
            }
            GameHooks.DropHeldBuilding();
            if (state.Open || state.Picking)
            {
                GuestMirror.MatchSupplies(state.Supplies);
                GameHooks.ShowSupplies(state.Supplies);
                var seen = SerializedMonoSingleton<UnlockStateController>.Instance.TutorialState;
                seen.HasUnlockedHeirloomPanel = state.HeirloomPanel;
                seen.HasUnlockedConsumablePanel = state.ConsumablePanel;
            }
            ShowSale(panel, state);
            ShowPack(state);

            _populated.SetValue(IC.Shopping, state.Open);
            InteractionState wanted = state.Picking ? (InteractionState)IC.OpeningPack : state.Open ? IC.Shopping : (InteractionState)IC.SelectingBuilding;
            // The council's screen closes itself.
            if (wanted == IC.SelectingBuilding && CouncilHooks.Open) return;
            if (wanted == IC.SelectingBuilding) GameHooks.KeepChoices();
            if (IC.CurrentInteractionState != wanted) IC.ChangeToState(wanted);
            Shared.SceneOrchestrator.Instance.StartCoroutine(TidyBars());
        }

        // A panel that the game hides right after loading a city never finishes setting
        // itself up. Without this, the first heirloom shows without its frame and with
        // the empty jewelry box beside it.
        static IEnumerator TidyBars()
        {
            foreach (float wait in new[] { 0.1f, 0.4f })
            {
                yield return new WaitForSeconds(wait);
                if (!MonoSingleton<HeirloomsPanel>.HasInstance || !MonoSingleton<ConsumablesPanel>.HasInstance) yield break;
                var heirlooms = MonoSingleton<HeirloomsPanel>.Instance;
                if (!heirlooms.HeirloomUsePanel.CurrentHeirloom)
                    foreach (var extra in new[] { heirlooms.JewelryBoxPanel, heirlooms.BookshelfPanel }) extra.gameObject.SetActive(false);
                LayoutRebuilder.MarkLayoutForRebuild((RectTransform)heirlooms.transform);
                LayoutRebuilder.MarkLayoutForRebuild((RectTransform)MonoSingleton<ConsumablesPanel>.Instance.transform);
            }
        }

        static void ShowSale(ShopPanel panel, ShopState state)
        {
            var singles = (Transform)_singles.GetValue(panel);
            var packs = (Transform)_packs.GetValue(panel);
            if (_onSale.Count == 0)
                foreach (var old in singles.Cast<Transform>().Concat(packs.Cast<Transform>()).ToArray()) UnityEngine.Object.Destroy(old.gameObject);
            Drop(_onSale, state.Ids);
            if (!state.Open) return;

            foreach (var field in _front)
            {
                var part = field.GetValue(panel.Exterior);
                (part as GameObject ?? ((Component)part).gameObject).SetActive(false);
            }
            for (int i = 0; i < state.Ids.Length; i++)
            {
                ShopItem item;
                if (!_onSale.TryGetValue(state.Ids[i], out item))
                {
                    if (state.Packs[i])
                        item = panel.InstantiatePack(JsonUtility.FromJson<PackData>(state.Details[i]), packs).GetComponent<ShopItem>();
                    else
                    {
                        _targets = ReadTargets(state.Details[i]);
                        try { item = panel.CreateShopSingle(state.Types[i], state.Tags[i], MonoSingleton<MilestoneManager>.Instance.CurrentMilestone, singles, state.Prices[i]).GetComponent<ShopItem>(); }
                        finally { _targets = null; }
                    }
                    _onSale[state.Ids[i]] = item;
                }
                // Also recolors the price for the money left.
                item.PriceTag.SetPrice(state.Prices[i], false);
            }
            _refreshCost.SetValue(panel, state.RefreshCost);
            ((TMPro.TextMeshProUGUI)_refreshText.GetValue(panel)).text = state.RefreshCost.ToString();
            var prices = new[] { state.Supplies.RerollsPrice, state.Supplies.RemovesPrice, state.Supplies.DismissesPrice };
            for (int i = 0; i < _special.Length; i++)
            {
                var button = _special[i].GetValue(panel);
                _specialPrice.SetValue(button, prices[i]);
                _updateSpecialPrice.Invoke(button, null);
            }
        }

        static void ShowPack(ShopState state)
        {
            var picker = MonoSingleton<PackSelectionPanel>.Instance;
            var info = (UiAnimator)_info.GetValue(picker);
            bool wasShown = _toPick.Count > 0;
            bool samePack = wasShown && state.PickIds.Any(_toPick.ContainsKey);
            Drop(_toPick, state.PickIds);
            if (!samePack)
            {
                _options.SetValue(picker, new List<ShopSingle>());
                ((Transform)_optionsParent.GetValue(picker)).gameObject.SetActive(true);
                SerializedMonoSingleton<UiElementStateController>.Instance.ShowPackSelectionButton.gameObject.SetActive(false);
            }
            if (!state.Picking)
            {
                if (wasShown) info.Hide();
                return;
            }
            _items.SetValue(picker, MonoSingleton<ItemHeirloomController>.Instance);
            _score.SetValue(picker, MonoSingleton<ScoreController>.Instance);
            _picksLeft.SetValue(picker, state.PicksLeft);
            _rerolledOnce.SetValue(picker, state.PackRerolled);
            _pickedAny.SetValue(picker, state.PackPicked);
            if (samePack) return;

            var layout = (HorizontalLayoutGroup)_layout.GetValue(picker);
            layout.enabled = true;
            var options = (List<ShopSingle>)_options.GetValue(picker);
            for (int i = 0; i < state.PickIds.Length; i++)
            {
                _targets = ReadTargets(state.PickDetails[i]);
                try { _addOption.Invoke(picker, new object[] { state.PickTags[i], state.PickType }); }
                finally { _targets = null; }
                _toPick[state.PickIds[i]] = options[options.Count - 1].GetComponent<ShopItem>();
            }
            info.Show();
            // Like the game does, so the cards left don't jump when one is picked.
            picker.StartCoroutine(StopLayout(layout));
        }

        static IEnumerator StopLayout(HorizontalLayoutGroup layout)
        {
            yield return new WaitForSeconds(0.5f);
            if (_toPick.Count > 0) layout.enabled = false;
        }

        static void Drop(Dictionary<int, ShopItem> shown, int[] keep)
        {
            foreach (int id in shown.Keys.Except(keep).ToArray())
            {
                if (shown[id]) UnityEngine.Object.Destroy(shown[id].gameObject);
                shown.Remove(id);
            }
        }

        static GamePieceCategory[] ReadTargets(string text)
        {
            return string.IsNullOrEmpty(text) ? new GamePieceCategory[0] : text.Split(',').Select(t => (GamePieceCategory)int.Parse(t)).ToArray();
        }

#if SELFTEST
        public static Dictionary<int, ShopItem> OnSale { get { return _onSale; } }
        public static Dictionary<int, ShopItem> ToPick { get { return _toPick; } }
        public static IEnumerable<ShopItem> HostSale { get { return SaleItems(); } }
#endif
    }
}
