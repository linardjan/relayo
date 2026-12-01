using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Relayo.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SlaAndOfficeHours : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "sla_policy_id",
                table: "tickets",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sla_started_at",
                table: "tickets",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "working_hours",
                table: "company_settings",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sla_policies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    is_enabled = table.Column<bool>(type: "bit", nullable: false),
                    is_default = table.Column<bool>(type: "bit", nullable: false),
                    use_working_hours = table.Column<bool>(type: "bit", nullable: false),
                    count_notes = table.Column<bool>(type: "bit", nullable: false),
                    by_assignee = table.Column<bool>(type: "bit", nullable: false),
                    position = table.Column<int>(type: "int", nullable: false),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false),
                    targets = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    usedesk_id = table.Column<int>(type: "int", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sla_policies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ticket_sla_results",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    metric = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    policy_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    target_seconds = table.Column<int>(type: "int", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    elapsed_seconds = table.Column<int>(type: "int", nullable: false),
                    success = table.Column<bool>(type: "bit", nullable: false),
                    operator_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    group_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    message_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    usedesk_id = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_sla_results", x => x.id);
                    table.ForeignKey(
                        name: "fk_ticket_sla_results_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ticket_sla_timers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    metric = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    policy_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    target_seconds = table.Column<int>(type: "int", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    paused_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    paused_seconds = table.Column<int>(type: "int", nullable: false),
                    message_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_sla_timers", x => x.id);
                    table.ForeignKey(
                        name: "fk_ticket_sla_timers_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // «В работе» теперь ставит сотрудник (как In progress в Usedesk); то, что Relayo ставил сам, — «Открыт».
            migrationBuilder.Sql("UPDATE tickets SET status = 'Opened' WHERE status = 'InProgress'");

            migrationBuilder.CreateIndex(
                name: "ix_sla_policies_usedesk_id",
                table: "sla_policies",
                column: "usedesk_id",
                unique: true,
                filter: "usedesk_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_sla_results_completed_at_metric",
                table: "ticket_sla_results",
                columns: new[] { "completed_at", "metric" });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_sla_results_ticket_id_completed_at",
                table: "ticket_sla_results",
                columns: new[] { "ticket_id", "completed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_sla_results_usedesk_id",
                table: "ticket_sla_results",
                column: "usedesk_id",
                unique: true,
                filter: "usedesk_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_sla_timers_due_at",
                table: "ticket_sla_timers",
                column: "due_at");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_sla_timers_policy_id",
                table: "ticket_sla_timers",
                column: "policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_sla_timers_ticket_id_metric",
                table: "ticket_sla_timers",
                columns: new[] { "ticket_id", "metric" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE tickets SET status = 'InProgress' WHERE status = 'Opened'");

            migrationBuilder.DropTable(
                name: "sla_policies");

            migrationBuilder.DropTable(
                name: "ticket_sla_results");

            migrationBuilder.DropTable(
                name: "ticket_sla_timers");

            migrationBuilder.DropColumn(
                name: "sla_policy_id",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "sla_started_at",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "working_hours",
                table: "company_settings");
        }
    }
}
