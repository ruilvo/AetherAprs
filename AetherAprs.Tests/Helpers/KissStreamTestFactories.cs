// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Configuration;
using AetherAprs.Transports.Kiss;

namespace AetherAprs.Tests.Helpers;

/// <summary>
/// Test factory that serves a scripted buffer (simulating RX) or records writes (simulating TX).
/// Used by port and seam tests to bypass actual KISS connections.
/// </summary>
public sealed class ScriptedKissStreamFactory(
    KissSettings? scriptedPortSettings,
    byte[]? firstPortBuffer,
    TaskCompletionSource<byte[]>? targetWriteTcs = null) : IKissStreamFactory
{
    public IReadOnlyCollection<Type> SupportedTransports { get; } =
        [typeof(TcpKissTransportSettings)];

    public Task<Stream> OpenAsync(KissSettings settings, CancellationToken cancellationToken = default)
    {
        // Ports publish copied configuration, so identity cannot be used to
        // tell the scripted receive port from a plain transmit port.
        if (scriptedPortSettings is not null &&
            firstPortBuffer is not null &&
            settings.Transport is TcpKissTransportSettings tcp &&
            scriptedPortSettings.Transport is TcpKissTransportSettings scriptedTcp &&
            tcp.Port == scriptedTcp.Port)
        {
            return Task.FromResult<Stream>(new ScriptedReadStream(firstPortBuffer));
        }

        return Task.FromResult<Stream>(new RecordingWriteStream(targetWriteTcs));
    }
}

/// <summary>A read-only stream serving a fixed buffer that blocks at EOF.</summary>
public sealed class ScriptedReadStream(byte[] buffer) : Stream
{
    private int _position;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => buffer.Length;
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) => ReadCore(buffer.AsSpan(offset, count));

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        int read = ReadCore(buffer.Span);
        while (read == 0 && !cancellationToken.IsCancellationRequested)
        {
            // Hold the read loop open (never-EOF) until cancellation.
            try
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }

            read = ReadCore(buffer.Span);
        }

        return read;
    }

    private int ReadCore(Span<byte> destination)
    {
        int remaining = buffer.Length - _position;
        if (remaining <= 0)
        {
            return 0;
        }

        int count = Math.Min(remaining, destination.Length);
        buffer.AsSpan(_position, count).CopyTo(destination);
        _position += count;
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count)
    {
        // The KISS modem requires a writable stream (TX side unused here).
    }
}

/// <summary>A write-capturing stream whose reads block until cancellation.</summary>
public sealed class RecordingWriteStream(TaskCompletionSource<byte[]>? writeTcs = null) : Stream
{
    private readonly MemoryStream _written = new();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _written.Length;
    public override long Position { get => _written.Position; set => throw new NotSupportedException(); }
    public override void Flush() { }

    public override void Write(byte[] buffer, int offset, int count)
    {
        _written.Write(buffer, offset, count);
        writeTcs?.TrySetResult(_written.ToArray());
    }

    public override int Read(byte[] buffer, int offset, int count) => 0;

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }

        return 0;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
