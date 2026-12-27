#if SELFTEST
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using CombolandsCoop.Game;
using CombolandsCoop.Net;
using Entities;
using Entities.Data;
using Progression;
using Library.Extensions;
using Environment;
using GameState;
using HarmonyLib;
using IO;
using Interaction;
using Library;
using Shared;
using Steamworks;
using UnityEngine;

namespace CombolandsCoop
{
    // Two copies of the game on one PC, joined over a local connection in place of Steam.
    // Only in the self-test build. Saves are redirected and achievements are off.
    static partial class SelfTest
    {
        static readonly string Role = System.Environment.GetEnvironmentVariable("COMBOLANDS_COOP_TEST");
        static readonly string Dir = System.Environment.GetEnvironmentVariable("COMBOLANDS_COOP_TEST_DIR");
        static bool _started;
        static CoopSession _session;
        static string _lastLog = "", _refusal = "";
        static float _lastNote;

        static bool On { get { return !string.IsNullOrEmpty(Role); } }

        public static void Install(Harmony harmony)
        {
            if (!On) return;
            harmony.Patch(AccessTools.PropertyGetter(typeof(StateSaver), "PATH"), new HarmonyMethod(typeof(SelfTest), nameof(TestPath)));
            harmony.Patch(AccessTools.Method(typeof(External.SteamAchievements), "CompleteAchievement"), new HarmonyMethod(typeof(SelfTest), nameof(Achieved)) { priority = Priority.Last });
            Note("mod loaded, saves redirected");
        }

        static bool TestPath(ref string __result) { __result = Path.Combine(Dir, "save-" + Role); return false; }
        // Never reaches Steam. Notes the ones that would have.
        static readonly List<string> _achieved = new List<string>();
        static bool Achieved(External.Achievement achievement, bool __runOriginal)
        {
            if (__runOriginal && !_achieved.Contains(achievement.ToString())) { _achieved.Add(achievement.ToString()); Note("achievement " + achievement); }
            return false;
        }

        static void Note(string text)
        {
            if (text.StartsWith("Could not") && !_expectBad) text = "FAIL " + text;
            _lastLog = text;
            if (text.StartsWith("Host refused")) _refusal = text;
            _lastNote = Time.realtimeSinceStartup;
            File.AppendAllText(Path.Combine(Dir, Role + ".log"), Time.realtimeSinceStartup.ToString("0.0") + " " + text + "\n");
        }

        static void Flag(string name, string text = "") { File.WriteAllText(Path.Combine(Dir, name), text); }
        static bool Has(string name) { return File.Exists(Path.Combine(Dir, name)); }

        public static bool Update(MonoBehaviour runner, BepInEx.Logging.ManualLogSource log)
        {
            if (!On) return false;
            // Hidden copies otherwise run at thousands of frames a second and waste CPU.
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            AudioListener.volume = 0f;
            if (MonoSingleton<UI.Tutorialization.TutorialPanel>.HasInstance && MonoSingleton<UI.Tutorialization.TutorialPanel>.Instance.IsShown) MonoSingleton<UI.Tutorialization.TutorialPanel>.Instance.Hide();
            if (Full && _session != null) Time.timeScale = Speed;
            if (_session != null) _session.Update();
            if (Time.realtimeSinceStartup > (Full ? 560f : Drops ? 330f : 260f)) { Note("FAIL timeout, last: " + _lastLog); Application.Quit(); }
            if (Full && Time.realtimeSinceStartup > _lastNote + 50f)
            {
                string state = SerializedMonoSingleton<InteractionController>.HasInstance ? SerializedMonoSingleton<InteractionController>.Instance.CurrentInteractionState + "" : "no city";
                Note("FAIL stuck in " + state + ", last: " + _lastLog);
                Application.Quit();
            }
            if (!_started && MonoSingleton<SceneOrchestrator>.HasInstance && MonoSingleton<SceneOrchestrator>.Instance.IsMenuCurrentlyLoaded)
            {
                _started = true;
                Note("menu reached");
                runner.StartCoroutine(Guarded(Drops ? Role == "host" ? DropsHost() : DropsGuest() : Full ? Role == "host" ? FullHost() : FullGuest() : Role == "host" ? Host() : Guest()));
            }
            return true;
        }

        static IEnumerator Guarded(IEnumerator body)
        {
            // Runs nested steps itself, so that a mistake in any of them is reported.
            var steps = new Stack<IEnumerator>();
            steps.Push(body);
            while (steps.Count > 0)
            {
                object current;
                try { if (!steps.Peek().MoveNext()) { steps.Pop(); continue; } current = steps.Peek().Current; }
                catch (Exception e) { Note("FAIL " + e); break; }
                var step = current as IEnumerator;
                if (step != null) steps.Push(step); else yield return current;
            }
            Note("done");
            Application.Quit();
        }

