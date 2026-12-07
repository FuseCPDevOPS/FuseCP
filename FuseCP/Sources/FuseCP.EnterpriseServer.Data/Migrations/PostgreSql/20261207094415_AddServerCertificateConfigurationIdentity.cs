using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddServerCertificateConfigurationIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TargetConfigurationIdentity",
                schema: "public",
                table: "ServerCertificateOperations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ServerCertificateConfigurationStates",
                schema: "public",
                columns: table => new
                {
                    ServerID = table.Column<int>(type: "integer", nullable: false),
                    ConfigurationIdentity = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerCertificateConfigurationStates", x => x.ServerID);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServerCertificateConfigurationStates",
                schema: "public");

            migrationBuilder.DropColumn(
                name: "TargetConfigurationIdentity",
                schema: "public",
                table: "ServerCertificateOperations");
        }
    }
}
