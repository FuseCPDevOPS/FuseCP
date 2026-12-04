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
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

using FuseCP.Providers.OS;
using FuseCP.UniversalInstaller.Core;

namespace FuseCP.UniversalInstaller.WinForms
{
	public partial class CertificatePage : BannerWizardPage
	{
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public CommonSettings Settings { get; private set; }

		public CertificatePage(CommonSettings settings)
		{
			InitializeComponent();
			Settings = settings;
		}

		protected override void InitializePageInternal()
		{
			base.InitializePageInternal();

			Text = "Certificate Settings";

			string component = Settings.ComponentName;
			Description = $"Configure a Server Certificate for {component}.";

			AllowMoveBack = true;
			AllowMoveNext = true;
			AllowCancel = true;

			// init fields
			txtLetsEncryptEmail.Text = Settings.LetsEncryptCertificateEmail ?? "";
			chkLetsEncryptTerms.Checked = Settings.AcceptLetsEncryptTerms;
			txtCertFileFile.Text = Settings.CertificateFile ?? "";
			txtCertFilePassword.Text = Settings.CertificatePassword ?? "";
			txtStoreLocation.Text = Settings.CertificateStoreLocation ?? "";
			txtStoreName.Text = Settings.CertificateStoreName ?? "";
			txtStoreFindType.Text = Settings.CertificateFindType ?? "";
			txtStoreFindValue.Text = Settings.CertificateFindValue ?? "";
			manualCert.Checked = false;
			tabControl.Selected += SetAllowedMoveNext;
			manualCert.CheckedChanged += SetAllowedMoveNext;
			bool portalAcme = Settings is WebPortalSettings && OSInfo.IsWindows &&
				Installer.Current.VerifiedNet10IisHost && Installer.Current.IsInstallAction;
			btnChooseInstalledCertificate.Visible = portalAcme;
			if (!portalAcme && (!Installer.UseLettuceEncrypt || OSInfo.IsWindows && !Settings.RunOnNetCore))
			{
				// remove Let's Encrypt tab pages
				tabControl.TabPages.Remove(tabPageLetsEncrypt);
				//tabControl.TabPages.RemoveAt(1);
			}

			if (!OSInfo.IsWindows || !Installer.Current.VerifiedNet10IisHost || !Installer.Current.IsInstallAction)
				tabControl.TabPages.Remove(tabPageSelfSigned);
			if (Settings is not ServerSettings) tabControl.TabPages.Remove(tabPageNoCertificate);
			if (Settings.UseNoCertificate && Settings is ServerSettings) tabControl.SelectedTab = tabPageNoCertificate;
			else if (Settings.CreateSelfSignedCertificate && tabControl.TabPages.Contains(tabPageSelfSigned)) tabControl.SelectedTab = tabPageSelfSigned;
			else if (!string.IsNullOrEmpty(Settings.CertificateFindValue)) tabControl.SelectedTab = tabPageCertStore;
			else if (!string.IsNullOrEmpty(Settings.CertificateFile)) tabControl.SelectedTab = tabPageCertFile;
			else if (!string.IsNullOrEmpty(Settings.LetsEncryptCertificateEmail)) tabControl.SelectedTab = tabPageLetsEncrypt;
			else if (portalAcme && !Settings.ConfigureCertificateManually) tabControl.SelectedTab = tabPageLetsEncrypt;
			else tabControl.SelectedTab = tabPageManual;

			string[] names, locations;
			CertificateStoreInfo.GetStoreNames(out names, out locations);

			txtStoreLocation.Items.Clear();
			txtStoreLocation.Items.AddRange(locations.OfType<object>().ToArray());

			txtStoreName.Items.Clear();
			txtStoreName.Items.AddRange(names.OfType<object>().ToArray());

			txtStoreFindType.Items.Clear();
			txtStoreFindType.Items.Add(X509FindType.FindBySubjectName.ToString());
			txtStoreFindType.Items.Add(X509FindType.FindByThumbprint.ToString());
			txtStoreFindType.Items.Add(X509FindType.FindBySubjectDistinguishedName.ToString());
			txtStoreFindType.Items.Add(X509FindType.FindBySubjectKeyIdentifier.ToString());
			txtStoreFindType.Items.Add(X509FindType.FindBySerialNumber.ToString());
			txtStoreFindType.Items.Add(X509FindType.FindByIssuerName.ToString());
			txtStoreFindType.Items.Add(X509FindType.FindByIssuerDistinguishedName.ToString());

			Update();
		}

