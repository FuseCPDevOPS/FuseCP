using System;
using System.Collections.Generic;
using FuseCP.Providers.OS;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxPortalSystemdServiceTests
{
	private sealed class FakeServiceController : ServiceController
	{
		public OSServiceStatus Status { get; set; } = OSServiceStatus.Stopped;
		public bool IgnoreStart { get; set; }
		public bool Removed { get; private set; }

		public override bool IsInstalled => true;
		public override IEnumerable<OSService> All() => Array.Empty<OSService>();
		public override OSService Info(string serviceId) => new() { Id = serviceId, Status = Status };
		public override ServiceManager Install(ServiceDescription service) => new(this, service.ServiceId);
		public override void ChangeStatus(string serviceId, OSServiceStatus status)
		{
			if (status == OSServiceStatus.Running && !IgnoreStart)
				Status = OSServiceStatus.Running;
			else if (status == OSServiceStatus.Stopped)
				Status = OSServiceStatus.Stopped;
		}
		public override void Remove(string serviceId) => Removed = true;
		public override void SystemReboot() { }
	}

	private sealed class TestInstaller : WindowsInstaller
	{
		public FakeServiceController Services { get; } = new();
		public override ServiceController ServiceController => Services;
		public override bool IsLinux => true;
	}

	[TestMethod]
	public void PortalServiceUsesDedicatedNonRootIdentityAndEmbeddedHostCommand()
	{
		var service = LinuxPortalSystemdService.CreateServiceDescription(
			"/opt/fusecp/Portal.Enterprise/bin_dotnet/FuseCP.WebPortal.dll",
			"/usr/share/dotnet/dotnet",
			"root",
			"fusecp",
			embeddedEnterprise: true);

		Assert.AreEqual("fusecp-portal", service.ServiceId);
		Assert.AreEqual("fusecp-portal", service.User);
		Assert.AreEqual("FuseCP Portal with embedded Enterprise", service.Description);
		StringAssert.Contains(service.Executable, "\"/opt/fusecp/Portal.Enterprise/bin_dotnet/FuseCP.WebPortal.dll\"");
		Assert.AreEqual("/opt/fusecp/Portal.Enterprise/bin_dotnet", service.Directory);
		Assert.AreEqual("fusecp", service.Group);
		Assert.AreEqual("fusecp-portal", service.RuntimeDirectory);
		Assert.AreEqual("0700", service.RuntimeDirectoryMode);
		Assert.AreEqual("/run/fusecp-portal", service.Environment["XDG_RUNTIME_DIR"]);
	}

	[TestMethod]
	public void PortalServiceUsesSelectedNonRootAccountForSeparateEnterprise()
	{
		var service = LinuxPortalSystemdService.CreateServiceDescription(
			"/opt/fusecp/Portal/bin_dotnet/FuseCP.WebPortal.dll",
			"/usr/share/dotnet/dotnet",
			"portal-web",
			"fusecp",
			embeddedEnterprise: false);

		Assert.AreEqual("portal-web", service.User);
		Assert.AreEqual("FuseCP Portal", service.Description);
	}

	[TestMethod]
	public void PortalServiceRejectsUnsafeAccountName()
	{
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxPortalSystemdService.NormalizePortalUser("portal;id"));
	}

	[TestMethod]
	public void PortalInstallFailsAndRollsBackWhenServiceStopsImmediately()
	{
		var installer = new TestInstaller();
		installer.Services.IgnoreStart = true;

		Assert.ThrowsExactly<InvalidOperationException>(() =>
			installer.InstallService(new ServiceDescription { ServiceId = LinuxPortalSystemdService.ServiceId }));

		Assert.IsTrue(installer.Services.Removed);
	}

	[TestMethod]
	public void PortalInstallSucceedsWhenServiceRemainsRunning()
	{
		var installer = new TestInstaller();

		installer.InstallService(new ServiceDescription { ServiceId = LinuxPortalSystemdService.ServiceId });

		Assert.AreEqual(OSServiceStatus.Running, installer.Services.Status);
		Assert.IsFalse(installer.Services.Removed);
	}
}
