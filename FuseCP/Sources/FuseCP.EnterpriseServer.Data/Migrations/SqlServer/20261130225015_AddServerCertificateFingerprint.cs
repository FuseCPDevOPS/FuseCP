using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddServerCertificateFingerprint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "IF COL_LENGTH(N'dbo.Servers', N'CertificateFingerprint') IS NULL " +
                "ALTER TABLE [dbo].[Servers] ADD [CertificateFingerprint] nvarchar(255) NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "IF COL_LENGTH(N'dbo.Servers', N'CertificateFingerprint') IS NOT NULL " +
                "ALTER TABLE [dbo].[Servers] DROP COLUMN [CertificateFingerprint];");
        }
    }
}
