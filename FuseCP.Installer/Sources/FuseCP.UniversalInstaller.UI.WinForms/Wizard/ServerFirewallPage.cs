// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.ComponentModel;
using System.Drawing;
using System.Net;
using System.Windows.Forms;

namespace FuseCP.UniversalInstaller.WinForms
{
	public sealed class ServerFirewallPage : BannerWizardPage
	{
		private readonly CheckBox createRule;
		private readonly TextBox remoteAddress;
		private readonly CheckBox includePublicProfile;

		public ServerFirewallPage()
		{
			Size = new Size(457, 228);
			AutoScaleMode = AutoScaleMode.Font;
			createRule = new CheckBox
			{
				Location = new Point(20, 15),
				Size = new Size(410, 25),
				Text = "Allow the Enterprise Server through Windows Firewall"
			};
			var label = new Label
			{
				Location = new Point(20, 55),
				Size = new Size(415, 35),
				Text = "Enterprise Server IP address or CIDR subnet:"
			};
			remoteAddress = new TextBox { Location = new Point(20, 90), Size = new Size(300, 23), Enabled = false };
			includePublicProfile = new CheckBox
			{
				Location = new Point(20, 120),
				Size = new Size(410, 25),
				Text = "Also allow access on Public network profiles",
				Enabled = false
			};
			var note = new Label
			{
				Location = new Point(20, 155),
				Size = new Size(415, 65),
				Text = "Domain and Private profiles are included. Public networks may be less trusted. The specified source restriction applies to all selected profiles; network firewalls must be configured separately."
			};
			createRule.CheckedChanged += (_, _) =>
			{
				remoteAddress.Enabled = createRule.Checked;
				includePublicProfile.Enabled = createRule.Checked;
			};
			Controls.AddRange(new Control[] { createRule, label, remoteAddress, includePublicProfile, note });
		}

		protected override void InitializePageInternal()
		{
			base.InitializePageInternal();
			Text = "Server Firewall";
			Description = "Optionally allow an Enterprise Server to connect.";
			AllowMoveBack = true;
			AllowMoveNext = true;
			AllowCancel = true;
			var value = Installer.Current.Settings.Server.FirewallRemoteAddress;
			remoteAddress.Text = value ?? "";
			createRule.Checked = !string.IsNullOrEmpty(value);
			includePublicProfile.Checked = createRule.Checked && Installer.Current.Settings.Server.FirewallIncludePublicProfile;
		}

		protected internal override void OnBeforeMoveNext(CancelEventArgs e)
		{
			var settings = Installer.Current.Settings.Server;
			if (createRule.Checked)
			{
				if (!WindowsServerFirewall.TryNormalizeAddress(remoteAddress.Text, out var address))
				{
					ShowWarning("Enter a specific IP address or non-zero CIDR subnet, for example 192.0.2.10 or 192.0.2.0/24.");
					e.Cancel = true;
					return;
				}
				if (IPAddress.TryParse(settings.WebSiteIp, out var ip) && IPAddress.IsLoopback(ip))
				{
					ShowWarning("The website is bound to a loopback address. Select a network address before allowing remote access.");
					e.Cancel = true;
					return;
				}
				settings.FirewallRemoteAddress = address;
				settings.FirewallIncludePublicProfile = includePublicProfile.Checked;
			}
			else
			{
				settings.FirewallRemoteAddress = null;
				settings.FirewallIncludePublicProfile = false;
			}
			base.OnBeforeMoveNext(e);
		}
	}
}
