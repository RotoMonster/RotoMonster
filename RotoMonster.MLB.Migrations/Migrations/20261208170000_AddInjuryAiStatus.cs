using Microsoft.EntityFrameworkCore.Infrastructure;
using RotoMonster.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RotoMonster.MLB.Migrations.Migrations
{
    [DbContext(typeof(RMDBContext))]
    [Migration("20261208170000_AddInjuryAiStatus")]
    public partial class AddInjuryAiStatus : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(name: "ProviderPlayerStatusTypeId", table: "PlayerInjuries", type: "int", nullable: true);
            migrationBuilder.AddColumn<int>(name: "AiPlayerStatusTypeId", table: "PlayerInjuries", type: "int", nullable: true);
            migrationBuilder.AddColumn<double>(name: "AiCost", table: "PlayerInjuries", type: "float", nullable: true);
            migrationBuilder.Sql("UPDATE PlayerInjuries SET ProviderPlayerStatusTypeId = PlayerStatusTypeId WHERE ProviderPlayerStatusTypeId IS NULL");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AiCost", table: "PlayerInjuries");
            migrationBuilder.DropColumn(name: "AiPlayerStatusTypeId", table: "PlayerInjuries");
            migrationBuilder.DropColumn(name: "ProviderPlayerStatusTypeId", table: "PlayerInjuries");
        }
    }
}
