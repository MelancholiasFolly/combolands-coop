using System;
using System.Collections.Generic;
using System.Linq;
using CombolandsCoop.Net;
using Entities;
using GameState;
using Library;
using Shared;
using UnityEngine;

namespace CombolandsCoop.Game
{
    // Host-authoritative: the host's game decides everything, the guest asks and mirrors.
    sealed class CoopSession
    {
        readonly ILink _link;
        readonly Action<string> _log;

        // Host
        bool _stateWanted;
        bool _wasReady;
        bool _guestMidPlacement;
        Hand _guestHand;
        string _guestHandWeek;
        string _shopSent = "", _councilSent = "";
        float _nextShopCheck;
        // The guest has just connected and has no city yet.
        bool _guestIsNew;
        // The run, milestone, score and supplies in the last city sent.
        long[] _tallySent;
        // The run the guest took part in, and the last city it could be shown from it.
        int _guestRun;
        string _lastCity;
        // A finished run that the guest hasn't said is saved, with the city to show it in.
        RunResult _owed;
        string _owedCity;

        // Guest
        readonly Queue<Message> _inbox = new Queue<Message>();
        HostState _shown;
        HostState _loading;
        bool _sawUnload;
        bool _turnEnding;
        bool _inShop, _inPack;
        // The host's run is over. Only a new city matters now.
        bool _ended;

        readonly PartnerPanel _panel = new PartnerPanel();
        readonly RestartWarning _warning = new RestartWarning();

        public CoopSession(ILink link, Action<string> log)
        {
            _link = link;
            _log = log;
            _link.Received += OnReceived;
            _link.JoinedHost += OnJoinedHost;
            _link.Interrupted += GreetGuest;
        }

        public bool InSession { get { return _link.IsActive; } }
        public bool IsGuest { get { return InSession && !_link.IsHost; } }
        // Stays true after leaving. See GameHooks.SkipWhenGuest.
        public bool WasGuest { get; private set; }
        // How many host states the guest has shown.
        public int StatesShown { get; private set; }

        // The other player's choices, or null while there are none to show.
        public Hand PartnerHand
        {
            get
            {
                if (!InSession || !_link.HasPartner) return null;
                if (!GameHooks.ReadyForTurn && GameHooks.HeldBuilding == GameTag.None) return null;
                if (_link.IsHost) return _guestHand;
                return _shown == null || _loading != null || _turnEnding ? null : _shown.HostHand;
            }
        }

        public void Tell(string text) { _log(text); }

        // The guest has the host's city on screen and the host isn't finishing a turn.
        public bool CanAct { get { return _shown != null && _loading == null && !_turnEnding && !_ended; } }
        public bool InShop { get { return _shown != null && _loading == null && !_ended && (_inShop || _inPack); } }

        void OnJoinedHost()
        {
            WasGuest = true;
            _ended = false;
            _inbox.Clear();
            _shown = _loading = null;
            _turnEnding = _inShop = _inPack = false;
            Send(new Message { Kind = MessageKind.Hello });
            _log("Waiting for the host's city");
        }

        public void Update()
        {
            _link.Poll();
            if (InSession) { if (_link.IsHost) UpdateHost(); else UpdateGuest(); }
            _panel.Show(PartnerHand);
            _warning.Show(WarningPlace);
        }

        // Where a former guest could start playing solo without noticing that nothing is saved:
        // after the end screen, in the menu, and again in every city they open there.
        string WarningPlace
        {
            get
            {
                if (!WasGuest || RunEnd.Showing) return null;
                if (IsGuest) return _ended && _loading == null ? "after a run" : null;
                return MonoSingleton<GameController>.HasInstance ? "city " + MonoSingleton<GameController>.Instance.GetInstanceID() : "menu";
            }
        }

#if SELFTEST
        public RestartWarning Warning { get { return _warning; } }
        public PartnerPanel Panel { get { return _panel; } }
#endif

