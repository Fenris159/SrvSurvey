using System.IO.MemoryMappedFiles;
using System.Numerics;
using SrvSurvey.Desktop.Input;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Owns the single-writer frame mailbox; the game writes health into a separate header region.</summary>
public sealed class OpenXrFrameBridge : IDisposable
{
    private readonly MemoryMappedFile mapping;
    private readonly MemoryMappedViewAccessor view;
    private readonly FileStream writerLease;
    private readonly OpenXrInputBridge input;
    private readonly Func<long> clock;
    private uint sequence;

    public OpenXrFrameBridge(string path, Func<long>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        FileStream lease = new(
            Path.ChangeExtension(path, "writer"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None
        );
        try
        {
            using var file = new FileStream(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete
            );
            if (file.Length != OpenXrFramePacket.Capacity)
            {
                file.SetLength(OpenXrFramePacket.Capacity);
            }
            mapping = MemoryMappedFile.CreateFromFile(
                file,
                null,
                OpenXrFramePacket.Capacity,
                MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None,
                leaveOpen: true
            );
            view = mapping.CreateViewAccessor();
            writerLease = lease;
            input = new OpenXrInputBridge(path + OpenXrInputBridge.FileSuffix, this.clock);
            sequence = view.ReadUInt32(8) & ~1u;
            Stop();
        }
        catch
        {
            input?.Dispose();
            view?.Dispose();
            mapping?.Dispose();
            lease.Dispose();
            throw;
        }
    }

    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SrvSurvey",
            "OpenXR",
            "frames.bin"
        );

    public OpenXrLayerState ReadState()
    {
        long heartbeat = view.ReadInt64(32);
        long age = clock() - heartbeat;
        return heartbeat > 0 && age is >= 0 and <= 3000
            ? (OpenXrLayerState)view.ReadUInt32(40)
            : OpenXrLayerState.Waiting;
    }

    public int LastError => view.ReadInt32(52);

    /// <summary>Returns the remaining composition layers reported by the native VDXR layer above the game's layers, or null for older layers.</summary>
    public int? AvailableOverlayLayers
    {
        get
        {
            if (ReadState() != OpenXrLayerState.Ready)
            {
                return null;
            }

            uint encoded = view.ReadUInt32(44);
            return encoded == 0 ? null : Math.Clamp((int)(encoded - 1u), 0, OpenXrFramePacket.MaximumOverlays + 1);
        }
    }

    /// <summary>Reads a fresh pose in the current overlay-origin coordinates, rejecting partial native writes.</summary>
    public bool TryReadHeadPose(uint originRevision, out VrOverlayHeadPose? pose)
    {
        pose = null;
        view.Write(96, clock());
        uint before = view.ReadUInt32(60);
        Thread.MemoryBarrier();
        long timestamp = view.ReadInt64(64);
        uint revision = view.ReadUInt32(72);
        var position = new Vector3(view.ReadSingle(76), view.ReadSingle(80), view.ReadSingle(84));
        float yaw = view.ReadSingle(88);
        Thread.MemoryBarrier();
        long age = clock() - timestamp;
        if (
            (before & 1) != 0
            || before != view.ReadUInt32(60)
            || timestamp <= 0
            || age is < 0 or > 1000
            || revision != originRevision
            || ReadState() != OpenXrLayerState.Ready
            || !float.IsFinite(position.X)
            || !float.IsFinite(position.Y)
            || !float.IsFinite(position.Z)
            || !float.IsFinite(yaw)
        )
        {
            return false;
        }
        pose = new VrOverlayHeadPose(position, yaw);
        return true;
    }

    public bool IsInputReady => input.IsReady;

    public int InputError => input.LastError;

    public bool IsFrameDrivenInput => input.IsFrameDriven;

    public void SetEdvrControllerInput(bool enabled) => input.SetEdvrControllerInput(enabled);

    public void SetInteractionEnabled(bool enabled) => input.SetEnabled(enabled);

    public IReadOnlyList<OpenXrPointerEvent> ReadPointerEvents() => input.ReadEvents();

    public void SetVrShortcutsEnabled(bool enabled) => input.SetVrShortcutsEnabled(enabled);

    public IReadOnlyList<VrControllerButtonEvent> ReadVrButtonEvents() => input.ReadVrButtonEvents();

    public void Publish(byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Length is < OpenXrFramePacket.HeaderBytes or > OpenXrFramePacket.Capacity)
        {
            throw new InvalidDataException("The OpenXR mailbox packet size is invalid.");
        }

        input.Refresh();
        view.Write(8, ++sequence);
        Thread.MemoryBarrier();
        view.WriteArray(0, packet, 0, 8);
        view.Write(12, packet.Length);
        view.Write(16, clock());
        view.WriteArray(24, packet, 24, 8);
        view.WriteArray(
            OpenXrFramePacket.HeaderBytes,
            packet,
            OpenXrFramePacket.HeaderBytes,
            packet.Length - OpenXrFramePacket.HeaderBytes
        );
        Thread.MemoryBarrier();
        view.Write(8, ++sequence);
    }

    public void Stop()
    {
        input.Stop();
        view.Write(8, ++sequence);
        Thread.MemoryBarrier();
        view.Write(0, 0u);
        view.Write(16, 0L);
        view.Write(32, 0L);
        view.Write(44, 0u);
        view.Write(64, 0L);
        view.Write(96, 0L);
        Thread.MemoryBarrier();
        view.Write(8, ++sequence);
        view.Flush();
    }

    public void Dispose()
    {
        Stop();
        input.Dispose();
        view.Dispose();
        mapping.Dispose();
        writerLease.Dispose();
    }
}

public enum OpenXrLayerState : uint
{
    Waiting,
    Ready,
    UnsupportedGraphics,
    WrongRuntime,
    Error,
}
