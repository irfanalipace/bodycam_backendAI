using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PERA360.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessedFilesAndTokenUsage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CandidatesTokenCount",
                table: "processed_files",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PromptTokenCount",
                table: "processed_files",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalTokenCount",
                table: "processed_files",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CandidatesTokenCount",
                table: "analysis_results",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PromptTokenCount",
                table: "analysis_results",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalTokenCount",
                table: "analysis_results",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CandidatesTokenCount",
                table: "processed_files");

            migrationBuilder.DropColumn(
                name: "PromptTokenCount",
                table: "processed_files");

            migrationBuilder.DropColumn(
                name: "TotalTokenCount",
                table: "processed_files");

            migrationBuilder.DropColumn(
                name: "CandidatesTokenCount",
                table: "analysis_results");

            migrationBuilder.DropColumn(
                name: "PromptTokenCount",
                table: "analysis_results");

            migrationBuilder.DropColumn(
                name: "TotalTokenCount",
                table: "analysis_results");
        }
    }
}
