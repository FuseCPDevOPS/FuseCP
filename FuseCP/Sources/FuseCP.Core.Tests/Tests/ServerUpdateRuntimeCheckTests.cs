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
using FuseCP.Providers.Common;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	[DoNotParallelize]
	public class ServerUpdateRuntimeCheckTests
	{
		private readonly List<string> temporaryDirectories = new List<string>();

		[TestCleanup]
		public void Cleanup()
		{
			foreach (var directory in temporaryDirectories)
			{
				try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
				catch (IOException) { /* best-effort cleanup */ }
			}
		}

		private string NewTempDirectory(string prefix)
		{
			var directory = Path.Join(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory);
			temporaryDirectories.Add(directory);
			return directory;
		}

		private string WriteConfig(string directory, string fileName, string content)
		{
			var path = Path.Join(directory, fileName);
			var parent = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
			File.WriteAllText(path, content);
			return path;
		}

		private static Dictionary<string, List<Version>> Installed(params (string Name, string Version)[] entries)
		{
			var installed = new Dictionary<string, List<Version>>(StringComparer.OrdinalIgnoreCase);
			foreach (var (name, version) in entries)
				installed[name] = new List<Version> { Version.Parse(version) };
			return installed;
		}

		private const string FrameworksConfig = @"{
  ""runtimeOptions"": {
    ""tfm"": ""net10.0"",
    ""frameworks"": [
      { ""name"": ""Microsoft.NETCore.App"", ""version"": ""10.0.0"" },
      { ""name"": ""Microsoft.AspNetCore.App"", ""version"": ""10.0.0"" }
    ]
  }
}";

		#region Payload inspection

		[TestMethod]
		public void FrameworksArrayProducesRequirements()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "FuseCP.Agent.runtimeconfig.json", FrameworksConfig);

			var inspection = ServerUpdateRuntimeCheck.InspectStagedDirectory(directory);

			Assert.AreEqual(StagedRuntimeKind.FrameworkDependent, inspection.Kind);
			Assert.AreEqual(2, inspection.Requirements.Count);
			CollectionAssert.Contains(inspection.Requirements.Select(r => r.Name).ToList(), "Microsoft.AspNetCore.App");
			CollectionAssert.Contains(inspection.Requirements.Select(r => r.Name).ToList(), "Microsoft.NETCore.App");
			Assert.AreEqual(new Version(10, 0, 0), inspection.Requirements.First(r => r.Name == "Microsoft.AspNetCore.App").MinimumVersion);
		}

		[TestMethod]
		public void SingleFrameworkObjectProducesRequirement()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "FuseCP.Core.runtimeconfig.json", @"{
  ""runtimeOptions"": {
    ""tfm"": ""net10.0"",
    ""framework"": { ""name"": ""Microsoft.AspNetCore.App"", ""version"": ""10.0.0"" }
  }
}");

			var inspection = ServerUpdateRuntimeCheck.InspectStagedDirectory(directory);

			Assert.AreEqual(StagedRuntimeKind.FrameworkDependent, inspection.Kind);
			Assert.AreEqual(1, inspection.Requirements.Count);
			Assert.AreEqual("Microsoft.AspNetCore.App", inspection.Requirements[0].Name);
		}

		[TestMethod]
		public void IncludedFrameworksMarksThePayloadSelfContained()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "FuseCP.Agent.runtimeconfig.json", @"{
  ""runtimeOptions"": {
    ""tfm"": ""net10.0"",
    ""includedFrameworks"": [
      { ""name"": ""Microsoft.NETCore.App"", ""version"": ""10.0.11"" }
    ]
  }
}");

			var inspection = ServerUpdateRuntimeCheck.InspectStagedDirectory(directory);

			Assert.AreEqual(StagedRuntimeKind.SelfContained, inspection.Kind);
			Assert.AreEqual(0, inspection.Requirements.Count);
		}

		[TestMethod]
		public void TfmOnlyConfigurationDerivesTheNetCoreRequirement()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "Tool.runtimeconfig.json", @"{ ""runtimeOptions"": { ""tfm"": ""net10.0-windows"" } }");

			var inspection = ServerUpdateRuntimeCheck.InspectStagedDirectory(directory);

			Assert.AreEqual(StagedRuntimeKind.FrameworkDependent, inspection.Kind);
			Assert.AreEqual(1, inspection.Requirements.Count);
			Assert.AreEqual("Microsoft.NETCore.App", inspection.Requirements[0].Name);
			Assert.AreEqual(new Version(10, 0, 0), inspection.Requirements[0].MinimumVersion);
		}

		[TestMethod]
		public void MalformedAndOptionlessConfigurationsDegradeToUndeclared()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "Broken.runtimeconfig.json", "{ not json");
			WriteConfig(directory, "Empty.runtimeconfig.json", @"{ ""other"": true }");

			var inspection = ServerUpdateRuntimeCheck.InspectStagedDirectory(directory);

			Assert.AreEqual(StagedRuntimeKind.Undeclared, inspection.Kind);
		}

		[TestMethod]
		public void DirectoryWithoutConfigurationsIsUndeclared()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "bin/FuseCP.Agent.dll", "not really a dll");

			var inspection = ServerUpdateRuntimeCheck.InspectStagedDirectory(directory);

			Assert.AreEqual(StagedRuntimeKind.Undeclared, inspection.Kind);
			StringAssert.Contains(inspection.Detail, "No *.runtimeconfig.json");
		}

		[TestMethod]
		public void NestedConfigurationsAreDiscoveredAndMergedByHighestVersion()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "bin/FuseCP.Core.runtimeconfig.json", @"{
  ""runtimeOptions"": { ""tfm"": ""net10.0"", ""framework"": { ""name"": ""Microsoft.AspNetCore.App"", ""version"": ""10.0.0"" } }
}");
			WriteConfig(directory, "tools/Helper.runtimeconfig.json", @"{
  ""runtimeOptions"": { ""tfm"": ""net10.0"", ""framework"": { ""name"": ""Microsoft.AspNetCore.App"", ""version"": ""10.0.4"" } }
}");

			var inspection = ServerUpdateRuntimeCheck.InspectStagedDirectory(directory);

			Assert.AreEqual(StagedRuntimeKind.FrameworkDependent, inspection.Kind);
			Assert.AreEqual(1, inspection.Requirements.Count);
			Assert.AreEqual(new Version(10, 0, 4), inspection.Requirements[0].MinimumVersion);
		}

		#endregion

		#region Requirement evaluation

		[TestMethod]
		public void MissingMajorVersionIsReportedAsUnmet()
		{
			var requirements = new[]
			{
				new FrameworkRequirement("Microsoft.NETCore.App", new Version(10, 0, 0)),
				new FrameworkRequirement("Microsoft.AspNetCore.App", new Version(10, 0, 0))
			};
			var installed = Installed(("Microsoft.NETCore.App", "10.0.11"), ("Microsoft.AspNetCore.App", "9.0.8"));

			var unmet = ServerUpdateRuntimeCheck.DescribeUnmetFrameworks(requirements, installed);

			Assert.IsNotNull(unmet);
			StringAssert.Contains(unmet, "Microsoft.AspNetCore.App 10.0.0");
			StringAssert.Contains(unmet, "9.0.8");
			Assert.IsFalse(unmet.Contains("Microsoft.NETCore.App"), "The satisfied framework must not be reported.");
		}

		[TestMethod]
		public void PatchAndMinorRollForwardWithinTheMajorAreSatisfied()
		{
			var requirements = new[] { new FrameworkRequirement(ServerUpdateRuntimeCheck.AspNetCoreAppFrameworkName, new Version(10, 0, 0)) };

			Assert.IsNull(ServerUpdateRuntimeCheck.DescribeUnmetFrameworks(requirements,
				Installed((ServerUpdateRuntimeCheck.AspNetCoreAppFrameworkName, "10.0.11"))));
			Assert.IsNull(ServerUpdateRuntimeCheck.DescribeUnmetFrameworks(requirements,
				Installed((ServerUpdateRuntimeCheck.AspNetCoreAppFrameworkName, "10.1.0"))));
		}

		[TestMethod]
		public void LowerPatchWithinTheRequiredMinorIsUnmet()
		{
			var requirements = new[] { new FrameworkRequirement(ServerUpdateRuntimeCheck.AspNetCoreAppFrameworkName, new Version(10, 0, 5)) };

			var unmet = ServerUpdateRuntimeCheck.DescribeUnmetFrameworks(requirements,
				Installed((ServerUpdateRuntimeCheck.AspNetCoreAppFrameworkName, "10.0.3")));

			Assert.IsNotNull(unmet);
			StringAssert.Contains(unmet, "10.0.5");
			StringAssert.Contains(unmet, "10.0.3");
		}

		[TestMethod]
		public void NoRequirementsNeverReportUnmet()
		{
			Assert.IsNull(ServerUpdateRuntimeCheck.DescribeUnmetFrameworks(new FrameworkRequirement[0], null));
			Assert.IsNull(ServerUpdateRuntimeCheck.DescribeUnmetFrameworks(null, null));
		}

		#endregion

		#region Swap-tree evaluation

		[TestMethod]
		public void EvaluateRefusesWhenTheDeclaredFrameworkIsMissing()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "bin/FuseCP.Agent.runtimeconfig.json", FrameworksConfig);

			var refusal = ServerUpdateRuntimeCheck.EvaluateStagedSwapTree(directory,
				Installed());

			Assert.IsNotNull(refusal);
			StringAssert.Contains(refusal, "Microsoft.AspNetCore.App");
			StringAssert.Contains(refusal, "not installed");
		}

		[TestMethod]
		public void EvaluatePassesWhenEveryRequirementIsSatisfied()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "bin/FuseCP.Agent.runtimeconfig.json", FrameworksConfig);

			var refusal = ServerUpdateRuntimeCheck.EvaluateStagedSwapTree(directory,
				Installed(
					("Microsoft.NETCore.App", "10.0.11"),
					("Microsoft.AspNetCore.App", "10.0.11")));

			Assert.IsNull(refusal);
		}

		[TestMethod]
		public void EvaluatePassesForUndeclaredPayloadsEvenWithNothingInstalled()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "bin/FuseCP.Agent.dll", "payload without runtime configuration");

			Assert.IsNull(ServerUpdateRuntimeCheck.EvaluateStagedSwapTree(directory, Installed()));
		}

		[TestMethod]
		public void EvaluatePassesForSelfContainedPayloadsEvenWithNothingInstalled()
		{
			var directory = NewTempDirectory("fusecp-runtime-check");
			WriteConfig(directory, "FuseCP.Agent.runtimeconfig.json", @"{
  ""runtimeOptions"": { ""tfm"": ""net10.0"", ""includedFrameworks"": [ { ""name"": ""Microsoft.NETCore.App"", ""version"": ""10.0.11"" } ] }
}");

			Assert.IsNull(ServerUpdateRuntimeCheck.EvaluateStagedSwapTree(directory, Installed()));
		}

		#endregion

		#region Host detection

		[TestMethod]
		public void RequireAspNetCoreRuntimeOnHostReflectsTheInjectedState()
		{
			Assert.IsNull(ServerUpdateRuntimeCheck.RequireAspNetCoreRuntimeOnHost(
				Installed((ServerUpdateRuntimeCheck.AspNetCoreAppFrameworkName, "10.0.11"))));

			var message = ServerUpdateRuntimeCheck.RequireAspNetCoreRuntimeOnHost(Installed());
			Assert.IsNotNull(message);
			StringAssert.Contains(message, ServerUpdateRuntimeCheck.AspNetCoreAppFrameworkName);
			StringAssert.Contains(message, "aspnetcore-runtime-10.0");
		}

		[TestMethod]
		public void DetectInstalledFrameworksScansProvidedRoots()
		{
			var root = NewTempDirectory("fusecp-dotnet-root");
			Directory.CreateDirectory(Path.Join(root, "shared", "Microsoft.AspNetCore.App", "10.0.2"));
			Directory.CreateDirectory(Path.Join(root, "shared", "Microsoft.AspNetCore.App", "10.0.11"));
			Directory.CreateDirectory(Path.Join(root, "shared", "Microsoft.NETCore.App", "10.0.11"));
			Directory.CreateDirectory(Path.Join(root, "shared", "NotAFramework", "latest"));

			var installed = ServerUpdateRuntimeCheck.DetectInstalledFrameworks(new[] { root });

			CollectionAssert.Contains(installed["Microsoft.AspNetCore.App"], Version.Parse("10.0.2"));
			CollectionAssert.Contains(installed["Microsoft.AspNetCore.App"], Version.Parse("10.0.11"));
			CollectionAssert.Contains(installed["Microsoft.NETCore.App"], Version.Parse("10.0.11"));
			Assert.IsFalse(installed.ContainsKey("NotAFramework"), "Directories without parsable versions are ignored.");
		}

		#endregion
	}
}