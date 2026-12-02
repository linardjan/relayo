using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Relayo.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClientCompanies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "company_id",
                table: "clients",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "client_companies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    domains = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    phone = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    country = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    city = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    address = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    note = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    is_vip = table.Column<bool>(type: "bit", nullable: false),
                    avatar_key = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2"),
                    usedesk_id = table.Column<int>(type: "int", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_companies", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_clients_company_id",
                table: "clients",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_client_companies_name",
                table: "client_companies",
                column: "name");

            migrationBuilder.CreateIndex(
                name: "ix_client_companies_usedesk_id",
                table: "client_companies",
                column: "usedesk_id",
                unique: true,
                filter: "usedesk_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_clients_client_companies_company_id",
                table: "clients",
                column: "company_id",
                principalTable: "client_companies",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_clients_client_companies_company_id",
                table: "clients");

            migrationBuilder.DropTable(
                name: "client_companies");

            migrationBuilder.DropIndex(
                name: "ix_clients_company_id",
                table: "clients");

            migrationBuilder.DropColumn(
                name: "company_id",
                table: "clients");
        }
    }
}
