using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FuseCP.Core.Data.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class MigrateRenamedComponentVocabulary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Component rename data migration: rewrite pre-rename type-qualified
            // vocabulary stored by earlier installs (FuseCP.EnterpriseServer.* ->
            // FuseCP.Core.*). The Ecommerce task types keep their historical
            // namespace by design; only the contiguous FuseCP.EnterpriseServer.
            // token is rewritten, which covers both the controller/task type part
            // and the ", FuseCP.EnterpriseServer.Code" assembly qualifier.
            migrationBuilder.Sql(@"UPDATE ""ScheduleTasks"" SET ""TaskType"" = REPLACE(""TaskType"", 'FuseCP.EnterpriseServer.', 'FuseCP.Core.') WHERE ""TaskType"" LIKE '%FuseCP.EnterpriseServer.%';");
            migrationBuilder.Sql(@"UPDATE ""ResourceGroups"" SET ""GroupController"" = REPLACE(""GroupController"", 'FuseCP.EnterpriseServer.', 'FuseCP.Core.') WHERE ""GroupController"" LIKE '%FuseCP.EnterpriseServer.%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Reverse of the component rename vocabulary rewrite.
            migrationBuilder.Sql(@"UPDATE ""ScheduleTasks"" SET ""TaskType"" = REPLACE(""TaskType"", 'FuseCP.Core.', 'FuseCP.EnterpriseServer.') WHERE ""TaskType"" LIKE '%FuseCP.Core.%';");
            migrationBuilder.Sql(@"UPDATE ""ResourceGroups"" SET ""GroupController"" = REPLACE(""GroupController"", 'FuseCP.Core.', 'FuseCP.EnterpriseServer.') WHERE ""GroupController"" LIKE '%FuseCP.Core.%';");
        }
    }
}