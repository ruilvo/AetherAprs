// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AetherAprs.Data.Migrations;

/// <inheritdoc />
public partial class ImprovePacketQueries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Packets_SourceBase_SourceSsid",
            table: "Packets");

        migrationBuilder.AddColumn<int>(
            name: "Item_Precision",
            table: "Packets",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Object_Precision",
            table: "Packets",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Position_Format",
            table: "Packets",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Position_Precision",
            table: "Packets",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Packets_Item_Name",
            table: "Packets",
            column: "Item_Name");

        migrationBuilder.CreateIndex(
            name: "IX_Packets_Object_Name",
            table: "Packets",
            column: "Object_Name");

        migrationBuilder.CreateIndex(
            name: "IX_Packets_SourceBase_SourceSsid_Id",
            table: "Packets",
            columns: new[] { "SourceBase", "SourceSsid", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_BeaconOutbox_Status_UpdatedAt",
            table: "BeaconOutbox",
            columns: new[] { "Status", "UpdatedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Packets_Item_Name",
            table: "Packets");

        migrationBuilder.DropIndex(
            name: "IX_Packets_Object_Name",
            table: "Packets");

        migrationBuilder.DropIndex(
            name: "IX_Packets_SourceBase_SourceSsid_Id",
            table: "Packets");

        migrationBuilder.DropIndex(
            name: "IX_BeaconOutbox_Status_UpdatedAt",
            table: "BeaconOutbox");

        migrationBuilder.DropColumn(
            name: "Item_Precision",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "Object_Precision",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "Position_Format",
            table: "Packets");

        migrationBuilder.DropColumn(
            name: "Position_Precision",
            table: "Packets");

        migrationBuilder.CreateIndex(
            name: "IX_Packets_SourceBase_SourceSsid",
            table: "Packets",
            columns: new[] { "SourceBase", "SourceSsid" });
    }
}
