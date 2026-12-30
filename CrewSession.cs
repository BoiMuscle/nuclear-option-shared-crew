using System;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("DualBridge")]

namespace SharedCrew
{
    // The seat handshake uses the match roster and its aircraft identifiers.
    // Gameplay always uses CrewTransport. The isolated two-process test provides
    // an offline match with its own roster and an explicitly paired aircraft.
    internal interface ICrewSession : IDisposable
    {
        ulong LocalId { get; }
        ulong LobbyId { get; }
        bool IsMember(ulong id);
        string DisplayName(ulong id);
        ulong PilotId(Aircraft aircraft);
        uint AircraftId(Aircraft aircraft);
        bool OperatorEligible(Aircraft aircraft, ulong id);
        bool Send(ulong id, byte[] payload);
        void Poll(Action<ulong, byte[]> receive);
    }
}
