// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Aprs;
using AetherAprs.Models.Aprs.Packets;
using AetherAprs.Modems.Aprs;

using Geo;

using Xunit;

namespace AetherAprs.Tests.Modems.Aprs;

public class AprsSerializerTests
{
    private static readonly Callsign Source = new("N0CALL");
    private static readonly Callsign Dest = new("APZ001");

    // ---------------------------------------------------------------
    // Position serialization
    // ---------------------------------------------------------------

    [Fact]
    public void FormatInfoField_PositionPacket_ProducesCorrectInfoField()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Raw = "!3830.00N/00906.00W#",
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.NumberSign),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.StartsWith("!3830.00N/", infoField);
        Assert.Contains("00906.00W", infoField);
        Assert.EndsWith("#", infoField);
    }

    [Fact]
    public void FormatInfoField_PositionPacket_UsesAprsUncompressedMinutePrecision()
    {
        PositionPacket packet = new()
        {
            Source = new Callsign("CT7ALW", 7),
            Destination = new Callsign("APRS"),
            Location = new Coordinate(41.41764333333333, -8.521698333333333),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LeftSquareBracket),
            Comment = "Walking",
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Equal("!4125.06N/00831.30W[Walking", infoField);
    }

    [Fact]
    public void FormatInfoField_PositionPacket_CarriesRoundingAcrossMinuteBoundary()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(41.999999, -8.999999),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinSmallLetterA),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Equal("!4200.00N/00900.00Wa", infoField);
    }

    [Fact]
    public void FormatInfoField_PositionPacket_PreservesHemisphereAtZero()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(-0.01, 0.01),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinSmallLetterA),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Equal("!0000.60S/00000.60Ea", infoField);
    }

    [Fact]
    public void FormatInfoField_PositionPacket_WithOverlayWritesItInTheTableSlot()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Alternate, SymbolCode.NumberSign, 'A'),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        // One character carries the table and the overlay, so the overlay replaces the
        // table slot instead of being written in front of it.
        Assert.StartsWith("!3830.00NA00906.00W#", infoField);
    }

    [Fact]
    public void FormatInfoField_CompressedPositionPacket_WithOverlayWritesItInTheTableSlot()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Alternate, SymbolCode.NumberSign, 'A'),
            Format = PositionFormat.Compressed,
            Precision = 3
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.StartsWith("!A", infoField);
        Assert.Equal('A', infoField[1]);
        Assert.Equal('#', infoField[10]);
    }

    [Fact]
    public void ParseInfoField_UncompressedPositionWithOverlay_ReadsTheOverlayFromTheTableSlot()
    {
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(
            "!3830.00NA00906.00W#",
            new AprsAddress("N0CALL"),
            new AprsAddress("APRS"));

        PositionPacket position = Assert.IsType<PositionPacket>(parsed);

        // The overlay implies the alternate table: 'A' is an overlay, not a table.
        Assert.Equal(SymbolTable.Alternate, position.Symbol.Table);
        Assert.Equal('A', position.Symbol.Overlay);
        Assert.Equal(SymbolCode.NumberSign, position.Symbol.Code);
    }

    [Fact]
    public void PositionPacket_WithOverlay_RoundTripsThroughTheUncompressedEncoding()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Alternate, SymbolCode.NumberSign, 'A'),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        PositionPacket reparsed = Assert.IsType<PositionPacket>(AprsInfoFieldParser.ParseInfoField(
            infoField,
            new AprsAddress("N0CALL"),
            new AprsAddress("APRS")));

        Assert.Equal(packet.Symbol.Table, reparsed.Symbol.Table);
        Assert.Equal(packet.Symbol.Overlay, reparsed.Symbol.Overlay);
        Assert.Equal(packet.Symbol.Code, reparsed.Symbol.Code);
    }

    [Fact]
    public void FormatInfoField_MicEPacket_WithOverlayWritesItInTheTableSlot()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Alternate, SymbolCode.NumberSign, 'A'),
            Course = 90,
            Speed = 30
        };

        string infoField = MicESerializer.FormatInfoField(packet);

        // Mic-E writes the symbol code first and then the table slot, which is where
        // the overlay lives: one data-type char, three longitude chars, three
        // course/speed chars, then code and table.
        Assert.Equal('#', infoField[7]);
        Assert.Equal('A', infoField[8]);
    }

    [Theory]
    [InlineData(-90.1, 0)]
    [InlineData(90.1, 0)]
    [InlineData(0, -180.1)]
    [InlineData(0, 180.1)]
    public void FormatInfoField_PositionPacket_InvalidCoordinatesThrow(double latitude, double longitude) =>
        // The Coordinate constructor validates ranges and throws ArgumentOutOfRangeException
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            PositionPacket packet = new()
            {
                Source = Source,
                Destination = Dest,
                Location = new Coordinate(latitude, longitude),
                Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinSmallLetterA),
                Precision = 2
            };
        });

    [Theory]
    [InlineData(0, 1)]  // Precision 0 is clamped to 1
    [InlineData(3, 2)]  // Precision 3 is clamped to 2 (compressed positions emit 3)
    public void FormatInfoField_PositionPacket_NonStandardPrecisionIsNormalized(int precision, int expectedPrecision)
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.NumberSign),
            Precision = precision
        };

        // Should not throw - precision is normalized/clamped
        string result = AprsInfoFieldSerializer.FormatInfoField(packet);

        // Verify the result contains valid APRS position format
        Assert.NotNull(result);
        Assert.NotEmpty(result);

        // The result should contain coordinates formatted with the normalized precision
        // For precision 1: format is DDMM.mN/S, for precision 2: DDMM.mmN/S
        _ = new
        // The result should contain coordinates formatted with the normalized precision
        // For precision 1: format is DDMM.mN/S, for precision 2: DDMM.mmN/S
        string('0', expectedPrecision);
        // Latitude format: DDMMthis.thisXXN/S where XX hasthis expectedPrecision digitsthis
        Assert.Matches(@"\d{4}\.\d{" + expectedPrecision + @"}[NS]", result);
    }

    [Fact]
    public void FormatInfoField_PositionWithComment_IncludesComment()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.NumberSign),
            Comment = "Test Comment",
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Contains("Test Comment", infoField);
    }

    [Fact]
    public void FormatInfoField_PositionWithSouthernLatitude_ProducesS()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(-33.5, 151.0),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.GreaterThanSign),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Contains('S', infoField);
    }

    [Fact]
    public void FormatInfoField_CompressedPosition_StartsWithBangAndEncodesBase91()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(42.2419, -8.59665),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinSmallLetterU),
            Precision = 3,
            Format = PositionFormat.Compressed
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        // Compressed positions begin with '!' then a symbol table char ('/' for primary)
        Assert.StartsWith("!/", infoField);
        // 8 base-91 chars + symbol code + csT triple = at least 13 chars after the table char
        Assert.True(infoField.Length >= 14, $"Expected >=14 chars, got '{infoField}'");
    }

    [Fact]
    public void FormatInfoField_CompressedPosition_RoundTripsThroughParser()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(42.2419, -8.59665),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinSmallLetterU),
            Course = 180,
            Speed = 12.5,
            Comment = "Compressed",
            Precision = 3,
            Format = PositionFormat.Compressed
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        PositionPacket pos = Assert.IsType<PositionPacket>(parsed);
        Assert.Equal(42.2419, pos.Location.Latitude, 3);
        Assert.Equal(-8.59665, pos.Location.Longitude, 3);
        Assert.Equal(SymbolTable.Primary, pos.Symbol.Table);
        Assert.Equal(SymbolCode.LatinSmallLetterU, pos.Symbol.Code);
        Assert.Equal(3, pos.Precision);
        Assert.Equal("Compressed", pos.Comment);
    }

    [Fact]
    public void FormatInfoField_CompressedPosition_WithAltitude_RoundTrips()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(42.2419, -8.59665),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinSmallLetterU),
            Altitude = 467.71,
            Precision = 3,
            Format = PositionFormat.Compressed
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        PositionPacket pos = Assert.IsType<PositionPacket>(parsed);
        Assert.NotNull(pos.Altitude);
        Assert.Equal(467.71, pos.Altitude.Value, 1);
        Assert.Null(pos.Course);
        Assert.Null(pos.Speed);
    }

    [Fact]
    public void FormatInfoField_CompressedPosition_AlternateTableAndOverlay_RoundTrips()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(42.2419, -8.59665),
            Symbol = new Symbol(SymbolTable.Alternate, SymbolCode.LatinSmallLetterU, 'A'),
            Precision = 3,
            Format = PositionFormat.Compressed
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        PositionPacket pos = Assert.IsType<PositionPacket>(parsed);
        Assert.Equal(SymbolTable.Alternate, pos.Symbol.Table);
        Assert.Equal('A', pos.Symbol.Overlay);
    }

    [Fact]
    public void Serialize_And_Parse_RoundTrip_Works()
    {
        PositionPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.1),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.NumberSign),
            Precision = 2
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        PositionPacket pos = Assert.IsType<PositionPacket>(parsed);
        Assert.Equal(38.5, pos.Location.Latitude, 4);
        Assert.Equal(-9.1, pos.Location.Longitude, 4);
        Assert.Equal(SymbolTable.Primary, pos.Symbol.Table);
        Assert.Equal(SymbolCode.NumberSign, pos.Symbol.Code);
    }

    // ---------------------------------------------------------------
    // Message serialization
    // ---------------------------------------------------------------

    [Fact]
    public void FormatInfoField_MessagePacket_ProducesCorrectInfoField()
    {
        MessagePacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Addressee = AprsAddress.FromCallsign(new Callsign("OTHER")),
            Text = "Hello there"
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.StartsWith(":OTHER    :", infoField);
        Assert.EndsWith("Hello there", infoField);
    }

    [Fact]
    public void FormatInfoField_MessageWithNumber_IncludesNumber()
    {
        MessagePacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Addressee = AprsAddress.FromCallsign(new Callsign("OTHER")),
            Text = "Hello",
            MessageNumber = 42
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Equal(":OTHER    :Hello{42}", infoField);
    }

    [Fact]
    public void FormatInfoField_MessageWithSsid_PreservesAddresseeSsid()
    {
        MessagePacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Addressee = AprsAddress.FromCallsign(new Callsign("N0CALL", 1)),
            Text = "Hello"
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Equal(":N0CALL-1 :Hello", infoField);
    }

    [Fact]
    public void Serialize_Message_RoundTrips()
    {
        MessagePacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Addressee = AprsAddress.FromCallsign(new Callsign("OTHER")),
            Text = "Hello there"
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        MessagePacket msg = Assert.IsType<MessagePacket>(parsed);
        Assert.Equal(AprsAddress.FromCallsign(new Callsign("OTHER")), msg.Addressee);
        Assert.Equal("Hello there", msg.Text);
        Assert.Null(msg.MessageNumber);
    }

    [Fact]
    public void Serialize_MessageWithNumber_RoundTrips()
    {
        MessagePacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Addressee = AprsAddress.FromCallsign(new Callsign("OTHER")),
            Text = "Hello",
            MessageNumber = 42
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        MessagePacket msg = Assert.IsType<MessagePacket>(parsed);
        Assert.Equal("Hello", msg.Text);
        Assert.Equal(42, msg.MessageNumber);
    }

    // ---------------------------------------------------------------
    // Status serialization
    // ---------------------------------------------------------------

    [Fact]
    public void FormatInfoField_StatusPacket_ProducesCorrectInfoField()
    {
        StatusPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Text = "Online via APRS"
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Equal(">Online via APRS", infoField);
    }

    [Fact]
    public void Serialize_Status_RoundTrips()
    {
        StatusPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Text = "Online via APRS"
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        StatusPacket status = Assert.IsType<StatusPacket>(parsed);
        Assert.Equal("Online via APRS", status.Text);
    }

    // ---------------------------------------------------------------
    // Weather serialization
    // ---------------------------------------------------------------

    [Fact]
    public void FormatInfoField_WeatherPacket_ProducesCorrectInfoField()
    {
        WeatherPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            WindDirection = 90,
            WindSpeed = 15,
            Temperature = 72,
            Humidity = 50,
            Pressure = 10130
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        // Spec-conformant fixed-width fields (APRS weather format).
        Assert.StartsWith("_", infoField);
        Assert.Contains("c090", infoField);
        Assert.Contains("s015", infoField);
        Assert.Contains("t072", infoField);
        Assert.Contains("h50", infoField);
        Assert.Contains("b10130", infoField); // 10130 tenths of millibars = 1013.0
        Assert.DoesNotContain("g", infoField); // no gust
    }

    [Fact]
    public void FormatInfoField_WeatherPacket_SpecWidthsAndNegativeTemperature()
    {
        WeatherPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            WindDirection = 5,
            Rain1h = 5.00,
            Temperature = -5
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        // Spec: wind "c005", rain "r500" (hundredths of an inch, no decimal point),
        // negative temperature encoded as 1000 - abs(temp): -5 °F → t995.
        Assert.Contains("c005", infoField);
        Assert.Contains("r500", infoField);
        Assert.Contains("t995", infoField);
    }

    [Fact]
    public void ParseWeather_NegativeTemperatureEncodedPerSpec_DecodesNegative()
    {
        // FEND... weather payload with temperature t995 → -5 °F per spec.
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField("_c005s005t995", Source, Dest);

        WeatherPacket w = Assert.IsType<WeatherPacket>(parsed);
        Assert.Equal(-5, w.Temperature);
    }

    [Fact]
    public void Serialize_Weather_NegativeTemperatureRoundTrips()
    {
        WeatherPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Temperature = -5
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        WeatherPacket w = Assert.IsType<WeatherPacket>(parsed);
        Assert.Equal(-5, w.Temperature);
    }

    [Fact]
    public void FormatInfoField_WeatherEmpty_OnlyUnderscore()
    {
        WeatherPacket packet = new()
        {
            Source = Source,
            Destination = Dest
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.Equal("_", infoField);
    }

    [Fact]
    public void Serialize_Weather_RoundTrips()
    {
        WeatherPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            WindDirection = 90,
            WindSpeed = 15,
            Temperature = 72,
            Humidity = 50,
            Pressure = 10130
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        WeatherPacket w = Assert.IsType<WeatherPacket>(parsed);
        Assert.Equal(90, w.WindDirection);
        Assert.Equal(15, w.WindSpeed);
        Assert.Equal(72, w.Temperature);
        Assert.Equal(50, w.Humidity);
        Assert.Equal(10130, w.Pressure);
        Assert.Null(w.WindGust);
        Assert.Null(w.Rain1h);
    }

    [Fact]
    public void Serialize_WeatherEmpty_RoundTrips()
    {
        WeatherPacket packet = new()
        {
            Source = Source,
            Destination = Dest
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        WeatherPacket w = Assert.IsType<WeatherPacket>(parsed);
        Assert.Null(w.WindDirection);
        Assert.Null(w.WindSpeed);
    }

    // ---------------------------------------------------------------
    // Unknown serialization
    // ---------------------------------------------------------------

    [Fact]
    public void Serialize_Unknown_RoundTrips()
    {
        UnknownPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Raw = "#SOME,WEIRD,DATA"
        };

        byte[] bytes = Ax25Serializer.Serialize(packet);
        AprsPacket parsed = Ax25Parser.ParseFrame(bytes);

        UnknownPacket unknown = Assert.IsType<UnknownPacket>(parsed);
        Assert.Equal("#SOME,WEIRD,DATA", unknown.Raw);
    }

    // ---------------------------------------------------------------
    // AprsPacket dispatch via FormatInfoField
    // ---------------------------------------------------------------

    [Fact]
    public void FormatInfoField_Object_RoundTripsThroughParser()
    {
        ObjectPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Name = "TESTOBJ",
            IsLive = true,
            RawTimestamp = "123456z",
            Location = new Coordinate(43.45816667, -8.14866667),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinCapitalLetterK),
            Comment = "Abierto viernes 19h-22h",
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        ObjectPacket obj = Assert.IsType<ObjectPacket>(parsed);
        Assert.Equal("TESTOBJ", obj.Name);
        Assert.True(obj.IsLive);
        Assert.Equal("123456z", obj.RawTimestamp);
        Assert.Equal(43.45816667, obj.Location.Latitude, 4);
        Assert.Equal(-8.14866667, obj.Location.Longitude, 4);
        Assert.Equal(SymbolTable.Primary, obj.Symbol.Table);
        Assert.Equal('K'.ToSymbolCode(), obj.Symbol.Code);
        Assert.Equal("Abierto viernes 19h-22h", obj.Comment);
    }

    [Fact]
    public void FormatInfoField_KilledObject_RoundTripsThroughParser()
    {
        ObjectPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Name = "TESTOBJ",
            IsLive = false,
            RawTimestamp = "123456z",
            Location = new Coordinate(43.45816667, -8.14866667),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinCapitalLetterK),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        ObjectPacket obj = Assert.IsType<ObjectPacket>(parsed);
        Assert.False(obj.IsLive);
    }

    [Fact]
    public void FormatInfoField_Item_RoundTripsThroughParser()
    {
        ItemPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Name = "ITEM123",
            IsLive = true,
            Location = new Coordinate(43.45816667, -8.14866667),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.LatinCapitalLetterK),
            Comment = "Test",
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        ItemPacket item = Assert.IsType<ItemPacket>(parsed);
        Assert.Equal("ITEM123", item.Name);
        Assert.True(item.IsLive);
        Assert.Equal(43.45816667, item.Location.Latitude, 4);
        Assert.Equal(-8.14866667, item.Location.Longitude, 4);
        Assert.Equal("Test", item.Comment);
    }

    [Fact]
    public void FormatInfoField_Bulletin_RoundTripsThroughParser()
    {
        BulletinPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Name = "BLN0SPCL",
            Text = "Club meeting Friday"
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        BulletinPacket bulletin = Assert.IsType<BulletinPacket>(parsed);
        Assert.Equal("BLN0SPCL", bulletin.Name);
        Assert.Equal("Club meeting Friday", bulletin.Text);
        Assert.Null(bulletin.MessageNumber);
    }

    [Fact]
    public void FormatInfoField_ThirdParty_RoundTripsThroughParser()
    {
        ThirdPartyPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Encapsulated = "N0CALL>APRS,TCPIP*:!4327.49N/00808.92WK"
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        ThirdPartyPacket thirdParty = Assert.IsType<ThirdPartyPacket>(parsed);
        Assert.Equal("N0CALL>APRS,TCPIP*:!4327.49N/00808.92WK", thirdParty.Encapsulated);
    }

    [Fact]
    public void FormatInfoField_Query_RoundTripsThroughParser()
    {
        QueryPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Query = "APRS?"
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        QueryPacket query = Assert.IsType<QueryPacket>(parsed);
        Assert.Equal("APRS?", query.Query);
    }

    [Fact]
    public void FormatInfoField_RawGps_RoundTripsThroughParser()
    {
        RawGpsPacket packet = new()
        {
            Source = Source,
            Destination = Dest,
            Sentence = "GPGGA,123519,4807.038,N,01131.000,E"
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);
        AprsPacket parsed = AprsInfoFieldParser.ParseInfoField(infoField, Source, Dest);

        RawGpsPacket rawGps = Assert.IsType<RawGpsPacket>(parsed);
        Assert.Equal("GPGGA,123519,4807.038,N,01131.000,E", rawGps.Sentence);
    }

    [Fact]
    public void FormatInfoField_DispatchesOnConcreteType()
    {
        AprsPacket packet = new PositionPacket
        {
            Source = Source,
            Destination = Dest,
            Location = new Coordinate(38.5, -9.10),
            Symbol = new Symbol(SymbolTable.Primary, SymbolCode.NumberSign),
            Precision = 2
        };

        string infoField = AprsInfoFieldSerializer.FormatInfoField(packet);

        Assert.StartsWith("!", infoField);
    }

    [Fact]
    public void FormatInfoField_NullPacket_ThrowsArgumentNullException()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => AprsInfoFieldSerializer.FormatInfoField(null!));
        Assert.Contains("packet", ex.Message, StringComparison.Ordinal);
    }
}
