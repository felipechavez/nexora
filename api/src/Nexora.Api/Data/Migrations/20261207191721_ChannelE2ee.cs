using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nexora.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChannelE2ee : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "E2ee",
                table: "Channels",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "E2ee",
                table: "Channels");
        }
    }
}
