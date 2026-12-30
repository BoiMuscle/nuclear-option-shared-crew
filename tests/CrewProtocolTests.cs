using System;
using System.Text;

namespace SharedCrew
{
    // Runs against the same source that ships in the plugin. No game, network,
    // Steam account, test framework, or SDK is required to run these cases.
    internal static class CrewProtocolTests
    {
        const ulong Pilot = 4242;
        const ulong Operator = 5555;
        const uint Aircraft = 100;
        static readonly Guid Session = new Guid("78143d46-f206-4282-8154-8b82780b306b");
        static int completed;

        static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        static void Run(string name, Action test)
        {
            test();
            Console.WriteLine("PASS  " + name);
            completed++;
        }

        static CrewPacket Wire(CrewPacket sent)
        {
            CrewPacket received;
            Check(CrewPacket.TryRead(sent.Encode(), out received), sent.Kind + " failed to decode");
            return received;
        }

        static CrewPacket Packet(MessageKind kind)
        {
            return new CrewPacket { Kind = kind, Session = Session, AircraftId = Aircraft, Sequence = 1 };
        }

        sealed class Pair
        {
            internal readonly SeatLink PilotSeat = new SeatLink();
            internal readonly SeatLink OperatorSeat = new SeatLink();

            internal Pair()
            {
                OperatorSeat.Start(CrewRole.Asking, Pilot, Aircraft, Session, 0);
                CrewPacket request = Wire(OperatorSeat.Make(MessageKind.Request));
                Check(PilotSeat.Role == CrewRole.Idle, "new pilot link occupied");
                PilotSeat.Start(CrewRole.Requested, Operator, request.AircraftId, request.Session, 1);
                Check(PilotSeat.Receive(Operator, request, 1), "request rejected");
            }

            internal void Accept()
            {
                PilotSeat.Accept(2);
                Check(OperatorSeat.Receive(Pilot, Wire(PilotSeat.Make(MessageKind.Accept)), 2), "accept rejected");
                OperatorSeat.Accept(2);
                Check(PilotSeat.Role == CrewRole.Pilot && OperatorSeat.Role == CrewRole.Operator, "incorrect roles");
            }
        }

        static void ConnectAndOperate()
        {
            var pair = new Pair();
            pair.Accept();
            var status = pair.PilotSeat.Make(MessageKind.Status);
            status.Stamp = 177;
            status.TargetId = 656;
            status.Weapon = "20 mm – test";
            var received = Wire(status);
            Check(pair.OperatorSeat.Receive(Pilot, received, 3), "initial status rejected");
            Check(received.Stamp == 177 && received.Weapon == status.Weapon && received.TargetId == 656,
                "status was not preserved on the wire");
            foreach (bool trigger in new[] {true, false})
            {
                var input = pair.OperatorSeat.Make(MessageKind.Input);
                input.Stamp = received.Stamp;
                input.Held = trigger;
                input.Aiming = true;
                input.Y = 1;
                var decoded = Wire(input);
                Check(decoded.Held == trigger && decoded.Aiming && decoded.Y == 1 && decoded.Stamp == 177,
                    "trigger, aim, or stamp changed on the wire");
                Check(pair.PilotSeat.Receive(Operator, decoded, 4), "trigger edge rejected");
            }
            foreach (var kind in new[] {MessageKind.PreviousWeapon, MessageKind.NextWeapon, MessageKind.Target})
            {
                var change = pair.OperatorSeat.Make(kind);
                change.TargetId = 996;
                var decoded = Wire(change);
                Check(pair.PilotSeat.Receive(Operator, decoded, 5), "operator control rejected");
                if (kind == MessageKind.Target) Check(decoded.TargetId == change.TargetId, "wrong target");
            }
            Check(!pair.PilotSeat.Expired(9.9f), "active pilot link expired too early");
            Check(pair.PilotSeat.Expired(10), "unresponsive operator did not expire");
            Check(pair.OperatorSeat.Expired(8), "unresponsive pilot did not expire");
        }

