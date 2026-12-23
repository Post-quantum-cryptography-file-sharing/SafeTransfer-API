using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafeTransfer_API.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLinkDownloadLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MaxDownloads",
                table: "ShareLinks");

            migrationBuilder.DropColumn(
                name: "DownloadCount",
                table: "FileCopies");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxDownloads",
                table: "ShareLinks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DownloadCount",
                table: "FileCopies",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }
    }
}
