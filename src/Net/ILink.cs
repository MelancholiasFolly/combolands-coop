using System;

namespace CombolandsCoop.Net
{
    // A connection between exactly two players.
    public interface ILink : IDisposable
    {
        bool IsActive { get; }
        bool IsHost { get; }
        bool HasPartner { get; }
        event Action<byte[]> Received;
        // Raised on the guest once it can talk to the host.
        event Action JoinedHost;
        // Raised on the host when messages may have been lost, once the guest might be reachable again.
        event Action Interrupted;
        bool Send(byte[] data);
        void Poll();
        void Leave();
    }
}