        static void RefuseAndDisconnect()
        {
            var pair = new Pair();
            Check(!pair.PilotSeat.Receive(Operator, Wire(pair.OperatorSeat.Make(MessageKind.Input)), 2),
                "operator could act before acceptance");
            Check(pair.OperatorSeat.Receive(Pilot, Wire(pair.PilotSeat.Make(MessageKind.Decline)), 3),
                "decline rejected");
            pair.PilotSeat.Clear();
            pair.OperatorSeat.Clear();
            Check(!pair.OperatorSeat.Expired(1000), "idle seat timed out");
            pair = new Pair();
            pair.Accept();
            var old = Wire(pair.OperatorSeat.Make(MessageKind.Input));
            Check(pair.PilotSeat.Receive(Operator, Wire(pair.OperatorSeat.Make(MessageKind.Leave)), 8),
                "valid disconnect rejected");
            pair.PilotSeat.Clear();
            Check(!pair.PilotSeat.Receive(Operator, old, 9), "an old command operated a vacant seat");
            Check(pair.PilotSeat.Peer == 0 && pair.PilotSeat.AircraftId == 0 && pair.PilotSeat.Id == Guid.Empty,
                "clear left part of the old seat assignment behind");
            pair.PilotSeat.Start(CrewRole.Pilot, Operator, Aircraft, Guid.NewGuid(), 10);
            Check(!pair.PilotSeat.Receive(Operator, old, 11), "rejoined crew accepted previous session");
        }

        static void RejectMisdeliveredInput()
        {
            var pair = new Pair();
            pair.Accept();
            var command = Wire(pair.OperatorSeat.Make(MessageKind.NextWeapon));
            var following = Wire(pair.OperatorSeat.Make(MessageKind.Target));
            Check(!pair.PilotSeat.Receive(Pilot, command, 3), "accepted unrelated sender");
            command.AircraftId++;
            Check(!pair.PilotSeat.Receive(Operator, command, 3), "accepted unrelated aircraft");
            command.AircraftId--;
            command.Session = Guid.NewGuid();
            Check(!pair.PilotSeat.Receive(Operator, command, 3), "accepted unrelated session");
            command.Session = Session;
            Check(!pair.OperatorSeat.Receive(Pilot, command, 3), "operator accepted pilot-only input");
            Check(pair.PilotSeat.Receive(Operator, following, 4), "valid subsequent command rejected");
            Check(!pair.PilotSeat.Receive(Operator, following, 5), "accepted duplicate command");
            Check(!pair.PilotSeat.Receive(Operator, command, 5), "accepted late command");
            Check(pair.PilotSeat.Expired(9), "invalid packets kept link alive");
        }

        static void RequestTimeout()
        {
            var pair = new Pair();
            Check(pair.PilotSeat.Receive(Operator, Wire(pair.OperatorSeat.Make(MessageKind.Request)), 19),
                "repeat pending request rejected");
            Check(!pair.PilotSeat.Expired(20.9f) && pair.PilotSeat.Expired(21),
                "repeated request extended the pilot deadline");
            Check(pair.OperatorSeat.Expired(20), "operator did not time out waiting");
        }

