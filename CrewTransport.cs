using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NuclearOption.Networking;
using Steamworks;

namespace SharedCrew
{
    // Steam runs its callbacks on the game's main thread. The game continues to own
    // its Mirage socket and its callback pump; this class only reads our channel.
    internal sealed class CrewTransport : ICrewSession
    {
        private const int Channel = 0x53435257; // "SCRW" in the Steam message channel namespace
        internal const int MaxPayload = 16 * 1024;
        private readonly IntPtr[] incoming = new IntPtr[32];
        private readonly HashSet<ulong> channels = new HashSet<ulong>();
        private readonly List<ulong> departed = new List<ulong>();
        private Callback<SteamNetworkingMessagesSessionRequest_t> requests;
        private Player localPlayer;
        private ulong generation;
        private bool disposed;

        public ulong LocalId
        {
            get { return CurrentPlayer() == null ? 0 : localPlayer.SteamID; }
        }

        // Local match generation, never put on the wire. Works for direct joins and
        // dedicated servers, which don't necessarily use a Steam matchmaking lobby.
        public ulong LobbyId
        {
            get { return CurrentPlayer() == null ? 0 : generation; }
        }

        private Player CurrentPlayer()
        {
            Player current = null;
            if (!disposed && SteamManager.ClientInitialized && GameManager.gameState == GameState.Multiplayer)
                GameManager.GetLocalPlayer(out current);

            if (current != null && (current.SteamID == 0 || !InRoster(current.SteamID)))
                current = null;

            if (!ReferenceEquals(current, localPlayer))
            {
                CloseAllChannels();
                localPlayer = current;
                if (current != null)
                    generation++;
            }
            return current;
        }

        private static bool InRoster(ulong id)
        {
            Player player;
            return id != 0 && UnitRegistry.playerLookupSteamId.TryGetValue(new CSteamID(id), out player)
                && player != null && player.SteamID == id;
        }

        public bool IsMember(ulong id)
        {
            return CurrentPlayer() != null && SameFactionMember(id);
        }

        public ulong PilotId(Aircraft aircraft)
        {
            return aircraft && aircraft.Player ? aircraft.Player.SteamID : 0;
        }

        public uint AircraftId(Aircraft aircraft) { return aircraft ? aircraft.persistentID.Id : 0; }

        public bool OperatorEligible(Aircraft aircraft, ulong id)
        {
            return GameAircraft.OperatorEligible(aircraft, id);
        }

        private bool SameFactionMember(ulong id)
        {
            Player other;
            return localPlayer != null && localPlayer.HQ != null && id != 0
                && UnitRegistry.playerLookupSteamId.TryGetValue(new CSteamID(id), out other)
                && other != null && other.SteamID == id && other.HQ == localPlayer.HQ;
        }

        public IEnumerable<ulong> Members()
        {
            var self = LocalId;
            if (self == 0)
                yield break;

            foreach (var pair in UnitRegistry.playerLookupSteamId)
                if (pair.Key.m_SteamID != self && SameFactionMember(pair.Key.m_SteamID))
                    yield return pair.Key.m_SteamID;
        }

        public string DisplayName(ulong id)
        {
            Player player;
            if (UnitRegistry.playerLookupSteamId.TryGetValue(new CSteamID(id), out player) && player != null)
                return player.GetDisplayName(PlayerNameContext.Other);
            return id.ToString();
        }

        private static SteamNetworkingIdentity Peer(ulong id)
        {
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID64(id);
            return identity;
        }

        private void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t request)
        {
            var identity = request.m_identityRemote;
            var id = identity.GetSteamID64();
            if (IsMember(id) && id != localPlayer.SteamID)
                SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
        }

        public bool Send(ulong id, byte[] payload)
        {
            if (payload == null || payload.Length == 0 || payload.Length > MaxPayload
                || !IsMember(id) || id == localPlayer.SteamID)
                return false;

            EnsureCallback();
            var identity = Peer(id);
            var pinned = GCHandle.Alloc(payload, GCHandleType.Pinned);
            try
            {
                const int flags = Constants.k_nSteamNetworkingSend_ReliableNoNagle
                    | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;
                var result = SteamNetworkingMessages.SendMessageToUser(ref identity,
                    pinned.AddrOfPinnedObject(), (uint)payload.Length, flags, Channel);
                if (result != EResult.k_EResultOK)
                    return false;
                channels.Add(id);
                return true;
            }
            finally
            {
                pinned.Free();
            }
        }

        public void Poll(Action<ulong, byte[]> receive)
        {
            if (CurrentPlayer() == null)
                return;

            EnsureCallback();
            departed.Clear();
            foreach (var id in channels)
                if (!SameFactionMember(id))
                    departed.Add(id);
            foreach (var id in departed)
            {
                CloseChannel(id);
                channels.Remove(id);
            }

            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, incoming, incoming.Length);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var message = SteamNetworkingMessage_t.FromIntPtr(incoming[i]);
                    var id = message.m_identityPeer.GetSteamID64();
                    if (!IsMember(id) || id == localPlayer.SteamID || message.m_pData == IntPtr.Zero
                        || message.m_cbSize <= 0 || message.m_cbSize > MaxPayload)
                        continue;

                    channels.Add(id);
                    var payload = new byte[message.m_cbSize];
                    Marshal.Copy(message.m_pData, payload, 0, payload.Length);
                    receive(id, payload);
                }
            }
            finally
            {
                for (int i = 0; i < count; i++)
                    SteamNetworkingMessage_t.Release(incoming[i]);
            }
        }

        private void EnsureCallback()
        {
            if (requests == null)
                requests = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequest);
        }

        private static void CloseChannel(ulong id)
        {
            var identity = Peer(id);
            SteamNetworkingMessages.CloseChannelWithUser(ref identity, Channel);
        }

        private void CloseAllChannels()
        {
            if (SteamManager.ClientInitialized)
                foreach (var id in channels)
                    CloseChannel(id);
            channels.Clear();
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            CloseAllChannels();
            if (requests != null)
                requests.Dispose();
            requests = null;
            localPlayer = null;
        }
    }
}
