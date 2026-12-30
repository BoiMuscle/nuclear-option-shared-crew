using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using NuclearOption.Networking;
using SharedCrew;
using UnityEngine;

// A test fixture for two ordinary, separate single-player games. It never connects
// to a game server or calls Steam. Seat requests, acceptance and input all come
// from SharedCrew itself. This plugin is only compiled into a staged test copy.
[BepInPlugin("sharedcrew.tests.dualbridge", "Shared Crew offline seat test connection", "1.0.0")]
[BepInDependency("nuclearoption.sharedcrew")]
public sealed class DualBridge : BaseUnityPlugin, ICrewSession
{
    private const ulong PilotEndpoint = 1, OperatorEndpoint = 2;
    private const byte Hello = 1, Snapshot = 2, Crew = 3;
    private readonly byte[] buffer = new byte[8192];
    private readonly Queue<byte[]> received = new Queue<byte[]>();
    private int buffered;
    private TcpListener listener;
    private TcpClient client;
    private NetworkStream stream;
    private bool pilot, paired, disposed;
    private Guid run;
    private string portFile, log, requested, faction, remoteFaction, remoteType;
    private float nextConnect, nextSnapshot, lastSnapshot;
    private Aircraft plane;
    private uint remoteAircraft;
    private int tx, rx;
    private bool lastTxHeld, lastRxHeld;
    private bool wasReady;
    private SharedCrewPlugin mod;

