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
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace FuseCP.UniversalInstaller;

public sealed class IisApplicationLayout
{
	private IisApplicationLayout(string contentRoot, string assemblyPath)
	{
		ContentRoot = contentRoot;
		AssemblyPath = assemblyPath;
	}

	public string ContentRoot { get; }
	public string AssemblyPath { get; }

	public static IisApplicationLayout FindNet10(string installPath, CommonSettings settings)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(installPath);
		var assembly = settings switch
		{
			ServerSettings => "FuseCP.Server",
			EnterpriseServerSettings => "FuseCP.EnterpriseServer",
			WebPortalSettings => "FuseCP.WebPortal",
			WebDavPortalSettings => "FuseCP.WebDavPortal",
			_ => throw new ArgumentException("Unsupported IIS component.", nameof(settings))
		};
		var root = Path.GetFullPath(installPath);
		var folders = new[] { root, Path.Combine(root, "bin"), Path.Combine(root, "bin_dotnet") };
		var assemblies = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		foreach (var folder in folders)
		{
			var runtimeConfig = Path.Combine(folder, assembly + ".runtimeconfig.json");
			if (!File.Exists(runtimeConfig)) continue;
			var runtime = JObject.Parse(File.ReadAllText(runtimeConfig));
			if (!string.Equals((string)runtime["runtimeOptions"]?["tfm"], "net10.0", StringComparison.OrdinalIgnoreCase))
				continue;
			var assemblyPath = Path.Combine(folder, assembly + ".dll");
			if (!File.Exists(assemblyPath))
				throw new FileNotFoundException($"The .NET 10 component assembly was not found: {assemblyPath}", assemblyPath);
			assemblies.Add(assemblyPath);
		}
		if (assemblies.Count == 0) return null;

		foreach (var folder in folders)
		{
			if (settings is WebPortalSettings && folder != root) break;
			var configPath = Path.Combine(folder, "Web.config");
			if (!File.Exists(configPath)) continue;
			var config = XElement.Load(configPath);
			var sections = new[] { config.Element("system.webServer") }
				.Concat(config.Elements("location")
					.Where(location => (string)location.Attribute("path") is "." or "")
					.Select(location => location.Element("system.webServer")));
			foreach (var section in sections.Where(section => section != null))
			{
				var host = section.Element("aspNetCore");
				var handler = section.Element("handlers")?.Elements("add").Any(element =>
					string.Equals((string)element.Attribute("modules"), "AspNetCoreModuleV2", StringComparison.OrdinalIgnoreCase));
				if (host == null || handler != true) continue;

				var process = ((string)host.Attribute("processPath") ?? "").Replace('\\', Path.DirectorySeparatorChar);
				var executable = Path.GetFileName(process);
				if (!string.Equals(executable, "dotnet", StringComparison.OrdinalIgnoreCase) &&
					!string.Equals(executable, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
					continue;
				var arguments = (string)host.Attribute("arguments") ?? "";
				var match = Regex.Match(arguments, "^\\s*(?:\"(?<path>[^\"]+)\"|(?<path>\\S+))(?:\\s|$)");
				if (!match.Success) continue;
				var assemblyPath = match.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar);
				assemblyPath = Path.GetFullPath(assemblyPath, folder);
				if (assemblies.Contains(assemblyPath)) return new IisApplicationLayout(folder, assemblyPath);
			}
		}

		throw new InvalidDataException($"No IIS ASP.NET Core Web.config points to the .NET 10 {assembly} assembly under '{root}'.");
	}
}
