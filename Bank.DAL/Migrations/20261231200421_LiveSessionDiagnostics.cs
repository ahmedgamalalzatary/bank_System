using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bank.DAL.Migrations
{
    /// <inheritdoc />
    public partial class LiveSessionDiagnostics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "live_check_logs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "live_check_logs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_session_id",
                table: "check_sessions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ai_warnings",
                table: "check_sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "audio_bytes",
                table: "check_sessions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "audio_gaps",
                table: "check_sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "chunks_received",
                table: "check_sessions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "client_app",
                table: "check_sessions",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "client_build",
                table: "check_sessions",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "client_session_id",
                table: "check_sessions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "close_reason",
                table: "check_sessions",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "check_sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "check_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "device_model",
                table: "check_sessions",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "heartbeats",
                table: "check_sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "longest_gap_seconds",
                table: "check_sessions",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "longest_zero_seconds",
                table: "check_sessions",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<int>(
                name: "plates_repeated",
                table: "check_sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "zero_seconds",
                table: "check_sessions",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.CreateTable(
                name: "live_session_traces",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    check_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_live_session_traces", x => x.id);
                    table.ForeignKey(
                        name: "FK_live_session_traces_check_sessions_check_session_id",
                        column: x => x.check_session_id,
                        principalTable: "check_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_check_sessions_ai_session_id",
                table: "check_sessions",
                column: "ai_session_id");

            migrationBuilder.CreateIndex(
                name: "IX_live_session_traces_at",
                table: "live_session_traces",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "IX_live_session_traces_check_session_id_at",
                table: "live_session_traces",
                columns: new[] { "check_session_id", "at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "live_session_traces");

            migrationBuilder.DropIndex(
                name: "IX_check_sessions_ai_session_id",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "live_check_logs");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "live_check_logs");

            migrationBuilder.DropColumn(
                name: "ai_session_id",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "ai_warnings",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "audio_bytes",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "audio_gaps",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "chunks_received",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "client_app",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "client_build",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "client_session_id",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "close_reason",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "device_model",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "heartbeats",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "longest_gap_seconds",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "longest_zero_seconds",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "plates_repeated",
                table: "check_sessions");

            migrationBuilder.DropColumn(
                name: "zero_seconds",
                table: "check_sessions");
        }
    }
}
