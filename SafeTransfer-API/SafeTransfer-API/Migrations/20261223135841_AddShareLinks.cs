using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafeTransfer_API.Migrations
{
    /// <inheritdoc />
    public partial class AddShareLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_FileCopies",
                table: "FileCopies");

            migrationBuilder.AlterColumn<string>(
                name: "UserId",
                table: "FileCopies",
                type: "nvarchar(450)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.AddColumn<Guid>(
                name: "Id",
                table: "FileCopies",
                type: "uniqueidentifier",
                nullable: false,
                defaultValueSql: "NEWID()");

            migrationBuilder.AddColumn<int>(
                name: "DownloadCount",
                table: "FileCopies",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "ShareLinkId",
                table: "FileCopies",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_FileCopies",
                table: "FileCopies",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "ShareLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    MaxDownloads = table.Column<int>(type: "int", nullable: true),
                    PasswordHash = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RingLwePublicKey = table.Column<byte[]>(type: "varbinary(4096)", maxLength: 4096, nullable: true),
                    KdfSalt = table.Column<byte[]>(type: "varbinary(16)", maxLength: 16, nullable: true),
                    KeyNonce = table.Column<byte[]>(type: "varbinary(12)", maxLength: 12, nullable: true),
                    KeyTag = table.Column<byte[]>(type: "varbinary(16)", maxLength: 16, nullable: true),
                    EncryptedPrivateKey = table.Column<byte[]>(type: "varbinary(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShareLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShareLinks_UploadBatches_BatchId",
                        column: x => x.BatchId,
                        principalTable: "UploadBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FileCopies_ShareLinkId",
                table: "FileCopies",
                column: "ShareLinkId");

            migrationBuilder.CreateIndex(
                name: "IX_FileCopies_StoredFileId_ShareLinkId",
                table: "FileCopies",
                columns: new[] { "StoredFileId", "ShareLinkId" },
                unique: true,
                filter: "[ShareLinkId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FileCopies_StoredFileId_UserId",
                table: "FileCopies",
                columns: new[] { "StoredFileId", "UserId" },
                unique: true,
                filter: "[UserId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FileCopies_OneReader",
                table: "FileCopies",
                sql: "([UserId] IS NOT NULL AND [ShareLinkId] IS NULL) OR ([UserId] IS NULL AND [ShareLinkId] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_ShareLinks_BatchId",
                table: "ShareLinks",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_ShareLinks_ExpiresAt",
                table: "ShareLinks",
                column: "ExpiresAt");

            migrationBuilder.AddForeignKey(
                name: "FK_FileCopies_ShareLinks_ShareLinkId",
                table: "FileCopies",
                column: "ShareLinkId",
                principalTable: "ShareLinks",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [FileCopies] WHERE [ShareLinkId] IS NOT NULL");

            migrationBuilder.DropForeignKey(
                name: "FK_FileCopies_ShareLinks_ShareLinkId",
                table: "FileCopies");

            migrationBuilder.DropTable(
                name: "ShareLinks");

            migrationBuilder.DropPrimaryKey(
                name: "PK_FileCopies",
                table: "FileCopies");

            migrationBuilder.DropIndex(
                name: "IX_FileCopies_ShareLinkId",
                table: "FileCopies");

            migrationBuilder.DropIndex(
                name: "IX_FileCopies_StoredFileId_ShareLinkId",
                table: "FileCopies");

            migrationBuilder.DropIndex(
                name: "IX_FileCopies_StoredFileId_UserId",
                table: "FileCopies");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FileCopies_OneReader",
                table: "FileCopies");

            migrationBuilder.DropColumn(
                name: "Id",
                table: "FileCopies");

            migrationBuilder.DropColumn(
                name: "DownloadCount",
                table: "FileCopies");

            migrationBuilder.DropColumn(
                name: "ShareLinkId",
                table: "FileCopies");

            migrationBuilder.AlterColumn<string>(
                name: "UserId",
                table: "FileCopies",
                type: "nvarchar(450)",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "nvarchar(450)",
                oldNullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_FileCopies",
                table: "FileCopies",
                columns: new[] { "StoredFileId", "UserId" });
        }
    }
}
