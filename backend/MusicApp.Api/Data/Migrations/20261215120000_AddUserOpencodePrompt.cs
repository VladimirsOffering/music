using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MusicApp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUserOpencodePrompt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OpencodePrompt",
                table: "Users",
                type: "TEXT",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OpencodePrompt",
                table: "Users");
        }
    }
}
