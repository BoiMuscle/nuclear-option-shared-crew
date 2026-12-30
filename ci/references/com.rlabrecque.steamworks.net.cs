using System;

namespace Steamworks
{
    public static class Constants
    {
        public const int k_nSteamNetworkingSend_ReliableNoNagle = 9;
        public const int k_nSteamNetworkingSend_AutoRestartBrokenSession = 32;
    }
    public enum EResult { k_EResultOK = 1 }
    public struct CSteamID
    {
        public ulong m_SteamID;
        public CSteamID(ulong id) { throw null; }
    }
    public class Callback<T> : IDisposable
    {
        public delegate void DispatchDelegate(T message);
        public static Callback<T> Create(DispatchDelegate callback) => throw null;
        public void Dispose() => throw null;
    }
    public struct SteamNetworkingMessagesSessionRequest_t { public SteamNetworkingIdentity m_identityRemote; }
    public struct SteamNetworkingIdentity
    {
        public ulong GetSteamID64() => throw null;
        public void SetSteamID64(ulong id) => throw null;
    }
    public struct SteamNetworkingMessage_t
    {
        public SteamNetworkingIdentity m_identityPeer;
        public IntPtr m_pData;
        public int m_cbSize;
        public static SteamNetworkingMessage_t FromIntPtr(IntPtr address) => throw null;
        public static void Release(IntPtr address) => throw null;
    }
    public static class SteamNetworkingMessages
    {
        public static bool AcceptSessionWithUser(ref SteamNetworkingIdentity peer) => throw null;
        public static bool CloseChannelWithUser(ref SteamNetworkingIdentity peer, int channel) => throw null;
        public static int ReceiveMessagesOnChannel(int channel, IntPtr[] targets, int count) => throw null;
        public static EResult SendMessageToUser(ref SteamNetworkingIdentity peer, IntPtr data, uint length, int flags, int channel) => throw null;
    }
}
