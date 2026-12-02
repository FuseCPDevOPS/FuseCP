using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FuseCP.EnterpriseServer.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddServerCertificateEnrollments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ServerCertificateEnrollments",
                schema: "public",
                columns: table => new
                {
                    ID = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ServerID = table.Column<int>(type: "integer", nullable: false),
                    ServerName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ServerUrl = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    KeyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Certificate = table.Column<byte[]>(type: "bytea", nullable: false),
                    AuthorityCertificate = table.Column<byte[]>(type: "bytea", nullable: false),
                    CertificateThumbprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AuthorityThumbprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IssuedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NotBeforeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NotAfterUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerCertificateEnrollments", x => x.ID);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServerCertificateEnrollments_KeyId",
                schema: "public",
                table: "ServerCertificateEnrollments",
                column: "KeyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServerCertificateEnrollments_ServerId",
                schema: "public",
                table: "ServerCertificateEnrollments",
                column: "ServerID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServerCertificateEnrollments",
                schema: "public");
        }
    }
}
