// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

using AetherAprs.Models.Aprs;

namespace AetherAprs.Configuration.Settings.Documents;

/// <summary>
/// Mutable binding target for the <c>Aprs</c> settings section. See
/// <see cref="AppSettingsDocument"/> for why this shape exists.
/// </summary>
/// <remarks>
/// Every initializer reads the default from <see cref="Settings.AprsSettings"/>, so
/// the record stays the single place a default is declared. A literal here would be
/// the value a partial or unversioned file actually gets, because the binder writes
/// into this document and <see cref="ToSettings"/> then copies it out.
/// </remarks>
internal sealed class AprsSettingsDocument
{
    private static readonly AprsSettings _defaults = new();

    public string Callsign
    {
        get;
        set => field = SettingsValidation.Callsign(value);
    } = _defaults.Callsign;

    public AprsSsid Ssid
    {
        get;
        set => field = SettingsValidation.Ssid(value);
    } = _defaults.Ssid;

    [JsonPropertyName("SymbolTableCharacter")]
    public SymbolTable SymbolTable
    {
        get;
        set => field = SettingsValidation.SymbolTable(value);
    } = _defaults.SymbolTable;

    [JsonPropertyName("SymbolCodeCharacter")]
    public SymbolCode SymbolCode
    {
        get;
        set => field = SettingsValidation.SymbolCode(value);
    } = _defaults.SymbolCode;

    [JsonPropertyName("SymbolOverlayCharacter")]
    public SymbolCode? SymbolOverlay
    {
        get;
        set => field = SettingsValidation.SymbolOverlay(value);
    } = _defaults.SymbolOverlay;

    public int PacketRetentionDays
    {
        get;
        set => field = SettingsValidation.PacketRetentionDays(value);
    } = _defaults.PacketRetentionDays;

    public int PacketRetentionMaxRows
    {
        get;
        set => field = SettingsValidation.PacketRetentionMaxRows(value);
    } = _defaults.PacketRetentionMaxRows;

    public PacketDisplayTimeRange DisplayTimeRange
    {
        get;
        set => field = SettingsValidation.DisplayTimeRange(value);
    } = _defaults.DisplayTimeRange;

    public int CustomDisplayTimeRangeHours
    {
        get;
        set => field = SettingsValidation.CustomDisplayTimeRangeHours(value);
    } = _defaults.CustomDisplayTimeRangeHours;

    public bool LoadHistoryOnStartup { get; set; } = _defaults.LoadHistoryOnStartup;

    public int MessageMaxRetries
    {
        get;
        set => field = SettingsValidation.MessageMaxRetries(value);
    } = _defaults.MessageMaxRetries;

    public int MessageRetryTimeoutSeconds
    {
        get;
        set => field = SettingsValidation.MessageRetryTimeoutSeconds(value);
    } = _defaults.MessageRetryTimeoutSeconds;

    public int MessageExpiryMinutes
    {
        get;
        set => field = SettingsValidation.MessageExpiryMinutes(value);
    } = _defaults.MessageExpiryMinutes;

    public bool ShowMessageTextInNotifications { get; set; } = _defaults.ShowMessageTextInNotifications;

    public bool AutoAcknowledgeMessages { get; set; } = _defaults.AutoAcknowledgeMessages;

    public bool EnableDigipeater { get; set; } = _defaults.EnableDigipeater;

    public bool DigipeaterInsertCallsign { get; set; } = _defaults.DigipeaterInsertCallsign;

    public bool DigipeaterRespondToWide1 { get; set; } = _defaults.DigipeaterRespondToWide1;

    public bool DigipeaterRespondToWide2 { get; set; } = _defaults.DigipeaterRespondToWide2;

    public bool DigipeaterRespondToTrace { get; set; } = _defaults.DigipeaterRespondToTrace;

    public bool EnableAprsIsToRfGate { get; set; } = _defaults.EnableAprsIsToRfGate;

    public string? AprsIsToRfAllowlist { get; set; } = _defaults.AprsIsToRfAllowlist;

    public bool EnableRfToAprsIsGate { get; set; } = _defaults.EnableRfToAprsIsGate;

    public string? BeaconComment
    {
        get;
        set => field = SettingsValidation.BeaconComment(value);
    } = _defaults.BeaconComment;

    public PositionFormat PositionFormat
    {
        get;
        set => field = SettingsValidation.PositionFormat(value);
    } = _defaults.PositionFormat;

    public string? DigipeaterPath
    {
        get;
        set => field = SettingsValidation.DigipeaterPath(value);
    } = _defaults.DigipeaterPath;

    public AprsSettings ToSettings() => new()
    {
        Callsign = Callsign,
        Ssid = Ssid,
        SymbolTable = SymbolTable,
        SymbolCode = SymbolCode,
        SymbolOverlay = SymbolOverlay,
        PacketRetentionDays = PacketRetentionDays,
        PacketRetentionMaxRows = PacketRetentionMaxRows,
        DisplayTimeRange = DisplayTimeRange,
        CustomDisplayTimeRangeHours = CustomDisplayTimeRangeHours,
        LoadHistoryOnStartup = LoadHistoryOnStartup,
        MessageMaxRetries = MessageMaxRetries,
        MessageRetryTimeoutSeconds = MessageRetryTimeoutSeconds,
        MessageExpiryMinutes = MessageExpiryMinutes,
        ShowMessageTextInNotifications = ShowMessageTextInNotifications,
        AutoAcknowledgeMessages = AutoAcknowledgeMessages,
        EnableDigipeater = EnableDigipeater,
        DigipeaterInsertCallsign = DigipeaterInsertCallsign,
        DigipeaterRespondToWide1 = DigipeaterRespondToWide1,
        DigipeaterRespondToWide2 = DigipeaterRespondToWide2,
        DigipeaterRespondToTrace = DigipeaterRespondToTrace,
        EnableAprsIsToRfGate = EnableAprsIsToRfGate,
        AprsIsToRfAllowlist = AprsIsToRfAllowlist,
        EnableRfToAprsIsGate = EnableRfToAprsIsGate,
        BeaconComment = BeaconComment,
        PositionFormat = PositionFormat,
        DigipeaterPath = DigipeaterPath,
    };
}
