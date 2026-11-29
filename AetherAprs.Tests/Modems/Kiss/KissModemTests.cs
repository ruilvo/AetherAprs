// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using AetherAprs.Modems.Kiss;

using Xunit;

namespace AetherAprs.Tests.Modems.Kiss;

public class KissModemTests
{
    // ---------------------------------------------------------------
    // Constructor
    // ---------------------------------------------------------------

    [Fact]
    public void Constructor_NullStream_ThrowsArgumentNullException() => Assert.Throws<ArgumentNullException>(() => new KissModem(null!));

    [Fact]
    public void Constructor_NonReadableStream_ThrowsArgumentException()
    {
        using NonReadableStream stream = new();

        ArgumentException exception = Assert.Throws<ArgumentException>(() => new KissModem(stream));

        Assert.Contains("stream", exception.Message);
    }

    [Fact]
    public void Constructor_NonWritableStream_ThrowsArgumentException()
    {
        using NonWritableStream stream = new();

        ArgumentException exception = Assert.Throws<ArgumentException>(() => new KissModem(stream));

        Assert.Contains("stream", exception.Message);
    }

    // ---------------------------------------------------------------
    // SendAsync
    // ---------------------------------------------------------------

    [Fact]
    public async Task SendAsync_EmptyDataFrame_WritesEncodedFrame()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        KissFrame frame = new(0x00, []);
        await modem.SendAsync(frame, TestContext.Current.CancellationToken);

