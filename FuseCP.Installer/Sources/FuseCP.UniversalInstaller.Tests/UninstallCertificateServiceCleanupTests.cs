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
using System.Collections.Generic;
using System.Runtime.Versioning;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

/// <summary>
/// Regression cover for uninstall-time certificate service cleanup: the Windows installer must
/// stop and unregister the FuseCP certificate services before the removal steps delete websites
/// and files, must clean the pre-rename legacy activator registration when present, and must
/// stay quiet when no service is registered.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public class UninstallCertificateServiceCleanupTests
{
	private const string ActivatorService = "FuseCP.AgentCertificateActivator";
	private const string LegacyActivatorService = "FuseCP.ServerCertificateActivator";
	private const string SignerService = "FuseCP.CertificateSigner";

	private sealed class RecordingServiceController : ServiceController
	{
		private readonly List<string> ops;
		private readonly Dictionary<string, OSServiceStatus> statuses = new(StringComparer.OrdinalIgnoreCase);

		public RecordingServiceController(List<string> ops, params string[] installedRunning)
		{
			this.ops = ops;
			foreach (string name in installedRunning)
				statuses[name] = OSServiceStatus.Running;
		}

		public override bool IsInstalled => true;
		public override IEnumerable<OSService> All() => Array.Empty<OSService>();
		public override OSService Info(string serviceId)
		{
			if (!statuses.TryGetValue(serviceId, out var status))
				return null;
			return new OSService { Id = serviceId, Name = serviceId, Status = status };
		}
		public override ServiceManager Install(ServiceDescription service) =>
			throw new AssertFailedException("Uninstall must not install services.");
		public override void SystemReboot() =>
			throw new AssertFailedException("No reboot is permitted.");
		public override void ChangeStatus(string serviceId, OSServiceStatus status)
		{
			ops.Add("stop:" + serviceId);
			statuses[serviceId] = status;
		}
		public override void Remove(string serviceId)
		{
			ops.Add("remove:" + serviceId);
			statuses.Remove(serviceId);
		}
	}

	private sealed class TestInstaller : WindowsInstaller
	{
		public TestInstaller(params string[] installedRunning)
		{
			ServiceController = new RecordingServiceController(Ops, installedRunning);
		}

		public override ServiceController ServiceController { get; }
		public List<string> Ops { get; } = new();

		public override void RemoveCoreWebsite() => Ops.Add("website");
		public override void DeleteDatabase() => Ops.Add("database");
		public override void RemoveCoreFolder() => Ops.Add("enterprise-folder");
		public override void RemoveCoreUser() => Ops.Add("enterprise-user");
		public override void RemoveServerWebsite() => Ops.Add("server-website");
		public override void RemoveServerFolder() => Ops.Add("server-folder");
		public override void RemoveServerUser() => Ops.Add("server-user");
		public override void RemoveWebPortalWebsite() => Ops.Add("portal-website");
		public override void RemoveStandaloneServerFolder() => Ops.Add("standalone-folder");
		// Keep the standalone WebDAV probe away from live IIS (marker file absent in tests).
		public override bool StandaloneWebDavSiteExists() => false;
	}

	[TestMethod]
	public void CoreUninstallRemovesSignerServiceBeforeFileRemoval()
	{
		var installer = new TestInstaller(SignerService);
		installer.RemoveCore();
		CollectionAssert.AreEqual(new[]
		{
			"stop:" + SignerService,
			"remove:" + SignerService,
			"website",
			"database",
			"enterprise-folder",
			"enterprise-user",
		}, installer.Ops);
	}

	[TestMethod]
	public void AgentUninstallRemovesActivatorServiceBeforeFileRemoval()
	{
		var installer = new TestInstaller(ActivatorService);
		installer.RemoveServer();
		CollectionAssert.AreEqual(new[]
		{
			"stop:" + ActivatorService,
			"remove:" + ActivatorService,
			"server-website",
			"server-folder",
			"server-user",
		}, installer.Ops);
	}

	[TestMethod]
	public void AgentUninstallAlsoRemovesLegacyActivatorRegistrationWhenPresent()
	{
		var installer = new TestInstaller(ActivatorService, LegacyActivatorService);
		installer.RemoveServer();
		CollectionAssert.AreEqual(new[]
		{
			"stop:" + ActivatorService,
			"remove:" + ActivatorService,
			"stop:" + LegacyActivatorService,
			"remove:" + LegacyActivatorService,
			"server-website",
			"server-folder",
			"server-user",
		}, installer.Ops);
	}

	[TestMethod]
	public void StandaloneUninstallRemovesAllCertificateServicesFirst()
	{
		var installer = new TestInstaller(ActivatorService, SignerService);
		installer.RemoveStandaloneServer();
		CollectionAssert.AreEqual(new[]
		{
			"stop:" + ActivatorService,
			"remove:" + ActivatorService,
			"stop:" + SignerService,
			"remove:" + SignerService,
			"portal-website",
			"server-website",
			"database",
			"standalone-folder",
		}, installer.Ops);
	}

	[TestMethod]
	public void UninstallWithoutRegisteredServicesOnlyRunsBaseSteps()
	{
		var installer = new TestInstaller();
		installer.RemoveCore();
		CollectionAssert.AreEqual(new[]
		{
			"website",
			"database",
			"enterprise-folder",
			"enterprise-user",
		}, installer.Ops);

		var agentInstaller = new TestInstaller();
		agentInstaller.RemoveServer();
		CollectionAssert.AreEqual(new[]
		{
			"server-website",
			"server-folder",
			"server-user",
		}, agentInstaller.Ops);
	}
}