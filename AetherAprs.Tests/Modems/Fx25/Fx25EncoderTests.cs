// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

using AetherAprs.Configuration;
using AetherAprs.Data;
using AetherAprs.Data.Entities;
using AetherAprs.Data.Mappers;
using AetherAprs.Modems.Afsk;
using AetherAprs.Modems.Fx25;
using AetherAprs.Tests.Helpers;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace AetherAprs.Tests.Modems.Fx25;

/// <summary>
/// The M3 transmit acceptance (ADR-0014): with FX.25 off, the bits the modulator is handed
/// are identical to plain AX.25 for the same packet, and with it on they carry the
/// correlation tag for the chosen block size. A default that changed what goes on the air
/// would not be a default, so the first case is the one that matters most.
/// </summary>
public class Fx25EncoderTests
{
    /// <summary>A frame long enough to exercise bit stuffing but short enough for every block.</summary>
    private const int InformationLength = 48;

    [Fact]
    public void TransmitOff_ProducesTheSameBitsAsWithoutFx25()
    {
        byte[] frame = CreateFrame(InformationLength);

        // The "without FX.25" side is the M2 call the modem made before the setting
        // existed, written out here so the comparison is against plain HDLC and not
        // against the same helper the modem uses.
        byte[] preFx25Bits = HdlcFramer.Encode(frame);
        byte[] offBits = AfskModem.BuildTransmitBits(frame, new Fx25Settings { TransmitEnabled = false });
        byte[] absentBits = AfskModem.BuildTransmitBits(frame, fx25: null);

        Assert.Equal(preFx25Bits, offBits);
        Assert.Equal(preFx25Bits, absentBits);

        // Both off shapes are the plain frame, so the bit count is the framed length and
        // no tag or parity slipped in: the acceptance criterion is equality, not a length
        // check on a differently-shaped stream.
        Assert.Equal(HdlcFramer.Encode(frame).Length, offBits.Length);
    }

    [Fact]
    public void TransmitOn_WrapsWithTheTagForTheChosenBlockSize()
    {
        byte[] frame = CreateFrame(InformationLength);
        Fx25BlockSize blockSize = Fx25Encoder.TransmitBlockSize;
        Fx25CorrelationTag tag = Fx25CorrelationTag.For(blockSize);

        byte[] wrapped = Fx25Encoder.Wrap(frame, blockSize);

        Assert.True(tag.Matches(wrapped), "The wrapped block must start with its correlation tag.");

        // The whole block is tag + payload + parity, and the payload is the framed frame
        // padded with flags, so the block is longer than the frame it protects.
        ReedSolomonCodec codec = ReedSolomonCodec.For(blockSize);
        Assert.Equal(Fx25CorrelationTag.TagLength + codec.BlockLength, wrapped.Length);
        Assert.True(wrapped.Length > frame.Length);

        // It survives the round trip the receive side performs, which is the only proof
        // that the wrapper and the unwrapper agree about where everything sits.
        Assert.True(Fx25Decoder.TryUnwrap(wrapped, out ReadOnlySpan<byte> payload, out int correctedBytes));
        Assert.Equal(0, correctedBytes);
        Assert.Equal(frame, payload.ToArray());
    }

    [Fact]
    public void TransmitOn_TheModulatedBitStreamCarriesTheTagAfterTheLeadingFlag()
    {
        // The setting reaches the modulator, not just the encoder. The stream on the air is
        // an HDLC frame whose payload is the FX.25 block, so the tag follows one flag; the
        // deframer is what proves the tag survives framing and bit stuffing intact.
        byte[] frame = CreateFrame(InformationLength);

        byte[] bits = AfskModem.BuildTransmitBits(frame, new Fx25Settings { TransmitEnabled = true });

        HdlcDeframer deframer = new();
        byte[]? block = null;
        foreach (byte bit in bits)
        {
            if (deframer.TryReadFrame(bit, out byte[]? completed))
            {
                block = completed;
                break;
            }
        }

        Assert.NotNull(block);
        Assert.True(
            Fx25CorrelationTag.For(Fx25Encoder.TransmitBlockSize).Matches(block),
            "The framed bits must begin with the correlation tag of the chosen block size.");
    }

    [Fact]
    public void Wrap_AFrameTooLongForTheBlock_Throws()
    {
        // ADR-0014 rule 7: a frame that cannot be protected must not be silently downgraded
        // to a plain transmission, because that hides the configuration problem.
        ReedSolomonCodec codec = ReedSolomonCodec.For(Fx25Encoder.TransmitBlockSize);
        byte[] oversized = CreateFrame(codec.PayloadBytes);

        Assert.Throws<ArgumentException>(() => Fx25Encoder.Wrap(oversized, Fx25Encoder.TransmitBlockSize));
    }

    [Fact]
    public void AnExistingRowWithoutTheSetting_LoadsAsOff()
    {
        // The migration's user-facing promise: a row written by a build that predates
        // FX.25 transmit keeps transmitting plain frames after the upgrade.
        PortRecord record = new()
        {
            Id = Guid.NewGuid(),
            Name = "Legacy Radio",
            Type = PortRecordMapper.ToStorageString(PortType.Afsk),
            Afsk = new SoundcardSettingsRecord { Fx25TxEnabled = null }
        };

        PortConfig loaded = PortRecordMapper.ToConfig(record);

        SoundcardSettings afsk = Assert.IsType<SoundcardSettings>(loaded.TypeSettings);
        Assert.NotNull(afsk.Fx25);
        Assert.False(afsk.Fx25.TransmitEnabled);

        // And off is what the transmit path reads: the same bits as plain AX.25.
        byte[] frame = CreateFrame(InformationLength);
        Assert.Equal(HdlcFramer.Encode(frame), AfskModem.BuildTransmitBits(frame, afsk.Fx25));
    }

    [Fact]
    public void AStoredEnabledRow_RoundTripsThroughTheDatabaseAsEnabled()
    {
        // The other direction: the mapping is bidirectional, so an operator's opt-in is not
        // silently lost on the next save.
        PortConfig port = new()
        {
            Id = Guid.NewGuid(),
            Name = "FX.25 Radio",
            TypeSettings = new SoundcardSettings
            {
                Fx25 = new Fx25Settings { TransmitEnabled = true }
            }
        };

        using TempAppDatabase db = TempAppDatabase.Create(port);
        using AppDbContext context = db.CreateContext();
        PortConfig loaded = PortRecordMapper.ToConfig(Assert.Single(context.Ports.AsNoTracking()));

        SoundcardSettings afsk = Assert.IsType<SoundcardSettings>(loaded.TypeSettings);
        Assert.NotNull(afsk.Fx25);
        Assert.True(afsk.Fx25.TransmitEnabled);
    }

    /// <summary>
    /// A syntactically valid AX.25 UI frame without its FCS: destination, source, control
    /// byte, PID and an information field of the requested length.
    /// </summary>
    private static byte[] CreateFrame(int informationLength)
    {
        List<byte> frame = [];

        AppendAddress(frame, "APZ001", last: false);
        AppendAddress(frame, "N0CALL", last: true);
        frame.Add(0x03);
        frame.Add(0xF0);

        for (int index = 0; index < informationLength; index++)
        {
            frame.Add((byte)('A' + (index % 26)));
        }

        return [.. frame];
    }

    private static void AppendAddress(List<byte> frame, string callsign, bool last)
    {
        for (int index = 0; index < 6; index++)
        {
            char character = index < callsign.Length ? callsign[index] : ' ';
            frame.Add((byte)(character << 1));
        }

        frame.Add((byte)((last ? 0x60 : 0x00) | 0x01));
    }
}
