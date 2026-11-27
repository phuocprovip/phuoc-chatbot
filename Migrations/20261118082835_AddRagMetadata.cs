using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phuoc_AI.Migrations
{
    /// <inheritdoc />
    public partial class AddRagMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ChunkIndex",
                table: "Memories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "Memories",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAt",
                table: "Memories",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "Memories",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Memories_Source",
                table: "Memories",
                column: "Source");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Memories_Source",
                table: "Memories");

            migrationBuilder.DropColumn(
                name: "ChunkIndex",
                table: "Memories");

            migrationBuilder.DropColumn(
                name: "ContentHash",
                table: "Memories");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "Memories");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "Memories");
        }
    }
}
