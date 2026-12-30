using System;
using System.IO;
using System.Text;

namespace SharedCrew
{
    internal enum MessageKind : byte
    {
        Request = 1, Accept, Decline, Leave, Status, Input, NextWeapon, PreviousWeapon, Target
    }

    // A seat belongs to one aircraft incarnation and one pilot-approved conversation.
    internal sealed class CrewPacket
    {
        private const uint Header = 0x01524353; // "SCR", wire version 1
        private const int MaxLabelBytes = 192;
        internal MessageKind Kind;
        internal uint AircraftId;
        internal Guid Session;
        internal uint Sequence, TargetId, Stamp;
        internal bool Held, Aiming;
        internal float X, Y, Z;
        internal string Weapon = "";

        internal byte[] Encode()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Header);
                writer.Write((byte)Kind);
                writer.Write(AircraftId);
                writer.Write(Session.ToByteArray());
                writer.Write(Sequence);
                switch (Kind)
                {
                    case MessageKind.Status:
                        writer.Write(Stamp);
                        writer.Write(TargetId);
                        var name = Encoding.UTF8.GetBytes(Weapon ?? "");
                        int count = Math.Min(name.Length, MaxLabelBytes);
                        if (count < name.Length)
                            while (count > 0 && (name[count] & 0xc0) == 0x80) count--;
                        writer.Write((byte)count);
                        writer.Write(name, 0, count);
                        break;
                    case MessageKind.Input:
                        writer.Write(Stamp);
                        writer.Write((byte)((Held ? 1 : 0) | (Aiming ? 2 : 0)));
                        writer.Write(X);
                        writer.Write(Y);
                        writer.Write(Z);
                        break;
                    case MessageKind.Target:
                        writer.Write(TargetId);
                        break;
                }
                return stream.ToArray();
            }
        }

        internal static bool TryRead(byte[] data, out CrewPacket packet)
        {
            packet = null;
            if (data == null || data.Length < 29 || data.Length > 230) return false;
            using (var stream = new MemoryStream(data))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadUInt32() != Header) return false;
                var p = new CrewPacket();
                p.Kind = (MessageKind)reader.ReadByte();
                p.AircraftId = reader.ReadUInt32();
                p.Session = new Guid(reader.ReadBytes(16));
                p.Sequence = reader.ReadUInt32();
                if (p.Kind < MessageKind.Request || p.Kind > MessageKind.Target ||
                    p.AircraftId == 0 || p.Session == Guid.Empty || p.Sequence == 0) return false;
                long remaining = stream.Length - stream.Position;
                switch (p.Kind)
                {
                    case MessageKind.Status:
                        if (remaining < 9) return false;
                        p.Stamp = reader.ReadUInt32();
                        p.TargetId = reader.ReadUInt32();
                        int count = reader.ReadByte();
                        if (count > MaxLabelBytes || remaining != 9 + count) return false;
                        p.Weapon = Encoding.UTF8.GetString(reader.ReadBytes(count));
                        break;
                    case MessageKind.Input:
                        if (remaining != 17) return false;
                        p.Stamp = reader.ReadUInt32();
                        byte flags = reader.ReadByte();
                        if (flags > 3) return false;
                        p.Held = (flags & 1) != 0;
                        p.Aiming = (flags & 2) != 0;
                        p.X = reader.ReadSingle();
                        p.Y = reader.ReadSingle();
                        p.Z = reader.ReadSingle();
                        float length = p.X * p.X + p.Y * p.Y + p.Z * p.Z;
                        if (!(length >= 0 && length <= 1.02f) || (p.Aiming && length < 0.98f)) return false;
                        break;
                    case MessageKind.Target:
                        if (remaining != 4) return false;
                        p.TargetId = reader.ReadUInt32();
                        break;
                    default:
                        if (remaining != 0) return false;
                        break;
                }
                packet = p;
                return true;
            }
        }
    }

    internal sealed class TriggerLease
    {
        private uint receivedAt, echoedAt;
        private bool down;

        // The operator echoes a timestamp supplied by the pilot. Both ages are
        // measured on the pilot's clock, including across TickCount rollover.
        internal bool IsDown(uint now)
        {
            return down && unchecked(now - receivedAt) < 350 && unchecked(now - echoedAt) < 1000;
        }

        internal bool Sample(uint now, uint echo, bool pressed)
        {
            bool previous = IsDown(now);
            receivedAt = now;
            echoedAt = echo;
            down = pressed && echo != 0 && unchecked(now - echo) < 1000;
            return down && !previous;
        }

        internal void Release() { down = false; }
    }

    internal enum CrewRole { Idle, Asking, Requested, Pilot, Operator }

    internal sealed class SeatLink
    {
        internal CrewRole Role { get; private set; }
        internal ulong Peer { get; private set; }
        internal uint AircraftId { get; private set; }
        internal Guid Id { get; private set; }
        internal float LastHeard { get; private set; }
        private uint sent, received;

        internal void Start(CrewRole role, ulong peer, uint craft, Guid id, float now)
        {
            Role = role;
            Peer = peer;
            AircraftId = craft;
            Id = id;
            LastHeard = now;
            sent = received = 0;
        }

        internal void Accept(float now)
        {
            if (Role == CrewRole.Requested) Role = CrewRole.Pilot;
            else if (Role == CrewRole.Asking) Role = CrewRole.Operator;
            else throw new InvalidOperationException("No seat request is pending.");
            LastHeard = now;
        }

        internal CrewPacket Make(MessageKind kind)
        {
            return new CrewPacket { Kind = kind, AircraftId = AircraftId, Session = Id, Sequence = ++sent };
        }

        internal bool Receive(ulong source, CrewPacket p, float now)
        {
            if (Role == CrewRole.Idle || source != Peer || Id != p.Session || AircraftId != p.AircraftId ||
                p.Sequence <= received || !Allows(p.Kind)) return false;
            received = p.Sequence;
            // An expired request cannot be kept alive by a repeated request.
            if (p.Kind != MessageKind.Request) LastHeard = now;
            return true;
        }

        private bool Allows(MessageKind kind)
        {
            if (kind == MessageKind.Leave) return true;
            switch (Role)
            {
                case CrewRole.Asking: return kind == MessageKind.Accept || kind == MessageKind.Decline;
                case CrewRole.Requested: return kind == MessageKind.Request;
                case CrewRole.Operator: return kind == MessageKind.Status;
                case CrewRole.Pilot: return kind == MessageKind.Input || kind == MessageKind.Target ||
                    kind == MessageKind.NextWeapon || kind == MessageKind.PreviousWeapon;
                default: return false;
            }
        }

        internal bool Expired(float now)
        {
            if (Role == CrewRole.Idle) return false;
            bool waiting = Role == CrewRole.Requested || Role == CrewRole.Asking;
            return now - LastHeard >= (waiting ? 20f : 5f);
        }

        internal void Clear() { Start(CrewRole.Idle, 0, 0, Guid.Empty, 0); }
    }
}
