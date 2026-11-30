// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Xml.Linq;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class IisHostingPrerequisitesTests
{
	[TestMethod]
	public void RuntimeCheckRequiresCompleteStableNet10Runtime()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-runtime-check-{Guid.NewGuid():N}");
		var shared = Path.Combine(root, "shared");
		var runtime = Path.Combine(shared, "Microsoft.NETCore.App", "10.0.1");
		var aspNet = Path.Combine(shared, "Microsoft.AspNetCore.App");
		try
		{
			Directory.CreateDirectory(runtime);
			Directory.CreateDirectory(Path.Combine(aspNet, "10.0.2"));
			Directory.CreateDirectory(Path.Combine(aspNet, "10.0.3-preview.1"));
			File.WriteAllText(Path.Combine(aspNet, "10.0.3-preview.1", "Microsoft.AspNetCore.App.runtimeconfig.json"), "{}");
			Assert.IsFalse(IisHostingPrerequisites.CheckAspNetCoreRuntime(runtime, out var missing));
			StringAssert.Contains(missing, ".NET 10 ASP.NET Core Runtime");

			File.WriteAllText(Path.Combine(aspNet, "10.0.2", "Microsoft.AspNetCore.App.runtimeconfig.json"), "{}");
			Assert.IsTrue(IisHostingPrerequisites.CheckAspNetCoreRuntime(runtime, out var installed));
			StringAssert.Contains(installed, "10.0.2");
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void ModuleCheckValidatesRegistrationFileAndRootLocation()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-iis-check-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var config = Path.Combine(root, "applicationHost.config");
		var moduleFile = Path.Combine(root, "aspnetcorev2.dll");
		try
		{
			void SaveConfig(bool registered, params XElement[] entries)
			{
				new XDocument(new XElement("configuration",
					new XElement("system.webServer",
						new XElement("globalModules", registered
							? new XElement("add", new XAttribute("name", "AspNetCoreModuleV2"), new XAttribute("image", moduleFile))
							: null)),
					new XElement("location", new XAttribute("path", ""),
						new XElement("system.webServer", new XElement("modules", entries))))).Save(config);
			}

			SaveConfig(false);
			Assert.IsFalse(IisHostingPrerequisites.CheckAspNetCoreModule(config, out var unregistered));
			StringAssert.Contains(unregistered, "not have AspNetCoreModuleV2 registered");
			SaveConfig(true);
			Assert.IsFalse(IisHostingPrerequisites.CheckAspNetCoreModule(config, out var missingFile));
			StringAssert.Contains(missingFile, "file was not found");
			File.WriteAllText(moduleFile, "test");
			Assert.IsFalse(IisHostingPrerequisites.CheckAspNetCoreModule(config, out var disabled));
			StringAssert.Contains(disabled, "not enabled");
			SaveConfig(true, new XElement("add", new XAttribute("name", "AspNetCoreModuleV2")));
			Assert.IsTrue(IisHostingPrerequisites.CheckAspNetCoreModule(config, out _));
			SaveConfig(true, new XElement("add", new XAttribute("name", "AspNetCoreModuleV2")), new XElement("clear"));
			Assert.IsFalse(IisHostingPrerequisites.CheckAspNetCoreModule(config, out _));
			File.Delete(config);
			Assert.Throws<FileNotFoundException>(() => IisHostingPrerequisites.CheckAspNetCoreModule(config, out _));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void HostingBundleRequirementReportsMissingRuntimeAndModule()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-hosting-check-{Guid.NewGuid():N}");
		var runtime = Path.Combine(root, "shared", "Microsoft.NETCore.App", "10.0.1");
		var aspNet = Path.Combine(root, "shared", "Microsoft.AspNetCore.App", "10.0.1");
		var config = Path.Combine(root, "applicationHost.config");
		Directory.CreateDirectory(runtime);
		try
		{
			var missingRuntime = Assert.ThrowsExactly<InvalidOperationException>(() =>
				IisHostingPrerequisites.RequireHostingBundle(runtime, config));
			StringAssert.Contains(missingRuntime.Message, ".NET 10 ASP.NET Core Runtime");

			Directory.CreateDirectory(aspNet);
			File.WriteAllText(Path.Combine(aspNet, "Microsoft.AspNetCore.App.runtimeconfig.json"), "{}");
			var missingIis = Assert.ThrowsExactly<InvalidOperationException>(() =>
				IisHostingPrerequisites.RequireHostingBundle(runtime, config));
			StringAssert.Contains(missingIis.Message, "Install IIS");
			new XDocument(new XElement("configuration", new XElement("system.webServer",
				new XElement("globalModules")))).Save(config);
			var missingModule = Assert.ThrowsExactly<InvalidOperationException>(() =>
				IisHostingPrerequisites.RequireHostingBundle(runtime, config));
			StringAssert.Contains(missingModule.Message, "AspNetCoreModuleV2");

			var module = Path.Combine(root, "aspnetcorev2.dll");
			File.WriteAllText(module, "fixture");
			new XDocument(new XElement("configuration", new XElement("system.webServer",
				new XElement("globalModules", new XElement("add", new XAttribute("name", "AspNetCoreModuleV2"),
					new XAttribute("image", module))),
				new XElement("modules", new XElement("add", new XAttribute("name", "AspNetCoreModuleV2")))))).Save(config);
			IisHostingPrerequisites.RequireHostingBundle(runtime, config);
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}
}
