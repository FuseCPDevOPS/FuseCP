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
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FuseCP.EnterpriseServer.Data.Migrations;

internal static class ServerCertificateWriterGuardMigrationSql
{
	private const string StatementSeparator = "-- FUSECP:STATEMENT";

	internal static void Up(MigrationBuilder migrationBuilder, string provider) =>
		Apply(migrationBuilder, provider, "up");

	internal static void Down(MigrationBuilder migrationBuilder, string provider) =>
		Apply(migrationBuilder, provider, "down");

	private static void Apply(MigrationBuilder migrationBuilder, string provider, string direction)
	{
		ArgumentNullException.ThrowIfNull(migrationBuilder);
		string suffix = $"Migrations.WriterGuards.{provider}.{direction}.sql";
		string resource = Assembly.GetExecutingAssembly().GetManifestResourceNames()
			.SingleOrDefault(name => name.EndsWith(suffix, StringComparison.Ordinal))
			?? throw new InvalidOperationException($"The embedded writer-guard SQL resource '{suffix}' is missing.");

		using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
			?? throw new InvalidOperationException($"The embedded writer-guard SQL resource '{resource}' could not be opened.");
		using var reader = new StreamReader(stream);
		string sql = reader.ReadToEnd();
		foreach (string statement in sql.Split(StatementSeparator, StringSplitOptions.RemoveEmptyEntries)
			.Select(statement => statement.Trim())
			.Where(statement => statement.Length > 0))
		{
			string command = provider == "SqlServer" &&
				statement.StartsWith("CREATE TRIGGER", StringComparison.OrdinalIgnoreCase)
					? $"EXEC(N'{statement.Replace("'", "''", StringComparison.Ordinal)}')"
					: statement;
			migrationBuilder.Sql(command);
		}
	}
}
