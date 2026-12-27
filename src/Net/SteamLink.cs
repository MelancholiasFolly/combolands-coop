using System;
using System.Runtime.InteropServices;
using Steamworks;

namespace CombolandsCoop.Net
{
    // A two-player Steam lobby plus reliable messages between its members.
    // Uses the Steamworks.NET copy that ships with the game. The game's own
    // SteamManager already initialises Steam and pumps callbacks.
    public sealed class SteamLink : ILink
    {
        const int Channel = 7;
        const int BatchSize = 16;
        const string VersionKey = "coop_version";
        const float RetryDelay = 3f;

        readonly bool _addressHidden;
        readonly string _version;
        readonly Action<string> _log;
        readonly IntPtr[] _inbox = new IntPtr[BatchSize];
        readonly CallResult<LobbyCreated_t> _created;
        readonly CallResult<LobbyEnter_t> _entered;
        readonly Callback<GameLobbyJoinRequested_t> _joinRequested;
        readonly Callback<LobbyChatUpdate_t> _memberChanged;
        readonly Callback<SteamNetworkingMessagesSessionRequest_t> _sessionRequested;

        readonly Callback<SteamNetworkingMessagesSessionFailed_t> _sessionFailed;
        readonly Callback<LobbyKicked_t> _kicked;

        CSteamID _lobby = CSteamID.Nil;
        // Where a guest was last, for joining again without a new invite.
        CSteamID _lastJoined = CSteamID.Nil;
        // Who we last exchanged messages with. Steam keeps that connection until it is closed.
        CSteamID _peer = CSteamID.Nil;
        float _retryAt = -1f;

        public event Action<byte[]> Received;
        public event Action JoinedHost;
        public event Action Interrupted;

        // version: mod version plus game build. Both players must match.
        public SteamLink(string version, Action<string> log)
        {
            _version = version;
            _log = log;
            _addressHidden = HideAddress();
            if (!_addressHidden) _log("Steam refused the relay-only setting, so co-op is off");
            _created = CallResult<LobbyCreated_t>.Create(OnCreated);
            _entered = CallResult<LobbyEnter_t>.Create(OnEntered);
            _joinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
            _memberChanged = Callback<LobbyChatUpdate_t>.Create(OnMemberChanged);
            _sessionRequested = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequested);
            _sessionFailed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(OnSessionFailed);
            _kicked = Callback<LobbyKicked_t>.Create(OnKicked);
        }

        public bool InLobby { get { return _lobby != CSteamID.Nil; } }
        public bool IsActive { get { return InLobby; } }
        public bool HasPartner { get { CSteamID p; return TryGetPartner(out p); } }
        public bool IsHost { get; private set; }

        public void Host(ELobbyType type = ELobbyType.k_ELobbyTypeFriendsOnly)
        {
            if (InLobby || !_addressHidden) return;
            _created.Set(SteamMatchmaking.CreateLobby(type, 2));
        }

