using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PresApp.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Instruments accepted with Form Y3 (units 31, 32, 41 and 42) have 10 steps: G9 and G10 are added (empty) and the units are
    /// marked. No gate, comment, date or document that exists is changed. An instrument that had its 8 steps closed stops counting
    /// as closed until steps 9 and 10 are filled.
    /// </summary>
    public partial class Phase27InstrumentationSteps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_GateDocumentation_Gate",
                table: "GateDocumentation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentLink_Gate",
                table: "DocumentLink");

            migrationBuilder.AddColumn<bool>(
                name: "HasInstrumentationItr",
                table: "Unit",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "G10Comments",
                table: "AssetPreservation",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "G10Status",
                table: "AssetPreservation",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "G9Comments",
                table: "AssetPreservation",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "G9Status",
                table: "AssetPreservation",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_GateDocumentation_Gate",
                table: "GateDocumentation",
                sql: "[Gate] BETWEEN 1 AND 10");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentLink_Gate",
                table: "DocumentLink",
                sql: "[Gate] IS NULL OR [Gate] BETWEEN 1 AND 10");

            migrationBuilder.CreateIndex(
                name: "IX_AssetPreservation_G10Status",
                table: "AssetPreservation",
                column: "G10Status");

            migrationBuilder.CreateIndex(
                name: "IX_AssetPreservation_G9Status",
                table: "AssetPreservation",
                column: "G9Status");

            // EXEC: in a script the batch is compiled before the column exists.
            migrationBuilder.Sql("EXEC(N'UPDATE [Unit] SET [HasInstrumentationItr] = 1 WHERE [Number] IN (31, 32, 41, 42)')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Steps 9 and 10 have no place in the previous version: signed documents stay linked to the asset, without the gate.
            migrationBuilder.Sql("UPDATE [AssetPreservation] SET [CurrentGate] = 'G8' WHERE [CurrentGate] IN ('G9', 'G10')");
            migrationBuilder.Sql("DELETE FROM [GateDocumentation] WHERE [Gate] > 8");
            migrationBuilder.Sql("UPDATE [DocumentLink] SET [Gate] = NULL WHERE [Gate] > 8");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GateDocumentation_Gate",
                table: "GateDocumentation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentLink_Gate",
                table: "DocumentLink");

            migrationBuilder.DropIndex(
                name: "IX_AssetPreservation_G10Status",
                table: "AssetPreservation");

            migrationBuilder.DropIndex(
                name: "IX_AssetPreservation_G9Status",
                table: "AssetPreservation");

            migrationBuilder.DropColumn(
                name: "HasInstrumentationItr",
                table: "Unit");

            migrationBuilder.DropColumn(
                name: "G10Comments",
                table: "AssetPreservation");

            migrationBuilder.DropColumn(
                name: "G10Status",
                table: "AssetPreservation");

            migrationBuilder.DropColumn(
                name: "G9Comments",
                table: "AssetPreservation");

            migrationBuilder.DropColumn(
                name: "G9Status",
                table: "AssetPreservation");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GateDocumentation_Gate",
                table: "GateDocumentation",
                sql: "[Gate] BETWEEN 1 AND 8");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentLink_Gate",
                table: "DocumentLink",
                sql: "[Gate] IS NULL OR [Gate] BETWEEN 1 AND 8");
        }
    }
}