    private void Awake()
    {
        var root = Paths.GameRootPath;
        string path = Path.Combine(root, "SharedCrew.DualTest.txt");
        if (!File.Exists(path) || !File.Exists(Path.Combine(root, "SharedCrew.LiveTest")))
        { enabled = false; return; }
        string[] config = File.ReadAllLines(path);
        if (config.Length != 3 || (config[0] != "pilot" && config[0] != "operator"))
            throw new InvalidDataException("Expected role, shared run directory and run GUID.");
        pilot = config[0] == "pilot";
        run = Guid.Parse(config[2]);
        requested = File.ReadAllText(Path.Combine(root, "SharedCrew.Aircraft.txt")).Trim();
        portFile = Path.Combine(config[1], "bridge-" + run.ToString("N") + ".port");
        log = Path.Combine(config[1], config[0], "bridge.log");
        mod = (SharedCrewPlugin)Chainloader.PluginInfos["nuclearoption.sharedcrew"].Instance;
        var field = typeof(SharedCrewPlugin).GetField("transport", BindingFlags.Instance | BindingFlags.NonPublic);
        ((ICrewSession)field.GetValue(mod)).Dispose();
        field.SetValue(mod, this);
        Record("Isolated single-player fixture, role " + config[0] + ", endpoint " + LocalId);
        if (pilot)
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            File.WriteAllText(portFile + ".tmp", ((IPEndPoint)listener.LocalEndpoint).Port.ToString());
            File.Move(portFile + ".tmp", portFile);
        }
    }

    private void Record(string text) { File.AppendAllText(log, DateTime.UtcNow.ToString("O") + " " + text + "\n"); }
    public ulong LocalId { get { return pilot ? PilotEndpoint : OperatorEndpoint; } }
    private ulong Peer { get { return pilot ? OperatorEndpoint : PilotEndpoint; } }
    private bool Ready
    {
        get
        {
            return !disposed && GameManager.gameState == GameState.SinglePlayer && paired && plane &&
                remoteAircraft != 0 && remoteType == plane.definition.jsonKey && faction == remoteFaction &&
                Time.realtimeSinceStartup - lastSnapshot < 5;
        }
    }
    public ulong LobbyId { get { return Ready ? 1UL : 0UL; } }
    public bool IsMember(ulong id) { return Ready && (id == LocalId || id == Peer); }
    public string DisplayName(ulong id) { return id == PilotEndpoint ? "Local test pilot" : "Local test operator"; }
    public ulong PilotId(Aircraft aircraft) { return Ready && aircraft == plane ? PilotEndpoint : 0; }
    public uint AircraftId(Aircraft aircraft)
    {
        return Ready && aircraft == plane ? (pilot ? plane.persistentID.Id : remoteAircraft) : 0;
    }
    public bool OperatorEligible(Aircraft aircraft, ulong id)
    {
        return Ready && aircraft == plane && id == OperatorEndpoint && GameAircraft.Seat(aircraft) &&
            !aircraft.disabled && !aircraft.HasEjected() && aircraft.pilots[0] && !aircraft.pilots[0].dead &&
            !aircraft.pilots[0].ejected && aircraft.weaponManager;
    }

    private void Update()
    {
        if (disposed || GameManager.gameState != GameState.SinglePlayer) return;
        try
        {
            FindFixture();
            Connect();
            if (stream == null) return;
            ReadFrames();
            float now = Time.realtimeSinceStartup;
            if (paired && now >= nextSnapshot) { nextSnapshot = now + .1f; SendSnapshot(); }
            if (Ready && !wasReady)
            {
                Record("Both missions ready, aircraft=" + plane.definition.unitName + " localId=" +
                    plane.persistentID.Id + " remoteId=" + remoteAircraft + " faction=" + faction);
            }
            else if (!Ready && wasReady) Record("Fixture lost readiness: " + Summary());
            wasReady = Ready;
        }
        catch (Exception e) { Record("Bridge stopped: " + e); Dispose(); }
    }

    private void FindFixture()
    {
        Player player;
        if (!GameManager.GetLocalPlayer(out player) || !player || !player.HQ)
        { plane = null; return; }
        faction = player.HQ.faction.factionName;
        if (pilot) { plane = GameAircraft.LocalPilot(); }
        else
        {
            if (player.Aircraft || player.AircraftSpawnPending || player.PilotDismounted) { plane = null; return; }
            if (!plane)
            {
                Aircraft candidate = null;
                int matches = 0;
                foreach (var aircraft in UnitRegistry.allAircraft)
                {
                    if (!aircraft || aircraft.NetworkHQ != player.HQ || !MatchesType(aircraft)) continue;
                    if (aircraft.UniqueName == "SharedCrewTestPlane" || aircraft.NetworkUniqueName == "SharedCrewTestPlane")
                    { candidate = aircraft; matches = 1; break; }
                    matches++;
                    candidate = aircraft;
                }
                plane = matches == 1 ? candidate : null;
            }
        }
        if (plane && (!MatchesType(plane) || plane.NetworkHQ != player.HQ || !plane.persistentID.IsValid ||
            plane.disabled || !GameAircraft.Seat(plane))) plane = null;
    }

    private bool MatchesType(Aircraft aircraft)
    {
        return aircraft.definition && aircraft.definition.unitName.IndexOf(requested, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void Connect()
    {
        if (stream != null || Time.realtimeSinceStartup < nextConnect) return;
        nextConnect = Time.realtimeSinceStartup + .3f;
        if (pilot)
        {
            if (!listener.Pending()) return;
            client = listener.AcceptTcpClient();
        }
        else
        {
            int port;
            if (!File.Exists(portFile) || !int.TryParse(File.ReadAllText(portFile), out port)) return;
            client = new TcpClient(AddressFamily.InterNetwork);
            client.Connect(IPAddress.Loopback, port);
        }
        client.NoDelay = true;
        stream = client.GetStream();
        stream.WriteTimeout = 1000;
        var hello = new byte[17];
        run.ToByteArray().CopyTo(hello, 0);
        hello[16] = (byte)LocalId;
        WriteFrame(Hello, hello);
    }

    private void WriteFrame(byte type, byte[] payload)
    {
        int length = 1 + payload.Length;
        byte[] frame = new byte[length + 2];
        frame[0] = (byte)length; frame[1] = (byte)(length >> 8); frame[2] = type;
        Buffer.BlockCopy(payload, 0, frame, 3, payload.Length);
        stream.Write(frame, 0, frame.Length);
    }

    private void ReadFrames()
    {
        if (client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0)
            throw new EndOfStreamException("Peer closed the local connection.");
        while (stream.DataAvailable)
        {
            int count = stream.Read(buffer, buffered, buffer.Length - buffered);
            if (count == 0) throw new EndOfStreamException();
            buffered += count;
            int offset = 0;
            while (buffered - offset >= 2)
            {
                int length = buffer[offset] | buffer[offset + 1] << 8;
                if (length < 1 || length > 1024) throw new InvalidDataException("Invalid frame size.");
                if (buffered - offset < length + 2) break;
                byte[] body = new byte[length - 1];
                Buffer.BlockCopy(buffer, offset + 3, body, 0, body.Length);
                HandleFrame(buffer[offset + 2], body);
                offset += length + 2;
            }
            Buffer.BlockCopy(buffer, offset, buffer, 0, buffered - offset);
            buffered -= offset;
        }
    }

    private void HandleFrame(byte type, byte[] data)
    {
        if (type == Hello && !paired && data.Length == 17 && data[16] == Peer)
        {
            byte[] id = new byte[16]; Buffer.BlockCopy(data, 0, id, 0, 16);
            if (new Guid(id) != run) throw new InvalidDataException("Unexpected run.");
            paired = true;
            return;
        }
        if (!paired) throw new InvalidDataException("Peer handshake missing.");
        if (type == Crew)
        {
            if (Ready && received.Count < 256) { received.Enqueue(data); Trace("RX", data, ++rx); }
            return;
        }
        if (type != Snapshot) throw new InvalidDataException("Unexpected fixture frame.");
        using (var r = new BinaryReader(new MemoryStream(data)))
        {
            lastSnapshot = Time.realtimeSinceStartup;
            remoteAircraft = r.ReadUInt32();
            if (remoteAircraft == 0) return;
            remoteFaction = r.ReadString(); remoteType = r.ReadString();
        }
    }

    private void SendSnapshot()
    {
        using (var bytes = new MemoryStream())
        using (var w = new BinaryWriter(bytes))
        {
            w.Write(plane ? plane.persistentID.Id : 0U);
            if (plane)
            {
                w.Write(faction); w.Write(plane.definition.jsonKey);
            }
            WriteFrame(Snapshot, bytes.ToArray());
        }
    }
    public bool Send(ulong id, byte[] payload)
    {
        if (!Ready || id != Peer || payload == null || payload.Length > 230) return false;
        try { WriteFrame(Crew, payload); Trace("TX", payload, ++tx); return true; }
        catch (IOException e) { Record("Send failed: " + e.Message); Dispose(); return false; }
    }
    public void Poll(Action<ulong, byte[]> receive)
    {
        while (received.Count > 0)
        {
            byte[] packet = received.Dequeue();
            if (Ready) receive(Peer, packet);
        }
    }
    private void Trace(string direction, byte[] bytes, int index)
    {
        CrewPacket packet;
        if (!CrewPacket.TryRead(bytes, out packet)) throw new InvalidDataException("Malformed SharedCrew message.");
        bool holdingChanged = false;
        if (packet.Kind == MessageKind.Input)
        {
            bool sending = direction == "TX";
            holdingChanged = packet.Held != (sending ? lastTxHeld : lastRxHeld);
            if (sending) lastTxHeld = packet.Held; else lastRxHeld = packet.Held;
        }
        if (!holdingChanged && (packet.Kind == MessageKind.Input || packet.Kind == MessageKind.Status) &&
            index > 5 && index % 25 != 0) return;
        Record(direction + " " + packet.Kind + " seatSession=" + packet.Session + " aircraft=" + packet.AircraftId +
            " seq=" + packet.Sequence + (packet.Kind == MessageKind.Input ? " held=" + packet.Held + " aiming=" +
            packet.Aiming + " echoAgeMs=" + unchecked((uint)Environment.TickCount - packet.Stamp) : " weapon=" + packet.Weapon));
        if (packet.Kind == MessageKind.Leave) Record("Leave state: " + Summary());
    }
    private string Summary()
    {
        const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
        var link = (SeatLink)typeof(SharedCrewPlugin).GetField("link", fields).GetValue(mod);
        var craft = (Aircraft)typeof(SharedCrewPlugin).GetField("craft", fields).GetValue(mod);
        var occupied = (Pilot)typeof(SharedCrewPlugin).GetField("occupiedSeat", fields).GetValue(mod);
        return "role=" + link.Role + " peer=" + link.Peer + " plane=" + (plane ? plane.persistentID.Id : 0) +
            " remote=" + remoteAircraft + " assigned=" + (craft ? craft.persistentID.Id : 0) +
            " disabled=" + (craft && craft.disabled) + " ejected=" + (craft && craft.HasEjected()) +
            " seatMatch=" + (occupied && GameAircraft.Seat(craft) == occupied) +
            " operatorEligible=" + OperatorEligible(craft, OperatorEndpoint) + " expired=" + link.Expired(Time.realtimeSinceStartup) +
            " pose=" + (craft ? craft.transform.position.ToGlobalPosition().ToString() : "-") +
            " pilot0Dead=" + (craft && craft.pilots[0] && craft.pilots[0].dead);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        received.Clear();
        if (client != null) client.Close();
        if (listener != null) listener.Stop();
        if (log != null) Record("Closed, crew packets sent=" + tx + " received=" + rx);
    }
    private void OnDestroy() { Dispose(); }
}
