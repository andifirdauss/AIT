using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AIThread.Data.Migrations
{
    /// <inheritdoc />
    public partial class NodeGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ActiveNodeGroupId",
                table: "SystemSettings",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NodeGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NodeGroupMembers",
                columns: table => new
                {
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NodeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeGroupMembers", x => new { x.GroupId, x.NodeId });
                    table.ForeignKey(
                        name: "FK_NodeGroupMembers_NodeGroups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "NodeGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_NodeGroupMembers_Nodes_NodeId",
                        column: x => x.NodeId,
                        principalTable: "Nodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NodeGroupSkills",
                columns: table => new
                {
                    GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SkillId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Order = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NodeGroupSkills", x => new { x.GroupId, x.SkillId });
                    table.ForeignKey(
                        name: "FK_NodeGroupSkills_NodeGroups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "NodeGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_NodeGroupSkills_Skills_SkillId",
                        column: x => x.SkillId,
                        principalTable: "Skills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SystemSettings_ActiveNodeGroupId",
                table: "SystemSettings",
                column: "ActiveNodeGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_NodeGroupMembers_NodeId",
                table: "NodeGroupMembers",
                column: "NodeId");

            migrationBuilder.CreateIndex(
                name: "IX_NodeGroups_Name",
                table: "NodeGroups",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NodeGroupSkills_SkillId",
                table: "NodeGroupSkills",
                column: "SkillId");

            migrationBuilder.AddForeignKey(
                name: "FK_SystemSettings_NodeGroups_ActiveNodeGroupId",
                table: "SystemSettings",
                column: "ActiveNodeGroupId",
                principalTable: "NodeGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SystemSettings_NodeGroups_ActiveNodeGroupId",
                table: "SystemSettings");

            migrationBuilder.DropTable(
                name: "NodeGroupMembers");

            migrationBuilder.DropTable(
                name: "NodeGroupSkills");

            migrationBuilder.DropTable(
                name: "NodeGroups");

            migrationBuilder.DropIndex(
                name: "IX_SystemSettings_ActiveNodeGroupId",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "ActiveNodeGroupId",
                table: "SystemSettings");
        }
    }
}
