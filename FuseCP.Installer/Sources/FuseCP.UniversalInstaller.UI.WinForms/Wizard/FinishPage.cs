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
using System.Diagnostics;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace FuseCP.UniversalInstaller.WinForms
{
	public partial class FinishPage : BannerWizardPage
	{
		public FinishPage()
		{
			InitializeComponent();
		}

		protected internal override void OnBeforeDisplay(EventArgs e)
		{
			base.OnBeforeDisplay(e);
			if (Installer.Current.HasError)
			{
				this.Text = "Setup failed";
				txtLog.Text = Installer.Current.Error.SourceException.ToString();
				btnCopyJoinToken.Enabled = false;
				btnCopyPassword.Enabled = false;
				//ParentForm.DialogResult = DialogResult.Abort;
			} else
			{
				this.Text = "Setup complete";
				var recordValues = FinishSummary.BuildRecordValues(Installer.Current.Settings);
				btnCopyJoinToken.Enabled = recordValues.Any(line => line.StartsWith("- Server join token", StringComparison.Ordinal));
				btnCopyPassword.Enabled = recordValues.Any(line => line.StartsWith("- Server password", StringComparison.Ordinal));
				this.txtLog.Text = string.Join(Environment.NewLine,
					new[] { "The Installer has:" }
					.Concat(Installer.Current.InstallLogs.SelectMany(log =>
					{
						bool first = true;
						return log.Split('\n')
							.Where(line => !string.IsNullOrWhiteSpace(line))
							.Select(line =>
							{
								line = line.Trim();
								line = first ? $"- {line}" : $"  {line}";
								first = false;
								return line;
							});
					}))
					.Concat(recordValues));
				//ParentForm.DialogResult = DialogResult.OK;
			}

			this.Description = "Click Finish to exit the wizard.";
			this.AllowMoveBack = false;
			this.AllowCancel = false;
			LayoutRecordActions();
		}

		/// <summary>
		/// Sizes the log box to its content so no dead whitespace remains inside it (long content
		/// still scrolls within the capped height) and parks both copy buttons directly beneath the
		/// box instead of at a fixed offset that leaves a visible band above them.
		/// </summary>
		private void LayoutRecordActions()
		{
			int preferredHeight = txtLog.GetPreferredSize(new Size(txtLog.ClientSize.Width, 0)).Height + 6;
			int maximumHeight = Math.Max(80, ClientSize.Height - txtLog.Top - 37);
			txtLog.Height = Math.Min(Math.Max(preferredHeight, 80), maximumHeight);
			btnCopyPassword.Top = btnCopyJoinToken.Top = txtLog.Bottom + 6;
			btnCopyPassword.Left = ClientSize.Width - 156;
			btnCopyJoinToken.Left = ClientSize.Width - 316;
		}

		protected internal override void OnAfterDisplay(EventArgs e)
		{
			base.OnAfterDisplay(e);
			//unattended setup
			if (Installer.Current.Settings.Installer.IsUnattended)
				Wizard.GoNext();
		}
		
		private void OnLinkClicked(object sender, LinkClickedEventArgs e)
		{
			var startInfo = new ProcessStartInfo(e.LinkText);
			startInfo.UseShellExecute = true;
			startInfo.Verb = "open";
			Process.Start(startInfo);
		}

		private void OnViewLogLinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
		{
			Log.ShowLogFile();
		}

		private void OnCopyJoinTokenClicked(object sender, EventArgs e)
		{
			CopyRecordValue("- Server join token");
		}

		private void OnCopyPasswordClicked(object sender, EventArgs e)
		{
			CopyRecordValue("- Server password");
		}

		/// <summary>
		/// Copies the value behind a finish-summary record line. The label portion never contains a
		/// colon-space, so splitting on the first one yields the secret/value regardless of whether
		/// the line is the generated or retained-password variant.
		/// </summary>
		private void CopyRecordValue(string prefix)
		{
			var line = txtLog.Text
				.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
				.Select(x => x.Trim())
				.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal));
			if (line == null)
				return;
			int separator = line.IndexOf(": ", StringComparison.Ordinal);
			if (separator < 0)
				return;
			string value = line.Substring(separator + 2).Trim();
			if (value.Length > 0)
				Clipboard.SetText(value);
		}
	}
}
