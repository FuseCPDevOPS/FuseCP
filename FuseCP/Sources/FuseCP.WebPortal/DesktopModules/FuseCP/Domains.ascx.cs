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
using System.Data;
using System.Configuration;
using System.Collections;
using System.Web;
using System.Web.Security;
using System.Web.UI;
using System.Web.UI.WebControls;
using System.Web.UI.WebControls.WebParts;
using System.Web.UI.HtmlControls;
using System.Linq;
#if NET5_0_OR_GREATER
using System.Net.Http;
#endif

using FuseCP.EnterpriseServer;
using System.Collections.Generic;
using System.Text;

namespace FuseCP.Portal
{
    public partial class Domains : FuseCPModuleBase
    {
        public Dictionary<int, string> dnsRecords;

        protected void Page_Load(object sender, EventArgs e)
        {
            ScriptManager.RegisterNamedClientScriptResource(Page, "jquery");

            dnsRecords = new Dictionary<int, string>();

            gvDomains.PageSize = UsersHelper.GetDisplayItemsPerPage();

            // SE Check
            bool SEEnable = false;

            if (Convert.ToBoolean(ConfigurationManager.AppSettings["SpamExpertsEnable"]))
            {
                SEEnable = true;
            }

            // visibility
            chkRecursive.Visible = (PanelSecurity.SelectedUser.Role != UserRole.User);
            gvDomains.Columns[5].Visible = gvDomains.Columns[6].Visible = (PanelSecurity.SelectedUser.Role != UserRole.User) && chkRecursive.Checked;
			gvDomains.Columns[7].Visible = (PanelSecurity.SelectedUser.Role == UserRole.Administrator);
            gvDomains.Columns[8].Visible = SEEnable;
            gvDomains.Columns[9].Visible = (PanelSecurity.EffectiveUser.Role == UserRole.Administrator);

            if (!IsPostBack)
            {
                // toggle controls
                btnAddDomain.Enabled = PackagesHelper.CheckGroupQuotaEnabled(PanelSecurity.PackageId, ResourceGroups.Os, Quotas.OS_DOMAINS)
                    || PackagesHelper.CheckGroupQuotaEnabled(PanelSecurity.PackageId, ResourceGroups.Os, Quotas.OS_SUBDOMAINS)
                    || PackagesHelper.CheckGroupQuotaEnabled(PanelSecurity.PackageId, ResourceGroups.Os, Quotas.OS_DOMAINPOINTERS);

                searchBox.AddCriteria("DomainName", GetLocalizedString("SearchField.DomainName"));
                if ((PanelSecurity.SelectedUser.Role != UserRole.User) && chkRecursive.Checked)
                {
                    searchBox.AddCriteria("Username", GetLocalizedString("SearchField.Username"));
                    searchBox.AddCriteria("FullName", GetLocalizedString("SearchField.FullName"));
                    searchBox.AddCriteria("Email", GetLocalizedString("SearchField.Email"));
                }
            }

            // F-041: the WebForms-for-Core shim does not bubble the GridView Command
            // event to RowCommand, so handle the Detach postback directly here. The
            // DomainID is carried in __EVENTARGUMENT by the cmdDetach OnClientClick.
            if (IsPostBack)
            {
                string evtTarget = Request.Form["__EVENTTARGET"];
                if (evtTarget != null && evtTarget.EndsWith("cmdDetach", StringComparison.Ordinal))
                {
                    int domainId = Utils.ParseInt(Request.Form["__EVENTARGUMENT"], 0);
                    if (domainId > 0)
                    {
                        int result = ES.Services.Servers.DetachDomain(domainId);
                        if (result < 0)
                            ShowResultMessage(result);
                        else
                            gvDomains.DataBind();
                    }
                }
            }

            searchBox.AjaxData = GetSearchBoxAjaxData();
        }

        public string GetItemEditUrl(object packageId, object itemId)
        {
            return EditUrl("DomainID", itemId.ToString(), "edit_item",
                PortalUtils.SPACE_ID_PARAM + "=" + packageId);
        }

        public string GetUserHomePageUrl(int userId)
        {
            return PortalUtils.GetUserHomePageUrl(userId);
        }

        public string GetSpaceHomePageUrl(int spaceId)
        {
            return NavigateURL(PortalUtils.SPACE_ID_PARAM, spaceId.ToString());
        }

        public string GetItemsPageUrl(string parameterName, string parameterValue)
        {
            return NavigateURL(PortalUtils.SPACE_ID_PARAM, PanelSecurity.PackageId.ToString(),
                parameterName + "=" + parameterValue);
        }

        public string GetDomainTypeName(bool isSubDomain, bool isPreviewDomain, bool isDomainPointer)
        {
            if(isDomainPointer)
                return GetLocalizedString("DomainType.DomainPointer");
            else if (isSubDomain)
                return GetLocalizedString("DomainType.SubDomain");
            else
                return GetLocalizedString("DomainType.Domain");
        }

        public string GetDomainExpirationDate(object expirationDateObject, object LastUpdateDateObject)
        {
            var expirationDate = expirationDateObject as DateTime?;
            var lastUpdateDate = LastUpdateDateObject as DateTime?;
           
            if (expirationDate != null && expirationDate < DateTime.Now)
            {
                return GetLocalizedString("DomainExpirationDate.Expired");
            }
            else if(expirationDate != null)
            {
                return expirationDate.Value.ToShortDateString();
            }
            else if (lastUpdateDate == null)
            {
                return GetLocalizedString("DomainExpirationDate.NotChecked");
            }
            else
            {
                return GetLocalizedString("DomainExpirationDate.NotExist");
            }
        }

