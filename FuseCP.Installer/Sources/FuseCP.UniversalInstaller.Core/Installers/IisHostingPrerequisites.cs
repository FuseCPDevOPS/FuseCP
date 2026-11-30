// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace FuseCP.UniversalInstaller;

public static class IisHostingPrerequisites
{
	private const string ModuleName = "AspNetCoreModuleV2";

	public static void RequireHostingBundle(string runtimeDirectory, string applicationHostConfig)
	{
		if (!CheckAspNetCoreRuntime(runtimeDirectory, out var runtimeDetails))
			throw new InvalidOperationException(runtimeDetails);
		if (!File.Exists(applicationHostConfig))
			throw new InvalidOperationException($"IIS configuration was not found at '{applicationHostConfig}'. Install IIS, then install or repair the .NET 10 Hosting Bundle.");
		if (!CheckAspNetCoreModule(applicationHostConfig, out var moduleDetails))
			throw new InvalidOperationException(moduleDetails);
	}

	public static bool CheckAspNetCoreRuntime(string runtimeDirectory, out string details)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(runtimeDirectory);
		var runtimeFamily = Directory.GetParent(Path.TrimEndingDirectorySeparator(runtimeDirectory));
		var sharedDirectory = runtimeFamily?.Parent
			?? throw new InvalidOperationException("Could not determine the shared .NET runtime directory.");
		var aspNetDirectory = Path.Combine(sharedDirectory.FullName, "Microsoft.AspNetCore.App");
		var version = Directory.Exists(aspNetDirectory)
			? Directory.EnumerateDirectories(aspNetDirectory)
				.Select(path => new { Path = path, Valid = Version.TryParse(Path.GetFileName(path), out var parsed), Version = parsed })
				.Where(item => item.Valid && item.Version.Major == 10 && item.Version.Build >= 0 &&
					File.Exists(Path.Combine(item.Path, "Microsoft.AspNetCore.App.runtimeconfig.json")))
				.Select(item => item.Version)
				.OrderByDescending(item => item)
				.FirstOrDefault()
			: null;

		if (version == null)
		{
			details = $".NET 10 ASP.NET Core Runtime ({RuntimeInformation.ProcessArchitecture}) was not found in {aspNetDirectory}. " +
				"Install the matching .NET 10 Hosting Bundle, then restart the installer.";
			return false;
		}

		details = $".NET ASP.NET Core Runtime {version} ({RuntimeInformation.ProcessArchitecture}) is installed.";
		return true;
	}

	public static bool CheckAspNetCoreModule(string applicationHostConfig, out string details)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(applicationHostConfig);
		var configuration = XDocument.Load(applicationHostConfig).Root
			?? throw new InvalidDataException("IIS configuration has no root element.");
		var webServer = configuration.Element("system.webServer")
			?? throw new InvalidDataException("IIS configuration does not contain system.webServer.");
		var module = webServer.Element("globalModules")?.Elements("add")
			.FirstOrDefault(element => string.Equals((string)element.Attribute("name"), ModuleName, StringComparison.OrdinalIgnoreCase));
		if (module == null)
		{
			details = "IIS does not have AspNetCoreModuleV2 registered. Install or repair the .NET 10 Hosting Bundle after installing IIS.";
			return false;
		}

		var image = (string)module.Attribute("image");
		if (string.IsNullOrWhiteSpace(image))
			throw new InvalidDataException("The IIS AspNetCoreModuleV2 registration has no image path.");
		var expandedImage = Environment.ExpandEnvironmentVariables(image);
		if (!File.Exists(expandedImage))
		{
			details = $"The IIS AspNetCoreModuleV2 file was not found: {expandedImage}. Repair the .NET 10 Hosting Bundle.";
			return false;
		}

		var moduleSections = new[] { webServer.Element("modules") }
			.Concat(configuration.Elements("location")
				.Where(location => string.IsNullOrEmpty((string)location.Attribute("path")))
				.Select(location => location.Element("system.webServer")?.Element("modules")))
			.Where(section => section != null);
		var enabled = false;
		foreach (var entry in moduleSections.SelectMany(section => section.Elements()))
		{
			if (entry.Name == "clear") enabled = false;
			else if (string.Equals((string)entry.Attribute("name"), ModuleName, StringComparison.OrdinalIgnoreCase))
			{
				if (entry.Name == "add") enabled = true;
				else if (entry.Name == "remove") enabled = false;
			}
		}
		if (!enabled)
		{
			details = "AspNetCoreModuleV2 is registered but is not enabled in the IIS global modules list. Repair the .NET 10 Hosting Bundle.";
			return false;
		}

		details = $"IIS AspNetCoreModuleV2 is registered and enabled ({expandedImage}).";
		return true;
	}
}