        // ---- Host

        // Every way the host's city, supplies or choices can change ends with the game
        // returning to "pick a building", so that is when the guest gets a fresh state.
        void UpdateHost()
        {
            bool ready = GameHooks.TurnFullyShown;
            if (ready) RollForGuest();
            if (ready && !_wasReady)
            {
                _stateWanted = true;
                if (_guestRun == RunId) _lastCity = CaptureState().Pack();
            }
            // Joining while the host shops or picks a council request. The city has to come first.
            if (_guestIsNew && _link.HasPartner && !ready && (ShopHooks.ShopOpen || ShopHooks.PackOpen || CouncilHooks.Open))
            {
                _guestIsNew = _stateWanted = false;
                var state = CaptureState();
                // Not a turn, so the next real state must load the city again.
                state.RunId = 0;
                SendCity(state.Pack());
            }
            // Some of an item's points or gold only land after the game is ready again.
            if (ready && _tallySent != null)
            {
                var now = Tally;
                if (now.Take(3).SequenceEqual(_tallySent.Take(3)) && !now.SequenceEqual(_tallySent)) _stateWanted = true;
            }
            UpdateShop(ready && !_wasReady);
            _wasReady = ready;
            if (_guestMidPlacement && !GameHooks.HasMoreToPlace) _guestMidPlacement = false;
            if (!_stateWanted || !_link.HasPartner || !(ready || _guestMidPlacement)) return;
            _stateWanted = false;
            _guestIsNew = false;
            SendCity(CaptureState().Pack());
        }

        static int RunId { get { return MonoSingleton<GameController>.Instance.GetInstanceID(); } }

        static long[] Tally
        {
            get
            {
                var s = MonoSingleton<ScoreController>.Instance;
                var m = MonoSingleton<MilestoneManager>.Instance;
                return new[] { RunId, m.CurrentMilestoneIndex, m.EndlessIndex, s.Score, s.Money, s.Rerolls, s.Removes, s.Dismisses };
            }
        }

        void SendCity(string city)
        {
            _tallySent = Tally;
            _guestRun = RunId;
            _lastCity = city;
            Send(new Message { Kind = MessageKind.State, Text = city });
        }

        // The guest connected, or may have missed something.
        void GreetGuest()
        {
            _stateWanted = _guestIsNew = true;
            _shopSent = _councilSent = "";
            if (_owed != null) SendOwed();
        }

        // The guest needs a city from that run on screen to show the result in.
        void SendOwed()
        {
            Send(new Message { Kind = MessageKind.State, Text = _owedCity });
            SendResult(_owed);
        }

        void SendResult(RunResult result)
        {
            Send(new Message { Kind = MessageKind.RunEnded, Text = Packed.Pack(JsonUtility.ToJson(result)) });
        }

        // Sent before the city, so the guest leaves the shop before the next city arrives.
        void UpdateShop(bool now)
        {
            if (!_link.HasPartner || !(now || Time.unscaledTime >= _nextShopCheck)) return;
            _nextShopCheck = Time.unscaledTime + 0.2f;
            SendShop();
            // After the shop, so that a shop closing can't close the council's screen.
            SendCouncil();
        }

        void SendCouncil()
        {
            if (!CouncilHooks.Open && _councilSent == "") return;
            var state = CouncilHooks.Capture();
            string json = JsonUtility.ToJson(state);
            if (json == _councilSent) return;
            _councilSent = state.Open ? json : "";
            Send(new Message { Kind = MessageKind.Council, Text = Packed.Pack(json) });
        }

        void SendShop()
        {
            bool open = ShopHooks.ShopOpen || ShopHooks.PackOpen;
            if (!open && _shopSent == "") return;
            string json = JsonUtility.ToJson(ShopHooks.Capture());
            if (json == _shopSent) return;
            _shopSent = open ? json : "";
            Send(new Message { Kind = MessageKind.Shop, Text = Packed.Pack(json) });
        }

