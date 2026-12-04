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

using System;
using System.Reflection;
using FuseCP.Providers;
using FuseCP.Providers.Web;
using FuseCP.Providers.OS;
using FuseCP.Providers.Utils;
using FuseCP.EnterpriseServer.Data;
using System.Globalization;
using System.Security.Policy;
using System.Diagnostics.Contracts;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Data;
using System.Xml.Linq;

namespace FuseCP.UniversalInstaller
{
	public abstract partial class Installer
	{
		private const string StandaloneWebDavMarker = ".fusecp-standalone-webdav";
		private string StandaloneWebDavMarkerPath => Path.Combine(Settings.Standalone.InstallPath, StandaloneWebDavMarker);
		public bool SkipStandaloneWebDavPage(CommonSettings settings) =>
			settings is WebDavPortalSettings && Settings.Standalone.WebDavWizardActive && !Settings.Standalone.IncludeWebDavPortal;
		public virtual bool StandaloneWebDavSiteExists() => false;

		public void ReadStandaloneWebDavSelection()
		{
			if (!OSInfo.IsWindows) return;
			string value;
			try
			{
				value = File.ReadAllText(StandaloneWebDavMarkerPath).Trim();
			}
			catch (IOException ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
			{
				Settings.Standalone.IncludeWebDavPortal = StandaloneWebDavSiteExists();
				return;
			}
			if (value == "enabled")
			{
				if (!StandaloneWebDavSiteExists())
					throw new InvalidOperationException("The standalone WebDAV site is missing; inspect the installation before continuing.");
				Settings.Standalone.IncludeWebDavPortal = true;
			}
			else if (value == "disabled") Settings.Standalone.IncludeWebDavPortal = false;
			else throw new InvalidOperationException("The standalone WebDAV selection marker is invalid; inspect the installation before continuing.");
		}

		public void PrepareStandaloneWebDavUpdate()
		{
			ReadStandaloneWebDavSelection();
			if (OSInfo.IsWindows && !IncludeStandaloneWebDav && Directory.Exists(Settings.WebDavPortal.InstallPath))
				throw new IOException("The unselected WebDAV directory exists; inspect it before updating the standalone installation.");
		}

		private bool IncludeStandaloneWebDav => OSInfo.IsWindows && Settings.Standalone.IncludeWebDavPortal;
		private void CheckStandaloneWebDavInstall()
		{
			if (!OSInfo.IsWindows) return;
			if (File.Exists(StandaloneWebDavMarkerPath) || Directory.Exists(Settings.WebDavPortal.InstallPath))
				throw new IOException("Standalone WebDAV installation state already exists; inspect it before installing.");
			if (IncludeStandaloneWebDav && StandaloneWebDavSiteExists())
				throw new InvalidOperationException("A WebDAV Portal IIS site already exists; it will not be overwritten.");
			if (IncludeStandaloneWebDav)
			{
				string package = Path.Combine(ComponentTempPath, WebDavPortalFolder);
				if (!File.Exists(Path.Combine(package, "Web.config")) ||
					(!File.Exists(Path.Combine(package, "bin", "FuseCP.WebDavPortal.dll")) &&
					 IisApplicationLayout.FindNet10(package, Settings.WebDavPortal) == null))
					throw new InvalidOperationException("The standalone package does not contain a complete WebDAV Portal. Use a package that includes WebDAV or leave it unselected.");
			}
		}
		private string FilterStandaloneWebDav(string path, Func<string, string> filter)
		{
			if (OSInfo.IsWindows && !IncludeStandaloneWebDav && path != null &&
				(path.Equals(WebDavPortalFolder, StringComparison.OrdinalIgnoreCase) ||
				 path.StartsWith(WebDavPortalFolder + "/", StringComparison.OrdinalIgnoreCase)))
				return null;
			return filter(path);
		}
		public virtual void InstallStandaloneServerPrerequisites() { }
		public virtual void RemoveStandaloneServerPrerequisites() { }
		public virtual void CreateStandaloneUsers()
		{
			CreateServerUser();
			if (!Settings.WebPortal.EmbedEnterpriseServer) CreateEnterpriseServerUser();
			CreateWebPortalUser();
			if (IncludeStandaloneWebDav) CreateWebDavPortalUser();
		}

		public virtual void RemoveStandaloneUsers()
		{
			RemoveServerUser();
			if (!Settings.WebPortal.EmbedEnterpriseServer) RemoveEnterpriseServerUser();
			RemoveWebPortalUser();
			if (IncludeStandaloneWebDav) RemoveWebDavPortalUser();
		}
		public virtual void SetStandaloneServerFilePermissions() {
			SetEnterpriseServerFilePermissions();
			SetServerFilePermissions();
			SetWebPortalFilePermissions();
			if (IncludeStandaloneWebDav) SetWebDavPortalFilePermissions();
		}
		public virtual void SetStandaloneServerFileOwner()
		{
			SetEnterpriseServerFileOwner();
			SetServerFileOwner();
			SetWebPortalFileOwner();
			if (IncludeStandaloneWebDav) SetWebDavPortalFileOwner();
		}
		public virtual void SetStandaloneServerSettings() { }
		public virtual void InstallStandaloneServer()
		{
			CheckStandaloneWebDavInstall();
			ResetEstimatedOutputLines();
			CountInstallDatabaseStatements();
			InstallStandaloneServerPrerequisites();
			CopyStandaloneServer(true, path => FilterStandaloneWebDav(path, StandaloneInstallFilter));
			CreateStandaloneUsers();
			InstallDatabase();
			RemoveSchedulerService();
			ConfigureStandaloneServer();
			SetStandaloneServerFilePermissions();
			SetStandaloneServerFileOwner();
			InstallServerWebsite();
			InstallWebPortalWebsite();
			if (IncludeStandaloneWebDav) InstallWebDavPortalWebsite();
			else if (!OSInfo.IsWindows) RemoveWebDavPortalFolder();
			if (OSInfo.IsWindows)
			{
				using var marker = new FileStream(StandaloneWebDavMarkerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
				using var writer = new StreamWriter(marker);
				writer.Write(IncludeStandaloneWebDav ? "enabled" : "disabled");
			}
		}
		public virtual void UpdateStandaloneServerConfig() {
			UpdateServerConfig();
			UpdateEnterpriseServerConfig();
			UpdateWebPortalConfig();
			if (IncludeStandaloneWebDav) UpdateWebDavPortalConfig();
		}
		public virtual void UpdateStandaloneServer()
		{
			PrepareStandaloneWebDavUpdate();
			ResetEstimatedOutputLines();
			CountUpdateDatabaseStatements();
			InstallStandaloneServerPrerequisites();
			CopyStandaloneServer(true, path => FilterStandaloneWebDav(path, StandaloneUpdateFiler));
			UpdateDatabase();
			UpdateStandaloneServerConfig();
		            RemoveSchedulerService();
            ConfigureStandaloneServer();
			SetStandaloneServerFilePermissions();
			SetStandaloneServerFileOwner();
			InstallServerWebsite();
			InstallWebPortalWebsite();
			if (IncludeStandaloneWebDav) InstallWebDavPortalWebsite();
			else if (!OSInfo.IsWindows) RemoveWebDavPortalFolder();
		}

		public virtual void SetupStandaloneServer()
		{
			ReadStandaloneWebDavSelection();
			RemoveServerWebsite();
			RemoveWebPortalWebsite();
			if (IncludeStandaloneWebDav) RemoveWebDavPortalWebsite();
		            RemoveSchedulerService();
            ConfigureStandaloneServer();
			InstallServerWebsite();
			InstallWebPortalWebsite();
			if (IncludeStandaloneWebDav) InstallWebDavPortalWebsite();
		}
		public virtual void InstallStandaloneServerWebsite() => InstallWebPortalWebsite();
		public virtual void RemoveSetupFolder()
		{
			var dir = Path.Combine(Settings.Standalone.InstallPath, "Setup");
			if (Directory.Exists(dir)) Directory.Delete(dir, true);
		}
		public virtual void RemoveStandaloneServerFolder()
		{
			RemoveEnterpriseServerFolder();
			RemoveServerFolder();
			RemoveWebPortalFolder();
			if (!OSInfo.IsWindows || IncludeStandaloneWebDav) RemoveWebDavPortalFolder();
			RemoveSetupFolder();
		}

		public virtual void RemoveStandaloneServer()
		{
			ReadStandaloneWebDavSelection();
			if (IncludeStandaloneWebDav) RemoveWebDavPortalWebsite();
			RemoveWebPortalWebsite();
			RemoveServerWebsite();
            RemoveSchedulerService();
			DeleteDatabase();
			RemoveStandaloneServerFolder();
			if (OSInfo.IsWindows && File.Exists(StandaloneWebDavMarkerPath))
				File.Delete(StandaloneWebDavMarkerPath);
		}
		public virtual void ReadStandaloneServerConfiguration() { }

		public virtual string PathWithSpaces(string path)
		{
			return Regex.Replace(path, "(?<=[a-z])([A-Z])", " $1");
		}
		public virtual void ConfigureStandaloneServer() {
			Settings.WebPortal.EmbedEnterpriseServer = true;
			Settings.WebPortal.EnterpriseServerPath = Path.Combine("..", EnterpriseServerFolder);
			ConfigureServer();
			ConfigureEnterpriseServer();
			ConfigureWebPortal();
			if (IncludeStandaloneWebDav) ConfigureWebDavPortal();
		}

		public virtual void CopyStandaloneServer(bool clearDestination = false, Func<string, string> filter = null)
		{
			filter ??= SetupFilter;
			var websitePath = Settings.Standalone.InstallPath;
			InstallWebRootPath = Path.GetDirectoryName(websitePath);
			CopyFiles(ComponentTempPath, websitePath, clearDestination, filter);
		}
	}
}
