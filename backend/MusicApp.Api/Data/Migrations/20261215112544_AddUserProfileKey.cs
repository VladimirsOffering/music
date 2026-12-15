using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MusicApp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUserProfileKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProfileKey",
                table: "Users",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_ProfileKey",
                table: "Users",
                column: "ProfileKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Users_ProfileKey",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ProfileKey",
                table: "Users");
        }
    }
}
