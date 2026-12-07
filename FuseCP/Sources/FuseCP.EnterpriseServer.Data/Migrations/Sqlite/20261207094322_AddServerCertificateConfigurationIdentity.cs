using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.Sqlite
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
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ServerCertificateConfigurationStates",
                columns: table => new
                {
                    ServerID = table.Column<int>(type: "INTEGER", nullable: false),
                    ConfigurationIdentity = table.Column<Guid>(type: "TEXT", nullable: false)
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
                name: "ServerCertificateConfigurationStates");

            migrationBuilder.DropColumn(
                name: "TargetConfigurationIdentity",
                table: "ServerCertificateOperations");
        }
    }
}
