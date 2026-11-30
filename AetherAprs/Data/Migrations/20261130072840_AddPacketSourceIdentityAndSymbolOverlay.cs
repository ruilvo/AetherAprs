// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AetherAprs.Data.Migrations;

/// <inheritdoc />
public partial class AddPacketSourceIdentityAndSymbolOverlay : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<char>(
            name: "Item_Overlay",
            table: "Packets",
            type: "TEXT",
            maxLength: 1,
            nullable: true);

        migrationBuilder.AddColumn<char>(
            name: "Object_Overlay",
            table: "Packets",
            type: "TEXT",
            maxLength: 1,
            nullable: true);

        migrationBuilder.AddColumn<char>(
            name: "Position_Overlay",
            table: "Packets",
            type: "TEXT",
            maxLength: 1,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RawSource",
            table: "Packets",
            type: "TEXT",
            maxLength: 12,
            nullable: false,
            defaultValue: "");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Item_Overlay",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "Object_Overlay",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "Position_Overlay",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "RawSource",
            table: "Packets");
    }
}
