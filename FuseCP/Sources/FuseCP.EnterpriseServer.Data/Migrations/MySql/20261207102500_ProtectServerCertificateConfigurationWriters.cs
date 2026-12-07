using FuseCP.EnterpriseServer.Data.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.MySql;

[DbContext(typeof(MySqlDbContext))]
[Migration("20261207102500_ProtectServerCertificateConfigurationWriters")]
public partial class ProtectServerCertificateConfigurationWriters : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder) =>
		ServerCertificateWriterGuardMigrationSql.Up(migrationBuilder, "MySql");

	protected override void Down(MigrationBuilder migrationBuilder) =>
		ServerCertificateWriterGuardMigrationSql.Down(migrationBuilder, "MySql");

	protected override void BuildTargetModel(ModelBuilder modelBuilder) { }
}