        void HandleShop(Message m)
        {
            string did, refusal = m.Text.EndsWith("council") ? CouncilHooks.Act(m.Text, m.X, out did) : ShopHooks.Act(m.Text, m.X, out did);
            if (refusal != null) Send(new Message { Kind = MessageKind.Refused, Text = refusal });
            else _log(did);
            _nextShopCheck = 0f;
        }

        HostState CaptureState()
        {
            if (!_guestMidPlacement) return HostState.Capture(GameHooks.OwnHand, _guestHand ?? new Hand());
            var state = HostState.Capture(new Hand(), GameHooks.HeldHand);
            state.GuestPlacing = true;
            return state;
        }

        // Both players get new choices every week, like the game does for one player.
        // A reroll by the host changes only the host's.
        void RollForGuest()
        {
            var game = MonoSingleton<GameController>.Instance;
            var milestones = MonoSingleton<MilestoneManager>.Instance;
            string week = game.GetInstanceID() + "/" + milestones.CurrentMilestoneIndex + "/" + milestones.EndlessIndex + "/" + game.WeeksSoFar;
            if (week == _guestHandWeek) return;
            _guestHandWeek = week;
            _guestHand = GameHooks.RollHand();
        }

        // The host's game just placed a building, for either player.
        public void HostPlaced(GameTag tag, Vector2Int at)
        {
            Send(new Message { Kind = MessageKind.PlaceResult, Text = tag.ToString(), X = at.x, Y = at.y });
        }

        // A number popped up on the host's screen.
        public void HostShowed(PointsShown shown)
        {
            if (_guestRun == RunId) Send(new Message { Kind = MessageKind.Points, Text = JsonUtility.ToJson(shown) });
        }

        public void SuppliesChanged() { _stateWanted = true; }

        public void HostRunEnded(RunResult result)
        {
            // Endless play gives nothing, and a run without the guest is only the host's.
            if (result.Endless || _guestRun != RunId) { SendResult(result); return; }
            _owed = result;
            _owedCity = _lastCity;
            if (!_link.HasPartner) { _log("Your friend gets this run's experience if they rejoin before you close the game"); return; }
            if (_guestIsNew) SendOwed(); else SendResult(result);
        }

        void HandleReroll()
        {
            string refusal = GameHooks.RerollForGuest(() => { _guestHand = GameHooks.RollHand(); _stateWanted = true; });
            if (refusal != null) Send(new Message { Kind = MessageKind.Refused, Text = refusal });
            else _log("Your friend rerolled their buildings");
        }

        void HandleItem(Message m)
        {
            ItemAsk ask;
            try { ask = JsonUtility.FromJson<ItemAsk>(m.Text); }
            catch (ArgumentException) { ask = null; }
            string refusal, did;
            if (ask == null) return;
            if (!MonoSingleton<ScoreController>.HasInstance || !MonoSingleton<UI.ConsumablesPanel>.HasInstance) { refusal = "the host is busy, try again"; did = null; }
            else if (ask.Action == "enough")
            {
                if (!_guestMidPlacement || !GameHooks.HasMoreToPlace) return;
                _guestMidPlacement = false;
                ItemHooks.StopPlacing();
                return;
            }
            else if (ask.Action == "remove") { refusal = ItemHooks.Remove(ask.At); did = "Your friend removed a building"; }
            else if (ask.Action == "dismiss") { refusal = ItemHooks.Dismiss(_guestHand, ask.Tag, () => { DropFromGuest(ask.Tag); _stateWanted = true; }); did = "Your friend dismissed a building"; }
            else if (ask.Action == "use") { refusal = ItemHooks.Use(ask); did = "Your friend used an item"; }
            else if (ask.Action == "sell" || ask.Action == "sellheirloom") { refusal = ItemHooks.Sell(ask, ask.Action != "sell"); did = "Your friend sold something"; }
            else { refusal = "unknown request"; did = null; }

            _nextShopCheck = 0f;
            if (refusal != null) { Send(new Message { Kind = MessageKind.Refused, Text = refusal }); return; }
            _log(did);
            _stateWanted = true;
            // Some blueprints are placed several times.
            if (ask.Action == "use") _guestMidPlacement = GameHooks.HasMoreToPlace;
        }

