using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nexora.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MembershipRevocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MembershipRevocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MembershipRevocations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRevocations_RevokedAt",
                table: "MembershipRevocations",
                column: "RevokedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRevocations_UserId",
                table: "MembershipRevocations",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MembershipRevocations");
        }
    }
}