        // With -Pictures, saves what the game camera sees. Works without a window.
        static void Photo(string name = "")
        {
            if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("COMBOLANDS_COOP_TEST_PICTURES"))) return;
            var target = new RenderTexture(1920, 1080, 24);
            var cam = Camera.main;
            cam.targetTexture = target;
            Canvas.ForceUpdateCanvases();
            cam.Render();
            RenderTexture.active = target;
            var image = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0);
            cam.targetTexture = null;
            RenderTexture.active = null;
            File.WriteAllBytes(Path.Combine(Dir, Role + name + ".png"), image.EncodeToPNG());
            foreach (var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(c => c.isRootCanvas))
                Note("canvas " + c.name + " " + c.renderMode + " " + ((RectTransform)c.transform).rect.size + " camera " + c.worldCamera);
            if (!MonoSingleton<UI.BuildingChoiceBar>.HasInstance) return;
            var bar = (RectTransform)MonoSingleton<UI.BuildingChoiceBar>.Instance.transform;
            Note("bar parent " + bar.parent.name + " " + ((RectTransform)bar.parent).rect + " bar at " + bar.anchoredPosition + " " + bar.rect);
        }

        // Presses OK the way a click does, and checks that it stays closed.
        static IEnumerator Warned(string when, string photo)
        {
            yield return Until(() => _session.Warning.IsShown);
            yield return new WaitForSeconds(0.3f);
            var canvas = _session.Warning.Panel.GetComponent<Canvas>();
            if (photo != "")
            {
                // The test camera sees only canvases that belong to a camera.
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = Camera.main;
                var like = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).First(c => c != canvas && c.name.Contains("Victory") || c != canvas && c.isRootCanvas);
                canvas.planeDistance = 1f;
                canvas.sortingLayerID = SortingLayer.layers.Last().id;
                foreach (var part in canvas.GetComponentsInChildren<Transform>()) part.gameObject.layer = like.gameObject.layer;
                yield return null;
                Photo(photo);
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            }
            yield return null;
            var ok = canvas.GetComponentsInChildren<UnityEngine.UI.Button>().Last();
            var click = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { position = ok.transform.position };
            var hits = new List<UnityEngine.EventSystems.RaycastResult>();
            canvas.GetComponent<UnityEngine.UI.GraphicRaycaster>().Raycast(click, hits);
            bool reachable = hits.Count > 0 && hits[0].gameObject == ok.gameObject;
            ok.OnPointerClick(click);
            yield return new WaitForSeconds(0.5f);
            Note((_session.Warning.IsShown || !reachable ? "FAIL" : "PASS") + " restart warning " + when + (reachable ? "" : ", OK can't be clicked"));
        }

        static IEnumerator Until(Func<bool> check) { while (!check()) yield return null; }

        // Everything both screens should agree on, in one comparable text.
        static string Picture()
        {
            bool host = Role == "host";
            var mine = GameHooks.OwnHand;
            var theirs = _session.PartnerHand ?? new Hand();
            var state = HostState.Capture(host ? mine : theirs, host ? theirs : mine);
            state.RunId = 0;
            var c = state.City;
            string numbers = "week " + state.WeeksSoFar + "/" + state.WeeksAllowed + " remaining " + MonoSingleton<GameController>.Instance.WeeksRemaining
                + " score " + state.Score + "/" + state.ScoreRequired + " milestone " + c.MilestoneIndex + " money " + c.MoneyCount
                + " rerolls " + c.RerollCount + " removes " + c.RemoveCount + " dismisses " + c.DismissCount + " dismissed " + string.Join(" ", c.DismissedTags) + " potions " + state.PlaceAnywhere + state.RareRoll + " enchant " + c.EnchantCount
                + " heirlooms " + string.Join(" ", c.Heirlooms.Select(h => JsonUtility.ToJson(h))) + " items " + string.Join(" ", c.Consumables.Select(i => JsonUtility.ToJson(i)))
                + " gems " + string.Join(" ", c.Gems) + " tomes " + string.Join(" ", c.Tomes) + " council " + string.Join(" ", c.Council.Select(v => v.CouncilCharacter + "=" + v.Votes)) + " request " + (c.CurrentQuest == null ? "" : JsonUtility.ToJson(c.CurrentQuest))
                + " prices " + c.RerollsPrice + "," + c.RemovesPrice + "," + c.DismissesPrice
                + "\nhost has " + state.HostHand + " / guest has " + state.GuestHand;
            return numbers + "\n" + string.Join("\n", c.Map.Select(t => t.X + "," + t.Y + " " + t.TileType + " " + JsonUtility.ToJson(t.Building)));
        }
        // The allowed spot with the most scoring neighbours, so that turns set off combos.
        static Vector2Int FindSpot(GameTag tag)
        {
            var map = SerializedMonoSingleton<MapController>.Instance;
            var bc = MonoSingleton<BuildingController>.Instance;
            var probe = bc.InstantiateBuilding(tag, 0, 0, true);
            int best = -1;
            var spot = Vector2Int.zero;
            try
            {
                for (int x = 0; x < map.Width; x++)
                    for (int y = 0; y < map.Height; y++)
                    {
                        CantPlaceBuildingReason why;
                        probe.transform.position = new Vector3(x, y);
                        BuildingExtensions.ResetCaches();
                        probe.Values.ResetCaches();
                        if (!bc.CanBuildBuildingAt(probe, x, y, out why)) continue;
                        int good = probe.GetTilesInRange().Count(t => t.Building && probe.Behaviour.TileOrBuildingPositiveHighlight(probe, t, t.Building));
                        if (good > best) { best = good; spot = new Vector2Int(x, y); }
                    }
            }
            finally { UnityEngine.Object.DestroyImmediate(probe.gameObject); }
            if (best >= 0) return spot;
            throw new InvalidOperationException("no spot for " + tag);
        }

        static bool IsAt(GameTag tag, Vector2Int at)
        {
            var b = SerializedMonoSingleton<MapController>.Instance.Grid.GetTile(at).Building;
            return b && b.Tag == tag;
        }

        static IEnumerator Host()
        {
            yield return new WaitForSeconds(1f);
            Note("steam initialised: " + SteamManager.Initialized);
            if (SteamManager.Initialized)
            {
                var steam = new SteamLink(Plugin.SessionVersion, Note);
                steam.Host(ELobbyType.k_ELobbyTypePrivate);
                float until = Time.realtimeSinceStartup + 10f;
                while (!steam.InLobby && Time.realtimeSinceStartup < until) yield return null;
                Note(steam.InLobby && steam.IsHost ? "PASS steam lobby created" : "FAIL steam lobby");
                steam.Dispose();
            }
            // Only the host has these. The guest's blank profile must still show them.
            foreach (var m in new[] { GameMechanicUnlock.Shop, GameMechanicUnlock.Heirlooms, GameMechanicUnlock.Blueprints, GameMechanicUnlock.BuildingSupplies, GameMechanicUnlock.Potions, GameMechanicUnlock.Gold })
                SerializedMonoSingleton<UnlockStateController>.Instance.ManuallyUnlockMechanic(m);
            MonoSingleton<SceneOrchestrator>.Instance.LoadMain();
            yield return Until(() => MonoSingleton<MilestoneManager>.HasInstance && MonoSingleton<GameController>.HasInstance && MonoSingleton<GameController>.Instance.RunHasBeenStarted);
            yield return new WaitForSeconds(1f);
            MonoSingleton<MilestoneManager>.Instance.StartNextMilestone();
            yield return Until(() => GameHooks.TurnFullyShown);
            // Out of reach, so the milestone can only end when the test ends it.
            MonoSingleton<GameController>.Instance.DebugSetTarget(100000);
            Note("run started");
            _session = GameHooks.Session = new CoopSession(new TcpLink(true), Note);
            Flag("host.listening");
            yield return Until(() => Has("guest.0"));
            Flag("host.picture0", Picture());
            Photo();

            // Odd turns are the host's, even turns the guest's.
            for (int turn = 1; turn <= Turns; turn++)
            {
                int week = turn;
                if (turn % 2 == 1)
                {
                    Vector2Int at;
                    var tag = PickPlaceable(out at);
                    string refusal = GameHooks.PlaceFrom(GameHooks.OwnHand, tag, at);
                    if (refusal != null) throw new Exception("host placement refused: " + refusal);
                    while (GameHooks.HasMoreToPlace) if (!GameHooks.PlaceHeld(FindSpot(tag))) throw new Exception("no second spot");
                    Note("turn " + turn + ": host placed " + tag + " at " + at);
                }
                if (turn == 2)
                {
                    // Both reroll in the same week, the host first.
                    yield return Until(() => Has("guest.rerolls"));
                    MonoSingleton<ScoreController>.Instance.ChangeRerolls(3 - MonoSingleton<ScoreController>.Instance.Rerolls, null);
                    string guestHad = _session.PartnerHand + "";
                    MonoSingleton<UI.ConsumablesPanel>.Instance.PressRerollButton();
                    yield return Until(() => MonoSingleton<ScoreController>.Instance.Rerolls == 2 && GameHooks.TurnFullyShown);
                    string mine = GameHooks.OwnHand + "";
                    Note((_session.PartnerHand + "" == guestHad ? "PASS" : "FAIL") + " the host's reroll left the guest's choices alone");
                    Flag("host.rerolled", mine);
                    yield return Until(() => Has("guest.rerolled"));
                    Note((GameHooks.OwnHand + "" == mine && MonoSingleton<ScoreController>.Instance.Rerolls == 0 ? "PASS" : "FAIL") + " the guest's rerolls left the host's choices alone");
                    Flag("host.reroll-ok");
                }
                yield return Until(() => MonoSingleton<GameController>.Instance.WeeksSoFar >= week && GameHooks.TurnFullyShown);
                Flag("host.picture" + turn, Picture());
                Flag("host.turn" + turn);
                int t = turn;
                yield return Until(() => Has("guest." + t));
            }
            yield return HostItems();
            // "Skip to end" and the skip button next to this player's own choices, both at once.
            SerializedMonoSingleton<UnlockStateController>.Instance.ManuallyUnlockMechanic(GameMechanicUnlock.ChooseWhenToEndMilestone);
            var endEarly = (UI.SettingsMenu.ToggleGroup)AccessTools.Field(typeof(UI.ScorePanel), "_completeMilestoneEarlyToggle").GetValue(MonoSingleton<UI.ScorePanel>.Instance);
            var skip = (UI.SkipBuildingPanel)AccessTools.Field(typeof(UI.BuildingChoiceBar), "_skipPanel").GetValue(MonoSingleton<UI.BuildingChoiceBar>.Instance);
            yield return new WaitForSeconds(0.5f);
            Photo("-toggle");
            Note("corner with the toggle: " + _session.Panel.Corner);
            endEarly.IsOn = false;
            MonoSingleton<GameController>.Instance.DebugSetTarget(0);
            skip.Toggle(true);
            yield return new WaitForSeconds(1f);
            Photo("-skip");
            string corner = _session.Panel.Corner;
            var early = (UnityEngine.UI.Button)AccessTools.Field(typeof(UI.ScorePanel), "_completeMilestoneEarlyButton").GetValue(MonoSingleton<UI.ScorePanel>.Instance);
            Note((corner.StartsWith("clear") && early.gameObject.activeInHierarchy ? "PASS" : "FAIL") + " nothing covers the partner's buildings: " + corner);
            MonoSingleton<GameController>.Instance.DebugSetTarget(100000);
            endEarly.IsOn = true;
            // A new milestone makes the guest load the city again.
            Note("starting the next milestone");
            var milestones = MonoSingleton<MilestoneManager>.Instance;
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            milestones.StartNextMilestone();
            yield return Until(() => ic.CurrentInteractionState == ic.Shopping);
            MonoSingleton<ScoreController>.Instance.ChangeMoney(200, null);
            var shop = MonoSingleton<UI.ShopPanel>.Instance;
            MonoSingleton<UI.ConsumablesPanel>.Instance.AddConsumable(GameTag.FavourMerchant);
            MonoSingleton<UI.ConsumablesPanel>.Instance.AddConsumable(GameTag.BsGoldPaint);
            shop.Exterior.EnterShop();
            yield return new WaitForSeconds(2f);
            Photo("-shop");
            yield return Until(() => ic.CurrentInteractionState == ic.OpeningPack && ShopHooks.PackOpen);
            yield return new WaitForSeconds(0.5f);
            Photo("-pack");
            yield return Until(() => Has("guest.shopped"));
            var forHost = ShopHooks.HostSale.FirstOrDefault(i => !i.IsBooster && i.CanPurchase());
            if (forHost) { Note("host picks " + forHost.Name); Press(forHost); }
            // The host opens a pack and looks at the map while the guest picks from it.
            var hostPack = ShopHooks.HostSale.FirstOrDefault(i => i.IsBooster && i.CanPurchase());
            if (hostPack)
            {
                Note("host opens " + hostPack.Name);
                Press(hostPack);
                yield return Until(() => ShopHooks.PackOpen);
                MonoSingleton<UI.PackSelectionPanel>.Instance.PressViewMapButton();
                Flag("host.pack");
                yield return Until(() => !ShopHooks.PackOpen && ic.CurrentInteractionState == ic.Shopping);
                var picks = (Transform)AccessTools.Field(typeof(UI.PackSelectionPanel), "_optionsParent").GetValue(MonoSingleton<UI.PackSelectionPanel>.Instance);
                Note(picks.gameObject.activeSelf ? "PASS guest picked from the host's pack" : "FAIL the pack screen stayed hidden");
            }
            else Flag("host.nopack");
            yield return new WaitForSeconds(1f);
            Flag("host.pictureS", ShopPicture(ShopHooks.HostSale));
            Flag("host.shopped");
            yield return Until(() => Has("guest.shopseen"));
            shop.FinishShopping();
            yield return new WaitForSeconds(0.5f);
            while (!GameHooks.TurnFullyShown || MonoSingleton<GameController>.Instance.WeeksSoFar != 0)
                yield return null;
            Flag("host.pictureM", Picture());
            Flag("host.milestone");
            yield return Until(() => Has("guest.next"));

            var guilds = MonoSingleton<GameController>.Instance.GetGuildCategories.Concat(MonoSingleton<GameController>.Instance.GetNeutralCategories).ToArray();
            EndRun(1, false);
            // The host moves on at once. The guest must still get to finish its end screen.
            yield return new WaitForSeconds(3f);
            Photo("-end");
            MonoSingleton<SceneOrchestrator>.Instance.LoadMain();
            yield return Until(() => !MonoSingleton<SceneOrchestrator>.Instance.IsMainCurrentlyLoaded);
            yield return Until(() => MonoSingleton<SceneOrchestrator>.Instance.IsMainCurrentlyLoaded && MonoSingleton<GameController>.HasInstance);
            yield return new WaitForSeconds(2f);
            if (!MonoSingleton<GameController>.Instance.RunHasBeenStarted) MonoSingleton<GameController>.Instance.SelectStartingCategories(guilds, ProgressionRank.Explorer);
            MonoSingleton<MilestoneManager>.Instance.StartNextMilestone();
            yield return Until(() => GameHooks.TurnFullyShown);
            Note("second run started");
            Flag("host.pictureR", Picture());
            Flag("host.run2");
            yield return Until(() => Has("guest.run2"));
            EndRun(2, true);
            yield return Until(() => Has("guest.done"));
        }

        static string _original;
        static string SaveFile(string name) { return Path.Combine(Dir, "save-" + Role, name); }

        // Nothing may be written when the guest's file is damaged or can't be replaced.
        static void BadSaves()
        {
            string file = SaveFile("Unlocks.save"), good = File.ReadAllText(file);
            var result = new RunResult { Milestones = new[] { CitySize.Village }, Scores = new[] { 50 } };
            foreach (var bad in new[] { "", "not a save", good.Substring(0, good.Length / 2) })
            {
                File.WriteAllText(file, bad);
                bool threw = false;
                try { RunEnd.Show(result); } catch (Exception) { threw = true; }
                Note((threw && File.ReadAllText(file) == bad ? "PASS" : "FAIL") + " a damaged progress file (" + bad.Length + " characters) was left alone");
            }
            File.WriteAllText(file, good);
            var profile = SerializedMonoSingleton<UnlockStateController>.Instance.UnlockState;
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) Refused("a locked file", file, good, profile);
            var configs = (Dictionary<GamePieceCategory, GuildUnlockConfig>)AccessTools.Field(typeof(UnlockStateController), "_guildUnlockConfigs").GetValue(SerializedMonoSingleton<UnlockStateController>.Instance);
            Refused("progress that would lose something", file, good, new UnlockState(configs.Values.ToArray()));

            // A copy of a real player's progress file, through a won run.
            string real = Path.Combine(Dir, "save-backup", "Unlocks.save");
            if (!File.Exists(real)) return;
            File.Copy(real, file, true);
            var before = Saved();
            result.Won = true;
            RunEnd.Show(result);
            var after = Saved();
            Note((Gained(before, after).Split(' ').All(g => g.EndsWith("+50")) && after.Victories.Count == before.Victories.Count + 1 && after.RunsStarted == before.RunsStarted
                && File.ReadAllText(file + ".before-last-run") == File.ReadAllText(real) ? "PASS" : "FAIL") + " a real progress file kept everything and gained " + Gained(before, after) + " and a win");
        }

        static void Refused(string what, string file, string good, UnlockState profile)
        {
            string why = null;
            try { ProfileFile.Save(Path.GetDirectoryName(file), profile); } catch (Exception e) { why = e.Message; }
            Note((why != null && File.ReadAllText(file) == good && !File.Exists(file + ".coop-new") ? "PASS " : "FAIL ") + what + " was refused: " + why);
        }

        static SerializedUnlockState Saved() { return IOManager<SerializedUnlockState>.LoadFile(Path.Combine(Dir, "save-" + Role), "Unlocks.save"); }

        static string Gained(SerializedUnlockState before, SerializedUnlockState after)
        {
            return string.Join(" ", after.GuildUnlockStates.Select(g => g.Guild + "+" + (g.TotalExp - before.GuildUnlockStates.First(b => b.Guild == g.Guild).TotalExp)).Where(s => !s.EndsWith("+0")).OrderBy(s => s));
        }

        static void EndRun(int run, bool won)
        {
            // Only the host has these scores, so they have to travel.
            var tally = SerializedMonoSingleton<UI.MilestoneScreen.MilestoneScoreTally>.Instance.MilestoneScores;
            tally[CitySize.Village] = 75;
            tally[CitySize.SmallTown] = 110 * run;
            var before = Saved();
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            ic.ChangeToState(ic.ShowingNewVictoryScreen, won);
            string gained = Gained(before, Saved());
            Note("run " + run + " ended, host gained " + gained);
            Flag("host.achieved", string.Join(" ", _achieved.OrderBy(a => a)));
            Flag("host.rank", SerializedMonoSingleton<UnlockStateController>.Instance.Victories.HighestAccessibleRank + "");
            Flag("host.xp" + run, gained);
        }

        // Follows the end screen with the same clicks a player makes, then checks the guest's saved profile.
        static IEnumerator RunEnds(int run, bool won = false, string beforeText = null, bool real = false)
        {
            if (!real) { won = run == 2; beforeText = File.ReadAllText(SaveFile("Unlocks.save")); }
            var before = Packed.Unpack<SerializedUnlockState>(beforeText);
            yield return Until(() => RunEnd.Showing);
            string written = File.ReadAllText(SaveFile("Unlocks.save"));
            Note(File.ReadAllText(SaveFile("Unlocks.save.before-coop")) == _original && File.ReadAllText(SaveFile("Unlocks.save.before-last-run")) == beforeText ? "PASS both backups are right" : "FAIL backups");
            yield return Until(() => Has("host.xp" + run));
            string want = File.ReadAllText(Path.Combine(Dir, "host.xp" + run)), got = Gained(before, Saved());
            Note((got == want && got != "" ? "PASS" : "FAIL") + " run " + run + ": guest gained " + got + ", host gained " + want);
            yield return ClickThrough(run.ToString());
            Note("PASS guest finished the end screen");
            if (run == 2 && !real || Drops && run == 1) yield return Warned("after the last run", "-warning-end");
            else if (!Full) Note(_session.Warning.IsShown ? "FAIL restart warning while following the host" : "PASS no restart warning while following the host");

            // What the guest's own profile should hold: before, plus this experience, and nothing of the host's.
            var after = Saved();
            var configs = (Dictionary<GamePieceCategory, GuildUnlockConfig>)AccessTools.Field(typeof(UnlockStateController), "_guildUnlockConfigs").GetValue(SerializedMonoSingleton<UnlockStateController>.Instance);
            var own = new UnlockState(configs.Values.ToArray());
            own.ApplySavedUnlockData(before);
            foreach (var part in want.Split(' ')) own.AddExpToGuild((GamePieceCategory)Enum.Parse(typeof(GamePieceCategory), part.Split('+')[0]), int.Parse(part.Split('+')[1]));
            if (won)
            {
                var guilds = MonoSingleton<GameController>.Instance.GetGuildCategories;
                own.Victories.Victories.Add(new VictoriesState.VictoryInfo { GuildA = guilds[0], GuildB = guilds[1], Rank = MonoSingleton<GameController>.Instance.CurrentRank });
                own.OverallStatsTracker.WinRun();
                own.UnlockedMechanics.Add(GameMechanicUnlock.Ranks);
            }
            Note(File.ReadAllText(SaveFile("Unlocks.save")) == written ? "PASS written once" : "FAIL profile written again after the end screen started");
            Note("highest rank open to the guest: " + SerializedMonoSingleton<UnlockStateController>.Instance.Victories.HighestAccessibleRank + ", host: " + (won || real ? File.ReadAllText(Path.Combine(Dir, "host.rank")) : "-"));
            var expected = StateSerializer.CreateSerializedUnlockState(own);
            Note((Contents(after) == Contents(expected) ? "PASS" : "FAIL") + " run " + run + ": guest's profile holds only its own unlocks\n  want " + Contents(expected) + "\n  got  " + Contents(after));
        }

        static string Contents(SerializedUnlockState s)
        {
            return "mechanics " + string.Join(",", s.UnlockedMechanics.OrderBy(x => x)) + " buildings " + string.Join(",", s.UnlockedBuildings.OrderBy(x => x)) + " heirlooms " + string.Join(",", s.UnlockedHeirlooms.OrderBy(x => x))
                + " characters " + string.Join(",", s.UnlockedCharacters.OrderBy(x => x)) + " levels " + string.Join(",", s.GuildUnlockStates.Select(g => g.Guild + ":" + g.CurrentLevel + ":" + g.CurrentExp + ":" + g.IsUnlocked))
                + " wins " + s.Victories.Count + "/" + s.RunsWon + " runs " + s.RunsStarted + " gold " + s.GoldEarned + " built " + s.BuildingsCreated;
        }

        const int Turns = 6;

        static GameTag PickPlaceable(out Vector2Int at)
        {
            foreach (var tag in GameHooks.OwnHand.Buildings)
                try { at = FindSpot(tag); return tag; } catch (InvalidOperationException) { }
            throw new Exception("none of the choices fit");
        }

        static IEnumerator Guest()
        {
            yield return Until(() => Has("host.listening"));
            var link = new TcpLink(false);
            // Progress from before co-op, which must survive.
            SerializedMonoSingleton<UnlockStateController>.Instance.AddXp(GamePieceCategory.Neutral, 30);
            // Stands in for a solo run the guest has in progress.
            File.WriteAllText(SaveFile("GameState.save"), "solo run");
            string profileBefore = File.ReadAllText(SaveFile("Unlocks.save"));
            _session = GameHooks.Session = new CoopSession(link, Note);
            link.Connect();
            yield return Until(() => _session.StatesShown == 1 && GameHooks.TurnFullyShown);
            Flag("guest.picture0", Picture());
            yield return new WaitForSeconds(1f);
            Photo();
            Flag("guest.0");
            var ic = SerializedMonoSingleton<InteractionController>.Instance;
            for (int turn = 1; turn <= Turns; turn++)
            {
                int shown = _session.StatesShown;
                if (turn % 2 == 0)
                {
                    Vector2Int at;
                    var tag = PickPlaceable(out at);
                    if (turn == 2)
                    {
                        Click(ic, tag, new Vector2Int(0, 0));
                        yield return Until(() => _lastLog.StartsWith("Host refused"));
                        Note("PASS a spot the host won't allow was refused");
                        var notMine = _session.PartnerHand.Buildings.Except(GameHooks.OwnHand.Buildings).FirstOrDefault();
                        if (notMine != GameTag.None)
                        {
                            Click(ic, notMine, FindSpot(notMine));
                            yield return Until(() => _lastLog.Contains("one of your choices"));
                            Note("PASS guest can't place " + notMine + " from the host's choices");
                        }
                        Flag("guest.rerolls");
                        yield return Until(() => Has("host.rerolled") && _session.PartnerHand + "" == File.ReadAllText(Path.Combine(Dir, "host.rerolled")) && GameHooks.TurnFullyShown);
                        Note("PASS guest sees the host's rerolled choices");
                        // Four buildings make a repeat possible, but hardly twice in a row.
                        bool changed = false;
                        for (int left = 1; left >= 0; left--)
                        {
                            string had = GameHooks.OwnHand + "";
                            MonoSingleton<UI.ConsumablesPanel>.Instance.PressRerollButton();
                            yield return Until(() => MonoSingleton<ScoreController>.Instance.Rerolls == left && GameHooks.TurnFullyShown);
                            changed |= GameHooks.OwnHand + "" != had;
                            Note((changed || left > 0 ? "PASS" : "FAIL") + " guest rerolled " + had + " into " + GameHooks.OwnHand);
                        }
                        MonoSingleton<UI.ConsumablesPanel>.Instance.PressRerollButton();
                        yield return Until(() => _lastLog.Contains("no rerolls left"));
                        Note("PASS guest can't reroll without rerolls");
                        Flag("guest.rerolled");
                        yield return Until(() => Has("host.reroll-ok"));
                        shown = _session.StatesShown;
                        tag = PickPlaceable(out at);
                    }
                    Click(ic, tag, at);
                    Note("turn " + turn + ": guest asked for " + tag + " at " + at);
                    // Some buildings are placed several times in one turn.
                    int t0 = turn;
                    while (!Has("host.turn" + t0))
                    {
                        if (_session.StatesShown > shown && GameHooks.TurnFullyShown && GameHooks.OwnHand.Buildings.Length == 1 && GameHooks.OwnHand.Buildings[0] == tag)
                        {
                            shown = _session.StatesShown;
                            Click(ic, tag, FindSpot(tag));
                        }
                        yield return null;
                    }
                }
                if (turn % 2 == 1)
                {
                    int numbers = PointsShow.Shown;
                    yield return Until(() => PointsShow.Shown > numbers || _session.StatesShown > shown);
                    yield return new WaitForSeconds(0.45f);
                    Photo("-points" + turn);
                }
                int t = turn;
                yield return Until(() => Has("host.turn" + t));
                string want = File.ReadAllText(Path.Combine(Dir, "host.picture" + turn)).Split('\n')[0];
                yield return Until(() => _session.StatesShown > (t % 2 == 1 ? shown : 0) && GameHooks.TurnFullyShown && Picture().Split('\n')[0] == want);
                Flag("guest.picture" + turn, Picture());
                Flag("guest." + turn);
            }
            Note((PointsShow.Matched > 0 && PointsShow.Missed == 0 ? "PASS" : "FAIL") + " points counted up to the host's score on " + PointsShow.Matched + " turns, not on " + PointsShow.Missed + ", " + PointsShow.Shown + " numbers shown");
            yield return GuestItems(new Harmony("coop.selftest"));
            yield return Shop(ic);
            yield return Until(() => Has("host.milestone"));
            string wantM = File.ReadAllText(Path.Combine(Dir, "host.pictureM")).Split('\n')[0];
            yield return Until(() => MonoSingleton<GameController>.HasInstance && GameHooks.TurnFullyShown && Picture().Split('\n')[0] == wantM);
            Note("PASS guest followed into the next milestone");
            Flag("guest.pictureM", Picture());
            Note(File.ReadAllText(SaveFile("GameState.save")) == "solo run" ? "PASS guest's solo run untouched" : "FAIL guest's solo run changed");
            Note(File.ReadAllText(SaveFile("Unlocks.save")) == profileBefore ? "PASS guest's profile untouched during the run" : "FAIL guest's profile changed during the run");
            _original = profileBefore;
            Note(_achieved.Count == 0 ? "PASS no achievements for the guest before a win" : "FAIL early achievements");
            Flag("guest.next");
            yield return RunEnds(1);
            yield return Until(() => Has("host.run2"));
            string wantR = File.ReadAllText(Path.Combine(Dir, "host.pictureR")).Split('\n')[0];
            yield return Until(() => MonoSingleton<GameController>.HasInstance && GameHooks.TurnFullyShown && Picture().Split('\n')[0] == wantR);
            Note("PASS guest followed into the host's next run");
            Flag("guest.pictureR", Picture());
            Flag("guest.run2");
            yield return RunEnds(2);
            Note(File.ReadAllText(SaveFile("GameState.save")) == "solo run" ? "PASS guest's solo run still untouched" : "FAIL guest's solo run changed");
            string gotA = string.Join(" ", _achieved.OrderBy(a => a)), wantA = File.ReadAllText(Path.Combine(Dir, "host.achieved"));
            Note((gotA == wantA && gotA != "" ? "PASS" : "FAIL") + " achievements: guest " + gotA + ", host " + wantA);
            BadSaves();
            yield return ClickThrough("");
            link.Leave();
            yield return Warned("after leaving", "-warning-left");
            MonoSingleton<SceneOrchestrator>.Instance.LoadMainMenu();
            yield return Until(() => MonoSingleton<SceneOrchestrator>.Instance.IsMenuCurrentlyLoaded);
            yield return Warned("in the menu", "-warning-menu");
            MonoSingleton<SceneOrchestrator>.Instance.LoadMain();
            yield return Until(() => MonoSingleton<GameController>.HasInstance);
            yield return Warned("in a solo run", "");
            Flag("guest.done");
            yield return new WaitForSeconds(0.5f);
        }
        static string ShopPicture(IEnumerable<UI.Shop.ShopItem> sale)
        {
            // The guest still shows the last milestone's score and week here, so leave those out.
            var lines = Picture().Split('\n');
            return lines[0].Substring(lines[0].IndexOf("money")) + "\n\n" + string.Join("\n", lines.Skip(2)) + "\n" + string.Join("\n", sale.Select(i => "for sale " + i.Name + " " + i.Type + " " + i.PriceTag.Price + " " + i.Desc
                + " " + string.Join(",", i.RandomTargetCategories ?? new GamePieceCategory[0])));
        }

        static void Press(UI.Shop.ShopItem item)
        {
            item.OnPointerClick(new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current));
        }

        // The guest shops with real clicks on its own shop screen.
        static IEnumerator Shop(InteractionController ic)
        {
            yield return Until(() => ic.CurrentInteractionState == ic.Shopping && ShopHooks.OnSale.Count > 0);
            Note("shop shown: " + string.Join(", ", ShopHooks.OnSale.Values.Select(i => i.Name + " " + i.PriceTag.Price)));
            yield return new WaitForSeconds(1f);
            Photo("-shop");

            var single = ShopHooks.OnSale.First(p => !p.Value.IsBooster);
            Press(single.Value);
            yield return Until(() => !ShopHooks.OnSale.ContainsKey(single.Key));
            Note("PASS guest picked an item");
            _session.RequestShop("buy", single.Key);
            yield return Until(() => _lastLog.StartsWith("Host refused"));
            Note(_lastLog.Contains("already gone") ? "PASS picking it again was refused" : "FAIL " + _lastLog);

            var pack = ShopHooks.OnSale.FirstOrDefault(p => p.Value.IsBooster);
            if (pack.Value)
            {
                Note("guest opens " + pack.Value.Name);
                Press(pack.Value);
                yield return Until(() => ic.CurrentInteractionState == ic.OpeningPack && ShopHooks.ToPick.Count > 0);
                yield return new WaitForSeconds(1f);
                Note("pack shown: " + string.Join(", ", ShopHooks.ToPick.Values.Select(i => i.Name)));
                Photo("-pack");
                while (ShopHooks.ToPick.Count > 0)
                {
                    var pick = ShopHooks.ToPick.First();
                    Press(pick.Value);
                    yield return Until(() => !ShopHooks.ToPick.ContainsKey(pick.Key));
                }
                yield return Until(() => ic.CurrentInteractionState == ic.Shopping);
                Note("PASS guest picked from a pack and came back to the shop");
            }
            var before = ShopHooks.OnSale.Keys.ToArray();
            MonoSingleton<UI.ShopPanel>.Instance.PressRefreshButton();
            yield return Until(() => ShopHooks.OnSale.Count > 0 && !ShopHooks.OnSale.Keys.Intersect(before).Any());
            Note("PASS guest refreshed the shop");
            int rerolls = MonoSingleton<ScoreController>.Instance.Rerolls;
            ((UI.Shop.SpecialConsumablesPurchaseButton)AccessTools.Field(typeof(UI.ShopPanel), "_purchaseRerolls").GetValue(MonoSingleton<UI.ShopPanel>.Instance)).Press();
            yield return Until(() => MonoSingleton<ScoreController>.Instance.Rerolls == rerolls + 1);
            Note("PASS guest bought a reroll");
            var panel = MonoSingleton<UI.ConsumablesPanel>.Instance.ConsumablesUsePanel;
            PressOn(panel, Bag.First(i => i.GameTag == GameTag.FavourMerchant), false);
            yield return Until(() => Bag.All(i => i.GameTag != GameTag.FavourMerchant));
            Note("PASS guest used a vote in the shop");
            int money = MonoSingleton<ScoreController>.Instance.Money;
            PressOn(panel, Bag.First(i => i.GameTag == GameTag.BsGoldPaint), true);
            yield return Until(() => Bag.All(i => i.GameTag != GameTag.BsGoldPaint) && MonoSingleton<ScoreController>.Instance.Money > money);
            Note("PASS guest sold paint in the shop");
            Flag("guest.shopped");
            yield return Until(() => Has("host.pack") || Has("host.nopack"));
            if (Has("host.pack"))
            {
                yield return Until(() => ShopHooks.ToPick.Count > 0);
                while (ShopHooks.ToPick.Count > 0)
                {
                    var pick = ShopHooks.ToPick.First();
                    Note("guest picks " + pick.Value.Name + " from the host's pack");
                    Press(pick.Value);
                    yield return Until(() => !ShopHooks.ToPick.ContainsKey(pick.Key));
                }
            }
            yield return Until(() => Has("host.shopped"));
            string want = File.ReadAllText(Path.Combine(Dir, "host.pictureS"));
            float limit = Time.realtimeSinceStartup + 3f;
            string got;
            do { yield return null; got = ShopPicture(ShopHooks.OnSale.Values); } while (got != want && Time.realtimeSinceStartup < limit);
            Flag("guest.pictureS", got);
            Flag("guest.shopseen");
        }

        // The same private method a mouse click reaches.
        static void Click(InteractionController ic, GameTag tag, Vector2Int at)
        {
            ic.ChangeToState(ic.PlacingBuilding, tag, 1, false, GameTag.None);
            AccessTools.Method(ic.PlacingBuilding.GetType(), "PlaceCurrentBuilding").Invoke(ic.PlacingBuilding, new object[] { at });
        }
    }

    sealed class TcpLink : ILink
    {
        const int Port = 47562;
        readonly TcpListener _listener;
        TcpClient _client;
        public static TcpLink Current;

        public TcpLink(bool host)
        {
            Current = this;
            IsHost = host;
            if (host) { _listener = new TcpListener(IPAddress.Loopback, Port); _listener.Start(); }
        }

        public bool IsHost { get; private set; }
        public bool IsActive { get { return IsHost || _client != null; } }
        public bool HasPartner { get { return _client != null; } }
        public event Action<byte[]> Received;
        public event Action JoinedHost;
        public event Action Interrupted { add { } remove { } }
        // Swallows messages of this kind, as if the connection broke right then.
        public MessageKind Lose;

        public void Connect()
        {
            _client = new TcpClient();
            _client.Connect(IPAddress.Loopback, Port);
            JoinedHost();
        }

        public bool Send(byte[] data)
        {
            Message m;
            if (Lose != 0 && Protocol.TryRead(data, out m) && m.Kind == Lose) return true;
            var s = _client.GetStream();
            s.Write(BitConverter.GetBytes(data.Length), 0, 4);
            s.Write(data, 0, data.Length);
            return true;
        }

        public void Poll()
        {
            if (_client == null)
            {
                if (_listener == null || !_listener.Pending()) return;
                _client = _listener.AcceptTcpClient();
            }
            if (_client.Client.Poll(0, SelectMode.SelectRead) && _client.Available == 0) { Leave(); return; }
            while (_client != null && _client.Available >= 4)
            {
                var data = Read(BitConverter.ToInt32(Read(4), 0));
                Received(data);
            }
        }

        byte[] Read(int count)
        {
            var data = new byte[count];
            for (int got = 0; got < count;) got += _client.GetStream().Read(data, got, count - got);
            return data;
        }

        public void Leave() { if (_client != null) _client.Close(); _client = null; }
        public void Dispose() { Leave(); if (_listener != null) _listener.Stop(); }
    }
}
#endif