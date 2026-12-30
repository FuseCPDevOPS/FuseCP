using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.Core.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class FixRetiredLyncTableReferencesInSqlObjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SqlScript("FixRetiredLyncTableReferencesInSqlObjects.sql");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
