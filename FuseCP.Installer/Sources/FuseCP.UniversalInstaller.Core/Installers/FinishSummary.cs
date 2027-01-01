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

using System.Collections.Generic;

namespace FuseCP.UniversalInstaller;

/// <summary>
/// Builds the one-time record-values section of the installer finish summary so every UI renders
/// identical content. Values listed here are not recoverable after the wizard closes; secrets that
/// are persisted elsewhere (for example the Server certificate fingerprint, which is written to
/// ProgramData and the setup log) are intentionally not duplicated in this block.
/// </summary>
public static class FinishSummary
{
	public static IReadOnlyList<string> BuildRecordValues(InstallerSettings settings)
	{
		var lines = new List<string>();
		if (settings == null)
			return lines;
		var serverPassword = settings.Server?.ServerPasswordDisplay;
		var adminPassword = settings.EnterpriseServer?.ServerAdminPasswordDisplay;
		if (string.IsNullOrEmpty(serverPassword) && string.IsNullOrEmpty(adminPassword))
			return lines;
		lines.Add("");
		lines.Add("Record these values now. They are shown only once:");
		if (!string.IsNullOrEmpty(serverPassword))
			lines.Add($"- Server password: {serverPassword}");
		if (!string.IsNullOrEmpty(adminPassword))
			lines.Add($"- Core administrator (serveradmin) password: {adminPassword}");
		return lines;
	}
}