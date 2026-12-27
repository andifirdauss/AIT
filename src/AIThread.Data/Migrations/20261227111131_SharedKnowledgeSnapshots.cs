using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AIThread.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedKnowledgeSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SharedKnowledgeSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Scope = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    BranchKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Branch = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    Commit = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    FindingsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedKnowledgeSnapshots", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SharedKnowledgeSnapshots_Scope_BranchKey_CreatedAt",
                table: "SharedKnowledgeSnapshots",
                columns: new[] { "Scope", "BranchKey", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SharedKnowledgeSnapshots_Scope_Commit",
                table: "SharedKnowledgeSnapshots",
                columns: new[] { "Scope", "Commit" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SharedKnowledgeSnapshots");
        }
    }
}
