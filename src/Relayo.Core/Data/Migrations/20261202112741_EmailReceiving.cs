using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Relayo.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmailReceiving : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "imap_last_uid",
                table: "email_channels",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "imap_uid_validity",
                table: "email_channels",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_poll_at",
                table: "email_channels",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_poll_error",
                table: "email_channels",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "email_messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    channel_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    message_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    direction = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    header_message_id = table.Column<string>(type: "nvarchar(998)", maxLength: 998, nullable: false),
                    header_hash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    in_reply_to = table.Column<string>(type: "nvarchar(998)", maxLength: 998, nullable: true),
                    references = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    from = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    to = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    cc = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    subject = table.Column<string>(type: "nvarchar(998)", maxLength: 998, nullable: true),
                    html = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_messages", x => x.id);
                    table.ForeignKey(
                        name: "fk_email_messages_email_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "email_channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_email_messages_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_email_messages_channel_id_header_hash",
                table: "email_messages",
                columns: new[] { "channel_id", "header_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_email_messages_header_hash",
                table: "email_messages",
                column: "header_hash");

            migrationBuilder.CreateIndex(
                name: "ix_email_messages_message_id",
                table: "email_messages",
                column: "message_id");

            migrationBuilder.CreateIndex(
                name: "ix_email_messages_ticket_id",
                table: "email_messages",
                column: "ticket_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_messages");

            migrationBuilder.DropColumn(
                name: "imap_last_uid",
                table: "email_channels");

            migrationBuilder.DropColumn(
                name: "imap_uid_validity",
                table: "email_channels");

            migrationBuilder.DropColumn(
                name: "last_poll_at",
                table: "email_channels");

            migrationBuilder.DropColumn(
                name: "last_poll_error",
                table: "email_channels");
        }
    }
}
