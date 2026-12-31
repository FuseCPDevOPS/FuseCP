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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FuseCP.Agent
{
	internal static class ServerAuthenticationOverlayWriter
	{
		internal static void Write(string hashedSharedSecret, bool allowLegacyPasswordAuthentication, string targetPath)
		{
			var overlay = new JObject(
				new JProperty("Agent", new JObject(
					new JProperty("Password", hashedSharedSecret),
					new JProperty("AllowLegacyPasswordAuthentication", allowLegacyPasswordAuthentication)
				)),
				new JProperty("Server", new JObject(
					new JProperty("Password", hashedSharedSecret),
					new JProperty("AllowLegacyPasswordAuthentication", allowLegacyPasswordAuthentication)
				))
			);

			try
			{
				string directoryPath = Path.GetDirectoryName(targetPath);
				if (!string.IsNullOrWhiteSpace(directoryPath))
					Directory.CreateDirectory(directoryPath);

				File.WriteAllText(targetPath, overlay.ToString(Formatting.Indented));
			}
			catch (UnauthorizedAccessException ex)
			{
				throw new InvalidOperationException(
					$"Unable to write hardened authentication settings to '{targetPath}'. " +
					$"Ensure the IIS application pool identity has Modify permission on that file.", ex);
			}
			catch (IOException ex)
			{
				throw new InvalidOperationException(
					$"Unable to write hardened authentication settings to '{targetPath}'.", ex);
			}
		}
	}
}