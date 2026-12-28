using System.IO.MemoryMappedFiles;

namespace SrvSurvey.Desktop.Platform;

internal readonly record struct NhoeEvent(long UnixMs, ulong ObjectId, uint EventId, ushort SemanticId)
{
    internal const uint FullyTunedReticuleAppear = 4025397154;
    internal const uint FirstFootfallIdent = 1146059115;
    internal const ushort RigSpawned = 0x103;
    internal const ushort RigUnpacked = 0x105;
    internal const ushort RigPacked = 0x107;
}

internal sealed class NhoeEventReader : IDisposable
{
    private const uint Playing = 1;
    private const uint InsidePlayer = 4;
    private const uint DockedInShip = 8;
    private const uint LocalVerified = 0x20;
    private const uint Duplicate = 0x40;
    private const int Capacity = 256;
    private const int BlockSize = 64;
    private const int FileSize = BlockSize * (Capacity + 1);
    private MemoryMappedViewAccessor? view;
    private long sequence;
    private long retryAt;
    private readonly List<NhoeEvent> events = [];

    internal ulong Session { get; private set; }

    internal IReadOnlyList<NhoeEvent> Read(string path, long now)
    {
        events.Clear();
        if (now < retryAt)
        {
            return events;
        }
        try
        {
            view ??= Open(path);
            if (view is not null && IsLive(view, now))
            {
                ReadPublished(view, now);
                return events;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Discard a partial read and reconnect on the next retry.
        }
        Reset();
        retryAt = now + 1000;
        return [];
    }

    private static MemoryMappedViewAccessor? Open(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length != FileSize)
        {
            return null;
        }
        using var map = MemoryMappedFile.CreateFromFile(
            file,
            null,
            0,
            MemoryMappedFileAccess.Read,
            HandleInheritability.None,
            true
        );
        return map.CreateViewAccessor(0, FileSize, MemoryMappedFileAccess.Read);
    }

    private static bool IsLive(MemoryMappedViewAccessor buffer, long now) =>
        buffer.ReadUInt32(0) == 0x56454445
        && buffer.ReadUInt32(4) == 1
        && buffer.ReadUInt32(8) == BlockSize
        && buffer.ReadUInt32(12) == BlockSize
        && buffer.ReadUInt32(16) == Capacity
        && (buffer.ReadUInt32(48) & 1) != 0
        && now - buffer.ReadInt64(40) is >= -1000 and <= 3000
        && buffer.ReadUInt64(24) != 0;

    private void ReadPublished(MemoryMappedViewAccessor buffer, long now)
    {
        ulong session = buffer.ReadUInt64(24);
        long latest = buffer.ReadInt64(32);
        if (session != Session || latest < sequence)
        {
            Session = session;
            sequence = latest;
            return;
        }
        sequence = Math.Max(sequence, latest - Capacity);
        while (sequence < latest && TryReadSlot(buffer, sequence + 1, now))
        {
            sequence++;
        }
        if (buffer.ReadUInt64(24) != session || (buffer.ReadUInt32(48) & 1) == 0)
        {
            events.Clear();
            Session = 0;
        }
    }

    private bool TryReadSlot(MemoryMappedViewAccessor buffer, long next, long now)
    {
        long offset = BlockSize + ((next - 1) & (Capacity - 1)) * BlockSize;
        ulong version = buffer.ReadUInt64(offset);
        Thread.MemoryBarrier();
        if ((version & 1) != 0 || buffer.ReadInt64(offset + 8) != next)
        {
            return false;
        }
        var item = new NhoeEvent(
            buffer.ReadInt64(offset + 24),
            buffer.ReadUInt64(offset + 32),
            buffer.ReadUInt32(offset + 40),
            buffer.ReadUInt16(offset + 46)
        );
        ushort kind = buffer.ReadUInt16(offset + 44);
        uint flags = buffer.ReadUInt32(offset + 48);
        Thread.MemoryBarrier();
        if (buffer.ReadUInt64(offset) != version)
        {
            return false;
        }
        if (
            kind == 1
            && (flags & (Playing | DockedInShip | Duplicate)) == Playing
            && now - item.UnixMs is >= -250 and <= 3000
            && (
                item.EventId is NhoeEvent.FullyTunedReticuleAppear or NhoeEvent.FirstFootfallIdent
                || (flags & LocalVerified) != 0
                    && (
                        item.SemanticId is NhoeEvent.RigUnpacked or NhoeEvent.RigPacked
                        // The Rhino's own cockpit also posts Spawned when a retrieved rig is back on board.
                        || item.SemanticId == NhoeEvent.RigSpawned && (flags & InsidePlayer) == 0
                    )
            )
        )
        {
            events.Add(item);
        }
        return true;
    }

    internal void Reset()
    {
        view?.Dispose();
        view = null;
        Session = 0;
        retryAt = 0;
    }

    public void Dispose() => Reset();
}
