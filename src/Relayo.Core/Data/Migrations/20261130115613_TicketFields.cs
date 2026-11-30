using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Relayo.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class TicketFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ticket_fields",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    type = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    position = table.Column<int>(type: "int", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    is_hidden = table.Column<bool>(type: "bit", nullable: false),
                    is_required = table.Column<bool>(type: "bit", nullable: false),
                    parent_field_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    conditions = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    usedesk_id = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_fields", x => x.id);
                    table.ForeignKey(
                        name: "fk_ticket_fields_ticket_fields_parent_field_id",
                        column: x => x.parent_field_id,
                        principalTable: "ticket_fields",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "ticket_field_options",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    field_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    position = table.Column<int>(type: "int", nullable: false),
                    is_hidden = table.Column<bool>(type: "bit", nullable: false),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false),
                    usedesk_id = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_field_options", x => x.id);
                    table.ForeignKey(
                        name: "fk_ticket_field_options_ticket_fields_field_id",
                        column: x => x.field_id,
                        principalTable: "ticket_fields",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ticket_field_values",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    field_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    option_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    text = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_field_values", x => x.id);
                    table.ForeignKey(
                        name: "fk_ticket_field_values_ticket_field_options_option_id",
                        column: x => x.option_id,
                        principalTable: "ticket_field_options",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_ticket_field_values_ticket_fields_field_id",
                        column: x => x.field_id,
                        principalTable: "ticket_fields",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_ticket_field_values_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_field_options_field_id_position",
                table: "ticket_field_options",
                columns: new[] { "field_id", "position" });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_field_options_usedesk_id",
                table: "ticket_field_options",
                column: "usedesk_id",
                unique: true,
                filter: "usedesk_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_field_values_field_id_option_id",
                table: "ticket_field_values",
                columns: new[] { "field_id", "option_id" });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_field_values_option_id",
                table: "ticket_field_values",
                column: "option_id");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_field_values_ticket_id_field_id",
                table: "ticket_field_values",
                columns: new[] { "ticket_id", "field_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ticket_fields_parent_field_id",
                table: "ticket_fields",
                column: "parent_field_id");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_fields_position",
                table: "ticket_fields",
                column: "position");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_fields_usedesk_id",
                table: "ticket_fields",
                column: "usedesk_id",
                unique: true,
                filter: "usedesk_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ticket_field_values");

            migrationBuilder.DropTable(
                name: "ticket_field_options");

            migrationBuilder.DropTable(
                name: "ticket_fields");
        }
    }
}
