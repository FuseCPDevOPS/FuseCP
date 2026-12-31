// Copyright (C) 2025 FuseCP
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

using System.Diagnostics;
using System.Reflection;
using System.Collections;
using System.Text;
using FuseCP.Providers.OS;

namespace FuseCP.UniversalInstaller
{	
	[Flags]
	public enum Packages { None = 0, Server = 1, EnterpriseServer = 2, WebPortal = 4, WebDavPortal = 8, All = 15 }

	public abstract class UI
	{
		public const bool UseWinForms = true;

		static UI current;
		public static UI Current
		{
			get
			{
				if (current == null)
				{
					var naUI = new NotAvailableUI();
					UI ui = naUI;
					if (!OperatingSystem.IsLinux())
					{
						if (!ui.IsAvailable && UseWinForms) ui = WinFormsUI;
						if (!ui.IsAvailable) ui = AvaloniaUI;
					}
					if (!ui.IsAvailable) ui = ConsoleUI;
					if (!ui.IsAvailable) ui = naUI;
					current = ui;
					Installer.Current.Settings.Installer.UI = ui.GetType().Name;
				}
				return current;
			}
			set
			{
				current = value;
			}
		}

		public static UI SetCurrent(string name)
		{
			if (OperatingSystem.IsLinux() &&
				(name == nameof(AvaloniaUI) || name == nameof(WinFormsUI)))
				throw new PlatformNotSupportedException("The Linux installer supports only the console interface.");

			switch (name)
			{
				case nameof(AvaloniaUI): Current = AvaloniaUI; break;
				case nameof(WinFormsUI): Current = WinFormsUI; break;
				case nameof(NotAvailableUI): Current = new NotAvailableUI(); break;
				default:
				case nameof(ConsoleUI): Current = ConsoleUI; break;
			}
			Installer.Current.Settings.Installer.UI = name;
			return Current;
		}

		public abstract bool IsAvailable { get; }

		static UI winFormsUI = null;
		public static UI WinFormsUI
		{
			get
			{
				if (winFormsUI == null)
				{
					var type = Installer.Current.GetType($"FuseCP.UniversalInstaller.WinFormsUI, FuseCP.UniversalInstaller.UI.WinForms.{
						(OSInfo.IsNetFX ? "NetFX" : "NetCore")}");
					if (type != null) winFormsUI = CreateUI(type, nameof(WinFormsUI));
					else winFormsUI = NotAvailableUI;
				}
				return winFormsUI;
			}
		}

		static UI consoleUI = null;
		public static UI ConsoleUI {
			get {
				if (consoleUI == null)
				{
					var type = Installer.Current.GetType("FuseCP.UniversalInstaller.ConsoleUI, FuseCP.UniversalInstaller.UI.Console");
					if (type != null) consoleUI = CreateUI(type, nameof(ConsoleUI));
					else consoleUI = NotAvailableUI;
				}
				return consoleUI;
			}
		}

		static UI notAvailableUI = null;
		public static UI NotAvailableUI => notAvailableUI ??= new NotAvailableUI();

		static UI avaloniaUI = null;
		public static UI AvaloniaUI {
			get
			{
				if (avaloniaUI == null)
				{
					var type = Installer.Current.GetType("FuseCP.UniversalInstaller.AvaloniaUI, FuseCP.UniversalInstaller.UI.Avalonia");
					if (type != null) avaloniaUI = CreateUI(type, nameof(AvaloniaUI));
					else avaloniaUI = NotAvailableUI;
				}
				return avaloniaUI;
			}
		}

		static UI CreateUI(Type type, string name)
		{
			var instance = Activator.CreateInstance(type) as UI;
			if (instance != null)
				return instance;
			DumpUiResolutionDiagnostics(type, name);
			return NotAvailableUI;
		}

		static void DumpUiResolutionDiagnostics(Type type, string name)
		{
			try
			{
				var message = new StringBuilder();
				message.AppendLine($"FuseCP Installer: resolved '{name}' type '{type?.FullName}' is not compatible with the running UI base class.");
				AppendAssemblyDetails(message, "Running UI base assembly", typeof(UI).Assembly);
				if (type != null)
					AppendAssemblyDetails(message, "Resolved type assembly", type.Assembly);
				foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
				{
					if (assembly == null || assembly.IsDynamic)
						continue;
					var simpleName = assembly.GetName().Name;
					if (simpleName != null && simpleName.StartsWith("FuseCP.UniversalInstaller", StringComparison.Ordinal))
						AppendAssemblyDetails(message, "Loaded assembly", simpleName + ": " + assembly.FullName, assembly);
				}
				Console.Error.WriteLine(message.ToString());
			}
			catch
			{
			}
		}

		static void AppendAssemblyDetails(StringBuilder message, string label, Assembly assembly)
		{
			AppendAssemblyDetails(message, label, assembly.FullName, assembly);
		}

