// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FuseCP.Server
{
	internal static class ServerAuthenticationSettingsPath
	{
		internal static string Resolve(string overridePath, IEnumerable<string> candidateDirectories)
		{
			if (overridePath != null)
				return overridePath;

			string[] directories = candidateDirectories
				.Where(d => !string.IsNullOrWhiteSpace(d))
				.Select(Path.GetFullPath)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToArray();
			const string fileName = "appsettings.hardened.json";
			string directory = directories.FirstOrDefault(d => File.Exists(Path.Join(d, fileName))) ?? directories[0];
			return Path.Join(directory, fileName);
		}
	}
}
