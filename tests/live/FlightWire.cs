using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx;
using SharedCrew;
using Steamworks;

namespace SharedCrewLiveTests
{
    // Local test endpoints only. The game owns its Steam lifetime and callback pump.
    internal sealed class FlightWire : IDisposable
    {
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static | BindingFlags.Instance;
        private readonly uint aircraftId;
        private readonly Guid session = Guid.NewGuid();
        private readonly FieldInfo kind, aircraft, sessionField, sequence;
        private readonly object inputKind;
        private readonly MethodInfo encode, decode;
        private readonly IntPtr[] incoming = new IntPtr[1];
        private HSteamNetConnection sender, receiver;
        private bool connected;
        private uint sent;

        internal int Count { get; private set; }

        internal static FlightWire TryOpen(uint aircraftId)
        {
            if (!File.Exists(Path.Combine(Paths.GameRootPath, "SharedCrew.WireTest"))) return null;
            if (!SteamManager.ClientInitialized)
                throw new InvalidOperationException("WireFlight requires the game's active Steam client.");
            return new FlightWire(aircraftId);
        }

        private FlightWire(uint aircraftId)
        {
            this.aircraftId = aircraftId;
            var type = typeof(SharedCrewPlugin).Assembly.GetType("SharedCrew.CrewPacket", true);
            kind = type.GetField("Kind", Members);
            aircraft = type.GetField("AircraftId", Members);
            sessionField = type.GetField("Session", Members);
            sequence = type.GetField("Sequence", Members);
            inputKind = Enum.Parse(kind.FieldType, "Input");
            encode = type.GetMethod("Encode", Members);
            decode = type.GetMethod("TryRead", Members);

            var a = new SteamNetworkingIdentity();
            var b = new SteamNetworkingIdentity();
            a.SetLocalHost();
            b.SetLocalHost();
            connected = SteamNetworkingSockets.CreateSocketPair(out sender, out receiver, true, ref a, ref b);
            if (!connected) throw new InvalidOperationException("Steam could not open the flight test UDP socket pair.");
        }

        internal object TransferInput(object packet)
        {
            if (!connected) throw new ObjectDisposedException("FlightWire");
            try
            {
                kind.SetValue(packet, inputKind);
                aircraft.SetValue(packet, aircraftId);
                sessionField.SetValue(packet, session);
                sequence.SetValue(packet, ++sent);
                var body = (byte[])encode.Invoke(packet, null);
                var pinned = GCHandle.Alloc(body, GCHandleType.Pinned);
                try
                {
                    long number;
                    var result = SteamNetworkingSockets.SendMessageToConnection(sender, pinned.AddrOfPinnedObject(),
                        (uint)body.Length, Constants.k_nSteamNetworkingSend_ReliableNoNagle, out number);
                    if (result != EResult.k_EResultOK) throw new IOException("Flight input send failed: " + result);
                }
                finally { pinned.Free(); }

                // This is a bounded wait on a local datagram. The native sockets
                // worker progresses independently of the game's callback pump.
                var clock = Stopwatch.StartNew();
                do
                {
                    int count = SteamNetworkingSockets.ReceiveMessagesOnConnection(receiver, incoming, 1);
                    if (count < 0) throw new IOException("Flight input socket closed.");
                    if (count == 0) { Thread.Sleep(1); continue; }
                    try
                    {
                        var msg = SteamNetworkingMessage_t.FromIntPtr(incoming[0]);
                        if (msg.m_conn != receiver || msg.m_cbSize != body.Length) throw new IOException("Unexpected flight datagram.");
                        var received = new byte[msg.m_cbSize];
                        Marshal.Copy(msg.m_pData, received, 0, received.Length);
                        var args = new object[] { received, null };
                        if (!(bool)decode.Invoke(null, args) || (Guid)sessionField.GetValue(args[1]) != session ||
                            (uint)sequence.GetValue(args[1]) != sent)
                            throw new IOException("The loaded mod rejected the flight input datagram.");
                        Count++;
                        return args[1];
                    }
                    finally { SteamNetworkingMessage_t.Release(incoming[0]); }
                } while (clock.ElapsedMilliseconds < 200);
                throw new TimeoutException("Flight input was not received on loopback in 200 ms.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (!connected) return;
            connected = false;
            try { SteamNetworkingSockets.CloseConnection(sender, 0, null, false); }
            finally { SteamNetworkingSockets.CloseConnection(receiver, 0, null, false); }
        }
    }
}
