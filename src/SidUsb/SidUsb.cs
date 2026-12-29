// SPDX-License-Identifier: GPL-2.0-or-later
namespace SidPlayFp;

/// <summary>Stable device path and USB descriptor fields from a descriptor-only probe.</summary>
public readonly record struct SidUsbDevice(string Path, string Serial, string Product, ushort VendorId, ushort ProductId);

/// <summary>Supply an OS-specific USB bus while retaining the managed SID protocols.</summary>
public interface ISidUsbBus
{
    /// <summary>Return unique devices in physical bus / port order. Do not reset devices.</summary>
    IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId);
    /// <summary>Recheck identity and claim the given USB interfaces for exclusive use.</summary>
    ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces);
}

/// <summary>Blocking USB operations. Timeout zero means infinite. Report timeouts
/// with TimeoutException and failures or short writes with IOException. Buffers
/// must not be used after the call returns.</summary>
public interface ISidUsbConnection : IDisposable
{
    int MaxPacketSize(byte endpoint);
    void ControlOut(byte requestType, byte request, ushort value, ushort index, ReadOnlySpan<byte> data, int timeoutMs);
    void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs);
    int Read(byte endpoint, Span<byte> data, int timeoutMs);
    void ResetPipe(byte endpoint);
    /// <summary>Interrupt pending transfers from another thread during shutdown.</summary>
    void AbortPipe(byte endpoint);

    /// <summary>Claim a second interface on the same board. Dispose its connection independently.</summary>
    ISidUsbConnection OpenInterface(byte number) => throw new NotSupportedException("No additional USB interface.");
    /// <summary>Receive a control reply and return the actual byte count.</summary>
    int ControlIn(byte requestType, byte request, ushort value, ushort index, Span<byte> data, int timeoutMs) =>
        throw new NotSupportedException("No USB control IN support.");
    /// <summary>Submit an IN transfer immediately. Its buffer belongs to the USB stack until completion.</summary>
    ValueTask<int> ReadAsync(byte endpoint, Memory<byte> data, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("No asynchronous USB reads.");
}