        // Accepting an invite while the game is closed starts it with this argument.
        public void JoinFromCommandLine()
        {
            var args = System.Environment.GetCommandLineArgs();
            ulong id;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out id))
                    Join(new CSteamID(id));
        }

        void Join(CSteamID lobby)
        {
            if (_addressHidden) _entered.Set(SteamMatchmaking.JoinLobby(lobby));
        }

        public bool CanRejoin { get { return !InLobby && _lastJoined != CSteamID.Nil; } }

        public void Rejoin()
        {
            if (CanRejoin) Join(_lastJoined);
        }

        public void OpenInvite()
        {
            if (InLobby) SteamFriends.ActivateGameOverlayInviteDialog(_lobby);
        }

        public bool TryGetPartner(out CSteamID partner)
        {
            partner = CSteamID.Nil;
            if (!InLobby) return false;
            var me = SteamUser.GetSteamID();
            int count = SteamMatchmaking.GetNumLobbyMembers(_lobby);
            for (int i = 0; i < count; i++)
            {
                var id = SteamMatchmaking.GetLobbyMemberByIndex(_lobby, i);
                if (id != me && IsFriend(id)) { partner = id; return true; }
            }
            return false;
        }

        // Steam may connect two friends directly, which tells each of them the other's IP address.
        // With this off, everything goes through Steam's own relay servers instead.
        public static bool HideAddress()
        {
            var off = GCHandle.Alloc(Constants.k_nSteamNetworkingConfig_P2P_Transport_ICE_Enable_Disable, GCHandleType.Pinned);
            try
            {
                return SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_P2P_Transport_ICE_Enable,
                    ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero,
                    ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, off.AddrOfPinnedObject());
            }
            finally { off.Free(); }
        }

        // Nobody else gets a connection, whichever way they came into the lobby.
        static bool IsFriend(CSteamID id)
        {
            return SteamFriends.HasFriend(id, EFriendFlags.k_EFriendFlagImmediate);
        }

        public bool Send(byte[] data)
        {
            CSteamID partner;
            if (data.Length > Protocol.MaxMessageBytes || !TryGetPartner(out partner)) return false;
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID(partner);
            _peer = partner;
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var result = SteamNetworkingMessages.SendMessageToUser(ref identity, pin.AddrOfPinnedObject(),
                    (uint)data.Length, Constants.k_nSteamNetworkingSend_Reliable | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession, Channel);
                if (result != EResult.k_EResultOK) _log("Send failed: " + result);
                return result == EResult.k_EResultOK;
            }
            finally { pin.Free(); }
        }

        // Call once per frame.
        public void Poll()
        {
            if (!InLobby) return;
            if (_retryAt >= 0f && UnityEngine.Time.realtimeSinceStartup >= _retryAt)
            {
                _retryAt = -1f;
                var again = IsHost ? Interrupted : JoinedHost;
                if (HasPartner && again != null) again();
            }
            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, _inbox, BatchSize);
            for (int i = 0; i < count; i++)
            {
                byte[] data = null;
                try
                {
                    var msg = SteamNetworkingMessage_t.FromIntPtr(_inbox[i]);
                    CSteamID partner;
                    if (msg.m_cbSize > 0 && msg.m_cbSize <= Protocol.MaxMessageBytes
                        && TryGetPartner(out partner) && msg.m_identityPeer.GetSteamID() == partner)
                    {
                        data = new byte[msg.m_cbSize];
                        Marshal.Copy(msg.m_pData, data, 0, data.Length);
                    }
                }
                finally { SteamNetworkingMessage_t.Release(_inbox[i]); }
                var handler = Received;
                if (data != null && handler != null) handler(data);
            }
        }

        public void Leave()
        {
            if (!InLobby) return;
            CloseSession();
            _retryAt = -1f;
            SteamMatchmaking.LeaveLobby(_lobby);
            _lobby = CSteamID.Nil;
            IsHost = false;
        }

        void CloseSession()
        {
            if (_peer == CSteamID.Nil) return;
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID(_peer);
            SteamNetworkingMessages.CloseSessionWithUser(ref identity);
            _peer = CSteamID.Nil;
        }

        void OnCreated(LobbyCreated_t e, bool ioFailure)
        {
            if (ioFailure || e.m_eResult != EResult.k_EResultOK)
            {
                _log("Could not create lobby: " + (ioFailure ? "Steam did not answer" : e.m_eResult.ToString()));
                return;
            }
            _lobby = new CSteamID(e.m_ulSteamIDLobby);
            IsHost = true;
            SteamMatchmaking.SetLobbyData(_lobby, VersionKey, _version);
            _log("Lobby ready");
        }

        void OnJoinRequested(GameLobbyJoinRequested_t e)
        {
            Leave();
            Join(e.m_steamIDLobby);
        }

        void OnEntered(LobbyEnter_t e, bool ioFailure)
        {
            if (ioFailure || e.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                _lastJoined = CSteamID.Nil;
                _log("Could not join. Ask your friend for a new invite");
                return;
            }
            _lobby = new CSteamID(e.m_ulSteamIDLobby);
            IsHost = false;
            // A link on a web page can make Steam join a stranger's lobby without asking.
            if (!IsFriend(SteamMatchmaking.GetLobbyOwner(_lobby)))
            {
                _log("The host isn't on your Steam friends list, so the mod didn't connect");
                Leave();
                return;
            }
            var theirs = SteamMatchmaking.GetLobbyData(_lobby, VersionKey);
            if (theirs != _version)
            {
                _log("Version mismatch. Host: '" + theirs + "', you: '" + _version + "'");
                Leave();
                return;
            }
            _lastJoined = _lobby;
            _log("Joined lobby");
            var joined = JoinedHost;
            if (joined != null) joined();
        }

        void OnMemberChanged(LobbyChatUpdate_t e)
        {
            if (!InLobby || e.m_ulSteamIDLobby != _lobby.m_SteamID || e.m_ulSteamIDUserChanged == SteamUser.GetSteamID().m_SteamID) return;
            if ((e.m_rgfChatMemberStateChange & (uint)EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0) return;
            CloseSession();
            _retryAt = -1f;
            if (IsHost) { _log("Your friend left. You can play on, or invite them back"); return; }
            // Steam would make the guest the owner of an empty lobby.
            Leave();
            _lastJoined = CSteamID.Nil;
            _log("The host left. Ask for a new invite when they are back");
        }

        // The connection broke, but both players are still in the lobby as far as Steam knows.
        void OnSessionFailed(SteamNetworkingMessagesSessionFailed_t e)
        {
            CSteamID partner;
            if (!TryGetPartner(out partner) || e.m_info.m_identityRemote.GetSteamID() != partner) return;
            CloseSession();
            _retryAt = UnityEngine.Time.realtimeSinceStartup + RetryDelay;
            _log("Lost the connection. Trying again");
        }

        // Steam itself lost its connection, which ends the lobby for this player.
        void OnKicked(LobbyKicked_t e)
        {
            if (!InLobby || e.m_ulSteamIDLobby != _lobby.m_SteamID) return;
            bool hosted = IsHost;
            Leave();
            _log(hosted ? "Steam lost its connection. Host again and send a new invite" : "Steam lost its connection. Rejoin or ask for a new invite");
        }

        // Only the other member of our own lobby may open a connection.
        void OnSessionRequested(SteamNetworkingMessagesSessionRequest_t e)
        {
            CSteamID partner;
            var identity = e.m_identityRemote;
            if (TryGetPartner(out partner) && identity.GetSteamID() == partner)
                SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
        }

        public void Dispose()
        {
            Leave();
            _created.Dispose();
            _entered.Dispose();
            _joinRequested.Dispose();
            _memberChanged.Dispose();
            _sessionRequested.Dispose();
            _sessionFailed.Dispose();
            _kicked.Dispose();
        }
    }
}
