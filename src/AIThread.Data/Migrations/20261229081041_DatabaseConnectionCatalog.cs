using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AIThread.Data.Migrations
{
    /// <inheritdoc />
    public partial class DatabaseConnectionCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ProjectDatabases_Projects_ProjectId",
                table: "ProjectDatabases");

            migrationBuilder.DropIndex(
                name: "IX_ProjectDatabases_ProjectId_Name",
                table: "ProjectDatabases");

            migrationBuilder.DropColumn(
                name: "MaskedColumns",
                table: "ProjectDatabases");

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "DatabaseBackups",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "ProjectDatabaseLinks",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DatabaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectDatabaseLinks", x => new { x.ProjectId, x.DatabaseId });
                    table.ForeignKey(
                        name: "FK_ProjectDatabaseLinks_ProjectDatabases_DatabaseId",
                        column: x => x.DatabaseId,
                        principalTable: "ProjectDatabases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProjectDatabaseLinks_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Compile the backfill after the preceding DDL, including when this migration is run as a SQL script.
            migrationBuilder.Sql("""
                EXEC(N'
                INSERT INTO ProjectDatabaseLinks (ProjectId, DatabaseId)
                    SELECT ProjectId, Id FROM ProjectDatabases;

                UPDATE b SET ProjectId = d.ProjectId
                    FROM DatabaseBackups AS b JOIN ProjectDatabases AS d ON d.Id = b.ProjectDatabaseId;

                UPDATE g SET Target = LOWER(CONVERT(varchar(36), d.Id))
                    FROM ApprovalGrants AS g JOIN ProjectDatabases AS d ON d.ProjectId = g.ProjectId AND d.Name = g.Target
                    WHERE g.Kind = ''DatabaseWrite'';

                WITH Ranked AS (
                    SELECT Id, ROW_NUMBER() OVER (PARTITION BY UPPER(Name) ORDER BY CreatedAt, Id) AS Position
                    FROM ProjectDatabases
                )
                UPDATE d SET Name = LEFT(d.Name, 67) + ''~'' + REPLACE(LOWER(CONVERT(varchar(36), d.Id)), ''-'', '''')
                    FROM ProjectDatabases AS d JOIN Ranked AS r ON r.Id = d.Id WHERE r.Position > 1;
                ');
                """);

            migrationBuilder.DropColumn(name: "ProjectId", table: "ProjectDatabases");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectDatabases_Name",
                table: "ProjectDatabases",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DatabaseBackups_ProjectId",
                table: "DatabaseBackups",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectDatabaseLinks_DatabaseId",
                table: "ProjectDatabaseLinks",
                column: "DatabaseId");

            migrationBuilder.AddForeignKey(
                name: "FK_DatabaseBackups_Projects_ProjectId",
                table: "DatabaseBackups",
                column: "ProjectId",
                principalTable: "Projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DatabaseBackups_Projects_ProjectId",
                table: "DatabaseBackups");

            migrationBuilder.DropIndex(
                name: "IX_ProjectDatabases_Name",
                table: "ProjectDatabases");

            migrationBuilder.DropIndex(
                name: "IX_DatabaseBackups_ProjectId",
                table: "DatabaseBackups");

            migrationBuilder.AddColumn<string>(
                name: "MaskedColumns",
                table: "ProjectDatabases",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "ProjectDatabases",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql("""
                EXEC(N'
                IF EXISTS (
                    SELECT d.Id FROM ProjectDatabases AS d LEFT JOIN ProjectDatabaseLinks AS l ON l.DatabaseId = d.Id
                    GROUP BY d.Id HAVING COUNT(l.DatabaseId) <> 1
                ) OR EXISTS (
                    SELECT 1 FROM DatabaseBackups AS b LEFT JOIN ProjectDatabaseLinks AS l
                        ON l.DatabaseId = b.ProjectDatabaseId AND l.ProjectId = b.ProjectId WHERE l.DatabaseId IS NULL
                )
                THROW 50001, ''Cannot roll back the database catalog while a connection or its backups do not belong to exactly one project.'', 1;

                UPDATE d SET ProjectId = l.ProjectId
                    FROM ProjectDatabases AS d JOIN ProjectDatabaseLinks AS l ON l.DatabaseId = d.Id;
                UPDATE g SET Target = d.Name
                    FROM ApprovalGrants AS g JOIN ProjectDatabases AS d ON d.ProjectId = g.ProjectId AND d.Id = TRY_CONVERT(uniqueidentifier, g.Target)
                    WHERE g.Kind = ''DatabaseWrite'';
                ');
                """);

            migrationBuilder.DropTable(name: "ProjectDatabaseLinks");
            migrationBuilder.DropColumn(name: "ProjectId", table: "DatabaseBackups");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectDatabases_ProjectId_Name",
                table: "ProjectDatabases",
                columns: new[] { "ProjectId", "Name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectDatabases_Projects_ProjectId",
                table: "ProjectDatabases",
                column: "ProjectId",
                principalTable: "Projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