		private void SetAllowedMoveNext(object sender, EventArgs args)
		{
			AllowMoveNext = Hidden || (tabControl.SelectedTab != tabPageManual) || manualCert.Checked;
		}
		bool IsIis7 => OSInfo.IsWindows && OSInfo.Windows?.WebServer.Version.Major >= 7;
		bool IsSecure(Uri uri) => uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || (IsIis7 || !OSInfo.IsWindows) && Utils.IsHostLocal(uri.Host);
		bool IsSecure(string urls) => (urls ?? "").Split(',', ';')
			.Any(url => !string.IsNullOrEmpty(url) && IsSecure(new Uri(url)));

		public override bool Hidden => Installer.Current.SkipStandaloneWebDavPage(Settings);
		protected internal override void OnAfterDisplay(EventArgs e)
		{
			base.OnAfterDisplay(e);
			//unattended setup
			if ((Installer.Current.Settings.Installer.IsUnattended || Hidden) && AllowMoveNext)
				Wizard.GoNext();
		}

		private bool CheckEmail()
		{
			string email = txtLetsEncryptEmail.Text?.Trim() ?? "";

			if (!email.Contains("@"))
			{
				ShowWarning(String.Format("'{0}' is not a valid email address.", email));
				return false;
			}
			return true;
		}

		private bool CheckCertStore()
		{
			if (Settings is WebPortalSettings portal && btnChooseInstalledCertificate.Visible)
			{
				var selection = new WebPortalSettings
				{
					WebSiteDomain = portal.WebSiteDomain,
					WebSiteIp = portal.WebSiteIp,
					CertificateStoreLocation = txtStoreLocation.Text,
					CertificateStoreName = txtStoreName.Text,
					CertificateFindType = txtStoreFindType.Text,
					CertificateFindValue = txtStoreFindValue.Text
				};
				try
				{
					using var certificate = WindowsInstaller.FindPortalCertificate(selection);
					return true;
				}
				catch (Exception ex) when (ex is InvalidOperationException || ex is System.Security.Cryptography.CryptographicException ||
					ex is UnauthorizedAccessException || ex is ArgumentException)
				{
					ShowWarning(ex.Message);
					return false;
				}
			}
			X509FindType findType;
			StoreLocation location;
			StoreName name;
			if (!Enum.TryParse<StoreLocation>(txtStoreLocation.Text, out location)) {
				ShowWarning("The entered Store Location is invalid.");
				return false;
			}
			if (!Enum.TryParse<StoreName>(txtStoreName.Text, out name)) {
				ShowWarning("The entered Store Name is invalid.");
				return false;
			}
			if (!Enum.TryParse<X509FindType>(txtStoreFindType.Text, out findType))
			{
				ShowWarning("The entered Find Type is invalid.");
				return false;
			}
			if (string.IsNullOrEmpty(txtStoreFindValue.Text))
			{
				ShowWarning("You must specify a Find Value.");
				return false;
			}

			if (!CertificateStoreInfo.Exists(location, name, findType, txtStoreFindValue.Text))
			{
				ShowWarning($"No valid certificates found for {txtStoreFindValue.Text}.");
				return false;
			}
			
			return true;

		}

