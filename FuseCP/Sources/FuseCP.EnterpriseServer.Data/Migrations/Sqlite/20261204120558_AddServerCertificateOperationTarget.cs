using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.Sqlite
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
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetProviderId",
                table: "ServerCertificateOperations",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetProviderType",
                table: "ServerCertificateOperations",
                type: "TEXT",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetServerFingerprint",
                table: "ServerCertificateOperations",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetServerUrl",
                table: "ServerCertificateOperations",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetServiceId",
                table: "ServerCertificateOperations",
                type: "INTEGER",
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