        // Like the game, a player who dismisses the last choice gets new ones.
        void DropFromGuest(GameTag tag)
        {
            var keep = Enumerable.Range(0, _guestHand.Buildings.Length).Where(i => _guestHand.Buildings[i] != tag).ToArray();
            _guestHand = keep.Length == 0 ? GameHooks.RollHand()
                : new Hand { Buildings = keep.Select(i => _guestHand.Buildings[i]).ToArray(), Extras = keep.Select(i => _guestHand.Extras[i]).ToArray() };
        }

        void HandleRequest(Message m)
        {
            GameTag tag;
            var at = new Vector2Int(m.X, m.Y);
            string refusal = null;
            if (!GameHooks.TryParseBuilding(m.Text, out tag)) refusal = "unknown building";
            else if (_guestMidPlacement && GameHooks.HeldBuilding == tag)
            {
                if (!GameHooks.PlaceHeld(at)) refusal = "can't build there";
            }
            else refusal = GameHooks.PlaceFrom(_guestHand, tag, at);

            if (refusal != null)
            {
                Send(new Message { Kind = MessageKind.Refused, Text = refusal });
                return;
            }
            _log("Your friend placed a building");
            _guestMidPlacement = GameHooks.HasMoreToPlace;
            if (_guestMidPlacement) _stateWanted = true;
        }

        // ---- Guest

        void UpdateGuest()
        {
            if (_loading != null)
            {
                var scenes = MonoSingleton<SceneOrchestrator>.Instance;
                if (!scenes.IsMainCurrentlyLoaded) _sawUnload = true;
                if (!_sawUnload || !scenes.IsMainCurrentlyLoaded || scenes.SavedGame != _loading.City || !GameHooks.TurnFullyShown) return;
                var loaded = _loading;
                _loading = null;
                Show(loaded);
                return;
            }
            // The guest gets to finish the end screen before following the host.
            while (_inbox.Count > 0 && _loading == null && !RunEnd.Showing)
            {
                var next = _inbox.Peek();
                bool shown;
                try { shown = ShowNext(next); }
                // Dropped, or it would fail again every frame. The next city puts things right.
                catch (Exception e) { shown = true; _log("Could not show what the host sent: " + e.Message); Debug.LogException(e); }
                if (!shown) return;
                _inbox.Dequeue();
            }
        }

        // False means "not yet, try again next frame".
        bool ShowNext(Message next)
        {
            if (_ended && next.Kind != MessageKind.State) return true;
            if (next.Kind == MessageKind.State)
            {
                HostState state;
                try { state = HostState.Unpack(next.Text); }
                catch (Exception e) { _log("Could not read the host's city: " + e.Message); return true; }
                if (!TryShow(state)) return false;
            }
            else if (next.Kind == MessageKind.Shop)
            {
                // Only the newest matters when several are waiting.
                if (_shown != null && ShopHooks.SceneLoaded && !(_inbox.Count > 1 && _inbox.ElementAt(1).Kind == MessageKind.Shop))
                {
                    if (!ShopHooks.CanShow) return false;
                    ShowShop(next);
                }
            }
            else if (next.Kind == MessageKind.Council)
            {
                if (_shown != null && ShopHooks.SceneLoaded)
                {
                    if (!ShopHooks.CanShow) return false;
                    ShowCouncil(next);
                }
            }
            else if (next.Kind == MessageKind.Points)
            {
                // Not worth showing once the result is already waiting.
                if (_shown != null && !_inbox.Any(m => m.Kind == MessageKind.State)) ShowPoints(next);
            }
            else if (next.Kind == MessageKind.RunEnded) ShowRunEnd(next);
            else if (GuestBusy) return false;
            else ShowPlacement(next);
            return true;
        }

