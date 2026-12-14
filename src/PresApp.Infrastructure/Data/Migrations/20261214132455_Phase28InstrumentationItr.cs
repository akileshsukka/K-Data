using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PresApp.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Instrumentation ITR (Form Y3): its source and documents number per unit (empty), and the Record No. code INST for the
    /// Instrumentation discipline when it has none (a code given by an administrator is kept).
    /// </summary>
    public partial class Phase28InstrumentationItr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InstrumentationDocumentsNo",
                table: "GateFormUnitSetting",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InstrumentationSource",
                table: "GateFormUnitSetting",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.Sql("UPDATE [Discipline] SET [RecordNoCode] = 'INST' WHERE [Name] = 'Instrumentation' AND [RecordNoCode] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous version does not know this form: its uploaded templates would stop the templates page.
            migrationBuilder.Sql("DELETE FROM [GateFormTemplate] WHERE [Kind] = 'Instrumentation'");

            migrationBuilder.DropColumn(
                name: "InstrumentationDocumentsNo",
                table: "GateFormUnitSetting");

            migrationBuilder.DropColumn(
                name: "InstrumentationSource",
                table: "GateFormUnitSetting");
        }
    }
}
