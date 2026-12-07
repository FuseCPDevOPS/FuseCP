// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Globalization;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FuseCP.EnterpriseServer.Data.Migrations.SqlServer
{
    internal static class SqlServerProviderMigrationSql
    {
        internal static void DeleteUnusedProviders(MigrationBuilder migrationBuilder, int[] providerIds)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            ArgumentNullException.ThrowIfNull(providerIds);

            string ids = string.Join(", ", providerIds);
            migrationBuilder.Sql(
                $"DELETE FROM [ServiceDefaultProperties] WHERE [ProviderID] IN ({ids}) " +
                "AND NOT EXISTS (SELECT 1 FROM [Services] WHERE [Services].[ProviderID] = [ServiceDefaultProperties].[ProviderID]);");
            migrationBuilder.Sql(
                $"DELETE FROM [Providers] WHERE [ProviderID] IN ({ids}) " +
                "AND NOT EXISTS (SELECT 1 FROM [Services] WHERE [Services].[ProviderID] = [Providers].[ProviderID]);");
        }

        internal static void InsertMissingProviders(MigrationBuilder migrationBuilder, object[,] providers)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            ArgumentNullException.ThrowIfNull(providers);

            for (int row = 0; row < providers.GetLength(0); row++)
            {
                string values = string.Join(", ", new[]
                {
                    SqlLiteral(providers[row, 0]),
                    SqlLiteral(providers[row, 1]),
                    SqlLiteral(providers[row, 2]),
                    SqlLiteral(providers[row, 3]),
                    SqlLiteral(providers[row, 4]),
                    SqlLiteral(providers[row, 5]),
                    SqlLiteral(providers[row, 6])
                });

                migrationBuilder.Sql(
                    $"IF NOT EXISTS (SELECT 1 FROM [dbo].[Providers] WHERE [ProviderID] = {SqlLiteral(providers[row, 0])}) " +
                    "BEGIN " +
                    "INSERT INTO [dbo].[Providers] ([ProviderID], [DisableAutoDiscovery], [DisplayName], [EditorControl], [GroupID], [ProviderName], [ProviderType]) " +
                    $"VALUES ({values}); " +
                    "END;");
            }
        }

        private static string SqlLiteral(object value)
        {
            return value switch
            {
                null => "NULL",
                bool boolean => boolean ? "1" : "0",
                int integer => integer.ToString(CultureInfo.InvariantCulture),
                string text => "N'" + text.Replace("'", "''") + "'",
                _ => throw new ArgumentException($"Unsupported SQL Server provider seed type: {value.GetType().FullName}.", nameof(value))
            };
        }
    }
}
