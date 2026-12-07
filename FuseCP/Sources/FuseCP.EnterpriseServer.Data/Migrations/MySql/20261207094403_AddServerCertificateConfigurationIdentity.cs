using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class AddServerCertificateConfigurationIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TargetConfigurationIdentity",
                table: "ServerCertificateOperations",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateTable(
                name: "ServerCertificateConfigurationStates",
                columns: table => new
                {
                    ServerID = table.Column<int>(type: "int", nullable: false),
                    ConfigurationIdentity = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerCertificateConfigurationStates", x => x.ServerID);
                })
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServerCertificateConfigurationStates");

            migrationBuilder.DropColumn(
                name: "TargetConfigurationIdentity",
                table: "ServerCertificateOperations");
        }
    }
}
