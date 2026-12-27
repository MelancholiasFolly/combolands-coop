using System;
using BepInEx;
using CombolandsCoop.Game;
using CombolandsCoop.Net;
using Entities;
using HarmonyLib;
using Library;
using Shared;
using UnityEngine;

namespace CombolandsCoop
{
    [BepInPlugin("combolands.coop", "Combolands Coop", ModVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string ModVersion = "0.9.1";

        void Awake()
        {
            try
            {
                var harmony = new Harmony("combolands.coop");
                GameHooks.Install(harmony);
#if SELFTEST
                SelfTest.Install(harmony);
#endif
            }
            catch (Exception e)
            {
                Logger.LogError("Co-op is off: this game version doesn't match the mod. " + e);
                return;
            }
            // A separate object, because some games destroy BepInEx's own.
            var go = new GameObject("CombolandsCoop") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<CoopRunner>().Log = Logger;
            Logger.LogInfo("Combolands Coop " + ModVersion + " loaded");
        }

        // Changes with every game build, so mismatched versions refuse to connect.
        public static string SessionVersion
        {
            get { return ModVersion + "/" + typeof(GameTag).Module.ModuleVersionId.ToString("N"); }
        }
    }

    sealed class CoopRunner : MonoBehaviour
    {
        public BepInEx.Logging.ManualLogSource Log;
        SteamLink _steam;
        CoopSession _session;
        string _status = "Starting";
        bool _open;
        Rect _window = new Rect(20, 20, 300, 0);

        void Say(string text)
        {
            _status = text;
            Log.LogInfo(text);
        }

        void Update()
        {
#if SELFTEST
            if (SelfTest.Update(this, Log)) return;
#endif
            if (_session == null)
            {
                // Wait for the game to start Steam itself.
                if (!MonoSingleton<SceneOrchestrator>.HasInstance || !MonoSingleton<SceneOrchestrator>.Instance.IsMenuCurrentlyLoaded) return;
                if (!SteamManager.Initialized) { _status = "Steam isn't running"; return; }
                _steam = new SteamLink(Plugin.SessionVersion, Say);
                _session = GameHooks.Session = new CoopSession(_steam, Say);
                Say("Not connected");
                _steam.JoinFromCommandLine();
            }
            if (Input.GetKeyDown(KeyCode.F8)) _open = !_open;
            _session.Update();
        }

        void OnGUI()
        {
            if (_session != null && _session.InSession)
                GUI.Box(new Rect(Screen.width / 2f - 200, 4, 400, 24), "Co-op: " + _status);
            else if (_session != null && _session.WasGuest)
                GUI.Box(new Rect(Screen.width / 2f - 250, 4, 500, 24), "Not saving. Restart the game before playing solo.");
            if (_open) _window = GUILayout.Window(4075620, _window, DrawWindow, "Co-op (F8)");
        }

        void DrawWindow(int id)
        {
            GUILayout.Label(_status);
            if (_steam != null)
            {
                if (!_steam.IsActive)
                {
                    if (_steam.CanRejoin && GUILayout.Button("Rejoin your friend")) _steam.Rejoin();
                    if (GUILayout.Button("Host")) _steam.Host();
                }
                else
                {
                    if (_steam.IsHost && !_steam.HasPartner && GUILayout.Button("Invite friend")) _steam.OpenInvite();
                    if (GUILayout.Button("Leave")) { _steam.Leave(); Say("Not connected"); }
                }
                if (_session.WasGuest && !_steam.IsActive) GUILayout.Label("Restart the game before playing solo, so your own progress saves again.");
            }
            GUI.DragWindow();
        }

        void OnApplicationQuit()
        {
            if (_steam != null) _steam.Leave();
        }
    }
}