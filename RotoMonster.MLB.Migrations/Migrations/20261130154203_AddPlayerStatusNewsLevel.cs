using Microsoft.EntityFrameworkCore.Infrastructure;
using RotoMonster.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RotoMonster.MLB.Migrations.Migrations
{
    [DbContext(typeof(RMDBContext))]
    [Migration("20261130154203_AddPlayerStatusNewsLevel")]
    /// <inheritdoc />
    public partial class AddPlayerStatusNewsLevel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "NewsLevel",
                table: "PlayerStatuses",
                type: "tinyint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NewsLevel",
                table: "PlayerStatuses");
        }
    }
}
