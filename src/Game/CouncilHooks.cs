using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Entities;
using HarmonyLib;
using IO.GameState;
using Interaction;
using Interaction.InteractionStates;
using Library;
using Quests;
using UI;
using UI.Quests;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // The council requests on offer right now. Either player can pick one.
    [Serializable]
    sealed class CouncilState
    {
        public bool Open;
        // Each is the game's own save format for a request.
        public string[] Requests = new string[0];
        public int[] Ids = new int[0];
        // The one the host has clicked, or -1.
        public int Selected = -1;
        public int RerollCost;
        public int Money;
    }

    // The council half of GameHooks. Both see the same requests, and the first to confirm one decides.
    // The host's game does the picking, so the guest's buttons are requests, like in the shop.
    static class CouncilHooks
    {
        static FieldInfo _parent, _selected, _cost, _showButton, _items, _score, _populated, _possible, _current, _border;
        static MethodInfo _clear, _addOption;
        // The requests on the guest's screen.
        static string[] _shown = new string[0];
        static int[] _ids = new int[0];
        // For the request the host has clicked. The game marks this player's own in cyan.
        static readonly Color HostColor = new Color(1f, 0.85f, 0.2f);
        static QuestSelectionPanel _panel;

        static CoopSession Session { get { return GameHooks.Session; } }
        static bool Guest { get { return Session != null && Session.IsGuest; } }
        static InteractionController IC { get { return SerializedMonoSingleton<InteractionController>.Instance; } }

        public static void Install(Harmony harmony)
        {
            var panel = typeof(QuestSelectionPanel);
            _parent = GameHooks.Field(panel, "_questOptionsParent");
            _selected = GameHooks.Field(panel, "_selected");
            _cost = GameHooks.Field(panel, "_currentRerollCost");
            _showButton = GameHooks.Field(panel, "_showOptionsButton");
            _items = GameHooks.Field(panel, "IC");
            _score = GameHooks.Field(panel, "SC");
            _clear = GameHooks.Method(panel, "Clear");
            _addOption = GameHooks.Method(panel, "InstantiateOption");
            _populated = GameHooks.Field(typeof(SelectingQuest), "_hasBeenPopulated");
            _possible = GameHooks.Field(typeof(CouncilQuestController), "_possibleQuests");
            _current = GameHooks.Field(typeof(CouncilQuestController), "_currentQuests");
            _border = GameHooks.Field(typeof(CouncilQuestOptionButton), "_border");
            harmony.Patch(GameHooks.Method(panel, "Confirm"), new HarmonyMethod(typeof(CouncilHooks), nameof(BeforeConfirm)));
            harmony.Patch(GameHooks.Method(panel, "PressRerollButton"), new HarmonyMethod(typeof(CouncilHooks), nameof(BeforeReroll)));
            harmony.Patch(GameHooks.Method(typeof(CouncilQuest), "ClaimReward"), new HarmonyMethod(typeof(CouncilHooks), nameof(BeforeClaim)), new HarmonyMethod(typeof(CouncilHooks), nameof(AfterClaim)));
        }

        static bool BeforeConfirm(QuestSelectionPanel __instance)
        {
            if (!Guest) return true;
            int index = Array.IndexOf(Options, (CouncilQuestOptionButton)_selected.GetValue(__instance));
            if (index >= 0 && index < _ids.Length) Session.RequestShop("council", _ids[index]);
            return false;
        }

        static bool BeforeReroll()
        {
            if (!Guest) return true;
            Session.RequestShop("rerollcouncil", 0);
            return false;
        }

        static bool BeforeClaim(ref bool __result)
        {
            if (!Guest) return true;
            Session.Tell("The host claims the council's reward");
            __result = false;
            return false;
        }

        // A reward can be claimed in the middle of a turn, which changes the shared supplies.
        static void AfterClaim(bool __result)
        {
            if (__result && !Guest && Session != null) Session.SuppliesChanged();
        }

        // ---- Host

        public static bool Open
        {
            get { return SerializedMonoSingleton<InteractionController>.HasInstance && IC.CurrentInteractionState != null && IC.CurrentInteractionState == IC.SelectingQuest; }
        }

        public static CouncilState Capture()
        {
            var state = new CouncilState { Open = Open };
            if (!state.Open) return state;
            var panel = MonoSingleton<QuestSelectionPanel>.Instance;
            var options = Options;
            state.Ids = options.Select(o => o.GetInstanceID()).ToArray();
            state.Requests = options.Select(o => ToJson(o.Quest)).ToArray();
            state.Selected = Array.IndexOf(options, (CouncilQuestOptionButton)_selected.GetValue(panel));
            state.RerollCost = (int)_cost.GetValue(panel);
            state.Money = MonoSingleton<GameState.ScoreController>.Instance.Money;
            return state;
        }

        // Does what the guest clicked. Returns null when it worked, otherwise the reason it didn't.
        public static string Act(string action, int id, out string did)
        {
            did = null;
            if (!Open || MonoSingleton<CouncilQuestController>.Instance.CurrentQuest() != null) return "the council request is already picked";
            var panel = MonoSingleton<QuestSelectionPanel>.Instance;
            if (action == "rerollcouncil")
            {
                if (MonoSingleton<GameState.ScoreController>.Instance.Money < (int)_cost.GetValue(panel)) return "not enough gold";
                StopViewingMap(panel);
                panel.PressRerollButton();
                did = "Your friend rerolled the council requests";
                return null;
            }
            var option = Options.FirstOrDefault(o => o.GetInstanceID() == id);
            if (!option) return "that request is already gone";
            StopViewingMap(panel);
            if ((CouncilQuestOptionButton)_selected.GetValue(panel) != option) panel.SelectQuest(option);
            panel.Confirm();
            did = "Your friend picked the council request";
            return null;
        }

        // Either player may be looking at the map when the other one picks.
        static void StopViewingMap(QuestSelectionPanel panel)
        {
            if (((Component)_showButton.GetValue(panel)).gameObject.activeSelf) panel.PressShowRequestButton();
        }

        static string ToJson(CouncilQuest q)
        {
            return JsonUtility.ToJson(new SerializedQuest
            {
                QuestType = q.Type, TargetCategory = q.TargetCategory, TargetAmount = q.TargetAmountRemaining,
                QuestGiver = q.QuestGiver, QuestReward = q.QuestReward, Completed = q.Completed
            });
        }

        // ---- Guest

        static CouncilQuest FromSave(SerializedQuest saved)
        {
            if (saved == null || saved.QuestType == CouncilQuestType.None || !MonoSingleton<CouncilQuestController>.HasInstance) return null;
            var data = ((List<CouncilQuestData>)_possible.GetValue(MonoSingleton<CouncilQuestController>.Instance)).FirstOrDefault(d => d.CouncilQuestType == saved.QuestType);
            return data ? new CouncilQuest(saved, data) : null;
        }

        public static void Show(CouncilState state)
        {
            if (!state.Open)
            {
                if (!Open) return;
                StopViewingMap(MonoSingleton<QuestSelectionPanel>.Instance);
                GameHooks.KeepChoices();
                IC.ChangeToState(IC.SelectingBuilding);
                return;
            }
            GameHooks.DropHeldBuilding();
            bool opening = !Open;
            // Without this, the guest's game rolls its own requests.
            _populated.SetValue(IC.SelectingQuest, true);
            if (opening) IC.ChangeToState(IC.SelectingQuest);
            GameHooks.SetMoney(state.Money);
            SerializedMonoSingleton<MoneyPanel>.Instance.UpdateMoneyCount();

            var panel = MonoSingleton<QuestSelectionPanel>.Instance;
            _items.SetValue(panel, MonoSingleton<ItemHeirloomController>.Instance);
            _score.SetValue(panel, MonoSingleton<GameState.ScoreController>.Instance);
            _cost.SetValue(panel, state.RerollCost);
            var parent = (Transform)_parent.GetValue(panel);
            if (opening || panel != _panel || !_shown.SequenceEqual(state.Requests))
            {
                _panel = panel;
                _shown = state.Requests;
                _clear.Invoke(panel, null);
                // The old ones are only gone at the end of the frame.
                foreach (var old in parent.Cast<Transform>().ToArray()) old.SetParent(null, false);
                foreach (var json in state.Requests)
                {
                    var quest = FromSave(JsonUtility.FromJson<SerializedQuest>(json));
                    if (quest != null) _addOption.Invoke(panel, new object[] { quest });
                }
            }
            _ids = state.Ids;
            var options = Options;
            var own = (CouncilQuestOptionButton)_selected.GetValue(panel);
            for (int i = 0; i < options.Length; i++)
            {
                if (options[i] == own) continue;
                options[i].ToggleBorderSelected(false);
                if (i == state.Selected) ((UnityEngine.UI.Image)_border.GetValue(options[i])).color = HostColor;
            }
        }

        static CouncilQuestOptionButton[] Options
        {
            get
            {
                var all = ((Transform)_parent.GetValue(MonoSingleton<QuestSelectionPanel>.Instance)).Cast<Transform>().Select(t => t.GetComponent<CouncilQuestOptionButton>()).Where(o => o).ToArray();
                // Right after a reroll the old ones are still there, in front of the new ones.
                return all.Skip(Math.Max(0, all.Length - 3)).ToArray();
            }
        }

        // How far along the accepted request is.
        public static void MatchRequest(SerializedQuest host)
        {
            if (!MonoSingleton<CouncilQuestController>.HasInstance || !MonoSingleton<CouncilQuestTextArea>.HasInstance) return;
            var controller = MonoSingleton<CouncilQuestController>.Instance;
            var mine = controller.CurrentQuest();
            var wanted = FromSave(host);
            if (wanted == null ? mine == null : mine != null && ToJson(mine) == ToJson(wanted)) return;
            var area = MonoSingleton<CouncilQuestTextArea>.Instance;
            _current.SetValue(controller, wanted == null ? new List<CouncilQuest>() : new List<CouncilQuest> { wanted });
            if (wanted == null) { area.RemoveCurrentQuests(); area.Hide(); }
            else { area.PopulateWith(wanted); area.Show(); }
        }

#if SELFTEST
        public static CouncilQuestOptionButton[] Shown { get { return Options; } }
        public static string Current
        {
            get
            {
                var q = MonoSingleton<CouncilQuestController>.HasInstance ? MonoSingleton<CouncilQuestController>.Instance.CurrentQuest() : null;
                return q == null ? "" : ToJson(q);
            }
        }
        public static string Save(CouncilQuestOptionButton option) { return ToJson(option.Quest); }

        // What is on this screen, in words, for comparing the two copies.
        public static string OnScreen
        {
            get
            {
                if (!Open) return "closed";
                return string.Join("\n", Options.Select(o => ToJson(o.Quest) + " " + string.Join("|", o.GetComponentsInChildren<TMPro.TextMeshProUGUI>().Select(t => t.text))));
            }
        }
#endif
    }
}
