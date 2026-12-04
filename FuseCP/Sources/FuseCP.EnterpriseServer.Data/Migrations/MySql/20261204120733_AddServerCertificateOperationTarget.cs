using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class AddServerCertificateOperationTarget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TargetHelperIdentity",
                table: "ServerCertificateOperations",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "TargetProviderId",
                table: "ServerCertificateOperations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetProviderType",
                table: "ServerCertificateOperations",
                type: "varchar(400)",
                maxLength: 400,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "TargetServerFingerprint",
                table: "ServerCertificateOperations",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "TargetServerUrl",
                table: "ServerCertificateOperations",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "TargetServiceId",
                table: "ServerCertificateOperations",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TargetHelperIdentity",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetProviderId",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetProviderType",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetServerFingerprint",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetServerUrl",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetServiceId",
                table: "ServerCertificateOperations");
        }
    }
}
