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
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FuseCP.UniversalInstaller
{

	[Flags]
	public enum Platforms { Undefined = 0, None = 0, Windows = 1, Unix = 2, All = 3 };

	public class ElementJson
	{
		public string application { get; set; }
		public string name { get; set; }
		public string code { get; set; }
		public string description { get; set; }
		public string platforms { get; set; }
		public int id { get; set; }
		public string fullFilePath { get; set; }
		public string upgradeFilePath { get; set; }
		public string fullFile { get; set; }
		public string updateFile { get; set; }
		public string fullSha256 { get; set; }
		public string updateSha256 { get; set; }
		public string installerPath { get; set; }
		public string installerType { get; set; }
		public string version { get; set; }
		public bool beta { get; set; }
		public bool assetOnly { get; set; }
		/// <summary>Optional ISO-8601 publish date stamped by the release manifest generators.</summary>
		public string released { get; set; }
	}

	public class ElementInfo
	{
		public ElementInfo() { }
		public ElementInfo(ElementJson json)
		{
			ReleaseFileId = json.id;
			ApplicationName = json.application;
			Component = $"{json.application} {json.name}";
			Version = json.version;
			Beta = json.beta;
			ComponentDescription = json.description;
			ComponentCode = json.code;
			ComponentName = json.name;
			FullFilePath = json.fullFilePath ?? json.fullFile;
			UpgradeFilePath = json.upgradeFilePath ?? json.updateFile;
			FullSha256 = json.fullSha256;
			UpgradeSha256 = json.updateSha256;
			InstallerPath = json.installerPath;
			InstallerType = json.installerType;
			Platforms = json.platforms;
			AssetOnly = json.assetOnly;
			ReleasedUtc = ParseReleasedUtc(json.released);
		}
		/// <summary>
		/// Parses the optional manifest publish date leniently: ISO-8601 values with an offset are
		/// converted to UTC, values without one are assumed UTC, and anything else (empty or
		/// malformed text) resolves to null so consumers can degrade gracefully.
		/// </summary>
		public static DateTime? ParseReleasedUtc(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
				return null;
			return DateTimeOffset.TryParse(value.Trim(), CultureInfo.InvariantCulture,
				DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
				? parsed.UtcDateTime
				: null;
		}
		public int ReleaseFileId { get; set; }
		public string ApplicationName { get; set; }
		public string Component { get; set; }
		public string Version { get; set; }
		public bool Beta { get; set; }
		public string ComponentDescription { get; set; }
		public string ComponentCode { get; set; }
		public string ComponentName { get; set; }
		public string FullFilePath { get; set; }
		public string UpgradeFilePath { get; set; }
		public string FullSha256 { get; set; }
		public string UpgradeSha256 { get; set; }
		public string InstallerPath { get; set; }
		public string InstallerType { get; set; }
        public string Platforms { get; set; }
		public bool AssetOnly { get; set; }
		/// <summary>Publish date from the optional manifest "released" field; null when absent or unparsable.</summary>
		public DateTime? ReleasedUtc { get; set; }
	}

	public class ReleaseFileInfo
	{
		public ReleaseFileInfo() { }
		public ReleaseFileInfo(ElementInfo raw)
		{
			ReleaseFileId = raw.ReleaseFileId;
			FullFilePath = raw.FullFilePath;
			UpgradeFilePath = raw.UpgradeFilePath;
			FullSha256 = raw.FullSha256;
			UpgradeSha256 = raw.UpgradeSha256;
			InstallerPath = raw.InstallerPath;
			InstallerType = raw.InstallerType;
			AssetOnly = raw.AssetOnly;
			ReleasedUtc = raw.ReleasedUtc;
			if (string.IsNullOrEmpty(raw.Platforms)) Platforms = Platforms.Windows;
			else {
				Platforms = default;
				foreach (var platformToken in raw.Platforms.Split(','))
				{
					if (!Enum.TryParse(platformToken.Trim(), true, out Platforms platform) ||
						platform == Platforms.Undefined || (platform & ~Platforms.All) != 0)
						throw new FormatException($"Invalid installer platform: {platformToken}.");
					Platforms |= platform;
				}
			}
		}
		public int ReleaseFileId { get; set; }
		public string FullFilePath { get; set; }
		public string UpgradeFilePath { get; set; }
		public string FullSha256 { get; set; }
		public string UpgradeSha256 { get; set; }
		public string InstallerPath { get; set; }
		public string InstallerType { get; set; }
		public Platforms Platforms { get; set; }
		public bool AssetOnly { get; set; }
		/// <summary>Publish date carried from the manifest "released" field; null when the source provides none.</summary>
		public DateTime? ReleasedUtc { get; set; }
		public bool GitHub { get; set; }
		public bool Mirror { get; set; }
		public bool Offline { get; set; }
	}

	public class RemoteFile
	{
		public RemoteFile(ComponentUpdateInfo release, bool fullFile, string downloadUrl = null)
		{
			Release = release;
			FullFile = fullFile;
			DownloadUrl = downloadUrl;
		}
		public RemoteFile(string downloadUrl) : this(null, true, downloadUrl) { }
		public ComponentUpdateInfo Release { get; set; }
		public bool FullFile { get; set; }
		public string File => FullFile ? Release.FullFilePath : Release.UpgradeFilePath;
		public string Sha256 => FullFile ? Release.FullSha256 : Release.UpgradeSha256;
		public string DownloadUrl { get; set; }
	}

	public class ComponentUpdateInfo: ReleaseFileInfo
	{
		public ComponentUpdateInfo() { }
		public ComponentUpdateInfo(ComponentInfo info)
		{
			this.Beta = info.Beta;
			this.FullFilePath = info.FullFilePath;
			this.FullSha256 = info.FullSha256;
			this.InstallerPath = info.InstallerPath;
			this.InstallerType = info.InstallerType;
			this.Platforms = info.Platforms;
			this.AssetOnly = info.AssetOnly;
			this.ReleaseFileId = info.ReleaseFileId;
			this.UpgradeFilePath = info.UpgradeFilePath;
			this.UpgradeSha256 = info.UpgradeSha256;
			this.Version = info.Version;
			this.VersionName = info.VersionName;
			this.GitHub = info.GitHub;
			this.Mirror = info.Mirror;
			this.Offline = info.Offline;
			this.ReleasedUtc = info.ReleasedUtc;
		}
		public ComponentUpdateInfo(ReleaseFileInfo info, string release)
		{
			Version version = default;
			var vm = Regex.Match(release, "[0-9][0-9.]+");
			if (vm.Success) Version.TryParse(vm.Value, out version);
			// Any SemVer prerelease suffix marks the build as non-stable (beta, alpha, rc, preview...).
			this.Beta = Regex.IsMatch(release, @"\d(?:\.\d+){1,3}-[0-9A-Za-z]", RegexOptions.IgnoreCase);
			this.FullFilePath = info.FullFilePath;
			this.FullSha256 = info.FullSha256;
			this.InstallerPath = info.InstallerPath;
			this.InstallerType = info.InstallerType;
			this.Platforms = info.Platforms;
			this.AssetOnly = info.AssetOnly;
			this.ReleaseFileId = info.ReleaseFileId;
			this.UpgradeFilePath = info.UpgradeFilePath;
			this.UpgradeSha256 = info.UpgradeSha256;
			this.Version = version;
			this.VersionName = release;
			this.GitHub = info.GitHub;
			this.Mirror = info.Mirror;
			this.Offline = info.Offline;
			this.ReleasedUtc = info.ReleasedUtc;
		}

		public ComponentUpdateInfo(ElementInfo raw): base(raw)
		{
			VersionName = raw.Version;
			Version version;
			var m = Regex.Match(raw.Version, "[0-9.]+");
			Version = m.Success && Version.TryParse(m.Value, out version) ? version : default;
			Beta = raw.Beta;
		}
		public string VersionName { get; set; }
		public Version Version { get; set; }
		public bool Beta { get; set; }
		public string DisplayVersion
		{
			get
			{
				if (!string.IsNullOrEmpty(VersionName)) return VersionName;
				return Version != null ? Version.ToString() : string.Empty;
			}
		}
	}
	public class ComponentInfo : ComponentUpdateInfo
	{
		public static Platforms CurrentPlatform => OperatingSystem.IsWindows() ? Platforms.Windows : Platforms.Unix;

		public ComponentInfo(): base() { }
	
		public ComponentInfo(ComponentInfo component, ComponentUpdateInfo update): base(component)
		{
			this.Beta = update.Beta;
			this.FullFilePath = update.FullFilePath;
			this.FullSha256 = update.FullSha256;
			this.InstallerPath = update.InstallerPath;
			this.InstallerType = update.InstallerType;
			this.Platforms = update.Platforms;
			this.AssetOnly = update.AssetOnly;
			this.ReleaseFileId = update.ReleaseFileId;
			this.UpgradeFilePath = update.UpgradeFilePath;
			this.UpgradeSha256 = update.UpgradeSha256;
			this.Version = update.Version;
			this.VersionName = update.VersionName;
			this.GitHub = update.GitHub;
			this.Mirror = update.Mirror;
			this.Offline = update.Offline;
			this.ReleasedUtc = update.ReleasedUtc;
			this.ApplicationName = component.ApplicationName;
			this.Component = component.Component;
			this.ComponentCode = component.ComponentCode;
			this.ComponentDescription = component.ComponentDescription;
			this.ComponentName = component.ComponentName;
		}
		public ComponentInfo(ElementInfo raw): base(raw)
		{
			ApplicationName = raw.ApplicationName;
			Component = raw.Component;
			ComponentDescription = raw.ComponentDescription;
			ComponentCode = raw.ComponentCode;
			ComponentName = raw.ComponentName;
		}
		public string ApplicationName { get; set; }
		public string Component { get; set; }
		public string ComponentDescription { get; set; }
		public string ComponentCode { get; set; }
		public string ComponentName { get; set; }
		public bool IsAvailableOnPlatform
		{
			get => SupportsPlatform(CurrentPlatform);
		}
		public bool SupportsPlatform(Platforms platform)
		{
			var supportedPlatforms = Platforms == Platforms.Undefined ? Platforms.Windows : Platforms;
			return supportedPlatforms.HasFlag(platform);
		}

		public bool UsesNewInstaller => !InstallerPath.Equals("setup\\setup.dll", StringComparison.OrdinalIgnoreCase);
	}
}
