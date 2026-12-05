using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PresApp.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Shaft Rotation ITR (Form SR1): its ITR No. and rotations per asset (apart from the gate form Record No.), the
    /// disciplines that have it, and the project number of each plant. The gate form of rotating equipment gets the RTM code.
    /// </summary>
    public partial class Phase25ShaftRotationItr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProjectNo",
                table: "Plant",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasShaftRotation",
                table: "Discipline",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "AssetFormRecord",
                columns: table => new
                {
                    AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RecordNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastRun = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetFormRecord", x => new { x.AssetId, x.Kind });
                    table.ForeignKey(
                        name: "FK_AssetFormRecord_Asset_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Asset",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AssetFormRun",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Run = table.Column<int>(type: "int", nullable: false),
                    RecordNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PrintedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PrintedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetFormRun", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AssetFormRun_Asset_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Asset",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssetFormRecord_RecordNo",
                table: "AssetFormRecord",
                column: "RecordNo");

            migrationBuilder.CreateIndex(
                name: "IX_AssetFormRun_AssetId_Kind_Run",
                table: "AssetFormRun",
                columns: new[] { "AssetId", "Kind", "Run" });

            // Agreed with the client (Dec 2026); an admin changes them in Admin → Gate forms.
            migrationBuilder.Sql("UPDATE [Discipline] SET [HasShaftRotation] = 1 WHERE [Name] IN ('Rotating', 'Rotating / Mechanical', 'Package Mechanical')");
            migrationBuilder.Sql("UPDATE [Discipline] SET [RecordNoCode] = 'RTM' WHERE [Name] = 'Rotating' AND [RecordNoCode] IS NULL");
            migrationBuilder.Sql("UPDATE [Plant] SET [ProjectNo] = 'PE-113A' WHERE [Name] = 'Habshan - 5'");
            migrationBuilder.Sql("UPDATE [Plant] SET [ProjectNo] = 'PE-113B' WHERE [Name] = 'Habshan - 0'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssetFormRecord");

            migrationBuilder.DropTable(
                name: "AssetFormRun");

            migrationBuilder.DropColumn(
                name: "ProjectNo",
                table: "Plant");

            migrationBuilder.DropColumn(
                name: "HasShaftRotation",
                table: "Discipline");
        }
    }
}