        // The guest's own game is part-way through something, such as a menu.
        static bool GuestBusy
        {
            get { return !GameHooks.ReadyForTurn && GameHooks.HeldBuilding == GameTag.None && !ItemHooks.Aiming; }
        }

        // False means "not yet, try again next frame".
        bool TryShow(HostState state)
        {
            bool sameRun = _shown != null && _shown.RunId == state.RunId
                && _shown.City.MilestoneIndex == state.City.MilestoneIndex && _shown.City.EndlessIndex == state.City.EndlessIndex;
            if (sameRun && !_ended)
            {
                if (GuestBusy) return false;
                ItemHooks.StopAiming();
                if (!state.GuestHand.SameAs(GameHooks.OwnHand)) GameHooks.DropHeldBuilding();
                if (GuestMirror.TryMatchCity(state.City)) { state.UseUnlocks(); GuestMirror.MatchSupplies(state.City); Show(state); return true; }
            }
            if (!MonoSingleton<SceneOrchestrator>.HasInstance) return false;
            var scenes = MonoSingleton<SceneOrchestrator>.Instance;
            if (!(scenes.IsMenuCurrentlyLoaded || scenes.IsMainCurrentlyLoaded || scenes.IsMetaCurrentlyLoaded)) return false;
            _log("Loading the host's city");
            _ended = false;
            _loading = state;
            _sawUnload = false;
            state.UseUnlocks();
            scenes.LoadMain(state.City);
            return true;
        }

        void Show(HostState state)
        {
            _shown = state;
            PointsShow.Stop(state.Score);
            GameHooks.ShowNumbers(state);
            _turnEnding = false;
            // Leave the cards alone when only the host's side changed.
            if (!state.GuestHand.SameAs(GameHooks.OwnHand)) GameHooks.ShowHand(state.GuestHand);
            if (state.GuestPlacing) ItemHooks.ShowSkipRest();
            StatesShown++;
            _log("Week " + (state.WeeksSoFar + 1) + ": either of you can place a building");
        }

        void ShowShop(Message m)
        {
            ShopState state;
            try { state = Packed.Unpack<ShopState>(m.Text); }
            catch (Exception e) { _log("Could not read the host's shop: " + e.Message); return; }
            if (state == null || !state.IsValid) { _log("Could not read the host's shop"); return; }
            bool pack = state.Picking && !_inPack, shop = state.Open && !_inShop;
            _inPack = state.Picking;
            _inShop = state.Open;
            ShopHooks.Show(state);
            if (pack) _log("A pack is open: first to pick gets it");
            else if (shop) _log("The shop is open: first to pick gets it");
            else if (!state.Open && !state.Picking) _log("Waiting for the host");
        }

        void ShowCouncil(Message m)
        {
            try
            {
                var state = Packed.Unpack<CouncilState>(m.Text);
                bool open = CouncilHooks.Open;
                CouncilHooks.Show(state);
                if (state.Open && !open) _log("Pick a council request: first to confirm decides");
                else if (!state.Open) _log("Waiting for the host");
            }
            catch (Exception e) { _log("Could not show the council: " + e.Message); }
        }

        void ShowPoints(Message m)
        {
            try
            {
                var shown = JsonUtility.FromJson<PointsShown>(m.Text);
                if (shown != null && shown.IsValid) PointsShow.Show(shown);
            }
            catch (Exception e) { _log("Could not show the points: " + e.Message); }
        }

        // Guest clicked something in the shop or on the council's screen.
        public void RequestShop(string action, int id)
        {
            Send(new Message { Kind = MessageKind.ShopRequest, Text = action, X = id });
        }