		private bool CheckCertFile()
		{
			var file = txtCertFileFile.Text;
			if (!File.Exists(file))
			{
				ShowWarning("The entered Certificate File could not be found.");
				return false;
			}
			try
			{
				#if NETCOREAPP
				var cert2 = X509CertificateLoader.LoadPkcs12FromFile(file, txtCertFilePassword.Text);
				#else
				var cert2 = new X509Certificate2(file, txtCertFilePassword.Text);
				#endif
			} catch
			{
				ShowWarning("The entered password is invalid.");
				return false;
			}
			return true;
		}
		protected internal override void OnBeforeMoveNext(CancelEventArgs e)
		{
			Installer.ClearCertificateSettings(Settings);

			if (!Hidden)
			{

				if (tabControl.SelectedTab == tabPageSelfSigned)
				{
					var host = string.IsNullOrWhiteSpace(Settings.WebSiteDomain) ? Settings.WebSiteIp : Settings.WebSiteDomain;
					if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
					{
						ShowWarning("Enter a valid website hostname or IP address before creating a self-signed certificate.");
						e.Cancel = true;
						return;
					}
					Settings.CreateSelfSignedCertificate = true;
					Settings.Urls = Installer.SetHttpScheme(Settings.Urls, true);
				}
				else if (tabControl.SelectedTab == tabPageNoCertificate && Settings is ServerSettings)
				{
					Settings.UseNoCertificate = true;
					Settings.Urls = Installer.SetHttpScheme(Settings.Urls, false);
				}
				else if (tabControl.SelectedTab == tabPageCertStore)
				{
					if (!CheckCertStore())
					{
						e.Cancel = true;
						return;
					}
					Settings.CertificateStoreLocation = txtStoreLocation.Text;
					Settings.CertificateStoreName = txtStoreName.Text;
					Settings.CertificateFindType = txtStoreFindType.Text;
					Settings.CertificateFindValue = txtStoreFindValue.Text;
					Settings.Urls = Installer.SetHttpScheme(Settings.Urls, true);
				} else if (tabControl.SelectedTab == tabPageCertFile)
				{
					if (!CheckCertFile())
					{
						e.Cancel = true;
						return;
					}
					Settings.CertificateFile = txtCertFileFile.Text;
					Settings.CertificatePassword = txtCertFilePassword.Text;
					Settings.Urls = Installer.SetHttpScheme(Settings.Urls, true);
				} else if (tabControl.SelectedTab == tabPageLetsEncrypt)
				{
					if (!CheckEmail())
					{
						e.Cancel = true;
						return;
					}
					if (Settings is WebPortalSettings portal && OSInfo.IsWindows &&
						Installer.Current.VerifiedNet10IisHost && Installer.Current.IsInstallAction)
					{
						string host = Settings.WebSiteDomain?.Trim();
						if (string.IsNullOrEmpty(host) || !host.Contains('.') || Uri.CheckHostName(host) != UriHostNameType.Dns)
						{
							ShowWarning("Enter a public DNS hostname on the Web Settings page for HTTP-01 validation.");
							e.Cancel = true;
							return;
						}
						if (!chkLetsEncryptTerms.Checked)
						{
							ShowWarning("Accept the Let's Encrypt subscriber agreement to continue.");
							e.Cancel = true;
							return;
						}
						Settings.AcceptLetsEncryptTerms = true;
						Settings.LetsEncryptCertificateDomains = host;
						Settings.LetsEncryptCertificateEmail = txtLetsEncryptEmail.Text.Trim();
						try
						{
							WindowsInstaller.ValidatePortalAcmeSettings(portal);
						}
						catch (InvalidOperationException ex)
						{
							ShowWarning(ex.Message);
							e.Cancel = true;
							return;
						}
						Settings.Urls = Installer.SetHttpScheme(Settings.Urls, true);
						base.OnBeforeMoveNext(e);
						return;
					}
					Settings.LetsEncryptCertificateEmail = txtLetsEncryptEmail.Text;
					System.Net.IPAddress ip;
					var urls = string.IsNullOrEmpty(Settings.Urls) ? Settings.WebSiteDomain : Settings.Urls;
					Settings.LetsEncryptCertificateDomains = string.Join(",", urls.Split(',', ';')
						.Where(url => url.StartsWith("https", StringComparison.OrdinalIgnoreCase) ||
							url.StartsWith("net.tcp", StringComparison.OrdinalIgnoreCase))
						.Select(url => new Uri(url).Host)
						.Where(host => !System.Net.IPAddress.TryParse(host, out ip))
						.ToArray());
				} else if (tabControl.SelectedTab == tabPageManual)
				{
					Settings.ConfigureCertificateManually = manualCert.Checked;

					if (!manualCert.Checked)
					{
						e.Cancel = true;
						return;
					}
				}
			}

			base.OnBeforeMoveNext(e);
		}

		private void btnOpenCertFile_Click(object sender, EventArgs e)
		{
			if (openCertFileDialog.ShowDialog() == DialogResult.OK)
			{
				txtCertFileFile.Text = openCertFileDialog.FileName;
			}
		}

		private void btnChooseInstalledCertificate_Click(object sender, EventArgs e)
		{
			try
			{
				using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
				store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
				var available = new X509Certificate2Collection();
				foreach (var certificate in store.Certificates)
					if (certificate.HasPrivateKey) available.Add(certificate);
				if (available.Count == 0)
				{
					ShowWarning("No installed machine certificates with private keys were found.");
					return;
				}
				var selected = X509Certificate2UI.SelectFromCollection(available,
					"Choose a Portal certificate", "Select an installed certificate for the Portal.",
					X509SelectionFlag.SingleSelection, Handle);
				if (selected.Count == 0) return;
				txtStoreLocation.Text = nameof(StoreLocation.LocalMachine);
				txtStoreName.Text = nameof(StoreName.My);
				txtStoreFindType.Text = nameof(X509FindType.FindByThumbprint);
				txtStoreFindValue.Text = selected[0].Thumbprint;
			}
			catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException || ex is UnauthorizedAccessException)
			{
				ShowWarning($"Could not open the machine certificate store: {ex.Message}");
			}
		}
	}
}
