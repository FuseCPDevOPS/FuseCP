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

namespace FuseCP.Providers.Common
{
	/// <summary>
	/// Per-component release marker persisted by update helpers after a successful apply so version
	/// readers can report the exact installed release tag — including pre-release suffixes that
	/// assembly file versions and some platform installs cannot carry. Readers fall back to package
	/// manager or assembly metadata whenever no marker exists. File naming convention:
	/// ".fusecp-&lt;component&gt;.version" inside the component install directory.
	/// </summary>
	public static class ReleaseVersionMarker
	{
		public static string GetFileName(string component) =>
			".fusecp-" + (component ?? string.Empty).Trim().ToLowerInvariant() + ".version";

		public static string Read(string directory, string component)
		{
			try
			{
				if (string.IsNullOrWhiteSpace(directory))
					return null;
				var path = Path.Join(directory, GetFileName(component));
				if (!File.Exists(path))
					return null;
				var value = File.ReadAllText(path).Trim();
				return value.Length == 0 ? null : value;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		public static bool Write(string directory, string component, string version)
		{
			try
			{
				if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(version))
					return false;
				Directory.CreateDirectory(directory);
				File.WriteAllText(Path.Join(directory, GetFileName(component)), version.Trim());
				return true;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return false;
			}
		}
	}
}