        void ShowRunEnd(Message m)
        {
            // Nothing to add up without the host's city.
            if (_shown == null || !ShopHooks.SceneLoaded) return;
            try
            {
                var result = Packed.Unpack<RunResult>(m.Text);
                if (result == null || !result.IsValid) throw new System.IO.InvalidDataException("Result is not valid");
                _ended = true;
                _inShop = _inPack = _turnEnding = false;
                if (result.Endless) { _log("The host's endless run is over"); return; }
                if (RunEnd.AlreadySaved(result))
                {
                    Send(new Message { Kind = MessageKind.RunSaved, Text = result.Id });
                    _log("Your experience from this run is already saved");
                    return;
                }
                RunEnd.Show(result);
                Send(new Message { Kind = MessageKind.RunSaved, Text = result.Id });
                _log((result.Won ? "You won! " : "The run is over. ") + "Your experience is saved");
            }
            catch (Exception e) { _log("Your progress was not changed: " + e.Message); }
        }

        void ShowPlacement(Message m)
        {
            GameTag tag;
            if (!GameHooks.TryParseBuilding(m.Text, out tag)) { _log("Unknown building from host: " + m.Text); return; }
            GameHooks.ShowPlacement(tag, new Vector2Int(m.X, m.Y));
            _turnEnding = true;
            _log("The host's game is finishing the turn");
        }

        public GameTag ExtraForChoice(int index)
        {
            return _shown != null && index < _shown.GuestHand.Extras.Length ? _shown.GuestHand.Extras[index] : GameTag.None;
        }

        // Guest clicked the reroll button in the city.
        public void RequestReroll()
        {
            if (_shown == null || _loading != null || _turnEnding) return;
            Send(new Message { Kind = MessageKind.RerollRequest });
        }

        // Guest used up a remove or a dismiss, or used or sold an item.
        public void RequestItem(ItemAsk ask)
        {
            if (_shown == null || _loading != null || _ended) return;
            Send(new Message { Kind = MessageKind.ItemRequest, Text = JsonUtility.ToJson(ask) });
        }

        // Guest clicked to place a building.
        public void RequestPlacement(GameTag tag, Vector2Int at)
        {
            if (_shown == null || _loading != null) return;

            Send(new Message { Kind = MessageKind.PlaceRequest, Text = tag.ToString(), X = at.x, Y = at.y });
        }

        // ---- Both

        void OnReceived(byte[] data)
        {
            Message m;
            if (!Protocol.TryRead(data, out m)) { _log("Ignored an unreadable message"); return; }
            try { Handle(m); }
            // A request that breaks something must not stop the game that received it.
            catch (Exception e) { _log("Could not do what the other player sent: " + e.Message); Debug.LogException(e); }
        }

        void Handle(Message m)
        {
            if (_link.IsHost)
            {
                if (m.Kind == MessageKind.Hello) { _log("Your friend joined"); GreetGuest(); }
                else if (m.Kind == MessageKind.RunSaved) { if (_owed != null && _owed.Id == m.Text) _owed = null; }
                else if (m.Kind == MessageKind.PlaceRequest) HandleRequest(m);
                else if (m.Kind == MessageKind.ShopRequest) HandleShop(m);
                else if (m.Kind == MessageKind.RerollRequest) HandleReroll();
                else if (m.Kind == MessageKind.ItemRequest) HandleItem(m);
            }
            else if (m.Kind == MessageKind.Refused) _log("Host refused: " + (m.Text.Length > 100 ? m.Text.Substring(0, 100) : m.Text));
            else if (m.Kind == MessageKind.State || m.Kind == MessageKind.Shop || m.Kind == MessageKind.PlaceResult || m.Kind == MessageKind.RunEnded
                || m.Kind == MessageKind.Points || m.Kind == MessageKind.Council) _inbox.Enqueue(m);
        }

        void Send(Message m)
        {
            if (_link.HasPartner && !_link.Send(Protocol.Write(m))) _log("Could not send " + m.Kind);
        }
    }
}