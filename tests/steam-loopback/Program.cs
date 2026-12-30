using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Steamworks;

namespace SharedCrew
{
    // Uses the stock codec and state machines over Valve's UDP loopback sockets.
    // Connection handles identify the endpoints inside the test. No Steam player
    // account or game roster entry is manufactured for either end.
    internal static class SteamLoopbackTest
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static int messages;
        private static long longestReceive;
        private static float Now { get { return (float)Clock.Elapsed.TotalSeconds; } }
        private static uint Ticks { get { return unchecked((uint)Environment.TickCount); } }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static CrewPacket Transfer(HSteamNetConnection from, HSteamNetConnection to, CrewPacket packet)
        {
            byte[] bytes = packet.Encode();
            var buffer = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                long number;
                var result = SteamNetworkingSockets.SendMessageToConnection(from, buffer.AddrOfPinnedObject(),
                    (uint)bytes.Length, Constants.k_nSteamNetworkingSend_ReliableNoNagle, out number);
                Check(result == EResult.k_EResultOK, "Steam rejected " + packet.Kind + " (" + result + ")");
            }
            finally { buffer.Free(); }

            var pointers = new IntPtr[1];
            long started = Clock.ElapsedMilliseconds;
            long deadline = started + 3000;
            while (Clock.ElapsedMilliseconds < deadline)
            {
                int count = SteamNetworkingSockets.ReceiveMessagesOnConnection(to, pointers, 1);
                if (count < 0) throw new InvalidOperationException("The receiving socket closed.");
                if (count == 0) { Thread.Sleep(2); continue; }
                try
                {
                    var incoming = SteamNetworkingMessage_t.FromIntPtr(pointers[0]);
                    Check(incoming.m_conn == to && incoming.m_cbSize == bytes.Length, "Wrong endpoint or packet length.");
                    var payload = new byte[incoming.m_cbSize];
                    Marshal.Copy(incoming.m_pData, payload, 0, payload.Length);
                    CrewPacket received;
                    Check(CrewPacket.TryRead(payload, out received) && received.Kind == packet.Kind, "Invalid crew packet.");
                    messages++;
                    longestReceive = Math.Max(longestReceive, Clock.ElapsedMilliseconds - started);
                    return received;
                }
                finally { SteamNetworkingMessage_t.Release(pointers[0]); }
            }
            throw new TimeoutException("Timed out receiving " + packet.Kind);
        }

        private static void Test(HSteamNetConnection pilotHandle, HSteamNetConnection operatorHandle)
        {
            var pilot = new SeatLink();
            var crew = new SeatLink();
            var trigger = new TriggerLease();
            var session = Guid.NewGuid();
            const uint plane = 1;
            ulong pilotId = pilotHandle.m_HSteamNetConnection;
            ulong operatorId = operatorHandle.m_HSteamNetConnection;

            crew.Start(CrewRole.Asking, pilotId, plane, session, Now);
            var request = Transfer(operatorHandle, pilotHandle, crew.Make(MessageKind.Request));
            pilot.Start(CrewRole.Requested, operatorId, request.AircraftId, request.Session, Now);
            Check(pilot.Receive(operatorId, request, Now), "Pilot rejected seat request.");
            var accept = Transfer(pilotHandle, operatorHandle, pilot.Make(MessageKind.Accept));
            pilot.Accept(Now);
            Check(crew.Receive(pilotId, accept, Now), "Operator did not receive admission.");
            crew.Accept(Now);
            Check(pilot.Role == CrewRole.Pilot && crew.Role == CrewRole.Operator, "Seat roles were not established.");

            var status = pilot.Make(MessageKind.Status);
            status.Weapon = "Test station (3)";
            status.Stamp = Ticks;
            var echoed = Transfer(pilotHandle, operatorHandle, status);
            Check(crew.Receive(pilotId, echoed, Now) && echoed.Weapon == status.Weapon, "Station status failed.");
            var change = Transfer(operatorHandle, pilotHandle, crew.Make(MessageKind.NextWeapon));
            Check(pilot.Receive(operatorId, change, Now), "Weapon switch failed.");
            var target = crew.Make(MessageKind.Target);
            target.TargetId = 73;
            target = Transfer(operatorHandle, pilotHandle, target);
            Check(pilot.Receive(operatorId, target, Now) && target.TargetId == 73, "Target selection failed.");
            var held = crew.Make(MessageKind.Input);
            held.Stamp = echoed.Stamp;
            held.Held = held.Aiming = true;
            held.Z = 1;
            held = Transfer(operatorHandle, pilotHandle, held);
            Check(pilot.Receive(operatorId, held, Now) && held.Aiming && held.Z == 1, "Aim sample failed.");
            Check(trigger.Sample(Ticks, held.Stamp, held.Held) && trigger.IsDown(Ticks), "Trigger press failed.");
            var release = crew.Make(MessageKind.Input);
            release.Stamp = echoed.Stamp;
            release = Transfer(operatorHandle, pilotHandle, release);
            Check(pilot.Receive(operatorId, release, Now), "Key-up sample was rejected.");
            trigger.Sample(Ticks, release.Stamp, release.Held);
            Check(!trigger.IsDown(Ticks), "The released trigger remained held.");
            var leave = Transfer(operatorHandle, pilotHandle, crew.Make(MessageKind.Leave));
            Check(pilot.Receive(operatorId, leave, Now), "Leave was rejected.");
            pilot.Clear();
            crew.Clear();
            Check(!pilot.Receive(operatorId, held, Now), "Stale input survived teardown.");
        }

        public static int Main()
        {
            bool initialized = false, connected = false;
            HSteamNetConnection pilot = HSteamNetConnection.Invalid, crew = HSteamNetConnection.Invalid;
            try
            {
                initialized = SteamAPI.Init();
                Check(initialized, "Steam initialization failed. Start Steam with an account that owns Nuclear Option.");
                var a = new SteamNetworkingIdentity();
                var b = new SteamNetworkingIdentity();
                a.SetLocalHost();
                b.SetLocalHost();
                connected = SteamNetworkingSockets.CreateSocketPair(out pilot, out crew, true, ref a, ref b);
                Check(connected, "Valve could not create a network loopback socket pair.");
                Test(pilot, crew);
                Console.WriteLine("PASS  " + messages + " crew messages exchanged over a real Valve network loopback pair.");
                Console.WriteLine("Longest local receive wait: " + longestReceive + " ms.");
                Console.WriteLine("Verified seat admission, status, weapon switch, target, aim, fire/stop and departure.");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally
            {
                if (connected)
                {
                    SteamNetworkingSockets.CloseConnection(pilot, 0, null, false);
                    SteamNetworkingSockets.CloseConnection(crew, 0, null, false);
                }
                if (initialized) SteamAPI.Shutdown();
            }
        }
    }
}
