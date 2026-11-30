using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Relayo.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class RuleUsedeskId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "usedesk_id",
                table: "rules",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_rules_usedesk_id",
                table: "rules",
                column: "usedesk_id",
                unique: true,
                filter: "usedesk_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_rules_usedesk_id",
                table: "rules");

            migrationBuilder.DropColumn(
                name: "usedesk_id",
                table: "rules");
        }
    }
}
