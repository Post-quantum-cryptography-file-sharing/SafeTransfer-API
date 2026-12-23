using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafeTransfer_API.Migrations
{
    public partial class SplitPrivateKeyColumns : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "KdfSalt",
                table: "AspNetUsers",
                type: "varbinary(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "KeyNonce",
                table: "AspNetUsers",
                type: "varbinary(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "KeyTag",
                table: "AspNetUsers",
                type: "varbinary(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "EncryptedPrivateKey",
                table: "AspNetUsers",
                type: "varbinary(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.Sql(@"
EXEC(N'UPDATE AspNetUsers SET
    KdfSalt = SUBSTRING(RingLwePrivateKey, 1, 16),
    KeyNonce = SUBSTRING(RingLwePrivateKey, 17, 12),
    KeyTag = SUBSTRING(RingLwePrivateKey, 29, 16),
    EncryptedPrivateKey = SUBSTRING(RingLwePrivateKey, 45, 2048)
WHERE DATALENGTH(RingLwePrivateKey) = 2092;

UPDATE AspNetUsers SET EncryptedPrivateKey = RingLwePrivateKey
WHERE DATALENGTH(RingLwePrivateKey) = 2048;');");

            migrationBuilder.DropColumn(
                name: "RingLwePrivateKey",
                table: "AspNetUsers");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "RingLwePrivateKey",
                table: "AspNetUsers",
                type: "varbinary(2092)",
                maxLength: 2092,
                nullable: true);

            migrationBuilder.Sql(@"
EXEC(N'UPDATE AspNetUsers SET RingLwePrivateKey = KdfSalt + KeyNonce + KeyTag + EncryptedPrivateKey
WHERE KdfSalt IS NOT NULL;

UPDATE AspNetUsers SET RingLwePrivateKey = EncryptedPrivateKey
WHERE KdfSalt IS NULL AND EncryptedPrivateKey IS NOT NULL;');");

            migrationBuilder.DropColumn(
                name: "KdfSalt",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "KeyNonce",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "KeyTag",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "EncryptedPrivateKey",
                table: "AspNetUsers");
        }
    }
}
