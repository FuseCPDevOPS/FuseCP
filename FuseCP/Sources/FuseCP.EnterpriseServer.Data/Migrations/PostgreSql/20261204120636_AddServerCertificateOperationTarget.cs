using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddServerCertificateOperationTarget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TargetHelperIdentity",
                schema: "public",
                table: "ServerCertificateOperations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetProviderId",
                schema: "public",
                table: "ServerCertificateOperations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetProviderType",
                schema: "public",
                table: "ServerCertificateOperations",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetServerFingerprint",
                schema: "public",
                table: "ServerCertificateOperations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetServerUrl",
                schema: "public",
                table: "ServerCertificateOperations",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetServiceId",
                schema: "public",
                table: "ServerCertificateOperations",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TargetHelperIdentity",
                schema: "public",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetProviderId",
                schema: "public",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetProviderType",
                schema: "public",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetServerFingerprint",
                schema: "public",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetServerUrl",
                schema: "public",
                table: "ServerCertificateOperations");

            migrationBuilder.DropColumn(
                name: "TargetServiceId",
                schema: "public",
                table: "ServerCertificateOperations");
        }
    }
}