        static void TriggerExpires()
        {
            var trigger = new TriggerLease();
            Check(!trigger.IsDown(1000), "trigger started held");
            Check(!trigger.Sample(1000, 0, true), "trigger armed before pilot status arrived");
            Check(trigger.Sample(1000, 990, true), "first press lost");
            Check(!trigger.Sample(1080, 990, true), "repeat hold became another press");
            Check(trigger.IsDown(1429) && !trigger.IsDown(1430), "missing release held a trigger past its lease");
            Check(!trigger.Sample(2010, 1001, true), "old status echo rearmed the trigger");
            Check(!trigger.Sample(2010, 2011, true), "future status echo rearmed the trigger");
            Check(trigger.Sample(2050, 2010, true), "fresh input rejected after stale input");
            Check(!trigger.Sample(2051, 2010, false) && !trigger.IsDown(2051), "explicit key-up left trigger down");
            Check(trigger.Sample(3000, 2020, true), "timely status reply rejected");
            Check(trigger.IsDown(3019) && !trigger.IsDown(3020), "too-old echo remained valid during a held sample");
            Check(trigger.Sample(uint.MaxValue - 5, uint.MaxValue - 9, true), "failed to arm near tick rollover");
            Check(trigger.IsDown(11), "timer rollover interrupted a fresh trigger");
            trigger.Release();
            Check(!trigger.IsDown(12), "seat teardown did not release the trigger");
        }

        static void Reject(byte[] data, string reason)
        {
            CrewPacket packet;
            Check(!CrewPacket.TryRead(data, out packet) && packet == null, "accepted " + reason);
        }

        static void MalformedPackets()
        {
            Reject(null, "null input");
            Reject(new byte[231], "oversize packet");
            foreach (MessageKind kind in Enum.GetValues(typeof(MessageKind)))
            {
                byte[] full = Packet(kind).Encode();
                for (int i = 0; i < full.Length; i++)
                {
                    byte[] truncated = new byte[i];
                    Array.Copy(full, truncated, i);
                    Reject(truncated, kind + " truncated at " + i);
                }
                Array.Resize(ref full, full.Length + 1);
                Reject(full, kind + " trailing bytes");
            }
            var raw = Packet(MessageKind.Leave).Encode();
            raw[3]++;
            Reject(raw, "different protocol version");
            raw = Packet(MessageKind.Leave).Encode();
            raw[4] = 200;
            Reject(raw, "unknown message type");
            var invalid = Packet(MessageKind.Target);
            invalid.AircraftId = 0;
            Reject(invalid.Encode(), "zero aircraft");
            invalid = Packet(MessageKind.Request);
            invalid.Session = Guid.Empty;
            Reject(invalid.Encode(), "empty seat token");
            invalid = Packet(MessageKind.Input);
            invalid.Sequence = 0;
            Reject(invalid.Encode(), "zero sequence");
            invalid = Packet(MessageKind.Input);
            foreach (float value in new[] {float.NaN, float.NegativeInfinity, float.PositiveInfinity, 1.1f})
            {
                invalid.X = value;
                Reject(invalid.Encode(), "invalid direction component");
            }
            invalid.X = 0;
            invalid.Aiming = true;
            Reject(invalid.Encode(), "zero-length aim");
            raw = Packet(MessageKind.Input).Encode();
            raw[33] = 4;
            Reject(raw, "unknown input flags");
            raw = Packet(MessageKind.Status).Encode();
            raw[37] = 192;
            Reject(raw, "truncated text");
            var status = Packet(MessageKind.Status);
            status.Weapon = new string('x', 2000);
            Check(Encoding.UTF8.GetByteCount(Wire(status).Weapon) == 192, "text length guard failed");
            status.Weapon = new string('x', 191) + "\u20ac";
            Check(Wire(status).Weapon == new string('x', 191), "label ended halfway through a UTF-8 character");
        }

        public static int Main()
        {
            try
            {
                Run("two peers negotiate, exchange status, target, switch weapons, press and release", ConnectAndOperate);
                Run("decline, disconnect and rejoin revoke old commands", RefuseAndDisconnect);
                Run("wrong role, peer, aircraft, session, duplicate and late input", RejectMisdeliveredInput);
                Run("pending requests expire even when repeated", RequestTimeout);
                Run("held input release, stale/future echo, timeout, teardown and timer rollover", TriggerExpires);
                Run("truncation, framing, stale versions, invalid IDs, aim and flags", MalformedPackets);
                Console.WriteLine(completed + " test groups passed");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
    }
}
