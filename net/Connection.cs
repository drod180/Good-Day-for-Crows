using System.Net.Sockets;

namespace Crows.Net;

/// <summary>Message types on the wire. Each message is a 4-byte length, a type byte and a payload.</summary>
public enum Wire : byte
{
    /// <summary>Client to host: protocol version, data hash, name.</summary>
    Hello = 1,
    /// <summary>Host to client: your slot and everyone in the lobby.</summary>
    Lobby,
    /// <summary>Host to client: you cannot join, and why.</summary>
    Refuse,
    /// <summary>Host to client: the match begins. Seed, players, names, teams, your player number.</summary>
    Start,
    /// <summary>Host to client: the next command of the match, in order.</summary>
    Stream,
    /// <summary>Client to host: a command this player wants to issue.</summary>
    Request,
    /// <summary>Client to host: my state hash after a given number of commands.</summary>
    Hash,
    /// <summary>Host to client: somebody's hash did not match.</summary>
    Desync,
    /// <summary>Host to client: seconds left in this phase, or 0 for no limit.</summary>
    Timer,
    /// <summary>Host to client: a line to show the player.</summary>
    Notice,
    /// <summary>Host to client: a seat changed hands between a person and a bot.</summary>
    Seat,
}

public static class Protocol
{
    public const int Version = 1;
    public const int DefaultPort = 27015;
    public const int MaxMessage = 1 << 20;
}

/// <summary>
/// One TCP connection carrying framed messages. Nothing here blocks on reading: the owner
/// polls it from its own loop, so no threads are involved.
/// </summary>
public sealed class Connection : IDisposable
{
    private readonly Socket _socket;
    private byte[] _buffer = new byte[16 * 1024];
    private int _filled;

    public bool Closed { get; private set; }

    public Connection(Socket socket)
    {
        _socket = socket;
        _socket.NoDelay = true;
        _socket.SendTimeout = 3000;
    }

    /// <summary>Takes the next whole message, if one has arrived.</summary>
    public bool TryRead(out Wire type, out byte[] payload)
    {
        type = 0;
        payload = Array.Empty<byte>();
        Fill();
        if (_filled < 5) return false;

        int length = BitConverter.ToInt32(_buffer, 0);
        if (length < 0 || length > Protocol.MaxMessage)
        {
            Close();
            return false;
        }
        if (_filled < 5 + length) return false;

        type = (Wire)_buffer[4];
        payload = _buffer.AsSpan(5, length).ToArray();
        int used = 5 + length;
        Buffer.BlockCopy(_buffer, used, _buffer, 0, _filled - used);
        _filled -= used;
        return true;
    }

    public void Send(Wire type, byte[] payload)
    {
        if (Closed) return;
        var frame = new byte[5 + payload.Length];
        BitConverter.TryWriteBytes(frame.AsSpan(0, 4), payload.Length);
        frame[4] = (byte)type;
        payload.CopyTo(frame, 5);
        try
        {
            int sent = 0;
            while (sent < frame.Length) sent += _socket.Send(frame, sent, frame.Length - sent, SocketFlags.None);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            Close();
        }
    }

    public void Send(Wire type, Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) write(writer);
        Send(type, stream.ToArray());
    }

    private void Fill()
    {
        if (Closed) return;
        try
        {
            // Readable with nothing to read means the other side has gone.
            if (_socket.Poll(0, SelectMode.SelectRead) && _socket.Available == 0)
            {
                Close();
                return;
            }
            while (_socket.Available > 0)
            {
                if (_filled == _buffer.Length) Array.Resize(ref _buffer, _buffer.Length * 2);
                int read = _socket.Receive(_buffer, _filled, _buffer.Length - _filled, SocketFlags.None);
                if (read == 0)
                {
                    Close();
                    return;
                }
                _filled += read;
                if (_filled > Protocol.MaxMessage + 5) break;
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            Close();
        }
    }

    public void Close()
    {
        if (Closed) return;
        Closed = true;
        try { _socket.Close(); } catch (SocketException) { }
    }

    public void Dispose() => Close();
}
