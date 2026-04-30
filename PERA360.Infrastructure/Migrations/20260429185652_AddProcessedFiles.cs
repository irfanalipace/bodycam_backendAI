using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PERA360.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessedFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "processed_files",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FilePath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    SourceFolder = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    FileSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    LastWriteTimeUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    DiscoveredAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FinishedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    OfficerId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    RecordingId = table.Column<long>(type: "bigint", nullable: true),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    ErrorMessage = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    ProcessingTimeSec = table.Column<double>(type: "float", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_processed_files", x => x.Id);
                    table.ForeignKey(
                        name: "FK_processed_files_recordings_RecordingId",
                        column: x => x.RecordingId,
                        principalTable: "recordings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_processed_files_discovered",
                table: "processed_files",
                column: "DiscoveredAt");

            migrationBuilder.CreateIndex(
                name: "ix_processed_files_path_size_mtime",
                table: "processed_files",
                columns: new[] { "FilePath", "FileSizeBytes", "LastWriteTimeUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_processed_files_RecordingId",
                table: "processed_files",
                column: "RecordingId");

            migrationBuilder.CreateIndex(
                name: "ix_processed_files_status",
                table: "processed_files",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "processed_files");
        }
    }
}
