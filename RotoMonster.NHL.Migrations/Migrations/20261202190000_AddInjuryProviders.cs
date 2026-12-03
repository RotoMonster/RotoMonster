using Microsoft.EntityFrameworkCore.Infrastructure;
using RotoMonster.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RotoMonster.NHL.Migrations.Migrations
{
    [DbContext(typeof(RMDBContext))]
    [Migration("20261202190000_AddInjuryProviders")]
    public partial class AddInjuryProviders : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(name: "FantasyProviderId", table: "PlayerInjuries", type: "int", nullable: true);
            migrationBuilder.AddColumn<int>(name: "PlayerStatusTypeId", table: "PlayerInjuries", type: "int", nullable: true);
            migrationBuilder.AddColumn<byte>(name: "NewsLevel", table: "PlayerInjuries", type: "tinyint", nullable: true);
            migrationBuilder.AddColumn<int>(name: "PlayerStatusTagTypeId", table: "PlayerInjuries", type: "int", nullable: true);
            migrationBuilder.AddColumn<string>(name: "SourceUrl", table: "PlayerInjuries", type: "nvarchar(max)", nullable: true);
            migrationBuilder.AddColumn<string>(name: "OwningUserId", table: "PlayerInjuries", type: "nvarchar(max)", nullable: true);
            migrationBuilder.AddColumn<int>(name: "PlayerInjuryId", table: "PlayerStatuses", type: "int", nullable: true);
            migrationBuilder.AddColumn<bool>(name: "UseForStatuses", table: "FantasyProviders", type: "bit", nullable: false, defaultValue: false);
            migrationBuilder.Sql("UPDATE FantasyProviders SET UseForStatuses = 1 WHERE Name = 'ESPN'");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM FantasyProviders WHERE Name = 'RotoMonster') INSERT INTO FantasyProviders (Name, DisplayOrder, IsDefault, UseForStatuses) VALUES ('RotoMonster', 100, 0, 1)");
            migrationBuilder.Sql("UPDATE PlayerInjuries SET FantasyProviderId = (SELECT Id FROM FantasyProviders WHERE Name = 'ESPN') WHERE Source = 'ESPN'");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM FantasyProviders WHERE Name = 'RotoMonster'");
            migrationBuilder.DropColumn(name: "UseForStatuses", table: "FantasyProviders");
            migrationBuilder.DropColumn(name: "PlayerInjuryId", table: "PlayerStatuses");
            migrationBuilder.DropColumn(name: "OwningUserId", table: "PlayerInjuries");
            migrationBuilder.DropColumn(name: "SourceUrl", table: "PlayerInjuries");
            migrationBuilder.DropColumn(name: "PlayerStatusTagTypeId", table: "PlayerInjuries");
            migrationBuilder.DropColumn(name: "NewsLevel", table: "PlayerInjuries");
            migrationBuilder.DropColumn(name: "PlayerStatusTypeId", table: "PlayerInjuries");
            migrationBuilder.DropColumn(name: "FantasyProviderId", table: "PlayerInjuries");
        }
    }
}
