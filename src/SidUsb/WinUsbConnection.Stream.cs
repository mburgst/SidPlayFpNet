// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static SidPlayFp.WinUsbNative;

namespace SidPlayFp;

internal sealed unsafe partial class WinUsbConnection
{
    private readonly bool shared;
    internal Func<byte, ISidUsbConnection?>? OpenSibling { get; set; }

    public ISidUsbConnection OpenInterface(byte number)
    {
        ObjectDisposedException.ThrowIf(closed != 0, this);
        if (shared || interfaces.ContainsKey(number)) throw new IOException("USB interface already claimed.");
        // Composite Windows devices often expose the stream as a separate
        // WinUSB function. A device bound as a whole uses associated interfaces.
        if (OpenSibling?.Invoke(number) is { } sibling) return sibling;
        return new WinUsbConnection(this, number);
    }

    private WinUsbConnection(WinUsbConnection parent, byte number)
    {
        shared = true;
        file = parent.file;
        control = parent.control;
        bool fileRef = false, firstRef = false;
        try
        {
            file.DangerousAddRef(ref fileRef);
            control.Owner.DangerousAddRef(ref firstRef);
            // Bound handles are consecutive from the default interface.
            for (int i = parent.handles.Count - 1; i < byte.MaxValue; i++)
            {
                Check(WinUsb_GetAssociatedInterface(control.Owner, (byte)i, out var h), "claim additional USB interface");
                handles.Add(h);
                Check(WinUsb_QueryInterfaceSettings(h, 0, out var info), "inspect additional USB interface");
                if (info.Number == number)
                {
                    Bind([number], handles.Count - 1);
                    return;
                }
            }
            throw new IOException("USB interface unavailable.");
        }
        catch
        {
            for (int i = handles.Count - 1; i >= 0; --i) handles[i].Dispose();
            if (firstRef) control.Owner.DangerousRelease();
            if (fileRef) file.DangerousRelease();
            throw;
        }
    }

    public int ControlIn(byte requestType, byte request, ushort value, ushort index, Span<byte> data, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(closed != 0, this);
        if ((requestType & 0x80) == 0) throw new ArgumentOutOfRangeException(nameof(requestType));
        var setup = new Setup { Type = requestType, Request = request, Value = value, Index = index,
            Length = checked((ushort)data.Length) };
        var recipient = Recipient(requestType, index);
        control.SetTimeout(0, timeoutMs);
        fixed (byte* ptr = data)
        {
            Check(WinUsb_ControlTransfer(recipient, setup, ptr, setup.Length, out uint n, 0), "read USB control response");
            return n <= data.Length ? (int)n : throw new IOException("Oversized USB control reply.");
        }
    }

    public ValueTask<int> ReadAsync(byte endpoint, Memory<byte> data, CancellationToken cancellationToken = default)
    {
        if ((endpoint & 0x80) == 0) throw new ArgumentOutOfRangeException(nameof(endpoint));
        cancellationToken.ThrowIfCancellationRequested();
        var pipe = PipeAt(endpoint);
        pipe.SetTimeout(endpoint, 0);
        var transfer = new InTransfer(file, control.Owner, pipe.Owner);
        return transfer.Submit(endpoint, data, cancellationToken);
    }

    // One OVERLAPPED and manual-reset event per in-flight read. CancelIoEx only
    // requests cancellation. Buffers/handles must live until actual completion.
    private sealed class InTransfer(SafeFileHandle file, WinUsbHandle first, WinUsbHandle pipe)
    {
        private readonly EventWaitHandle ready = new(false, EventResetMode.ManualReset);
        private readonly TaskCompletionSource<int> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private MemoryHandle pin;
        private CancellationTokenRegistration registration;
        private bool fileRef, firstRef, pipeRef;
        private OverlappedIo* state;
        private int size;

        internal ValueTask<int> Submit(byte endpoint, Memory<byte> data, CancellationToken token)
        {
            bool pending = false;
            try
            {
                size = data.Length;
                file.DangerousAddRef(ref fileRef);
                first.DangerousAddRef(ref firstRef);
                pipe.DangerousAddRef(ref pipeRef);
                pin = data.Pin();
                state = (OverlappedIo*)NativeMemory.AllocZeroed((nuint)sizeof(OverlappedIo));
                state->Event = ready.SafeWaitHandle.DangerousGetHandle();
                if (WinUsb_ReadPipe(pipe, endpoint, (byte*)pin.Pointer, (uint)size, out uint n, (nint)state) != 0)
                {
                    if (n > size) throw new IOException("Oversized asynchronous USB read.");
                    Release();
                    return ValueTask.FromResult((int)n);
                }
                int error = Marshal.GetLastPInvokeError();
                if (error != 997) throw Failure("submit USB read", error);
                pending = true;
                registration = token.UnsafeRegister(static owner => ((InTransfer)owner!).Cancel(), this);
                ThreadPool.UnsafeRegisterWaitForSingleObject(ready, static (owner, _) =>
                    ((InTransfer)owner!).Complete(), this, Timeout.Infinite, true);
                return new ValueTask<int>(result.Task);
            }
            catch
            {
                if (pending)
                {
                    Cancel();
                    ready.WaitOne();
                }
                Release();
                throw;
            }
        }

        private void Cancel() => CancelIoEx(file.DangerousGetHandle(), (nint)state);

        private void Complete()
        {
            int ok = WinUsb_GetOverlappedResult(first.DangerousGetHandle(), (nint)state, out uint count, 0);
            int error = Marshal.GetLastPInvokeError();
            Release();
            if (ok == 0 && error == 995) result.TrySetCanceled();
            else if (ok == 0) result.TrySetException(Failure("complete USB read", error));
            else if (count > size) result.TrySetException(new IOException("Oversized asynchronous USB read."));
            else result.TrySetResult((int)count);
        }

        private void Release()
        {
            registration.Dispose();
            NativeMemory.Free(state);
            pin.Dispose();
            ready.Dispose();
            if (pipeRef) pipe.DangerousRelease();
            if (firstRef) first.DangerousRelease();
            if (fileRef) file.DangerousRelease();
        }
    }
}