        // FEND + command(0x00) + FEND = 3 bytes
        byte[] written = stream.ToArray();
        Assert.Equal(3, written.Length);
        Assert.Equal(0xC0, written[0]);
        Assert.Equal(0x00, written[1]);
        Assert.Equal(0xC0, written[2]);
    }

    [Fact]
    public async Task SendAsync_DataFrameWithPayload_WritesEscapedFrame()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        KissFrame frame = new(0x00, [0x01, 0x02, 0x03]);
        await modem.SendAsync(frame, TestContext.Current.CancellationToken);

        // FEND + cmd + 3 bytes data + FEND = 6
        byte[] written = stream.ToArray();
        Assert.Equal(6, written.Length);
        Assert.Equal(0xC0, written[0]);
        Assert.Equal(0x00, written[1]);
        Assert.Equal(0x01, written[2]);
        Assert.Equal(0x02, written[3]);
        Assert.Equal(0x03, written[4]);
        Assert.Equal(0xC0, written[5]);
    }

    [Fact]
    public async Task SendAsync_DataWithFEND_FrameEscapesTheBytes()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        KissFrame frame = new(0x00, [0xC0]);
        await modem.SendAsync(frame, TestContext.Current.CancellationToken);

        // FEND + cmd + FESC(0xDB) + TFEND(0xDC) + FEND = 5
        byte[] written = stream.ToArray();
        Assert.Equal(5, written.Length);
        Assert.Equal(0xC0, written[0]);
        Assert.Equal(0x00, written[1]);
        Assert.Equal(0xDB, written[2]);
        Assert.Equal(0xDC, written[3]);
        Assert.Equal(0xC0, written[4]);
    }

    [Fact]
    public async Task SendAsync_DataWithFESC_FrameEscapesTheBytes()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        KissFrame frame = new(0x00, [0xDB]);
        await modem.SendAsync(frame, TestContext.Current.CancellationToken);

        // FEND + cmd + FESC(0xDB) + TFESC(0xDD) + FEND = 5
        byte[] written = stream.ToArray();
        Assert.Equal(5, written.Length);
        Assert.Equal(0xC0, written[0]);
        Assert.Equal(0x00, written[1]);
        Assert.Equal(0xDB, written[2]);
        Assert.Equal(0xDD, written[3]);
        Assert.Equal(0xC0, written[4]);
    }

    [Fact]
    public async Task SendAsync_TXDelayCommand_EncodesCommandByte()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        KissFrame frame = new((byte)KissCommandType.TXDelay, [0x05]);
        await modem.SendAsync(frame, TestContext.Current.CancellationToken);

        byte[] written = stream.ToArray();
        Assert.Equal(0x01, written[1]); // TXDelay = 0x01
        Assert.Equal(0x05, written[2]);
    }

    [Fact]
    public async Task SendAsync_PortInUpperBits_CommandBytePreservesPort()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        KissFrame frame = new(0x30, [0x01]); // port 3, DataFrame
        await modem.SendAsync(frame, TestContext.Current.CancellationToken);

        byte[] written = stream.ToArray();
        Assert.Equal(0x30, written[1]);
    }

    [Fact]
    public async Task SendAsync_FlushesStreamAfterWrite()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        KissFrame frame = new(0x00, [0x01]);
        await modem.SendAsync(frame, TestContext.Current.CancellationToken);

        // For MemoryStream, ToArray() should return all data after flush
        Assert.Equal(4, stream.Length); // FEND + cmd + 1 data byte + FEND
    }

    // ---------------------------------------------------------------
    // SendAsync - disposed
    // ---------------------------------------------------------------

    [Fact]
    public async Task SendAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        using MemoryStream stream = new();
        KissModem modem = new(stream);
        await modem.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => modem.SendAsync(new KissFrame(0x00, []), TestContext.Current.CancellationToken));
    }

    // ---------------------------------------------------------------
    // Start / Stop lifecycle
    // ---------------------------------------------------------------

    [Fact]
    public async Task Start_FirstCall_Succeeds()
    {
        await using MemoryStream stream = new().ConfigureAwait(false);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        modem.Start();

        // No exception is the assertion
    }

    [Fact]
    public async Task Start_DoubleCall_ThrowsInvalidOperationException()
    {
        await using MemoryStream stream = new().ConfigureAwait(false);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        modem.Start();

        Assert.Throws<InvalidOperationException>(() => modem.Start());
    }

    [Fact]
    public async Task StopAsync_WithoutStart_IsNoOp()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        // Should not throw
        await modem.StopAsync();
    }

    [Fact]
    public async Task StartThenStopAsync_CompletesCleanly()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        modem.Start();
        await modem.StopAsync();

        // Can start again after stop
        modem.Start();
        await modem.StopAsync();
    }

    [Fact]
    public async Task StartAfterStop_ReceivesNewFrames()
    {
        // Regression: a restart used to reuse the cancelled CTS, so the new
        // read loop exited immediately and no frames were ever received.
        using BlockingDuplexStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        modem.Start();
        await modem.StopAsync();

        TaskCompletionSource<KissFrame> tcs = new();
        modem.FrameReceived += (_, frame) => tcs.TrySetResult(frame);

        modem.Start();

        // FEND + cmd(0x00) + data(0x01) + FEND
        stream.Enqueue([0xC0, 0x00, 0x01, 0xC0]);

        KissFrame received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal([0x01], received.Data);
    }

    [Fact]
    public async Task StopAsync_Twice_IsNoOpSecondTime()
    {
        using MemoryStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        modem.Start();
        await modem.StopAsync();
        await modem.StopAsync();
    }

    // ---------------------------------------------------------------
    // FrameReceived
    // ---------------------------------------------------------------

    [Fact]
    public async Task FrameReceived_SingleDataFrame_ReceivesCorrectFrame()
    {
        // FEND + cmd(0x00) + data(0x01) + FEND
        using MemoryStream stream = new([0xC0, 0x00, 0x01, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<KissFrame> tcs = new();
        modem.FrameReceived += (_, frame) => tcs.TrySetResult(frame);

        modem.Start();

        KissFrame received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(0x00, received.Command);
        Assert.Equal([0x01], received.Data);
        Assert.Equal(KissCommandType.DataFrame, received.CommandType);
    }

    [Fact]
    public async Task FrameReceived_EmptyPayload_ReceivesFrameWithNoData()
    {
        using MemoryStream stream = new([0xC0, 0x00, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<KissFrame> tcs = new();
        modem.FrameReceived += (_, frame) => tcs.TrySetResult(frame);

        modem.Start();

        KissFrame received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(0x00, received.Command);
        Assert.Empty(received.Data);
    }

    [Fact]
    public async Task FrameReceived_FENDInPayload_ReceivesUnescapedData()
    {
        // FEND + cmd + FESC(0xDB) + TFEND(0xDC) + FEND
        using MemoryStream stream = new([0xC0, 0x00, 0xDB, 0xDC, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<KissFrame> tcs = new();
        modem.FrameReceived += (_, frame) => tcs.TrySetResult(frame);

        modem.Start();

        KissFrame received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        // The data byte 0xC0 should be restored from the escape sequence
        Assert.Equal([0xC0], received.Data);
    }

    [Fact]
    public async Task FrameReceived_FESCInPayload_ReceivesUnescapedData()
    {
        // FEND + cmd + FESC(0xDB) + TFESC(0xDD) + FEND
        using MemoryStream stream = new([0xC0, 0x00, 0xDB, 0xDD, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<KissFrame> tcs = new();
        modem.FrameReceived += (_, frame) => tcs.TrySetResult(frame);

        modem.Start();

        KissFrame received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        // The data byte 0xDB should be restored from the escape sequence
        Assert.Equal([0xDB], received.Data);
    }

    [Fact]
    public async Task FrameReceived_MultipleFramesInOneRead_ReceivesAll()
    {
        // Two frames: [FEND 0x00 0x01 FEND] [FEND 0x01 0x05 FEND]
        using MemoryStream stream = new([0xC0, 0x00, 0x01, 0xC0, 0xC0, 0x01, 0x05, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        List<KissFrame> receivedFrames = [];
        TaskCompletionSource<bool> tcs = new();
        int expectedCount = 2;

        modem.FrameReceived += (_, frame) =>
        {
            receivedFrames.Add(frame);
            if (receivedFrames.Count >= expectedCount)
            {
                tcs.TrySetResult(true);
            }
        };

        modem.Start();

        // Wait for the read loop to process all data
        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(2, receivedFrames.Count);
        Assert.Equal(0x00, receivedFrames[0].Command);
        Assert.Equal([0x01], receivedFrames[0].Data);
        Assert.Equal(0x01, receivedFrames[1].Command);
        Assert.Equal([0x05], receivedFrames[1].Data);
    }

    [Fact]
    public async Task FrameReceived_BackToBackFrames_NoSpuriousEmptyFrame()
    {
        // FEND + data(0x01) + FEND FEND + data(0x02) + FEND
        // The FEND-FEND boundary should not create an empty frame
        using MemoryStream stream = new([0xC0, 0x00, 0x01, 0xC0, 0xC0, 0x00, 0x02, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        List<KissFrame> receivedFrames = [];
        TaskCompletionSource<bool> tcs = new();
        int expectedCount = 2;

        modem.FrameReceived += (_, frame) =>
        {
            receivedFrames.Add(frame);
            if (receivedFrames.Count >= expectedCount)
            {
                tcs.TrySetResult(true);
            }
        };

        modem.Start();

        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(2, receivedFrames.Count);
        Assert.Equal([0x01], receivedFrames[0].Data);
        Assert.Equal([0x02], receivedFrames[1].Data);
    }

    [Fact]
    public async Task FrameReceived_NonZeroPort_ExtractsPort()
    {
        // Command = 0x31 → port 3 (upper nibble), TXDelay (lower nibble)
        using MemoryStream stream = new([0xC0, 0x31, 0x05, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<KissFrame> tcs = new();
        modem.FrameReceived += (_, frame) => tcs.TrySetResult(frame);

        modem.Start();

        KissFrame received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(KissCommandType.TXDelay, received.CommandType);
        Assert.Equal(3, received.Port);
    }

    [Fact]
    public async Task FrameReceived_ReturnCommand_ReceivesCommand()
    {
        // Return (0xFF) uses all 8 bits. The lower 4 bits extract 0x0F = 15,
        // and port extracts upper nibble = 15.
        await using MemoryStream stream = new([0xC0, 0xFF, 0xC0]).ConfigureAwait(false);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<KissFrame> tcs = new();
        modem.FrameReceived += (_, frame) => tcs.TrySetResult(frame);

        modem.Start();

        KissFrame received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(KissCommandType.Return, received.CommandType);
        Assert.Equal(15, received.Port);
    }

    [Fact]
    public async Task FrameReceived_ConsecutiveFENDWithoutPayload_SkipsEmptyFrame()
    {
        // Two FENDs with nothing between them should not generate a frame
        using MemoryStream stream = new([0xC0, 0xC0, 0xC0, 0x00, 0x01, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        List<KissFrame> receivedFrames = [];
        TaskCompletionSource<bool> tcs = new();

        modem.FrameReceived += (_, frame) =>
        {
            receivedFrames.Add(frame);
            // Signal completion when we get the expected frame
            if (frame.Command == 0x00 && frame.Data.SequenceEqual(new byte[] { 0x01 }))
            {
                tcs.TrySetResult(true);
            }
        };

        modem.Start();

        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        // Only one frame should be received (with cmd=0x00, data=[0x01])
        KissFrame item = Assert.Single(receivedFrames);
        Assert.Equal(0x00, item.Command);
    }

    // ---------------------------------------------------------------
    // ReceiveError
    // ---------------------------------------------------------------

    [Fact]
    public async Task ReceiveError_InvalidEscapeSequence_FiresErrorEvent()
    {
        // FEND + cmd + FESC(0xDB) + 0x42(invalid) + FEND
        using MemoryStream stream = new([0xC0, 0x00, 0xDB, 0x42, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<Exception> tcs = new();
        modem.ReceiveError += (_, ex) => tcs.TrySetResult(ex);

        modem.Start();

        Exception error = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.IsType<ArgumentException>(error);
        Assert.Contains("Invalid escape sequence", error.Message);
    }

    [Fact]
    public async Task ReceiveError_IncompleteEscapeSequence_FiresErrorEvent()
    {
        // FEND + cmd + FESC(0xDB) + FEND (incomplete escape at end)
        using MemoryStream stream = new([0xC0, 0x00, 0xDB, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<Exception> tcs = new();
        modem.ReceiveError += (_, ex) => tcs.TrySetResult(ex);

        modem.Start();

        Exception error = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.IsType<ArgumentException>(error);
        Assert.Contains("Incomplete escape sequence", error.Message);
    }

    [Fact]
    public async Task ReceiveError_ReadError_FiresErrorEvent()
    {
        using FailingStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<Exception> tcs = new();
        modem.ReceiveError += (_, ex) => tcs.TrySetResult(ex);

        modem.Start();

        Exception error = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.IsType<IOException>(error);
        Assert.Contains("simulated", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReceiveError_RemoteStreamClosure_FiresErrorEvent()
    {
        using RemoteClosedStream stream = new();
        await using KissModem modem = new(stream).ConfigureAwait(false);

        TaskCompletionSource<Exception> tcs = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        modem.ReceiveError += (_, ex) => tcs.TrySetResult(ex);

        modem.Start();

        Exception error = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.IsType<IOException>(error);
        Assert.Contains("remote", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------
    // ReceiveError - FrameReceived not fired for corrupt frames
    // ---------------------------------------------------------------

    [Fact]
    public async Task InvalidEscapeSequence_FrameReceivedNotFired()
    {
        using MemoryStream stream = new([0xC0, 0x00, 0xDB, 0x42, 0xC0]);
        await using KissModem modem = new(stream).ConfigureAwait(false);

        bool frameReceived = false;
        modem.FrameReceived += (_, _) => frameReceived = true;

        TaskCompletionSource<Exception> errorTcs = new();
        modem.ReceiveError += (_, ex) => errorTcs.TrySetResult(ex);

        modem.Start();

        await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.False(frameReceived);
    }

    private sealed class RemoteClosedStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    // ---------------------------------------------------------------
    // DisposeAsync
    // ---------------------------------------------------------------

    [Fact]
    public async Task DisposeAsync_StopsReadLoop()
    {
        using MemoryStream stream = new();
        KissModem modem = new(stream);

        modem.Start();
        await modem.DisposeAsync();

        // After dispose, the read task should complete
        Assert.True(true); // No hang = success
    }

    [Fact]
    public async Task DisposeAsync_Idempotent_CanBeCalledMultipleTimes()
    {
        using MemoryStream stream = new();
        KissModem modem = new(stream);

        await modem.DisposeAsync();
        await modem.DisposeAsync(); // Should not throw

        Assert.True(true);
    }

    // ---------------------------------------------------------------
    // Blocking RFCOMM teardown
    // ---------------------------------------------------------------

    [Fact]
    public async Task StopAsync_WithABlockingNonCancellableRead_ClosesTheStreamBeforeWaiting()
    {
        BlockingRfcommStream stream = new();
        KissModem modem = new(stream);
        modem.Start();
        await stream.WaitForReadAsync(TestContext.Current.CancellationToken);

        Stopwatch stopwatch = Stopwatch.StartNew();
        await modem.StopAsync();
        stopwatch.Stop();

        // "read" then "dispose" then "unwound" is the property: the close is what
        // releases the read, so it must happen before the loop is awaited.
        Assert.Equal(["read", "dispose", "unwound"], stream.Events);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(1),
            $"Stop waited {stopwatch.Elapsed} on a read that only the close could release.");
    }

    [Fact]
    public async Task DisposeAsync_WithABlockingNonCancellableRead_ClosesTheStreamBeforeWaiting()
    {
        BlockingRfcommStream stream = new();
        KissModem modem = new(stream);
        modem.Start();
        await stream.WaitForReadAsync(TestContext.Current.CancellationToken);

        await modem.DisposeAsync();

        Assert.Equal(["read", "dispose", "unwound"], stream.Events);
    }

    [Fact]
    public async Task StopAsync_WhenTheNativeReadNeverUnwinds_StopsAfterTheBoundedWait()
    {
        BlockingRfcommStream stream = new(unwindsOnClose: false);
        KissModem modem = new(stream);
        modem.Start();
        await stream.WaitForReadAsync(TestContext.Current.CancellationToken);

        Stopwatch stopwatch = Stopwatch.StartNew();
        await modem.StopAsync();
        stopwatch.Stop();

        Assert.Contains("dispose", stream.Events);
        Assert.DoesNotContain("unwound", stream.Events);

        // The shutdown wait is bounded, so a wedged native read cannot hang stop.
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(15));
    }

    // ---------------------------------------------------------------
    // Helper stream types
    // ---------------------------------------------------------------

    private sealed class NonReadableStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    private sealed class NonWritableStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("Simulated read failure.");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    /// <summary>
    /// Duplex stream whose reads block until data is enqueued, so receive-loop
    /// lifecycles can be tested without timing races.
    /// </summary>
    private sealed class BlockingDuplexStream : Stream
    {
        private readonly Queue<byte[]> _pending = [];
        private readonly SemaphoreSlim _dataAvailable = new(0, int.MaxValue);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Enqueue(byte[] data)
        {
            lock (_pending)
            {
                _pending.Enqueue(data);
            }

            _dataAvailable.Release();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _dataAvailable.WaitAsync(cancellationToken).ConfigureAwait(false);

            byte[] chunk;
            lock (_pending)
            {
                chunk = _pending.Dequeue();
            }

            int toCopy = Math.Min(buffer.Length, chunk.Length);
            chunk.AsSpan(0, toCopy).CopyTo(buffer.Span);
            if (toCopy < chunk.Length)
            {
                // Re-queue the remainder for the next read.
                lock (_pending)
                {
                    _pending.Enqueue(chunk[toCopy..]);
                }

                _dataAvailable.Release();
            }

            return toCopy;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Memory<byte> memory = new(buffer, offset, count);
            return ReadAsync(memory).AsTask().GetAwaiter().GetResult();
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }
}
