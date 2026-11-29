// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AetherAprs.Data.Migrations;

/// <summary>
/// Removes the copy of the delivery state that packet history kept alongside the
/// durable outbox.
/// </summary>
/// <remarks>
/// <para>
/// <c>Packets.Message</c> keeps the addressee, the text, the wire number and the
/// logical identity. Status, attempt count and retry schedule belong to
/// <c>OutboxMessages</c>, which the history row joins on. Two copies of the same
/// fact is how a row said "pending" while its message had already been
/// acknowledged.
/// </para>
/// <para>
/// A row written before the outbox existed had no logical identity, so it cannot
/// be joined to anything and its old status cannot be migrated into a durable
/// record. Those rows keep their text and number and simply display no outcome;
/// they were never replayed, and they still are not.
/// </para>
/// </remarks>
public partial class OutboxOwnsMessageDelivery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Message_DeliveryStatus",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "Message_NextRetryTime",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "Message_RetryCount",
            table: "Packets");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Message_DeliveryStatus",
            table: "Packets",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "Message_NextRetryTime",
            table: "Packets",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Message_RetryCount",
            table: "Packets",
            type: "INTEGER",
            nullable: true);
    }
}