        public bool ShowDomainDnsInfo(object expirationDateObject, object LastUpdateDateObject, bool isTopLevelDomain)
        {
            var expirationDate = expirationDateObject as DateTime?;
            var lastUpdateDate = LastUpdateDateObject as DateTime?;

            if (!isTopLevelDomain)
            {
                return false;
            }
            else if (expirationDate != null && expirationDate < DateTime.Now)
            {
                return false;
            }
            else if(expirationDate != null)
            {
                return true;
            }
            else if (lastUpdateDate == null)
            {
                return false;
            }
            else
            {
                return false;
            }
        }

        public string GetDomainDnsRecords(int domainId)
        {
if (dnsRecords.TryGetValue(domainId, out var _ckv))
            {
                return _ckv;
            }

            var records = ES.Services.Servers.GetDomainDnsRecords(domainId);

            if (!records.Any())
            {
                dnsRecords.Add(domainId, string.Empty);

                return string.Empty;
            }

            var header = GetLocalizedString("DomainLookup.TooltipHeader");

            var tooltipLines = new List<string>();

            tooltipLines.Add(header);
            tooltipLines.Add(" ");
            tooltipLines.AddRange( records.Select(x=>string.Format("{0}: {1}", x.RecordType, x.Value)));

            dnsRecords.Add(domainId, string.Join("\r\n", tooltipLines));

            return dnsRecords[domainId];
        }

        public string GetDomainTooltip(int domainId, string registrar)
        {
            var dnsString = GetDomainDnsRecords(domainId);

            var tooltipLines = new List<string>();

            if (!string.IsNullOrEmpty(registrar))
            {
                var header = GetLocalizedString("DomainLookup.TooltipHeader.Registrar");
                tooltipLines.Add(header + " " + registrar);
                tooltipLines.Add("\r\n");
            }

            return string.Join("\r\n", tooltipLines) + dnsString;
        }

        protected void odsDomainsPaged_Selected(object sender, ObjectDataSourceStatusEventArgs e)
        {
            if (e.Exception != null)
            {
                ProcessException(e.Exception);
                //this.DisableControls = true;
                e.ExceptionHandled = true;
            }
        }

        protected void btnAddDomain_Click(object sender, EventArgs e)
        {
            Response.Redirect(EditUrl(PortalUtils.SPACE_ID_PARAM, PanelSecurity.PackageId.ToString(), "add_domain"));
        }

 		protected void gvDomains_RowCommand(object sender, GridViewCommandEventArgs e)
 		{
 			// F-041: the WebForms-for-Core shim does not bubble the GridView Command
 			// event to RowCommand, so this handler never fires. The Detach postback
 			// is handled in Page_Load instead. Kept as a stub for the markup wiring.
 		}

 		protected void gvDomains_RowDataBound(object sender, GridViewRowEventArgs e)
 		{
 			// F-041: carry the DomainID into the Detach postback via a data attribute,
 			// since the WebForms-for-Core shim does not render the LinkButton
 			// CommandArgument into __EVENTARGUMENT.
 			LinkButton cmdDetach = e.Row.FindControl("cmdDetach") as LinkButton;
 			if (cmdDetach != null)
 				cmdDetach.Attributes["data-itemid"] = Convert.ToString(cmdDetach.CommandArgument);
 		}

        public string GetSearchBoxAjaxData()
        {
            StringBuilder res = new StringBuilder();
            res.Append("PagedStored: 'Domains'");
            res.Append(", RedirectUrl: '" + GetItemEditUrl(Request.QueryString["SpaceID"] ?? "-1", "{0}").Substring(2) + "'");
            res.Append(", PackageID: " + (String.IsNullOrEmpty(Request.QueryString["SpaceID"]) ? "-1" : Request.QueryString["SpaceID"]));
            res.Append(", ServerID: " + (String.IsNullOrEmpty(Request.QueryString["ServerID"]) ? "0" : Request.QueryString["ServerID"]));
            res.Append(", Recursive: ($('#" + chkRecursive.ClientID + "').val() == 'on')");
            return res.ToString();
        }

        // RB ADDED for SpamExperts
        #region
        protected void btnSE_Click(object sender, EventArgs e)
        {
            string SEUrl = ConfigurationManager.AppSettings["SpamExpertsUrl"];
            string SEUser = ConfigurationManager.AppSettings["SpamExpertsUser"];
            string SEPassword = ConfigurationManager.AppSettings["SpamExpertsPassword"];

            Button btn = sender as Button;
            string domain = btn!.CommandArgument;


            string result = string.Empty;
            try
            {
                #if NET5_0_OR_GREATER
                using (var handler = new HttpClientHandler())
                {
                    handler.Credentials = new System.Net.NetworkCredential(SEUser, SEPassword);
                    using (var client = new HttpClient(handler))
                    {
                        string uri = SEUrl + "api/authticket/create/username/" + domain;
                        result = client.GetStringAsync(uri).GetAwaiter().GetResult();
                    }
                }
                #else
                System.Net.WebClient Client = new System.Net.WebClient();
                Client.Credentials = new System.Net.NetworkCredential(SEUser, SEPassword);
                string uri = SEUrl + "api/authticket/create/username/" + domain;
                using (System.IO.Stream strm = Client.OpenRead(uri))
                {
                    System.IO.StreamReader sr = new System.IO.StreamReader(strm);
                    result = sr.ReadToEnd();
                }
                #endif
            }
            catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
            {
                result = string.Empty;
            }

            if (!string.IsNullOrEmpty(result))
            {
                string script = "window.open('" + SEUrl + "?authticket=" + result + "', 'SpamExperts');";
                ScriptManager.RegisterClientScriptBlock(this, typeof(Page), "SpamExperts", script, true);
            }
        }
        #endregion

    }
}
