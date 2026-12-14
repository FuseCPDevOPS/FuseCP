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
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace FuseCP.UniversalInstaller
{
	[JsonConverter(typeof(StringEnumConverter))]
	public enum ReleaseSource { GitHub, StableMirror, OfflineBundle }

	public class ProxySettings
	{
		public string Address { get; set; }
		public string Username { get; set; }
		public string Password { get; set; }
	}

	public interface IReleaseSourceSettings
	{
		ReleaseSource ReleaseSource { get; }
		bool IncludePrereleases { get; }
		ProxySettings Proxy { get; }
		string GitHubUrl { get; }
		List<ComponentInfo> InstalledComponents { get; }
	}
}