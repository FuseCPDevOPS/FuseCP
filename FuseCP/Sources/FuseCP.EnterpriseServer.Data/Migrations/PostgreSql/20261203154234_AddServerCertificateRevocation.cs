using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddServerCertificateRevocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RevokedByUserId",
                schema: "public",
                table: "ServerCertificateEnrollments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RevokedUtc",
                schema: "public",
                table: "ServerCertificateEnrollments",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RevokedByUserId",
                schema: "public",
                table: "ServerCertificateEnrollments");

            migrationBuilder.DropColumn(
                name: "RevokedUtc",
                schema: "public",
                table: "ServerCertificateEnrollments");
        }
    }
}
