using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafeTransfer_API.Migrations
{
    /// <inheritdoc />
    public partial class AddRingLweEncryption : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StorageKey",
                table: "StoredFiles");

            migrationBuilder.AddColumn<bool>(
                name: "Optimized",
                table: "StoredFiles",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<byte[]>(
                name: "Sha256Hash",
                table: "StoredFiles",
                type: "varbinary(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<byte[]>(
                name: "RingLwePrivateKey",
                table: "AspNetUsers",
                type: "varbinary(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RingLwePublicKey",
                table: "AspNetUsers",
                type: "varbinary(4096)",
                maxLength: 4096,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FileCopies",
                columns: table => new
                {
                    StoredFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EncryptedSizeBytes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileCopies", x => new { x.StoredFileId, x.UserId });
                    table.ForeignKey(
                        name: "FK_FileCopies_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_FileCopies_StoredFiles_StoredFileId",
                        column: x => x.StoredFileId,
                        principalTable: "StoredFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FileCopies_UserId",
                table: "FileCopies",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FileCopies");

            migrationBuilder.DropColumn(
                name: "Optimized",
                table: "StoredFiles");

            migrationBuilder.DropColumn(
                name: "Sha256Hash",
                table: "StoredFiles");

            migrationBuilder.DropColumn(
                name: "RingLwePrivateKey",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "RingLwePublicKey",
                table: "AspNetUsers");

            migrationBuilder.AddColumn<string>(
                name: "StorageKey",
                table: "StoredFiles",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");
        }
    }
}
