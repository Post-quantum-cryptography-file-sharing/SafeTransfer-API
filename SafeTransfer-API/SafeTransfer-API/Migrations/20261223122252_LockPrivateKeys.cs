using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafeTransfer_API.Migrations
{
    public partial class LockPrivateKeys : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<byte[]>(
                name: "RingLwePrivateKey",
                table: "AspNetUsers",
                type: "varbinary(2092)",
                maxLength: 2092,
                nullable: true,
                oldClrType: typeof(byte[]),
                oldType: "varbinary(2048)",
                oldMaxLength: 2048,
                oldNullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<byte[]>(
                name: "RingLwePrivateKey",
                table: "AspNetUsers",
                type: "varbinary(2048)",
                maxLength: 2048,
                nullable: true,
                oldClrType: typeof(byte[]),
                oldType: "varbinary(2092)",
                oldMaxLength: 2092,
                oldNullable: true);
        }
    }
}
