using Microsoft.Win32;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Server.Tests;

[TestClass]
public class WindowsOSVersionDetectionTests
{
	[TestMethod]
	public void WindowsServerIsRecognizedFromRegistryProductName()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Windows is required for OS version detection.");
			return;
		}

		using RegistryKey? currentVersionKey = Registry.LocalMachine.OpenSubKey(
			@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
		string? productName = currentVersionKey?.GetValue("ProductName") as string;
		if (string.IsNullOrWhiteSpace(productName) ||
			!productName.Contains("Server", StringComparison.OrdinalIgnoreCase))
		{
			Assert.Inconclusive("A Windows Server host is required for this regression test.");
			return;
		}

		WindowsVersion version = WindowsOSInfo.GetVersion();

		Assert.IsTrue(
			version.ToString().StartsWith("WindowsServer", StringComparison.Ordinal),
			$"Expected a Windows Server classification for '{productName}', got '{version}'.");
	}
}