		static void AppendAssemblyDetails(StringBuilder message, string label, string displayName, Assembly assembly)
		{
			var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(assembly);
			message.AppendLine($"{label}: {displayName}");
			message.AppendLine($"  location='{assembly.Location}' context='{context?.Name ?? "<none>"}' isDefault={context == System.Runtime.Loader.AssemblyLoadContext.Default}");
		}
		public bool IsConsole => this == ConsoleUI;
		public bool IsWinForms => this == WinFormsUI;
		public bool IsAvalonia => this == AvaloniaUI;
		public bool IsGraphical => !IsConsole && this != NotAvailableUI;

		public void ShowRunningInstance()
		{
			if (OSInfo.IsWindows && IsGraphical)
			{
				Process currentProcess = Process.GetCurrentProcess();
				foreach (Process process in Process.GetProcessesByName(currentProcess.ProcessName))
				{
					if (process.Id != currentProcess.Id)
					{
						//set focus
						User32.SetForegroundWindow(process.MainWindowHandle);
						break;
					}
				}
			}
		}

		public abstract class SetupWizard
		{
			public UI UI { get; protected set; }
			public Installer Installer => UI.Installer;
			public InstallerSettings Settings => Installer.Settings;

			public SetupWizard(UI ui) => UI = ui;

			public virtual SetupWizard Introduction(ComponentSettings settings) => this;
			public virtual SetupWizard Certificate(CommonSettings settings) => this;
			public virtual SetupWizard CheckPrerequisites() => this;
			public virtual SetupWizard ConfirmUninstall(ComponentSettings settings) => this;
			public virtual SetupWizard Database() => this;
			public virtual SetupWizard EmbedEnterpriseServer() => this;
			public virtual SetupWizard EnterpriseServerUrl() => this;
			public virtual SetupWizard Progress() => this;
			public virtual SetupWizard Download() => this;
			public virtual SetupWizard Finish() => this;
			public virtual SetupWizard InsecureHttpWarning(CommonSettings settings) => this;
			public virtual SetupWizard InstallFolder(ComponentSettings settings) => this;
			public virtual SetupWizard FreshInstallFolder(ComponentSettings settings) => InstallFolder(settings);
			public virtual SetupWizard LicenseAgreement() => this;
			public virtual SetupWizard ServerAdminPassword() => this;
			public virtual SetupWizard ServerFirewall() => this;
			public virtual SetupWizard ServerPassword() => this;
			public virtual SetupWizard RunWithProgress(string title, Action action, ComponentSettings settings) => this;
			public virtual SetupWizard UserAccount(CommonSettings settings) => this;
			public virtual SetupWizard Web(CommonSettings settings) => this;
			public abstract bool Show();
		}

		public Installer Installer => Installer.Current;
		public InstallerSettings Settings => Installer.Settings;
		public abstract SetupWizard Wizard { get; }
		public abstract void Init();
		public abstract void Exit();
		public abstract void RunMainUI();
		public abstract string GetRootPassword();
		public abstract void ShowError(Exception ex);
		public abstract void ShowLogFile();
		public virtual void ShowWaitCursor() { }
		public virtual void EndWaitCursor() { }
		public virtual void PassArguments(Hashtable args) { }
		public virtual void ReadArguments(Hashtable args) { }
		public virtual void PrintInstallerVersion()
		{
			var version = Installer.Current.Version;
			Console.WriteLine($"FuseCP Installer {version.ToString(3)}");
			Log.WriteLine($"FuseCP Installer {version.ToString(3)}");
			if (Releases.LocalPackageTest)
			{
				Console.WriteLine(Releases.LocalPackageTestWarning);
				Log.WriteLine(Releases.LocalPackageTestWarning);
			}
			else if (Installer.OfflineBundleActive)
			{
				Console.WriteLine($"Installing from offline bundle: {Installer.OfflineBundleDirectory}");
				Console.WriteLine(Releases.OfflineBundleNotice);
				Log.WriteLine(Releases.OfflineBundleNotice);
			}
		}

		public abstract void ShowWarning(string msg);
		public abstract bool DownloadSetup(RemoteFile file, bool setupOnly = false);
		public virtual bool ExecuteSetup(string path, string installerType, string method, object[] args)
		{
			var res = (Result)Installer.Current.LoadContext.Execute(path, installerType, method, new object[] { args });
			Log.WriteInfo(string.Format("Installer returned {0}", res));
			Log.WriteEnd("Installer finished");
			
			EndWaitCursor();
			
			return res == Result.OK;
		}
		public abstract void DownloadInstallerUpdate();
		public abstract bool CheckForInstallerUpdate(bool appStartup = false);
		public virtual object MainForm { get; set; }
	}
}
