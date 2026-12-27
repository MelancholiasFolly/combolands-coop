using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Audio;
using GameState;
using HarmonyLib;
using IO;
using Interaction;
using Entities;
using Library;
using Progression;
using UI;
using UI.EndingScreens;
using UI.MilestoneScreen;
using UnityEngine;
using System.Collections.Generic;

namespace CombolandsCoop.Game
{
    // The host's result when a run ends, in the parts the game's end screen adds up.
    [Serializable]
    sealed class RunResult
    {
        // Different for every finished run, so that none is added twice.
        public string Id = "";
        public bool Won;
        // Endless play after a win. The game gives no experience for it.
        public bool Endless;
        public CitySize[] Milestones = new CitySize[0];
        public int[] Scores = new int[0];
        // Points for leftover gold and heirlooms, 10 for each gold.
        public int GoldScore;

        public bool IsValid
        {
            get
            {
                return Id != null && Id.Length <= 64 && (Endless || Id != "") && Milestones.Length == Scores.Length && Milestones.Length <= 50 && Milestones.Distinct().Count() == Milestones.Length
                    && Scores.All(s => Math.Abs((long)s) <= 100000) && GoldScore >= 0 && GoldScore <= 1000;
            }
        }
    }

    // Shows the guest the end of the host's run and adds the same experience, and the win if it was
    // one, to the guest's own profile. Nothing the host unlocked is copied.
    static class RunEnd
    {
        static FieldInfo _state, _configs, _midRun, _won;
        static MethodInfo _path;

        public static void Install(Harmony harmony)
        {
            _state = GameHooks.Field(typeof(UnlockStateController), "_unlockState");
            _configs = GameHooks.Field(typeof(UnlockStateController), "_guildUnlockConfigs");
            _midRun = GameHooks.Field(typeof(GameController), "_unlockedMidRun");
            _won = GameHooks.Field(typeof(VictoryScreenSequence), "_won");
            _path = AccessTools.PropertyGetter(typeof(StateSaver), "PATH") ?? throw new MissingMethodException("StateSaver", "PATH");
            harmony.Patch(GameHooks.Method(typeof(VictoryScreenSequence), "StartSequence"), new HarmonyMethod(typeof(RunEnd), nameof(BeforeSequence)));
            harmony.Patch(GameHooks.Method(typeof(EndingScreen), "Populate"), new HarmonyMethod(typeof(RunEnd), nameof(BeforeEndless)));
        }

        // The guest is getting the achievements its own profile has earned.
        public static bool Awarding { get; private set; }

        // Runs before the game empties the host's gold for the score.
        static void BeforeSequence(bool won)
        {
            if (!Hosting) return;
            var tally = SerializedMonoSingleton<MilestoneScoreTally>.Instance.MilestoneScores;
            GameHooks.Session.HostRunEnded(new RunResult
            {
                Id = Guid.NewGuid().ToString("N"),
                Won = won,
                Milestones = tally.Keys.ToArray(),
                Scores = tally.Values.ToArray(),
                GoldScore = Mathf.Clamp((MonoSingleton<ScoreController>.Instance.Money + HeirloomGold) * 10, 0, 1000)
            });
        }

        static void BeforeEndless(bool won)
        {
            if (Hosting) GameHooks.Session.HostRunEnded(new RunResult { Won = won, Endless = true });
        }

        static bool Hosting
        {
            get { return GameHooks.Session != null && GameHooks.Session.InSession && !GameHooks.Session.IsGuest; }
        }

        static int HeirloomGold
        {
            get { return MonoSingleton<ItemHeirloomController>.Instance.Items.Sum(i => i != null ? i.SellPrice : 0); }
        }

        // The end screen is still counting, or has something to click through.
        public static bool Showing
        {
            get { return MonoSingleton<VictoryScreenSequence>.HasInstance && MonoSingleton<VictoryScreenSequence>.Instance.InProgress; }
        }

        // The guest may have saved this run just before losing the connection.
        public static bool AlreadySaved(RunResult result)
        {
            return result.Id != "" && ProfileFile.LastRun((string)_path.Invoke(null, null)) == result.Id;
        }

        public static void Show(RunResult result)
        {
            // First, because nothing may be shown or saved if the profile can't be read.
            string folder = (string)_path.Invoke(null, null);
            ProfileFile.Check(folder);
            var profile = LoadOwnProfile();

            GameHooks.DropHeldBuilding();
            var tally = SerializedMonoSingleton<MilestoneScoreTally>.Instance.MilestoneScores;
            tally.Clear();
            for (int i = 0; i < result.Scores.Length; i++) tally[result.Milestones[i]] = result.Scores[i];
            // The end screen works the gold score out again, so give it gold that comes to the host's.
            GameHooks.SetMoney(result.GoldScore / 10 - HeirloomGold);

            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            // Without the "won" parameter the game shows the screen but doesn't start it.
            ic.ChangeToState(ic.ShowingNewVictoryScreen);
            _state.SetValue(SerializedMonoSingleton<UnlockStateController>.Instance, profile);
            // Unlocks the host found during the run are the host's.
            _midRun.SetValue(MonoSingleton<GameController>.Instance, new UnlockedMidRun());
            if (result.Won)
            {
                profile.ClearUnlockedLastRun();
                profile.OverallStatsTracker.WinRun();
            }
            var screen = MonoSingleton<VictoryScreenSequence>.Instance;
            screen.Show(result.Won);
            // Hides the endless button. The host decides whether to carry on.
            _won.SetValue(screen, false);
            // Adds all the experience before it returns. The rest is animation.
            screen.StartSequence(result.Won);
            MonoSingleton<MusicController>.Instance.StartCouncil();
            ProfileFile.Save(folder, profile);
            ProfileFile.SetLastRun(folder, result.Id);

            // Only now, so achievements always match what the guest's own profile has saved.
            if (!SerializedMonoSingleton<External.AchievementsHandler>.HasInstance) return;
            Awarding = true;
            try { SerializedMonoSingleton<External.AchievementsHandler>.Instance.EvaluateAchievements(); }
            finally { Awarding = false; }
        }

        // The profile in memory is mixed with the host's by now. The file isn't.
        static UnlockState LoadOwnProfile()
        {
            var configs = (Dictionary<Entities.GamePieceCategory, GuildUnlockConfig>)_configs.GetValue(SerializedMonoSingleton<UnlockStateController>.Instance);
            return StateSaver.LoadSavedUnlockState(new UnlockState(configs.Values.ToArray()));
        }
    }
}
